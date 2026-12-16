using Microsoft.Extensions.Configuration;
using Serilog;
using Serilog.Sinks.Elasticsearch;

namespace CloudMediaVortex.Telemetry;

/// <summary>
/// Обогащение структурных логов (ТЗ п.6.1) и опциональная отправка в Elasticsearch.
/// TraceId/SpanId добавляются <see cref="ActivityEnricher"/> из Activity.Current.
/// </summary>
public static class SerilogExtensions
{
    public static LoggerConfiguration AddCloudMediaVortexObservability(
        this LoggerConfiguration configuration,
        IConfiguration config,
        string serviceName)
    {
        configuration
            .Enrich.FromLogContext()
            .Enrich.WithProperty("service.name", serviceName)
            .Enrich.With(new ActivityEnricher());

        var es = config.GetSection($"{TelemetryOptions.SectionName}:Elasticsearch")
            .Get<ElasticsearchOptions>();

        if (es is { Enabled: true })
        {
            configuration.WriteTo.Elasticsearch(new ElasticsearchSinkOptions(new Uri(es.Uri))
            {
                AutoRegisterTemplate = true,
                IndexFormat = es.IndexFormat,
                EmitEventFailure = EmitEventFailureHandling.WriteToSelfLog
            });
        }

        var logstash = config.GetSection($"{TelemetryOptions.SectionName}:Logstash")
            .Get<LogstashOptions>();

        if (logstash is { Enabled: true })
        {
            // Serilog → Logstash (http input) → Elasticsearch: альтернатива прямой отправке в ES.
            // Построчный JSON (Logstash: codec json_lines).
            configuration.WriteTo.Http(
                logstash.Uri,
                queueLimitBytes: null,
                batchFormatter: new NewlineJsonBatchFormatter());
        }

        return configuration;
    }
}
