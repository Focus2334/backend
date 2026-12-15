using CloudMediaVortex.Telemetry.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CloudMediaVortex.Tests;

/// <summary>
/// Проверки readiness-хелперов: при недоступной зависимости статус должен быть Unhealthy.
/// (Успешный сценарий проверяется интеграционно с реальными контейнерами на Этапе 2.)
/// </summary>
public class HealthCheckTests
{
    private static HealthCheckContext Context(IHealthCheck check) => new()
    {
        Registration = new HealthCheckRegistration("test", check, failureStatus: null, tags: null)
    };

    [Fact]
    public async Task PostgresHealthCheck_Unreachable_ReturnsUnhealthy()
    {
        var check = new PostgresHealthCheck(
            "Host=127.0.0.1;Port=1;Username=test;Password=test;Timeout=1;Command Timeout=1");

        var result = await check.CheckHealthAsync(Context(check));

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }

    [Fact]
    public async Task RabbitMqHealthCheck_Unreachable_ReturnsUnhealthy()
    {
        var check = new RabbitMqHealthCheck("amqp://guest:guest@127.0.0.1:1/");

        var result = await check.CheckHealthAsync(Context(check));

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }
}
