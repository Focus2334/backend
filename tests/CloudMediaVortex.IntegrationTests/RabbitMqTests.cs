using System.Text;
using CloudMediaVortex.IntegrationTests.Infrastructure;
using RabbitMQ.Client;

namespace CloudMediaVortex.IntegrationTests;

/// <summary>
/// Проверка инфраструктуры RabbitMQ (ТЗ: publisher/consumer): сообщение,
/// отправленное в очередь, успешно доставляется.
/// </summary>
[Collection(IntegrationCollection.Name)]
public class RabbitMqTests(InfrastructureFixture infra)
{
    [DockerFact]
    public async Task Publish_And_Consume_RoundTrip()
    {
        var factory = new ConnectionFactory { Uri = new Uri(infra.RabbitMqConnectionString) };
        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();

        var queue = $"cmv-test-{Guid.NewGuid():N}";
        await channel.QueueDeclareAsync(
            queue: queue, durable: false, exclusive: true, autoDelete: true);

        var payload = "hello-rabbit";
        await channel.BasicPublishAsync(
            exchange: string.Empty,
            routingKey: queue,
            body: Encoding.UTF8.GetBytes(payload));

        var received = await channel.BasicGetAsync(queue, autoAck: true);

        Assert.NotNull(received);
        Assert.Equal(payload, Encoding.UTF8.GetString(received!.Body.ToArray()));
    }
}
