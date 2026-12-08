namespace CloudMediaVortex.Telemetry;

/// <summary>
/// Общие имена для телеметрии: единый Meter и ActivitySource, чтобы
/// метрики/трейсы всех сервисов попадали в общий набор (ТЗ п.6).
/// </summary>
public static class TelemetryConstants
{
    /// <summary>Имя Meter/ActivitySource для бизнес-инструментов и кастомных спанов.</summary>
    public const string Name = "CloudMediaVortex";

    /// <summary>Имя ActivitySource MassTransit (для сквозной трассировки через RabbitMQ).</summary>
    public const string MassTransitSource = "MassTransit";

    public const string CorrelationIdProperty = "CorrelationId";
    public const string UserIdProperty = "UserId";

    /// <summary>Заголовок сквозного идентификатора операции.</summary>
    public const string CorrelationIdHeader = "X-Correlation-Id";
}
