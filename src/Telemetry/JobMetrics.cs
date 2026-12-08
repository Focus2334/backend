using System.Diagnostics.Metrics;

namespace CloudMediaVortex.Telemetry;

/// <summary>
/// Бизнес-метрики задач конвертации (ТЗ п.6.3). Регистрируется как singleton;
/// Meter создаётся через IMeterFactory, поэтому попадает в общий провайдер.
/// </summary>
public sealed class JobMetrics
{
    private readonly Counter<long> _created;
    private readonly Counter<long> _completed;
    private readonly Counter<long> _failed;
    private readonly Histogram<double> _processingDuration;

    public JobMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(TelemetryConstants.Name);

        _created = meter.CreateCounter<long>(
            "jobs_created_total", unit: "{job}", description: "Total number of conversion jobs created.");
        _completed = meter.CreateCounter<long>(
            "jobs_completed_total", unit: "{job}", description: "Total number of successfully completed jobs.");
        _failed = meter.CreateCounter<long>(
            "jobs_failed_total", unit: "{job}", description: "Total number of failed jobs.");
        _processingDuration = meter.CreateHistogram<double>(
            "job_processing_duration_seconds", unit: "s", description: "Job processing duration (created -> finished).");
    }

    public void JobCreated() => _created.Add(1);

    public void JobCompleted() => _completed.Add(1);

    public void JobFailed() => _failed.Add(1);

    public void RecordProcessingDuration(double seconds) => _processingDuration.Record(seconds);
}
