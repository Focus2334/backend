using MassTransit;
using MediaManagerService.Infrastructure;
using MediaManagerService.Infrastructure.Models;
using Contracts;
using Microsoft.EntityFrameworkCore;

namespace MediaManagerService.Api;

public static class JobsEndpoints
{
    public static IEndpointRouteBuilder MapJobsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/jobs").WithTags("Jobs");

        group.MapPost("/", CreateJobAsync).WithName("CreateJob");
        group.MapGet("/{id:guid}", GetJobAsync).WithName("GetJob");

        return app;
    }

    private static async Task<IResult> CreateJobAsync(
        CreateJobRequest request,
        JobsDbContext db,
        IBus bus,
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

        var now = DateTimeOffset.UtcNow;
        var job = new Job
        {
            Id = Guid.NewGuid(),
            SourceUrl = request.SourceUrl,
            TargetFormat = request.TargetFormat.ToLowerInvariant(),
            Status = JobStatus.Pending,
            Attempts = 0,
            CreatedAt = now,
            LastUpdated = now
        };

        db.Jobs.Add(job);
        await db.SaveChangesAsync(ct);

        // Сквозной идентификатор операции (CorrelationId) — в сообщении и логах.
        var correlationId = Guid.NewGuid();

        db.JobEvents.Add(new JobEvent
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            EventName = "JobCreated",
            Message = $"Job created, queued for processing. CorrelationId={correlationId}.",
            Timestamp = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(ct);

        await bus.Publish<ProcessMediaCommand>(new
        {
            JobId = job.Id,
            CorrelationId = correlationId.ToString(),
            SourceUrl = job.SourceUrl,
            TargetFormat = job.TargetFormat
        }, ct);

        using (logger.BeginScope(new Dictionary<string, object>
               {
                   ["CorrelationId"] = correlationId,
                   ["JobId"] = job.Id
               }))
        {
            logger.LogInformation("Job {JobId} created and ProcessMediaCommand published", job.Id);
        }

        return Results.Created($"/api/jobs/{job.Id}", ToResponse(job));
    }

    private static async Task<IResult> GetJobAsync(
        Guid id,
        JobsDbContext db,
        CancellationToken ct)
    {
        var job = await db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id, ct);

        return job is null
            ? Results.Problem(statusCode: StatusCodes.Status404NotFound,
                title: "Job not found", detail: $"Job '{id}' does not exist.")
            : Results.Ok(ToResponse(job));
    }

    private static JobResponse ToResponse(Job job) =>
        new(job.Id, job.Status.ToString(), job.SourceUrl, job.TargetFormat,
            job.Attempts, job.CreatedAt, job.LastUpdated);
}
