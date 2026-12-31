using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace MatchdayHub.Infrastructure.Telemetry;

/// <summary>
/// Registers OpenTelemetry traces, metrics, and logs. Export uses OTLP when an
/// endpoint is configured. Azure Monitor is not wired here.
/// </summary>
public static class OpenTelemetryRegistration
{
    public static IServiceCollection AddMatchdayOpenTelemetry(
        this IServiceCollection services,
        IConfiguration configuration,
        ILoggingBuilder logging,
        string serviceName,
        bool aspNetCoreInstrumentation)
    {
        var options = configuration.GetSection(OpenTelemetryOptions.SectionName).Get<OpenTelemetryOptions>()
            ?? new OpenTelemetryOptions();
        if (!options.Enabled)
        {
            return services;
        }

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing =>
            {
                tracing.AddSource(MatchdayTelemetry.ActivitySourceName);
                tracing.AddHttpClientInstrumentation();
                if (aspNetCoreInstrumentation)
                {
                    tracing.AddAspNetCoreInstrumentation();
                }

                if (!string.IsNullOrWhiteSpace(options.OtlpEndpoint))
                {
                    tracing.AddOtlpExporter(otlp => otlp.Endpoint = new Uri(options.OtlpEndpoint));
                }
            })
            .WithMetrics(metrics =>
            {
                metrics.AddHttpClientInstrumentation();
                if (aspNetCoreInstrumentation)
                {
                    metrics.AddAspNetCoreInstrumentation();
                }

                if (!string.IsNullOrWhiteSpace(options.OtlpEndpoint))
                {
                    metrics.AddOtlpExporter(otlp => otlp.Endpoint = new Uri(options.OtlpEndpoint));
                }
            });

        logging.AddOpenTelemetry(otel =>
        {
            otel.IncludeFormattedMessage = true;
            otel.IncludeScopes = true;
            if (!string.IsNullOrWhiteSpace(options.OtlpEndpoint))
            {
                otel.AddOtlpExporter(exporter => exporter.Endpoint = new Uri(options.OtlpEndpoint));
            }
        });

        return services;
    }
}
