using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;

namespace CloudMediaVortex.IntegrationTests.Infrastructure;

/// <summary>
/// Общая инфраструктура для интеграционных тестов: один контейнер PostgreSQL и один
/// RabbitMQ на всю коллекцию. Запускается только когда есть Docker (см. DockerFact).
///
/// Строки подключения и параметры JWT передаются сервисам через переменные окружения:
/// в отличие от ConfigureAppConfiguration, env читаются на старте Program (WebApplication.CreateBuilder),
/// поэтому переопределяют и валидацию JWT, и регистрацию DbContext/MassTransit.
/// </summary>
public sealed class InfrastructureFixture : IAsyncLifetime
{
    private static readonly string[] EnvironmentKeys =
    [
        "ConnectionStrings__PostgreSQL",
        "ConnectionStrings__RabbitMQ",
        "Jwt__Issuer",
        "Jwt__Audience",
        "Jwt__SigningKey",
        "Telemetry__Enabled",
        "Telemetry__PrometheusEnabled",
        "Telemetry__Elasticsearch__Enabled"
    ];

    private PostgreSqlContainer? _postgres;
    private RabbitMqContainer? _rabbitMq;

    public string PostgresConnectionString { get; private set; } = string.Empty;

    public string RabbitMqConnectionString { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
        _rabbitMq = new RabbitMqBuilder("rabbitmq:3.13-management-alpine").Build();

        await _postgres.StartAsync();
        await _rabbitMq.StartAsync();

        PostgresConnectionString = _postgres.GetConnectionString();
        RabbitMqConnectionString = _rabbitMq.GetConnectionString();

        ApplyEnvironment();
    }

    public async Task DisposeAsync()
    {
        foreach (var key in EnvironmentKeys)
        {
            Environment.SetEnvironmentVariable(key, null);
        }

        if (_rabbitMq is not null)
        {
            await _rabbitMq.DisposeAsync();
        }

        if (_postgres is not null)
        {
            await _postgres.DisposeAsync();
        }
    }

    private void ApplyEnvironment()
    {
        Set("ConnectionStrings__PostgreSQL", PostgresConnectionString);
        Set("ConnectionStrings__RabbitMQ", RabbitMqConnectionString);
        Set("Jwt__Issuer", TestAuth.Issuer);
        Set("Jwt__Audience", TestAuth.Audience);
        Set("Jwt__SigningKey", TestAuth.SigningKey);
        Set("Telemetry__Enabled", "false");
        Set("Telemetry__PrometheusEnabled", "false");
        Set("Telemetry__Elasticsearch__Enabled", "false");
    }

    private static void Set(string key, string value) =>
        Environment.SetEnvironmentVariable(key, value);
}
