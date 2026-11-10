using Contracts;
using MassTransit;
using MediaManagerService.Api;
using MediaManagerService.Hubs;
using MediaManagerService.Infrastructure;
using MediaManagerService.Infrastructure.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace MediaManagerService.Messaging;

/// <summary>
/// Консьюмер событий завершения задач (JobCompletedEvent / JobFailedEvent).
/// Очередь: media-processing-manager. Обновляет статус задачи в БД
/// и отправляет push-уведомление через SignalR.
/// </summary>
public class JobCompletionConsumer(
    JobsDbContext db,
    IHubContext<JobsHub> hubContext,
    ILogger<JobCompletionConsumer> logger) :
    IConsumer<JobCompletedEvent>,
    IConsumer<JobFailedEvent>
{
    public async Task Consume(ConsumeContext<JobCompletedEvent> context)
    {
        await CompleteJobAsync(context.Message.JobId, JobStatus.Completed,
            context.Message.ResultUrl, context.Message.CorrelationId, context.CancellationToken);
    }

    public async Task Consume(ConsumeContext<JobFailedEvent> context)
    {
        await CompleteJobAsync(context.Message.JobId, JobStatus.Failed,
            context.Message.Reason, context.Message.CorrelationId, context.CancellationToken);
    }

    private async Task CompleteJobAsync(
        Guid jobId, JobStatus finalStatus, string message, string correlationId, CancellationToken ct)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == jobId, ct);

        if (job is null)
        {
            logger.LogWarning(
                "Received {Status} event for unknown job {JobId} (CorrelationId={CorrelationId})",
                finalStatus, jobId, correlationId);
            return;
        }

        // Идемпотентность: повторные события для уже завершенных задач игнорируются.
        if (job.Status is JobStatus.Completed or JobStatus.Failed)
        {
            logger.LogInformation(
                "Job {JobId} already in final status {Status}; event ignored",
                jobId, job.Status);
            return;
        }

        job.Status = finalStatus;
        job.LastUpdated = DateTimeOffset.UtcNow;

        db.JobEvents.Add(new JobEvent
        {
            Id = Guid.NewGuid(),
            JobId = jobId,
            EventName = finalStatus.ToString(),
            Message = message,
            Timestamp = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(ct);

        await hubContext.Clients
            .Group(JobsHub.GroupName(jobId.ToString()))
            .SendAsync("JobStatusChanged", new JobStatusChanged(jobId, finalStatus.ToString(), message), ct);

        logger.LogInformation(
            "Job {JobId} transitioned to {Status} (CorrelationId={CorrelationId})",
            jobId, finalStatus, correlationId);
    }
}
