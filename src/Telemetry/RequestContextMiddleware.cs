using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Serilog.Context;

namespace CloudMediaVortex.Telemetry;

/// <summary>
/// Прокидывает сквозной контекст в каждый лог запроса (ТЗ п.6.1):
/// CorrelationId (из заголовка X-Correlation-Id либо TraceId текущего спана)
/// и UserId (claim "sub" JWT). CorrelationId также возвращается клиенту.
/// </summary>
public sealed class RequestContextMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = ResolveCorrelationId(context);
        context.Response.Headers[TelemetryConstants.CorrelationIdHeader] = correlationId;

        var userId = context.User.FindFirst("sub")?.Value;

        using (LogContext.PushProperty(TelemetryConstants.CorrelationIdProperty, correlationId))
        using (LogContext.PushProperty(TelemetryConstants.UserIdProperty, userId ?? "anonymous"))
        {
            await next(context);
        }
    }

    private static string ResolveCorrelationId(HttpContext context)
    {
        var header = context.Request.Headers[TelemetryConstants.CorrelationIdHeader].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(header))
        {
            return header;
        }

        return Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
    }
}
