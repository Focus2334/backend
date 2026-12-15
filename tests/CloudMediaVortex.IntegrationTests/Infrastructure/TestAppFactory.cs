using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace CloudMediaVortex.IntegrationTests.Infrastructure;

/// <summary>
/// Создаёт <see cref="WebApplicationFactory{TEntryPoint}"/> сервиса с переопределённой
/// конфигурацией: строки подключения указывают на Testcontainers, телеметрия выключена.
/// TEntryPoint — любой публичный тип сборки сервиса (задаёт сборку для резолвера).
/// </summary>
internal static class TestAppFactory
{
    public static WebApplicationFactory<TEntryPoint> Create<TEntryPoint>(InfrastructureFixture infra)
        where TEntryPoint : class =>
        new WebApplicationFactory<TEntryPoint>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) =>
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:PostgreSQL"] = infra.PostgresConnectionString,
                    ["ConnectionStrings:RabbitMQ"] = infra.RabbitMqConnectionString,
                    ["Jwt:Issuer"] = TestAuth.Issuer,
                    ["Jwt:Audience"] = TestAuth.Audience,
                    ["Jwt:SigningKey"] = TestAuth.SigningKey,
                    ["Telemetry:Enabled"] = "false",
                    ["Telemetry:PrometheusEnabled"] = "false",
                    ["Telemetry:Elasticsearch:Enabled"] = "false"
                })));
}
