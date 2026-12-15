using System.Text;
using System.Threading.RateLimiting;
using CloudMediaVortex.Telemetry;
using CloudMediaVortex.Telemetry.HealthChecks;
using IdentityService.Api;
using IdentityService.Infrastructure;
using IdentityService.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    Log.Information("Starting IdentityService");

    var builder = WebApplication.CreateBuilder(args);

    // Serilog: структурное JSON-логирование в stdout (ТЗ, раздел 6).
    builder.Host.UseSerilog((context, services, configuration) => configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .AddCloudMediaVortexObservability(context.Configuration, "IdentityService"));

    // Отдельная схема identity в PostgreSQL (ТЗ, раздел 4).
    builder.Services.AddDbContext<IdentityDbContext>(options =>
        options.UseNpgsql(builder.Configuration.GetConnectionString("PostgreSQL")));

    var jwtSection = builder.Configuration.GetSection(JwtOptions.SectionName);
    builder.Services.Configure<JwtOptions>(jwtSection);
    builder.Services.AddSingleton<JwtTokenService>();

    // JWT Bearer нужен для защищённого GET /api/auth/me.
    var jwt = jwtSection.Get<JwtOptions>() ?? new JwtOptions();
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            // Читаем claim'ы по их исходным именам (sub/email/role).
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
        });
    builder.Services.AddAuthorization();

    // Rate limiting для эндпоинтов аутентификации (защита от перебора паролей).
    var rateLimit = builder.Configuration.GetSection(RateLimitingOptions.SectionName).Get<RateLimitingOptions>()
        ?? new RateLimitingOptions();
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddPolicy("auth", httpContext => RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = rateLimit.PermitLimit,
                Window = TimeSpan.FromSeconds(rateLimit.WindowSeconds),
                QueueLimit = 0,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst
            }));
    });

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
    builder.AddCloudMediaVortexTelemetry("IdentityService");

    // Readiness: проверка доступности PostgreSQL (тег "ready").
    builder.Services.AddCloudMediaVortexReadiness(builder.Configuration, includeRabbitMq: false);

    // RFC 7807 Problem Details для необработанных исключений (ТЗ, п.7).
    builder.Services.AddProblemDetails();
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

    // Миграции схемы identity при старте.
    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await db.Database.MigrateAsync();
    }

    app.UseExceptionHandler();
    app.UseSerilogRequestLogging();

    // Swagger включён в Development или при Swagger:Enabled=true.
    // RoutePrefix/OpenApiPattern позволяют открыть UI за reverse proxy по отдельному пути
    // (в production-стеке Identity доступен по /identity/swagger).
    var swaggerSection = app.Configuration.GetSection("Swagger");
    if (app.Environment.IsDevelopment() || swaggerSection.GetValue<bool>("Enabled"))
    {
        var routePrefix = swaggerSection["RoutePrefix"];
        var openApiPattern = swaggerSection["OpenApiPattern"];
        var openApiUrl = string.IsNullOrWhiteSpace(openApiPattern)
            ? "/openapi/v1.json"
            : openApiPattern.Replace("{documentName}", "v1");

        // Swagger UI: http://localhost:5001/swagger (документ — /openapi/v1.json).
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

    app.UseCors();

    app.UseAuthentication();
    app.UseAuthorization();
    app.UseRateLimiter();

    app.UseCloudMediaVortexTelemetry();

    app.MapAuthEndpoints();
    app.MapGet("/health", () => Results.Ok(new { status = "Healthy", service = "IdentityService" }))
        .WithName("Health");
    app.MapReadinessHealth("IdentityService");

    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "IdentityService terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
