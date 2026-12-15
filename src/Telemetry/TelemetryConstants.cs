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

    /// <summary>Имя ActivitySource собственных SignalR-спанов (подписка/отправка уведомлений).</summary>
    public const string SignalRSource = "CloudMediaVortex.SignalR";

    /// <summary>Имя Meter MassTransit (метрики шины: receive/consume/publish).</summary>
    public const string MassTransitMeter = "MassTransit";

    public const string CorrelationIdProperty = "CorrelationId";
    public const string UserIdProperty = "UserId";

    /// <summary>Заголовок сквозного идентификатора операции.</summary>
    public const string CorrelationIdHeader = "X-Correlation-Id";
}
