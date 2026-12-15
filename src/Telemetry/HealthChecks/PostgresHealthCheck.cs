using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace CloudMediaVortex.Telemetry.HealthChecks;

/// <summary>
/// Readiness-проверка доступности PostgreSQL: открывает соединение и выполняет
/// тривиальный запрос. Используется эндпоинтом /health/ready (тег "ready").
/// </summary>
public sealed class PostgresHealthCheck(string connectionString) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = new NpgsqlCommand("SELECT 1", connection);
            await command.ExecuteScalarAsync(cancellationToken);

            return HealthCheckResult.Healthy("PostgreSQL is reachable.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("PostgreSQL is not reachable.", ex);
        }
    }
}
