namespace CloudMediaVortex.Telemetry;

/// <summary>
/// Настройки телеметрии (секция "Telemetry" в appsettings.json).
/// </summary>
public sealed class TelemetryOptions
{
    public const string SectionName = "Telemetry";

    /// <summary>Глобальный выключатель экспорта трейсов/метрик (сам SDK остаётся поднятым).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>OTLP-эндпоинт коллектора (Jaeger принимает OTLP по gRPC на 4317).</summary>
    public string OtlpEndpoint { get; set; } = "http://localhost:4317";

    /// <summary>Публиковать метрики для скрейпа Prometheus (эндпоинт /metrics).</summary>
    public bool PrometheusEnabled { get; set; } = true;

    /// <summary>Путь скрейпа метрик.</summary>
    public string PrometheusPath { get; set; } = "/metrics";

    public ElasticsearchOptions Elasticsearch { get; set; } = new();
}

/// <summary>Отправка структурных логов Serilog напрямую в Elasticsearch (Kibana читает те же индексы).</summary>
public sealed class ElasticsearchOptions
{
    public bool Enabled { get; set; }

    public string Uri { get; set; } = "http://localhost:9200";

    public string IndexFormat { get; set; } = "cmv-{0:yyyy.MM.dd}";
}
