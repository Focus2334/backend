using MediaWorkerService.Infrastructure.Models;
using Microsoft.EntityFrameworkCore;

namespace MediaWorkerService.Infrastructure;

/// <summary>
/// Cron-воркер (ТЗ п.3 Сервис 3): раз в 5 минут ищет зависшие задачи
/// (статус Processing, LastUpdated > 10 минут назад) и сбрасывает их в Pending
/// для повторной обработки. Опирается на композитный индекс IX_Jobs_Status_LastUpdated.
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

        var staleBefore = DateTimeOffset.UtcNow - StaleThreshold;

        var recovered = await db.Jobs
            .Where(j => j.Status == JobStatus.Processing && j.LastUpdated < staleBefore)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, JobStatus.Pending)
                .SetProperty(j => j.LastUpdated, DateTimeOffset.UtcNow),
                ct);

        if (recovered > 0)
        {
            logger.LogWarning("Recovered {Count} stale job(s) from Processing back to Pending", recovered);
        }
        else
        {
            logger.LogDebug("No stale jobs found");
        }
    }
}
