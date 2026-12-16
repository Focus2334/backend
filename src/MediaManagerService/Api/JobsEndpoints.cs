using System.Security.Claims;
using CloudMediaVortex.Telemetry;
using Contracts;
using MassTransit;
using MediaManagerService.Hubs;
using MediaManagerService.Infrastructure;
using MediaManagerService.Infrastructure.Models;
using MediaManagerService.Security;
using MediaManagerService.Statistics;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MediaManagerService.Api;

public static class JobsEndpoints
{
    private const int DefaultPageSize = 50;
    private const int MaxPageSize = 200;

    public static IEndpointRouteBuilder MapJobsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/jobs")
            .WithTags("Jobs")
            .RequireAuthorization();

        group.MapPost("/", CreateJobAsync).WithName("CreateJob");
        group.MapPost("/upload", CreateJobFromUploadAsync).WithName("CreateJobFromUpload");
        group.MapGet("/stats", GetStatsAsync).WithName("GetJobStats");
        group.MapGet("/{id:guid}", GetJobAsync).WithName("GetJob");
        group.MapGet("/{id:guid}/result", GetResultAsync).WithName("GetJobResult");
        group.MapGet("/", GetJobsAsync).WithName("GetJobs");
        group.MapPatch("/{id:guid}", UpdateJobAsync).WithName("UpdateJob");
        group.MapDelete("/{id:guid}", DeleteJobAsync).WithName("DeleteJob");

