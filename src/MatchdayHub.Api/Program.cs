using System.Threading.RateLimiting;
using Asp.Versioning;
using MatchdayHub.Api.Endpoints;
using MatchdayHub.Infrastructure;
using MatchdayHub.Infrastructure.Aggregator;
using MatchdayHub.Infrastructure.Demo;
using MatchdayHub.Infrastructure.Ingestion;
using MatchdayHub.Infrastructure.Persistence;
using MatchdayHub.Infrastructure.Realtime;
using MatchdayHub.Infrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scalar.AspNetCore;

const string CorsPolicyName = "MatchdayClient";

var builder = WebApplication.CreateBuilder(args);

var redisConnection = builder.Configuration.GetConnectionString(DependencyInjection.RedisConnectionName);
var postgresConnection = builder.Configuration.GetConnectionString(DependencyInjection.PostgresConnectionName);

// ── Infrastructure: persistence, aggregator client, queue, notifier ──────────────
builder.Services.AddMatchdayInfrastructure(builder.Configuration);
builder.Services.AddMatchdayRealtime(builder.Configuration);
builder.Services.AddMatchdayOpenTelemetry(builder.Configuration, builder.Logging, "MatchdayHub.Api", aspNetCoreInstrumentation: true);

// For the single-process local demo the API also hosts the ingestion pipeline so
// `dotnet run` streams live events with no separate worker. Disable to run the Worker.
if (builder.Configuration.GetValue("Ingestion:RunInApi", true))
{
    builder.Services.AddMatchdayIngestionWorkers();
}

// ── API cross-cutting concerns ───────────────────────────────────────────────────
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

builder.Services.AddApiVersioning(options =>
{
    options.DefaultApiVersion = new ApiVersion(1, 0);
    options.AssumeDefaultVersionWhenUnspecified = true;
    options.ReportApiVersions = true;
    options.ApiVersionReader = new UrlSegmentApiVersionReader();
});

builder.Services.AddOutputCache(options =>
    options.AddPolicy(MatchEndpoints.TeamFormCachePolicy, policy => policy.Expire(TimeSpan.FromSeconds(30))));
if (!string.IsNullOrWhiteSpace(redisConnection))
{
    builder.Services.AddStackExchangeRedisOutputCache(options => options.Configuration = redisConnection);
}

// CORS so the standalone SignalR sample page (served from another origin) can run the
// negotiate POST. Credentials are allowed, so origins must be explicit — never a wildcard.
var corsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
    options.AddPolicy(CorsPolicyName, policy =>
    {
        if (corsOrigins.Length == 0)
        {
            return;
        }

        policy.WithOrigins(corsOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    }));

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        var path = context.Request.Path.Value;
        if (string.Equals(path, "/health", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, "/health/ready", StringComparison.OrdinalIgnoreCase))
        {
            return RateLimitPartition.GetNoLimiter("health");
        }

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 100,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });
    });
});

var healthChecks = builder.Services.AddHealthChecks();
if (!string.IsNullOrWhiteSpace(postgresConnection))
{
    healthChecks.AddNpgSql(postgresConnection, name: "postgres", tags: ["ready"]);
}

if (!string.IsNullOrWhiteSpace(redisConnection))
{
    healthChecks.AddRedis(redisConnection, name: "redis", tags: ["ready"]);
}

var app = builder.Build();

// ── Middleware pipeline ────────────────────────────────────────────────────────
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors(CorsPolicyName);
app.UseRateLimiter();
app.UseOutputCache();

app.MapOpenApi();
app.MapScalarApiReference(options => options.WithTitle("Matchday Hub API"));

var versionSet = app.NewApiVersionSet()
    .HasApiVersion(new ApiVersion(1, 0))
    .ReportApiVersions()
    .Build();

var v1 = app.MapGroup("/v{version:apiVersion}")
    .WithApiVersionSet(versionSet)
    .HasApiVersion(new ApiVersion(1, 0))
    .RequireCors(CorsPolicyName);
v1.MapMatchEndpoints();

app.MapHub<MatchHub>("/hubs/matches").RequireCors(CorsPolicyName);

// Liveness: no dependency probes, so a transient Postgres/Redis blip takes the instance
// out of rotation (readiness) without triggering a process restart (liveness).
app.MapHealthChecks("/health", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = _ => false,
});
app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready"),
});

app.MapGet("/", () => Results.Redirect("/scalar/v1")).ExcludeFromDescription();

await InitializeDatabaseAsync(app);

await app.RunAsync();

// ── Startup database init: migrate, reconcile fixtures, seed demo data ──────────
static async Task InitializeDatabaseAsync(WebApplication app)
{
    await using var scope = app.Services.CreateAsyncScope();
    var services = scope.ServiceProvider;

    if (app.Configuration.GetValue("Database:AutoMigrate", true))
    {
        var db = services.GetRequiredService<MatchdayDbContext>();
        await db.Database.MigrateAsync();
    }

    var seedOnStartup = app.Configuration.GetValue("SeedOnStartup", true);
    if (seedOnStartup)
    {
        await services.GetRequiredService<FixtureSyncService>().SyncAsync();
        var aggregator = services.GetRequiredService<IOptions<AggregatorOptions>>().Value;
        if (DemoDataSeeder.ShouldSeed(seedOnStartup, aggregator.UseFake))
        {
            await services.GetRequiredService<DemoDataSeeder>().SeedAsync();
        }
        else
        {
            app.Logger.LogInformation(
                "Skipping demo seed: the real aggregator is configured, so invented events and player loads are not attached.");
        }
    }
}

/// <summary>Exposed so the integration-test <c>WebApplicationFactory</c> can boot the app.</summary>
public partial class Program;
