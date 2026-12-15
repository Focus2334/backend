using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace CloudMediaVortex.Telemetry;

/// <summary>
/// Единая точка подключения телеметрии (ТЗ п.6):
/// трейсы (OpenTelemetry → OTLP → Jaeger), метрики (OpenTelemetry → Prometheus /metrics),
/// обогащение логов TraceId/SpanId/CorrelationId/UserId.
/// </summary>
public static class TelemetryExtensions
{
    public static IHostApplicationBuilder AddCloudMediaVortexTelemetry(
        this IHostApplicationBuilder builder,
        string serviceName)
    {
        var options = builder.Configuration
            .GetSection(TelemetryOptions.SectionName)
            .Get<TelemetryOptions>() ?? new TelemetryOptions();

        var version = typeof(TelemetryExtensions).Assembly.GetName().Version?.ToString() ?? "1.0.0";

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName, serviceVersion: version))
            .WithTracing(tracing =>
            {
                tracing
                    .AddSource(TelemetryConstants.Name)
                    .AddSource(TelemetryConstants.MassTransitSource)
                    .AddSource(TelemetryConstants.SignalRSource)
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddEntityFrameworkCoreInstrumentation();

                if (options.Enabled)
                {
                    tracing.AddOtlpExporter(o =>
                    {
                        o.Endpoint = new Uri(options.OtlpEndpoint);
                        o.Protocol = OtlpExportProtocol.Grpc;
                    });
                }
            })
            .WithMetrics(metrics =>
            {
                metrics
                    .AddMeter(TelemetryConstants.Name)
                    .AddMeter(TelemetryConstants.MassTransitMeter)
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation();

                if (options.PrometheusEnabled)
                {
                    metrics.AddPrometheusExporter();
                }

                if (options.Enabled)
                {
                    metrics.AddOtlpExporter(o =>
                    {
                        o.Endpoint = new Uri(options.OtlpEndpoint);
                        o.Protocol = OtlpExportProtocol.Grpc;
                    });
                }
            });

        return builder;
    }

    /// <summary>
    /// Подключает скрейп-эндпоинт Prometheus и middleware сквозного контекста
    /// (CorrelationId/UserId в логи). Вызывать после UseAuthentication/UseAuthorization.
    /// </summary>
    public static WebApplication UseCloudMediaVortexTelemetry(this WebApplication app)
    {
        var options = app.Configuration
            .GetSection(TelemetryOptions.SectionName)
            .Get<TelemetryOptions>() ?? new TelemetryOptions();

        if (options.PrometheusEnabled)
        {
            app.MapPrometheusScrapingEndpoint(options.PrometheusPath);
        }

        app.UseMiddleware<RequestContextMiddleware>();
        return app;
    }
}