        return app;
    }

    private static async Task<IResult> CreateJobAsync(
        CreateJobRequest request,
        JobsDbContext db,
        IPublishEndpoint publishEndpoint,
        JobMetrics metrics,
        ClaimsPrincipal user,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        // Валидация входящих параметров (ТЗ, п.3 Сервис 2).
        if (string.IsNullOrWhiteSpace(request.SourceUrl) ||
            !Uri.TryCreate(request.SourceUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["sourceUrl"] = ["SourceUrl must be an absolute http(s) URL."]
            });
        }

        if (string.IsNullOrWhiteSpace(request.TargetFormat) ||
            !MediaFormats.IsSupported(request.TargetFormat))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["targetFormat"] = [$"Unsupported target format '{request.TargetFormat}'. Supported: {string.Join(", ", MediaFormats.Supported)}."]
            });
        }

        var userId = user.GetUserId();
        var now = DateTimeOffset.UtcNow;
        var job = new Job
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            SourceUrl = request.SourceUrl,
            TargetFormat = request.TargetFormat.ToLowerInvariant(),
            Status = JobStatus.Pending,
            Attempts = 0,
            CreatedAt = now,
            LastUpdated = now
        };

        // Сквозной идентификатор операции (CorrelationId) — в сообщении и логах.
        var correlationId = Guid.NewGuid();

        db.Jobs.Add(job);
        db.JobEvents.Add(new JobEvent
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            EventName = "JobCreated",
            Message = $"Job created, queued for processing. CorrelationId={correlationId}.",
            Timestamp = DateTimeOffset.UtcNow
        });

        // С EF Outbox (UseBusOutbox) публикация попадает в outbox_message,
        // а SaveChanges коммитит задачу, событие и сообщение одной транзакцией.
        await publishEndpoint.Publish<ProcessMediaCommand>(new
        {
            JobId = job.Id,
            CorrelationId = correlationId.ToString(),
            SourceUrl = job.SourceUrl,
            SourcePath = (string?)null,
            TargetFormat = job.TargetFormat
        }, ct);

        await db.SaveChangesAsync(ct);

        using (logger.BeginScope(new Dictionary<string, object>
        {
            ["CorrelationId"] = correlationId,
            ["JobId"] = job.Id,
            ["UserId"] = userId
        }))
        {
            logger.LogInformation("Job {JobId} created by user {UserId} and queued in outbox", job.Id, userId);
        }

        metrics.JobCreated();

        return Results.Created($"/api/jobs/{job.Id}", ToResponse(job));
    }

    private static async Task<IResult> GetJobAsync(
        Guid id,
        JobsDbContext db,
        ClaimsPrincipal user,
        CancellationToken ct)
    {
        var userId = user.GetUserId();

        // Задачи других пользователей неотличимы от несуществующих (не раскрываем их наличие).
        var job = await db.Jobs
            .AsNoTracking()
            .FirstOrDefaultAsync(j => j.Id == id && j.UserId == userId, ct);

        return job is null
            ? Results.Problem(statusCode: StatusCodes.Status404NotFound,
                title: "Job not found", detail: $"Job '{id}' does not exist.")
            : Results.Ok(ToResponse(job));
    }

    private static async Task<IResult> GetJobsAsync(
        JobsDbContext db,
        ClaimsPrincipal user,
        CancellationToken ct,
        int skip = 0,
        int take = DefaultPageSize)
    {
        var userId = user.GetUserId();

        skip = Math.Max(skip, 0);
        take = Math.Clamp(take, 1, MaxPageSize);

        var jobs = await db.Jobs
            .AsNoTracking()
            .Where(j => j.UserId == userId)
            .OrderByDescending(j => j.CreatedAt)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

        return Results.Ok(jobs.Select(ToResponse));
    }

    /// <summary>
    /// Агрегированная статистика по задачам текущего пользователя (Этап 6).
    /// </summary>
    private static async Task<IResult> GetStatsAsync(
        JobStatsService statsService,
        ClaimsPrincipal user,
        CancellationToken ct,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        string? groupBy = null)
    {
        if (from is not null && to is not null && from > to)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["from"] = ["'from' must be earlier than or equal to 'to'."]
            });
        }

        var normalized = (groupBy ?? "all").Trim().ToLowerInvariant();
        if (normalized is not ("all" or "day" or "format"))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["groupBy"] = ["'groupBy' must be one of: all, day, format."]
            });
        }

        var mode = normalized switch
        {
            "day" => StatsGroupBy.Day,
            "format" => StatsGroupBy.Format,
            _ => StatsGroupBy.All
        };

        var stats = await statsService.GetStatsAsync(user.GetUserId(), from, to, mode, ct);
        return Results.Ok(stats);
    }

    /// <summary>
    /// Создаёт задачу из загруженного файла (multipart/form-data: поле file + targetFormat).
    /// Файл сохраняется в общий каталог (Storage:UploadsDirectory; в production — volume uploads),
    /// доступный воркеру по тому же пути.
    /// </summary>
    private static async Task<IResult> CreateJobFromUploadAsync(
        HttpRequest request,
        JobsDbContext db,
        IPublishEndpoint publishEndpoint,
        IOptions<StorageOptions> storage,
        JobMetrics metrics,
        ClaimsPrincipal user,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        if (!request.HasFormContentType)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["file"] = ["Request must be multipart/form-data with a 'file' field."]
            });
        }

        var form = await request.ReadFormAsync(ct);
        var file = form.Files.GetFile("file");
        var targetFormat = form["targetFormat"].ToString().Trim();

        if (file is null || file.Length == 0)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["file"] = ["A non-empty file is required."]
            });
        }

        if (!MediaFormats.IsSupported(targetFormat))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["targetFormat"] = [$"Unsupported target format '{targetFormat}'. Supported: {string.Join(", ", MediaFormats.Supported)}."]
            });
        }

        var options = storage.Value;
        if (file.Length > options.MaxUploadBytes)
        {
            return Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge,
                title: "File too large",
                detail: $"Maximum upload size is {options.MaxUploadBytes / (1024 * 1024)} MB.");
        }

        var userId = user.GetUserId();
        var jobId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        // Безопасное имя: только имя файла, без путей.
        var safeName = Path.GetFileName(file.FileName);
        if (string.IsNullOrWhiteSpace(safeName))
        {
            safeName = "input";
        }

        var uploadsRoot = Path.GetFullPath(options.UploadsDirectory);
        var jobDirectory = Path.Combine(uploadsRoot, jobId.ToString("N"));
        Directory.CreateDirectory(jobDirectory);
        var storedPath = Path.Combine(jobDirectory, safeName);

        await using (var stream = File.Create(storedPath))
        {
            await file.CopyToAsync(stream, ct);
        }

        var job = new Job
        {
            Id = jobId,
            UserId = userId,
            SourceUrl = $"upload://{safeName}",
            TargetFormat = targetFormat.ToLowerInvariant(),
            Status = JobStatus.Pending,
            Attempts = 0,
            CreatedAt = now,
            LastUpdated = now
        };

        var correlationId = Guid.NewGuid();

        db.Jobs.Add(job);
        db.JobEvents.Add(new JobEvent
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            EventName = "JobCreated",
            Message = $"Uploaded file '{safeName}' queued for processing. CorrelationId={correlationId}.",
            Timestamp = DateTimeOffset.UtcNow
        });

        await publishEndpoint.Publish<ProcessMediaCommand>(new
        {
            JobId = job.Id,
            CorrelationId = correlationId.ToString(),
            SourceUrl = job.SourceUrl,
            SourcePath = storedPath,
            TargetFormat = job.TargetFormat
        }, ct);

        await db.SaveChangesAsync(ct);

        using (logger.BeginScope(new Dictionary<string, object>
        {
            ["CorrelationId"] = correlationId,
            ["JobId"] = job.Id,
            ["UserId"] = userId
        }))
        {
            logger.LogInformation(
                "Job {JobId} created from uploaded file {FileName} by user {UserId}",
                job.Id, safeName, userId);
        }

        metrics.JobCreated();

        return Results.Created($"/api/jobs/{job.Id}", ToResponse(job));
    }

    /// <summary>
    /// Отдаёт сконвертированный файл пользователю. Файл записан воркером в общий
    /// каталог (Storage:OutputDirectory; в production — volume worker-output).
    /// </summary>
    private static async Task<IResult> GetResultAsync(
        Guid id,
        JobsDbContext db,
        IOptions<StorageOptions> storage,
        ClaimsPrincipal user,
        CancellationToken ct)
    {
        var userId = user.GetUserId();

        var job = await db.Jobs
            .AsNoTracking()
            .FirstOrDefaultAsync(j => j.Id == id && j.UserId == userId, ct);

        if (job is null)
        {
            return Results.Problem(statusCode: StatusCodes.Status404NotFound,
                title: "Job not found", detail: $"Job '{id}' does not exist.");
        }

        if (job.Status != JobStatus.Completed)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Result not available",
                detail: $"Job '{id}' is in status '{job.Status}'; the result is available only for completed jobs.");
        }

        var outputDirectory = Path.GetFullPath(storage.Value.OutputDirectory);
        var fileName = $"{job.Id:N}.{job.TargetFormat}";
        var filePath = Path.GetFullPath(Path.Combine(outputDirectory, fileName));

        // Защита от path traversal: итоговый путь обязан лежать внутри каталога результатов.
        if (!filePath.StartsWith(outputDirectory + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid result path");
        }

        if (!File.Exists(filePath))
        {
            return Results.Problem(statusCode: StatusCodes.Status404NotFound,
                title: "Result file not found",
                detail: $"Result for job '{id}' is not present on disk.");
        }

        return Results.File(
            filePath,
            contentType: ContentTypeFor(job.TargetFormat),
            fileDownloadName: fileName,
            enableRangeProcessing: true);
    }

    private static string ContentTypeFor(string format) => format.ToLowerInvariant() switch
    {
        "mp4" => "video/mp4",
        "webm" => "video/webm",
        "mkv" => "video/x-matroska",
        "avi" => "video/x-msvideo",
        "mov" => "video/quicktime",
        "mp3" => "audio/mpeg",
        "wav" => "audio/wav",
        "flac" => "audio/flac",
        "ogg" => "audio/ogg",
        "jpg" or "jpeg" => "image/jpeg",
        "png" => "image/png",
        "webp" => "image/webp",
        _ => "application/octet-stream"
    };

    /// <summary>
    /// Частичное обновление своей задачи (PATCH): смена целевого формата и/или отмена.
    /// Разрешено только для задач в статусе Pending.
    /// </summary>
    private static async Task<IResult> UpdateJobAsync(
        Guid id,
        UpdateJobRequest request,
        JobsDbContext db,
        IHubContext<JobsHub> hubContext,
        ClaimsPrincipal user,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var userId = user.GetUserId();

        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == id && j.UserId == userId, ct);
        if (job is null)
        {
            return JobNotFound(id);
        }

        if (job.Status != JobStatus.Pending)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Job not editable",
                detail: $"Job '{id}' is in status '{job.Status}'; only pending jobs can be modified.");
        }

        var cancelled = request.Cancel == true;
        var newFormat = request.TargetFormat?.Trim().ToLowerInvariant();

        if (!cancelled && string.IsNullOrWhiteSpace(newFormat))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["request"] = ["Provide 'targetFormat' and/or 'cancel: true'."]
            });
        }

        if (!string.IsNullOrWhiteSpace(newFormat) && !MediaFormats.IsSupported(newFormat))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["targetFormat"] = [$"Unsupported target format '{request.TargetFormat}'. Supported: {string.Join(", ", MediaFormats.Supported)}."]
            });
        }

        if (!string.IsNullOrWhiteSpace(newFormat))
        {
            job.TargetFormat = newFormat;
        }

        if (cancelled)
        {
            job.Status = JobStatus.Cancelled;
        }

        job.LastUpdated = DateTimeOffset.UtcNow;

        db.JobEvents.Add(new JobEvent
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            EventName = cancelled ? "JobCancelled" : "JobUpdated",
            Message = cancelled
                ? "Job cancelled by user."
                : $"Target format changed to '{job.TargetFormat}'.",
            Timestamp = DateTimeOffset.UtcNow
        });

        await db.SaveChangesAsync(ct);

        logger.LogInformation(
            "Job {JobId} updated by user {UserId} (cancelled={Cancelled})", job.Id, userId, cancelled);

        if (cancelled)
        {
            await hubContext.Clients
                .Group(JobsHub.GroupName(job.Id.ToString()))
                .SendAsync("JobStatusChanged",
                    new JobStatusChanged(job.Id, job.Status.ToString(), "Job cancelled by user."), ct);
        }

        return Results.Ok(ToResponse(job));
    }

    /// <summary>
    /// Удаление своей задачи вместе с её событиями (DELETE). Задача в обработке
    /// удалению не подлежит.
    /// </summary>
    private static async Task<IResult> DeleteJobAsync(
        Guid id,
        JobsDbContext db,
        ClaimsPrincipal user,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var userId = user.GetUserId();

        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == id && j.UserId == userId, ct);
        if (job is null)
        {
            return JobNotFound(id);
        }

        if (job.Status == JobStatus.Processing)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Job in progress",
                detail: $"Job '{id}' is being processed and cannot be deleted.");
        }

        await db.JobEvents.Where(e => e.JobId == id).ExecuteDeleteAsync(ct);
        db.Jobs.Remove(job);
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Job {JobId} deleted by user {UserId}", id, userId);

        return Results.NoContent();
    }

    private static IResult JobNotFound(Guid id) =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound,
            title: "Job not found", detail: $"Job '{id}' does not exist.");

    private static JobResponse ToResponse(Job job) =>
        new(job.Id, job.UserId, job.Status.ToString(), job.SourceUrl, job.TargetFormat,
            job.Attempts, job.CreatedAt, job.LastUpdated,
            job.Status == JobStatus.Completed ? $"/api/jobs/{job.Id}/result" : null);
}
