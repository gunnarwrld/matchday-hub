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

        // The server ends its span just after the client has the response, so wait for the export.
        var tracerProvider = app.Services.GetRequiredService<TracerProvider>();
        var elapsed = Stopwatch.StartNew();
        while (exported.Count == 0 && elapsed.Elapsed < TimeSpan.FromSeconds(5))
        {
            await Task.Delay(20);
            tracerProvider.ForceFlush();
        }

        Assert.NotEmpty(exported);
        Assert.Contains(exported, activity =>
            activity.DisplayName.Contains("health", StringComparison.OrdinalIgnoreCase) ||
            activity.OperationName.Contains("health", StringComparison.OrdinalIgnoreCase) ||
            (activity.GetTagItem("url.path") as string)?.Contains("/health") == true);
    }
}
