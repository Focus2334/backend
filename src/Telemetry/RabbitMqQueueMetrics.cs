using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CloudMediaVortex.Telemetry;

/// <summary>
/// Настройки сбора метрик длины очередей RabbitMQ (секция "Telemetry:RabbitMq").
/// Сбор включается только при заданном <see cref="ManagementUri"/>.
/// </summary>
public sealed class RabbitMqQueueMetricsOptions
{
    public const string SectionName = "Telemetry:RabbitMq";

    /// <summary>Базовый URI Management API (например, http://localhost:15673). Пусто — сбор выключен.</summary>
    public string? ManagementUri { get; set; }

    public string Username { get; set; } = "guest";

    public string Password { get; set; } = "guest";

    public string VirtualHost { get; set; } = "/";

    public string[] Queues { get; set; } = ["media-processing-worker", "media-processing-manager"];

    public int PollSeconds { get; set; } = 15;
}

public static class RabbitMqQueueMetricsExtensions
{
    /// <summary>
    /// Подключает gauge <c>rabbitmq_queue_messages</c> (ТЗ п.6: метрики длины очередей).
    /// No-op, если "Telemetry:RabbitMq:ManagementUri" не задан.
    /// </summary>
    public static IHostApplicationBuilder AddCloudMediaVortexQueueMetrics(this IHostApplicationBuilder builder)
    {
        var options = builder.Configuration
            .GetSection(RabbitMqQueueMetricsOptions.SectionName)
            .Get<RabbitMqQueueMetricsOptions>();

        if (options is null || string.IsNullOrWhiteSpace(options.ManagementUri))
        {
            return builder;
        }

        builder.Services.AddSingleton(options);
        builder.Services.AddHostedService<RabbitMqQueueMetricsCollector>();

        return builder;
    }
}

/// <summary>
/// Периодически опрашивает RabbitMQ Management API и публикует observable gauge
/// <c>rabbitmq_queue_messages{queue=...}</c> с текущим числом сообщений в очереди.
/// </summary>
public sealed class RabbitMqQueueMetricsCollector : BackgroundService
{
    private readonly RabbitMqQueueMetricsOptions _options;
    private readonly ILogger<RabbitMqQueueMetricsCollector> _logger;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, long> _messages = new();

    public RabbitMqQueueMetricsCollector(
        IMeterFactory meterFactory,
        RabbitMqQueueMetricsOptions options,
        ILogger<RabbitMqQueueMetricsCollector> logger)
    {
        _options = options;
        _logger = logger;

        var baseUri = options.ManagementUri!.TrimEnd('/');
        _http = new HttpClient { BaseAddress = new Uri(baseUri + "/") };
        var credentials = Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{options.Username}:{options.Password}"));
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);

        var meter = meterFactory.Create(TelemetryConstants.Name);
        foreach (var queue in options.Queues)
        {
            var name = queue;
            _messages[name] = 0;
            meter.CreateObservableGauge(
                "rabbitmq_queue_messages",
                () => new Measurement<long>(
                    _messages[name],
                    new KeyValuePair<string, object?>("queue", name)),
                unit: "{message}",
                description: "Number of messages in a RabbitMQ queue (from the Management API).");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(5, _options.PollSeconds));
        using var timer = new PeriodicTimer(interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PollAsync(stoppingToken);

                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "RabbitMQ queue metrics poll failed");

                try
                {
                    if (!await timer.WaitForNextTickAsync(stoppingToken))
                    {
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task PollAsync(CancellationToken ct)
    {
        var vhost = Uri.EscapeDataString(_options.VirtualHost);

        foreach (var queue in _options.Queues)
        {
            using var response = await _http.GetAsync(
                $"api/queues/{vhost}/{Uri.EscapeDataString(queue)}", ct);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug(
                    "RabbitMQ Management API returned {Status} for queue {Queue}",
                    response.StatusCode, queue);
                continue;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            if (document.RootElement.TryGetProperty("messages", out var messages) &&
                messages.TryGetInt64(out var value))
            {
                _messages[queue] = value;
            }
        }
    }
}
