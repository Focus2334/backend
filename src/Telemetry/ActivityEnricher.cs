using System.Diagnostics;
using Serilog.Core;
using Serilog.Events;

namespace CloudMediaVortex.Telemetry;

/// <summary>
/// Добавляет TraceId/SpanId текущего Activity (OpenTelemetry) в каждый лог (ТЗ п.6.1).
/// Заменяет внешний enricher, чтобы не тянуть лишнюю зависимость.
/// </summary>
public sealed class ActivityEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        var activity = Activity.Current;
        if (activity is null)
        {
            return;
        }

        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("TraceId", activity.TraceId.ToString()));
        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("SpanId", activity.SpanId.ToString()));
    }
}
