using Contracts;
using MassTransit;
using MediaWorkerService.Infrastructure.Models;
using Microsoft.EntityFrameworkCore;

namespace MediaWorkerService.Infrastructure;

/// <summary>
/// Cron-воркер (ТЗ п.3 Сервис 3): раз в 5 минут ищет зависшие задачи
/// (статус Processing, LastUpdated > 10 минут назад) и сбрасывает их в Pending
/// для повторной обработки. Опирается на композитный индекс IX_Jobs_Status_LastUpdated.
/// После сброса повторно публикует ProcessMediaCommand — без этого задача
/// осталась бы в Pending навсегда (исходное сообщение уже подтверждено брокеру).
/// Если лимит попыток исчерпан, задача фиксируется как Failed.
/// </summary>
public class StaleJobRecoveryService(
    IServiceScopeFactory scopeFactory,
    ILogger<StaleJobRecoveryService> logger) : BackgroundService
{
    private static readonly TimeSpan ScanInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan StaleThreshold = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "StaleJobRecoveryService started (interval={Interval}, threshold={Threshold})",
            ScanInterval, StaleThreshold);

        using var timer = new PeriodicTimer(ScanInterval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    break;
                }

                await RecoverStaleJobsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Ошибка скана не должна ронять процесс — попробуем на следующем тике.
                logger.LogError(ex, "Stale job recovery scan failed");
            }
        }
    }

    private async Task RecoverStaleJobsAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JobsDbContext>();
        var publishEndpoint = scope.ServiceProvider.GetRequiredService<IPublishEndpoint>();

        var staleBefore = DateTimeOffset.UtcNow - StaleThreshold;

        var staleJobs = await db.Jobs
            .AsNoTracking()
            .Where(j => j.Status == JobStatus.Processing && j.LastUpdated < staleBefore)
            .Select(j => new { j.Id, j.SourceUrl, j.TargetFormat, j.Attempts })
            .ToListAsync(ct);

        if (staleJobs.Count == 0)
        {
            logger.LogDebug("No stale jobs found");
            return;
        }

        foreach (var job in staleJobs)
        {
            if (job.Attempts >= JobProcessingLimits.MaxAttempts)
            {
                await FailExhaustedJobAsync(db, publishEndpoint, job.Id, job.Attempts, ct);
                continue;
            }

            // Атомарный перевод Processing → Pending: rowcount = 1 означает,
            // что задачу восстановили именно мы (защита от нескольких реплик).
            var recovered = await db.Jobs
                .Where(j => j.Id == job.Id && j.Status == JobStatus.Processing)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(j => j.Status, JobStatus.Pending)
                    .SetProperty(j => j.LastUpdated, DateTimeOffset.UtcNow),
                    ct);

            if (recovered == 0)
            {
                continue;
            }

            // Исходное сообщение уже подтверждено брокеру, поэтому публикуем новое.
            var correlationId = Guid.NewGuid();
            await publishEndpoint.Publish<ProcessMediaCommand>(new
            {
                JobId = job.Id,
                CorrelationId = correlationId.ToString(),
                SourceUrl = job.SourceUrl,
                TargetFormat = job.TargetFormat
            }, ct);

            logger.LogWarning(
                "Recovered stale job {JobId} (attempts={Attempts}) back to Pending and republished ProcessMediaCommand (CorrelationId={CorrelationId})",
                job.Id, job.Attempts, correlationId);
        }
    }

    private async Task FailExhaustedJobAsync(
        JobsDbContext db,
        IPublishEndpoint publishEndpoint,
        Guid jobId,
        int attempts,
        CancellationToken ct)
    {
        var failed = await db.Jobs
            .Where(j => j.Id == jobId && j.Status == JobStatus.Processing)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, JobStatus.Failed)
                .SetProperty(j => j.LastUpdated, DateTimeOffset.UtcNow),
                ct);

        if (failed == 0)
        {
            return;
        }

        var correlationId = Guid.NewGuid();
        await publishEndpoint.Publish<JobFailedEvent>(new
        {
            JobId = jobId,
            CorrelationId = correlationId.ToString(),
            Reason = $"Job exceeded the maximum number of attempts ({JobProcessingLimits.MaxAttempts}) and was recovered as stale.",
            FailedAt = DateTimeOffset.UtcNow
        }, ct);

        logger.LogError(
            "Stale job {JobId} exhausted {Attempts} attempt(s); marked Failed (CorrelationId={CorrelationId})",
            jobId, attempts, correlationId);
    }
}
