using System.Diagnostics.Metrics;
using CloudMediaVortex.Telemetry;
using MediaManagerService.Infrastructure;
using MediaManagerService.Infrastructure.Models;
using Microsoft.EntityFrameworkCore;

namespace MediaManagerService.Telemetry;

/// <summary>
/// Периодически измеряет число задач в статусах Pending/Processing и публикует
/// gauge'и tasks_pending_total / tasks_processing_total (ТЗ п.6.3).
/// </summary>
public sealed class PendingJobsMetrics : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PendingJobsMetrics> _logger;
    private long _pendingCount;
    private long _processingCount;

    public PendingJobsMetrics(
        IMeterFactory meterFactory,
        IServiceScopeFactory scopeFactory,
        ILogger<PendingJobsMetrics> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;

        var meter = meterFactory.Create(TelemetryConstants.Name);

        meter.CreateObservableGauge(
            "tasks_pending_total",
            () => Volatile.Read(ref _pendingCount),
            unit: "{job}",
            description: "Current number of jobs waiting to be processed.");

        meter.CreateObservableGauge(
            "tasks_processing_total",
            () => Volatile.Read(ref _processingCount),
            unit: "{job}",
            description: "Current number of jobs currently being processed.");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RefreshAsync(stoppingToken);

                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to refresh pending jobs gauge");
            }
        }
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JobsDbContext>();

        var pending = await db.Jobs.LongCountAsync(j => j.Status == JobStatus.Pending, ct);
        var processing = await db.Jobs.LongCountAsync(j => j.Status == JobStatus.Processing, ct);

        Volatile.Write(ref _pendingCount, pending);
        Volatile.Write(ref _processingCount, processing);
    }
}
