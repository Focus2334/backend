namespace CloudMediaVortex.IntegrationTests.Infrastructure;

/// <summary>
/// Все интеграционные тесты делят одну инфраструктуру и выполняются последовательно
/// (тесты внутри коллекции xUnit не запускаются параллельно).
/// </summary>
[CollectionDefinition(Name)]
public sealed class IntegrationCollection : ICollectionFixture<InfrastructureFixture>
{
    public const string Name = "integration";
}
