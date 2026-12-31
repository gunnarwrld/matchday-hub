using System.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace MatchdayHub.IntegrationTests;

[Collection(ApiCollection.Name)]
public class OpenTelemetryTests(MatchdayApiFactory factory)
{
    [Fact]
    public async Task Health_request_emits_a_trace_when_telemetry_is_enabled()
    {
        var exported = new List<Activity>();
        using var app = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("OpenTelemetry:Enabled", "true");
            builder.ConfigureServices(services =>
            {
                services.AddOpenTelemetry().WithTracing(tracing => tracing.AddInMemoryExporter(exported));
            });
        });

        var client = app.CreateClient();
        using var response = await client.GetAsync("/health");
        response.EnsureSuccessStatusCode();

        app.Services.GetRequiredService<TracerProvider>().ForceFlush();

        Assert.NotEmpty(exported);
        Assert.Contains(exported, activity =>
            activity.DisplayName.Contains("health", StringComparison.OrdinalIgnoreCase) ||
            activity.OperationName.Contains("health", StringComparison.OrdinalIgnoreCase) ||
            (activity.GetTagItem("url.path") as string)?.Contains("/health") == true);
    }
}
