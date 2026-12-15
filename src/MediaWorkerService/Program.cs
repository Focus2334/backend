using CloudMediaVortex.Telemetry;
using CloudMediaVortex.Telemetry.HealthChecks;
using MassTransit;
using MediaWorkerService.Infrastructure;
using MediaWorkerService.MediaProcessing;
using MediaWorkerService.Messaging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    Log.Information("Starting MediaWorkerService");

    // Воркер поднимает минимальный web-хост (Kestrel) только ради /metrics и /health.
    var builder = WebApplication.CreateBuilder(args);

    // Serilog: структурное JSON-логирование в stdout (требование ТЗ, раздел 6).
    builder.Logging.ClearProviders();
    builder.Logging.AddSerilog(new LoggerConfiguration()
        .ReadFrom.Configuration(builder.Configuration)
        .AddCloudMediaVortexObservability(builder.Configuration, "MediaWorkerService")
        .CreateLogger());

    // Минимальный контекст: воркер работает только с таблицей jobs.
    // Схему создает MediaManagerService через миграции.
    builder.Services.AddDbContext<JobsDbContext>(options =>
        options.UseNpgsql(builder.Configuration.GetConnectionString("PostgreSQL")));

    // ffmpeg-обработка (ТЗ п.3 Сервис 3): настройки из секции "Ffmpeg".
    builder.Services.Configure<FfmpegOptions>(
        builder.Configuration.GetSection(FfmpegOptions.SectionName));
    builder.Services.AddSingleton<IMediaProcessor, FfmpegMediaProcessor>();

    // Бизнес-метрики задач (jobs_created/completed/failed, длительность обработки).
    builder.Services.AddSingleton<JobMetrics>();

    // Телеметрия (ТЗ п.6): трейсы (OTLP→Jaeger), метрики (Prometheus /metrics), обогащение логов.
    builder.AddCloudMediaVortexTelemetry("MediaWorkerService");

    // Readiness: PostgreSQL + RabbitMQ (тег "ready").
    builder.Services.AddCloudMediaVortexReadiness(builder.Configuration, includeRabbitMq: true);

    // Метрики длины очередей RabbitMQ (opt-in через Telemetry:RabbitMq:ManagementUri).
    builder.AddCloudMediaVortexQueueMetrics();

    // MassTransit + RabbitMQ.
    builder.Services.AddMassTransit(x =>
    {
        x.AddConsumer<ProcessMediaConsumer>();

        x.UsingRabbitMq((context, cfg) =>
        {
            cfg.Host(new Uri(builder.Configuration.GetConnectionString("RabbitMQ")!));

            // Resilience (ТЗ п.5): 3 повторные попытки с интервалом 2 секунды.
            // Интервалы выводятся из JobProcessingLimits.MaxAttempts, чтобы лимит
            // попыток в консьюмере и политика Retry оставались согласованными.
            cfg.UseMessageRetry(r => r.Intervals(JobProcessingLimits.RetryIntervals));

            // Очередь из ТЗ: media-processing-worker (команды на обработку).
            // При исчерпании ретраев сообщение уходит в media-processing-worker_error (DLQ).
            cfg.ReceiveEndpoint("media-processing-worker", e =>
            {
                e.ConfigureConsumer<ProcessMediaConsumer>(context);
            });

            cfg.ConfigureEndpoints(context);
        });
    });

    // Cron-воркер: восстановление зависших задач.
    builder.Services.AddHostedService<StaleJobRecoveryService>();

    var app = builder.Build();

    // /metrics (Prometheus) + сквозной CorrelationId/UserId в логах.
    app.UseCloudMediaVortexTelemetry();

    app.MapGet("/health", () => Results.Ok(new { status = "Healthy", service = "MediaWorkerService" }))
        .WithName("Health");
    app.MapReadinessHealth("MediaWorkerService");

    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "MediaWorkerService terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
