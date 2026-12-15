using System.Text;
using CloudMediaVortex.Telemetry;
using CloudMediaVortex.Telemetry.HealthChecks;
using MassTransit;
using MediaManagerService.Api;
using MediaManagerService.Hubs;
using MediaManagerService.Infrastructure;
using MediaManagerService.Messaging;
using MediaManagerService.Middleware;
using MediaManagerService.Security;
using MediaManagerService.Statistics;
using MediaManagerService.Telemetry;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    Log.Information("Starting MediaManagerService");

    var builder = WebApplication.CreateBuilder(args);

    // Serilog: структурное JSON-логирование в stdout (требование ТЗ, раздел 6).
    builder.Host.UseSerilog((context, services, configuration) => configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .AddCloudMediaVortexObservability(context.Configuration, "MediaManagerService"));

    // База данных PostgreSQL.
    builder.Services.AddDbContext<JobsDbContext>(options =>
        options.UseNpgsql(builder.Configuration.GetConnectionString("PostgreSQL")));

    // SignalR Hub для real-time уведомлений.
    builder.Services.AddSignalR();

    // JWT Bearer: токены выпускает IdentityService, здесь только валидация.
    var jwtSection = builder.Configuration.GetSection(JwtOptions.SectionName);
    var jwt = jwtSection.Get<JwtOptions>() ?? new JwtOptions();
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            // Claim'ы читаются по исходным именам (sub/email/role).
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = jwt.Issuer,
                ValidateAudience = true,
                ValidAudience = jwt.Audience,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromSeconds(30),
                NameClaimType = "email",
                RoleClaimType = "role"
            };

            // WebSocket-клиенты SignalR не могут задать Authorization header,
            // поэтому токен передаётся в query string access_token.
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    var accessToken = context.Request.Query["access_token"];
                    if (!string.IsNullOrEmpty(accessToken) &&
                        context.HttpContext.Request.Path.StartsWithSegments("/hubs/jobs"))
                    {
                        context.Token = accessToken;
                    }

                    return Task.CompletedTask;
                }
            };
        });
    builder.Services.AddAuthorization();

    // CORS для демонстрационного фронтенда (frontend/).
    // Источники задаются в Cors:AllowedOrigins; "*" или пустой список — разрешить любой
    // источник (удобно для локального демо; в production перечислите конкретные origin'ы).
    var corsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>();
    builder.Services.AddCors(options =>
    {
        options.AddDefaultPolicy(policy =>
        {
            if (corsOrigins is { Length: > 0 } && !corsOrigins.Contains("*"))
            {
                policy.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod();
            }
            else
            {
                policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();
            }
        });
    });

    // Телеметрия (ТЗ п.6): трейсы (OTLP→Jaeger), метрики (Prometheus /metrics), обогащение логов.
    builder.AddCloudMediaVortexTelemetry("MediaManagerService");

    // Readiness: PostgreSQL + RabbitMQ (тег "ready").
    builder.Services.AddCloudMediaVortexReadiness(builder.Configuration, includeRabbitMq: true);

    // Метрики длины очередей RabbitMQ (opt-in через Telemetry:RabbitMq:ManagementUri).
    builder.AddCloudMediaVortexQueueMetrics();

    // Бизнес-метрики задач + gauge текущего числа задач в Pending/Processing.
    builder.Services.AddSingleton<JobMetrics>();
    builder.Services.AddHostedService<PendingJobsMetrics>();

    // Статистика конвертаций (Этап 6).
    builder.Services.AddScoped<JobStatsService>();

    // Результаты конвертации: Manager читает файлы из общего каталога
    // (в production — volume worker-output) для GET /api/jobs/{id}/result,
    // а также сохраняет загруженные файлы в общий каталог uploads.
    builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection(StorageOptions.SectionName));

    // Загрузка файлов: увеличиваем лимит multipart-тела (значение согласовано
    // с Kestrel:Limits:MaxRequestBodySize и Storage:MaxUploadBytes).
    builder.Services.Configure<FormOptions>(o =>
    {
        o.MultipartBodyLengthLimit = 512L * 1024 * 1024;
    });

    // MassTransit + RabbitMQ.
    builder.Services.AddMassTransit(x =>
    {
        x.AddConsumer<JobCompletionConsumer>();

        // Транзакционный Outbox: команда сохраняется в outbox_message в одной
        // транзакции с задачей и публикуется фоновым delivery-сервисом MassTransit.
        x.AddEntityFrameworkOutbox<JobsDbContext>(o =>
        {
            o.UsePostgres();
            o.UseBusOutbox();
            o.QueryDelay = TimeSpan.FromSeconds(1);
        });

        x.UsingRabbitMq((context, cfg) =>
        {
            cfg.Host(new Uri(builder.Configuration.GetConnectionString("RabbitMQ")!));

            // Resilience: 3 повторные попытки с интервалом 2 секунды (ТЗ, п.5).
            cfg.UseMessageRetry(r => r.Intervals(
                TimeSpan.FromSeconds(2),
                TimeSpan.FromSeconds(2),
                TimeSpan.FromSeconds(2)));

            // Очередь из ТЗ: media-processing-manager (события завершения задач).
            cfg.ReceiveEndpoint("media-processing-manager", e =>
            {
                e.ConfigureConsumer<JobCompletionConsumer>(context);
            });

            cfg.ConfigureEndpoints(context);
        });
    });

    builder.Services.AddOpenApi(options =>
    {
        // Security scheme для кнопки Authorize в Swagger UI.
        options.AddDocumentTransformer((document, _, _) =>
        {
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                Description = "JWT, полученный в IdentityService (POST /api/auth/login)."
            };

            return Task.CompletedTask;
        });

        // Bearer требуется только на эндпоинтах с RequireAuthorization()/[Authorize].
        options.AddOperationTransformer((operation, context, _) =>
        {
            if (context.Description.ActionDescriptor.EndpointMetadata.OfType<IAuthorizeData>().Any())
            {
                operation.Security ??= [];
                operation.Security.Add(new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference("Bearer", context.Document)] = []
                });
            }

            return Task.CompletedTask;
        });
    });

    var app = builder.Build();

    // Применение миграций БД при старте.
    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<JobsDbContext>();
        await db.Database.MigrateAsync();
    }

    // Глобальный обработчик исключений → RFC 7807.
    app.UseMiddleware<ExceptionHandlingMiddleware>();

    app.UseSerilogRequestLogging();

    app.UseCors();

    // Статическая раздача демонстрационного фронтенда (frontend/) в Development:
    // после запуска сервиса панель доступна по адресу http://localhost:5000/.
    if (app.Environment.IsDevelopment())
    {
        var frontendPath = Path.GetFullPath(
            Path.Combine(app.Environment.ContentRootPath, "..", "..", "frontend"));
        if (Directory.Exists(frontendPath))
        {
            var frontendProvider = new PhysicalFileProvider(frontendPath);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = frontendProvider });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = frontendProvider });
        }
    }

    app.UseAuthentication();
    app.UseAuthorization();

    app.UseCloudMediaVortexTelemetry();

    // Swagger включён в Development или при Swagger:Enabled=true.
    var swaggerSection = app.Configuration.GetSection("Swagger");
    if (app.Environment.IsDevelopment() || swaggerSection.GetValue<bool>("Enabled"))
    {
        var routePrefix = swaggerSection["RoutePrefix"];
        var openApiPattern = swaggerSection["OpenApiPattern"];
        var openApiUrl = string.IsNullOrWhiteSpace(openApiPattern)
            ? "/openapi/v1.json"
            : openApiPattern.Replace("{documentName}", "v1");

        // Swagger UI: http://localhost:5000/swagger (документ — /openapi/v1.json).
        app.UseSwaggerUI(options =>
        {
            options.SwaggerEndpoint(openApiUrl, "CloudMediaVortex API v1");
            options.RoutePrefix = string.IsNullOrWhiteSpace(routePrefix) ? "swagger" : routePrefix;
            options.DocumentTitle = "CloudMediaVortex API";
            options.DisplayRequestDuration();
        });

        if (string.IsNullOrWhiteSpace(openApiPattern))
        {
            app.MapOpenApi();
        }
        else
        {
            app.MapOpenApi(openApiPattern);
        }
    }

    app.MapJobsEndpoints();
    app.MapHub<JobsHub>("/hubs/jobs");

    app.MapGet("/health", () => Results.Ok(new { status = "Healthy", service = "MediaManagerService" }))
        .WithName("Health");
    app.MapReadinessHealth("MediaManagerService");

    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "MediaManagerService terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
