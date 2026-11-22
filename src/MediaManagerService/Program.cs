using System.Text;
using Contracts;
using MassTransit;
using MediaManagerService.Api;
using MediaManagerService.Hubs;
using MediaManagerService.Infrastructure;
using MediaManagerService.Middleware;
using MediaManagerService.Messaging;
using MediaManagerService.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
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
        .Enrich.FromLogContext());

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

    builder.Services.AddOpenApi();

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

    app.UseAuthentication();
    app.UseAuthorization();

    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi();
    }

    app.MapJobsEndpoints();
    app.MapHub<JobsHub>("/hubs/jobs");

    app.MapGet("/health", () => Results.Ok(new { status = "Healthy", service = "MediaManagerService" }))
        .WithName("Health");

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
