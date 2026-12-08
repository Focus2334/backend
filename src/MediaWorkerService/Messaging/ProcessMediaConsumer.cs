using CloudMediaVortex.Telemetry;
using Contracts;
using MassTransit;
using MediaWorkerService.Infrastructure;
using MediaWorkerService.Infrastructure.Models;
using MediaWorkerService.MediaProcessing;
using Microsoft.EntityFrameworkCore;

namespace MediaWorkerService.Messaging;

/// <summary>
/// Консьюмер команд на обработку (очередь media-processing-worker).
/// Lease-механизм: атомарный перевод Pending → Processing предотвращает
/// параллельную обработку одной задачи разными репликами воркера.
/// Идемпотентность: задачи в Processing/Completed/Failed не берутся в работу.
/// Ошибки не проглатываются: до исчерпания лимита попыток задача возвращается
/// в Pending и сообщение уходит на Retry, после — публикуется JobFailedEvent,
/// а сообщение попадает в DLQ (media-processing-worker_error).
/// </summary>
public class ProcessMediaConsumer(
    JobsDbContext db,
    IMediaProcessor mediaProcessor,
    JobMetrics metrics,
    ILogger<ProcessMediaConsumer> logger) :
    IConsumer<ProcessMediaCommand>
{
    public async Task Consume(ConsumeContext<ProcessMediaCommand> context)
    {
        var msg = context.Message;

        // --- Lease: атомарный UPDATE WHERE status = 'Pending' ---
        // SQL-уровень: UPDATE jobs SET status='Processing', attempts=attempts+1,
        // last_updated=now() WHERE id=@id AND status='Pending'.
        // Rowcount = 0 → задачу уже взял другой воркер (или она в финальном статусе).
        var leased = await db.Jobs
            .Where(j => j.Id == msg.JobId && j.Status == JobStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, JobStatus.Processing)
                .SetProperty(j => j.LastUpdated, DateTimeOffset.UtcNow)
                .SetProperty(j => j.Attempts, j => j.Attempts + 1),
                context.CancellationToken);

        if (leased == 0)
        {
            logger.LogInformation(
                "Job {JobId} not in Pending state (already leased or finished); command ignored (CorrelationId={CorrelationId})",
                msg.JobId, msg.CorrelationId);
            return;
        }

        var jobInfo = await db.Jobs
            .AsNoTracking()
            .Where(j => j.Id == msg.JobId)
            .Select(j => new { j.Attempts, j.CreatedAt })
            .FirstAsync(context.CancellationToken);

        var attempts = jobInfo.Attempts;

        using (logger.BeginScope(new Dictionary<string, object>
               {
                   ["CorrelationId"] = msg.CorrelationId,
                   ["JobId"] = msg.JobId
               }))
        {
            logger.LogInformation(
                "Job {JobId} leased, processing started (attempt {Attempt}/{MaxAttempts})",
                msg.JobId, attempts, JobProcessingLimits.MaxAttempts);

            try
            {
                // Реальная конвертация через ffmpeg CLI (ТЗ п.3 Сервис 3).
                var resultUrl = await mediaProcessor.ConvertAsync(msg, context.CancellationToken);

                await context.Publish<JobCompletedEvent>(new
                {
                    msg.JobId,
                    msg.CorrelationId,
                    ResultUrl = resultUrl,
                    CompletedAt = DateTimeOffset.UtcNow
                }, context.CancellationToken);

                metrics.JobCompleted();
                metrics.RecordProcessingDuration(
                    (DateTimeOffset.UtcNow - jobInfo.CreatedAt).TotalSeconds);

                logger.LogInformation("Job {JobId} completed, JobCompletedEvent published", msg.JobId);
            }
            catch (OperationCanceledException)
            {
                // Шатдаун: задача останется в Processing и будет восстановлена Cron-воркером.
                logger.LogWarning("Processing of job {JobId} cancelled (shutdown); job left in Processing for recovery", msg.JobId);
                throw;
            }
            catch (Exception ex)
            {
                if (attempts < JobProcessingLimits.MaxAttempts)
                {
                    // Возвращаем задачу в Pending, иначе Retry-политика MassTransit
                    // не сможет повторно взять lease (задача осталась бы в Processing).
                    await db.Jobs
                        .Where(j => j.Id == msg.JobId && j.Status == JobStatus.Processing)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(j => j.Status, JobStatus.Pending)
                            .SetProperty(j => j.LastUpdated, DateTimeOffset.UtcNow),
                            CancellationToken.None);

                    logger.LogWarning(
                        ex,
                        "Job {JobId} attempt {Attempt}/{MaxAttempts} failed; reset to Pending for retry",
                        msg.JobId, attempts, JobProcessingLimits.MaxAttempts);

                    // Пробрасываем исключение — MassTransit выполнит Retry (3 × 2 сек).
                    throw;
                }

                logger.LogError(
                    ex,
                    "Job {JobId} failed after {Attempts} attempt(s); publishing JobFailedEvent and moving message to DLQ",
                    msg.JobId, attempts);

                await context.Publish<JobFailedEvent>(new
                {
                    msg.JobId,
                    msg.CorrelationId,
                    Reason = $"Processing failed after {attempts} attempt(s): {ex.Message}",
                    FailedAt = DateTimeOffset.UtcNow
                }, context.CancellationToken);

                metrics.JobFailed();

                // Retry-политика исчерпана (MaxAttempts согласован с её интервалами),
                // поэтому сообщение уйдёт в media-processing-worker_error (DLQ).
                throw;
            }
        }
    }
}
