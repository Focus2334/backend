namespace CloudMediaVortex.IntegrationTests.Infrastructure;

/// <summary>
/// <see cref="FactAttribute"/>, который пропускает тест, если Docker недоступен
/// (интеграционные тесты поднимают реальные контейнеры PostgreSQL/RabbitMQ).
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class DockerFactAttribute : FactAttribute
{
    public DockerFactAttribute()
    {
        if (!DockerEnvironment.IsAvailable)
        {
            Skip = "Docker is not available; integration test skipped.";
        }
    }
}
