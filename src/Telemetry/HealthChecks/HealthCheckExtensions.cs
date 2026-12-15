using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CloudMediaVortex.Telemetry.HealthChecks;

/// <summary>
/// Readiness-проверки зависимостей (ТЗ, раздел «health/readiness endpoints»).
/// Liveness (/health) остаётся тривиальным; readiness (/health/ready) проверяет
/// доступность PostgreSQL и, при необходимости, RabbitMQ.
/// </summary>
public static class HealthCheckExtensions
{
    /// <summary>
    /// Регистрирует readiness-проверки на основе строк подключения из конфигурации.
    /// Проверки помечаются тегом "ready".
    /// </summary>
    public static IServiceCollection AddCloudMediaVortexReadiness(
        this IServiceCollection services,
        IConfiguration configuration,
        bool includeRabbitMq)
    {
        var builder = services.AddHealthChecks();

        var postgres = configuration.GetConnectionString("PostgreSQL");
        if (!string.IsNullOrWhiteSpace(postgres))
        {
            builder.AddCheck("postgres", new PostgresHealthCheck(postgres), tags: ["ready"]);
        }

        if (includeRabbitMq)
        {
            var rabbitMq = configuration.GetConnectionString("RabbitMQ");
            if (!string.IsNullOrWhiteSpace(rabbitMq))
            {
                builder.AddCheck("rabbitmq", new RabbitMqHealthCheck(rabbitMq), tags: ["ready"]);
            }
        }

        return services;
    }

    /// <summary>
    /// Маппит readiness-эндпоинт /health/ready: выполняет проверки с тегом "ready"
    /// и возвращает JSON. Статус HTTP — 200 (Healthy/Degraded) или 503 (Unhealthy).
    /// </summary>
    public static WebApplication MapReadinessHealth(this WebApplication app, string serviceName)
    {
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("ready"),
            ResponseWriter = (context, report) => WriteReadinessAsync(context, report, serviceName)
        });

        return app;
    }

    private static Task WriteReadinessAsync(HttpContext context, HealthReport report, string serviceName)
    {
        context.Response.ContentType = "application/json";

        var payload = new
        {
            status = report.Status.ToString(),
            service = serviceName,
            checks = report.Entries.Select(entry => new
            {
                name = entry.Key,
                status = entry.Value.Status.ToString(),
                description = entry.Value.Description
            })
        };

        return context.Response.WriteAsync(JsonSerializer.Serialize(payload));
    }
}
