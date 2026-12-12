using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using ShadowDiff.Core.Diffing;
using ShadowDiff.Proxy.Shadowing;
using ShadowDiff.Proxy.Storage;

namespace ShadowDiff.Proxy.Tests;

public class ServiceRegistrationTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("false", false)]
    [InlineData("true", true)]
    public void Registered_store_retains_examples_only_when_configured(string? retainExamples, bool expected)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ShadowDiff:ShadowBaseUrl"] = "http://localhost:8082/",
                ["ShadowDiff:RetainExamples"] = retainExamples,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddShadowDiff(configuration);
        using var provider = services.BuildServiceProvider();
        var store = provider.GetRequiredService<IDiffStore>();

        store.Record("GET", "/users/1", [new JsonDiff("$.email", DiffKind.ValueMismatch, "\"alice@example.com\"", "\"b\"")], TestJobs.Epoch);

        var snapshot = store.GetSnapshot();
        Assert.Equal(expected, snapshot.ExamplesRetained);
        var diff = Assert.Single(Assert.Single(snapshot.Endpoints).Diffs);
        Assert.Equal(expected ? "\"alice@example.com\"" : null, diff.ExamplePrimary);
        Assert.Equal(expected ? "\"b\"" : null, diff.ExampleShadow);
    }

    [Fact]
    public void Shadow_http_client_has_no_timeout_of_its_own()
    {
        // HttpShadowClient arms a per-job linked deadline for ShadowTimeout. A second
        // timer (HttpClient.Timeout set to the same duration) races it, and if the
        // HttpClient timer wins, a raw TaskCanceledException escapes SendAsync's filters
        // instead of TimeoutException. The named client must therefore have no timeout of
        // its own — the linked deadline is the only timer.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ShadowDiff:ShadowBaseUrl"] = "http://localhost:8082/",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddShadowDiff(configuration);
        using var provider = services.BuildServiceProvider();

        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(HttpShadowClient.ClientName);

        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
    }

    [Fact]
    public void Shadow_client_resolves_from_di_with_overloaded_constructors()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ShadowDiff:ShadowBaseUrl"] = "http://localhost:8082/",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddShadowDiff(configuration);
        using var provider = services.BuildServiceProvider();

        var shadowClient = provider.GetRequiredService<IShadowClient>();

        Assert.IsType<HttpShadowClient>(shadowClient);
    }

    [Fact]
    public void Shadow_http_client_disables_redirects_cookies_and_decompression()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ShadowDiff:ShadowBaseUrl"] = "http://localhost:8082/",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddShadowDiff(configuration);
        using var provider = services.BuildServiceProvider();

        var factoryOptions = provider.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>()
            .Get(HttpShadowClient.ClientName);
        var builder = new InspectingHandlerBuilder(provider);
        foreach (var action in factoryOptions.HttpMessageHandlerBuilderActions)
        {
            action(builder);
        }

        using var handler = Assert.IsType<SocketsHttpHandler>(builder.PrimaryHandler);
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
        Assert.Equal(TimeSpan.FromMinutes(2), handler.PooledConnectionLifetime);
    }

    private sealed class InspectingHandlerBuilder(IServiceProvider services) : HttpMessageHandlerBuilder
    {
        public override string? Name { get; set; }
        public override HttpMessageHandler PrimaryHandler { get; set; } = null!;
        public override IList<DelegatingHandler> AdditionalHandlers { get; } = [];
        public override IServiceProvider Services => services;
        public override HttpMessageHandler Build() => PrimaryHandler;
    }
}
