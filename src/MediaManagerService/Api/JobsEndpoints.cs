using CloudMediaVortex.Telemetry;
using System.Security.Claims;
using Contracts;
using MassTransit;
using MediaManagerService.Infrastructure;
using MediaManagerService.Infrastructure.Models;
using MediaManagerService.Security;
using MediaManagerService.Statistics;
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
        group.MapGet("/stats", GetStatsAsync).WithName("GetJobStats");
        group.MapGet("/{id:guid}", GetJobAsync).WithName("GetJob");
        group.MapGet("/{id:guid}/result", GetResultAsync).WithName("GetJobResult");
        group.MapGet("/", GetJobsAsync).WithName("GetJobs");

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

    private static JobResponse ToResponse(Job job) =>
        new(job.Id, job.UserId, job.Status.ToString(), job.SourceUrl, job.TargetFormat,
            job.Attempts, job.CreatedAt, job.LastUpdated,
            job.Status == JobStatus.Completed ? $"/api/jobs/{job.Id}/result" : null);
}
