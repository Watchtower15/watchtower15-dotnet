using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WatchTower15.Metrics;
using WatchTower15.Testing;
using Xunit;
using static WatchTower15.Extensions.Hosting.Tests.HostTestSupport;

namespace WatchTower15.Extensions.Hosting.Tests;

/// <summary>§9.5 F6 (D22): <c>AddWatchTower15Fakes()</c> in <c>WebApplicationFactory.ConfigureTestServices</c>: no request leaves the process.</summary>
public class FakesTests
{
    private static readonly Action<ILogger, string, Exception?> Shipped =
        LoggerMessage.Define<string>(LogLevel.Information, new EventId(1, "Shipped"), "shipped {Order}");

    private static readonly string[] Answered = ["public.me.view", "ingest.logs.push"];

    private const string MeAnswer = "{\"data\":{\"key\":{\"uuid\":\"k-1\",\"name\":\"ci\",\"last_four\":\"abcd\",\"scopes\":[],\"created_at\":1798761600000,\"expires_at\":1830297600000},"
        + "\"organisation\":{\"uuid\":\"o-1\",\"name\":\"Acme\"},\"user\":{\"uuid\":\"u-1\",\"name\":\"Ada\",\"email\":\"ada@example.test\",\"roles\":[]}}}";

    /// <summary>An application's host as its Program builds it: AddWatchTower15 on real variables and Logging.AddWatchTower15, one endpoint using both.</summary>
    private sealed class App : WebApplicationFactory<FakesTests>
    {
        protected override IHostBuilder CreateHostBuilder() => Host.CreateDefaultBuilder()
            .ConfigureLogging(logging => logging.AddWatchTower15())
            .ConfigureServices(services => services.AddWatchTower15(o =>
            {
                o.ApiUrl = "https://rest.unreachable.invalid/v1";
                o.IngestUrl = "https://ingest.unreachable.invalid";
            }))
            .ConfigureWebHostDefaults(web => web.Configure(app => app.Run(async context =>
            {
                var services = context.RequestServices;
                services.GetRequiredService<WatchTower15Aggregator>().Increment("orders.shipped");
                Shipped(services.GetRequiredService<ILoggerFactory>().CreateLogger("app.orders"), "o-1", null);
                var me = await services.GetRequiredService<WatchTower15Client>().MeAsync(cancellationToken: context.RequestAborted);
                await context.Response.WriteAsync(me.Value.Organisation.Name, context.RequestAborted);
            })));

        // The content root is the test's output folder: WebApplicationFactory's own search finds WatchTower15.slnx and names a project folder
        // beside it that does not exist.
        protected override IHost CreateHost(IHostBuilder builder) => base.CreateHost(builder.UseContentRoot(AppContext.BaseDirectory));

        protected override void ConfigureWebHost(IWebHostBuilder builder)
            => builder.UseEnvironment("Development").ConfigureTestServices(services => services.AddWatchTower15Fakes());
    }

    [Fact]
    public async Task F6TheFakesReplaceTheClientAndTheAggregatorAndNothingLeaves()
    {
        LogBreakers.Reset();
        using var variables = Environment();
        FakeTransport transport;
        FakeAggregator aggregator;
        await using (var factory = new App())
        {
            transport = factory.Services.GetRequiredService<FakeTransport>();
            aggregator = factory.Services.GetRequiredService<FakeAggregator>();
            Assert.Same(aggregator, factory.Services.GetRequiredService<WatchTower15Aggregator>());
            transport.Queue("public.me.view", 200, MeAnswer);
            using var http = factory.CreateClient();
            Assert.Equal("Acme", await http.GetStringAsync(new Uri("/ship", UriKind.Relative), Ct));
            aggregator.AssertIncremented("orders.shipped", 1);
            transport.AssertCalled("public.me.view", times: 1);
            transport.AssertNothingPushed();
        }

        // The host stopped: the shutdown service closed the fake aggregator and the provider, whose lines went to the fake transport.
        var line = Assert.Single(transport.PushedLines, l => l.GetProperty("stream_name").GetString() == "app.orders");
        Assert.Equal("shipped o-1 {\"Order\":\"o-1\"}", line.GetProperty("message").GetString());
        Assert.All(transport.Calls, c => Assert.Contains(c.Operation, Answered));
        Assert.All(transport.Calls, c => Assert.DoesNotContain("unreachable.invalid", c.Request.Uri.Host, StringComparison.Ordinal));
        aggregator.AssertNotIncremented("orders.lost");
    }
}
