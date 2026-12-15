using System.Text.Json;
using Serilog.Context;

namespace MediaManagerService.Middleware;

/// <summary>
/// Глобальный перехватчик необработанных исключений (ТЗ, п.7):
/// логирует ошибку и возвращает стандартизированный ответ RFC 7807 Problem Details.
/// </summary>
public class ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            var traceId = context.TraceIdentifier;

            using (LogContext.PushProperty("TraceId", traceId))
            {
                logger.LogError(ex, "Unhandled exception while processing {Method} {Path}",
                    context.Request.Method, context.Request.Path);
            }

            if (context.Response.HasStarted)
            {
                throw;
            }

            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.ContentType = "application/problem+json";

            var payload = JsonSerializer.Serialize(new
            {
                type = "https://httpstatuses.com/500",
                title = "An unexpected error occurred.",
                status = 500,
                detail = "The request could not be processed. Please try again later.",
                traceId
            });

            await context.Response.WriteAsync(payload);
        }
    }
}
