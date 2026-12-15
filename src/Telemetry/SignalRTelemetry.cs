using System.Diagnostics;

namespace CloudMediaVortex.Telemetry;

/// <summary>
/// ActivitySource собственной инструментации SignalR (ТЗ п.6): у OpenTelemetry
/// нет штатной инструментации SignalR, поэтому подписка на задачу и отправка
/// уведомления оборачиваются в спаны вручную.
/// </summary>
public static class SignalRTelemetry
{
    public static readonly ActivitySource Source = new(TelemetryConstants.SignalRSource);
}
