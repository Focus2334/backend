using Contracts;
using MassTransit;
using MediaWorkerService.Infrastructure;
using MediaWorkerService.Infrastructure.Models;
using Microsoft.EntityFrameworkCore;

namespace MediaWorkerService.Messaging;

/// <summary>
/// Консьюмер команд на обработку (очередь media-processing-worker).
/// Lease-механизм: атомарный перевод Pending → Processing предотвращает
/// параллельную обработку одной задачи разными репликами воркера.
/// Идемпотентность: задачи в Processing/Completed/Failed не берутся в работу.
/// </summary>
public class ProcessMediaConsumer(
    JobsDbContext db,
    ILogger<ProcessMediaConsumer> logger) :
    IConsumer<ProcessMediaCommand>
{
    // Длительность имитации ресурсоемкой работы (ТЗ: Task.Delay с логированием шагов).
    private static readonly TimeSpan SimulatedWorkDuration = TimeSpan.FromSeconds(5);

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

        using (logger.BeginScope(new Dictionary<string, object>
               {
                   ["CorrelationId"] = msg.CorrelationId,
                   ["JobId"] = msg.JobId
               }))
        {
            logger.LogInformation("Job {JobId} leased, processing started", msg.JobId);

            try
            {
                await SimulateWorkAsync(msg, context.CancellationToken);

                var resultUrl = $"https://storage.local/results/{msg.JobId}.{msg.TargetFormat}";

                await context.Publish<JobCompletedEvent>(new
                {
                    msg.JobId,
                    msg.CorrelationId,
                    ResultUrl = resultUrl,
                    CompletedAt = DateTimeOffset.UtcNow
                }, context.CancellationToken);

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
                logger.LogError(ex, "Job {JobId} failed", msg.JobId);

                await context.Publish<JobFailedEvent>(new
                {
                    msg.JobId,
                    msg.CorrelationId,
                    Reason = ex.Message,
                    FailedAt = DateTimeOffset.UtcNow
                }, context.CancellationToken);

                // Не пробрасываем исключение наружу: результат зафиксирован событием,
                // повторная доставка команды не нужна (иначе — retry/DLQ ради пустого повторного запуска).
            }
        }
    }

    /// <summary>
    /// Имитация ресурсоемкой работы (вместо вызова ffmpeg): пошаговый Task.Delay с логированием.
    /// </summary>
    private static async Task SimulateWorkAsync(ProcessMediaCommand msg, CancellationToken ct)
    {
        const int steps = 5;
        var stepDelay = SimulatedWorkDuration / steps;

        for (var i = 1; i <= steps; i++)
        {
            await Task.Delay(stepDelay, ct);
            // TODO: здесь будет вызов ffmpeg CLI (ТЗ п.3 Сервис 3).
        }
    }
}
