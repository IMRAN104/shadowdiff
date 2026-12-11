using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ShadowDiff.Proxy.Tests;

/// <summary>Hosts the real diagnostics routes on loopback and checks HTTP Basic authorization (fail closed).</summary>
public class DiagnosticsAuthTests
{
    private const string Key = "test-diagnostics-key";

    public static TheoryData<string> DiagnosticsPaths => new() { "/shadowdiff/stats", "/shadowdiff/" };

    [Theory]
    [MemberData(nameof(DiagnosticsPaths))]
    public async Task Anonymous_request_is_rejected(string path)
    {
        await using var host = await DiagnosticsHost.StartAsync(Key);

        using var response = await host.Client.GetAsync(path);

        AssertUnauthorized(response);
    }

    [Theory]
    [MemberData(nameof(DiagnosticsPaths))]
    public async Task Wrong_key_is_rejected(string path)
    {
        await using var host = await DiagnosticsHost.StartAsync(Key);

        using var response = await host.Client.SendAsync(Get(path, Basic("ops", "wrong-key")));

        AssertUnauthorized(response);
    }

    [Theory]
    [MemberData(nameof(DiagnosticsPaths))]
    public async Task Key_with_extra_suffix_is_rejected(string path)
    {
        await using var host = await DiagnosticsHost.StartAsync(Key);

        using var response = await host.Client.SendAsync(Get(path, Basic("ops", Key + "x")));

        AssertUnauthorized(response);
    }

    [Theory]
    [MemberData(nameof(DiagnosticsPaths))]
    public async Task Non_basic_scheme_is_rejected(string path)
    {
        await using var host = await DiagnosticsHost.StartAsync(Key);

        using var response = await host.Client.SendAsync(Get(path, new AuthenticationHeaderValue("Bearer", Key)));

        AssertUnauthorized(response);
    }

    [Theory]
    [MemberData(nameof(DiagnosticsPaths))]
    public async Task Correct_key_is_accepted_with_any_user_name(string path)
    {
        await using var host = await DiagnosticsHost.StartAsync(Key);

        using var withUser = await host.Client.SendAsync(Get(path, Basic("ops", Key)));
        using var withoutUser = await host.Client.SendAsync(Get(path, Basic("", Key)));

        Assert.Equal(HttpStatusCode.OK, withUser.StatusCode);
        Assert.Equal(HttpStatusCode.OK, withoutUser.StatusCode);
    }

    [Theory]
    [MemberData(nameof(DiagnosticsPaths))]
    public async Task Key_containing_colons_is_accepted(string path)
    {
        // Regression proof: the decoded credential is split at the FIRST colon, so a key that
        // itself contains colons still matches (the password is everything after the user name).
        const string colonKey = "key:with:colons";
        await using var host = await DiagnosticsHost.StartAsync(colonKey);

        using var response = await host.Client.SendAsync(Get(path, Basic("ops", colonKey)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(DiagnosticsPaths))]
    public async Task No_configured_key_rejects_every_request(string path)
    {
        await using var host = await DiagnosticsHost.StartAsync(diagnosticsKey: null);

        using var anonymous = await host.Client.GetAsync(path);
        using var emptyPassword = await host.Client.SendAsync(Get(path, Basic("ops", "")));

        AssertUnauthorized(anonymous);
        AssertUnauthorized(emptyPassword);
    }

    [Theory]
    [MemberData(nameof(DiagnosticsPaths))]
    public async Task Empty_configured_key_rejects_every_request(string path)
    {
        await using var host = await DiagnosticsHost.StartAsync(diagnosticsKey: "");

        using var anonymous = await host.Client.GetAsync(path);
        using var emptyPassword = await host.Client.SendAsync(Get(path, Basic("ops", "")));

        AssertUnauthorized(anonymous);
        AssertUnauthorized(emptyPassword);
    }

    private static void AssertUnauthorized(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var challenge = Assert.Single(response.Headers.WwwAuthenticate);
        Assert.Equal("Basic", challenge.Scheme);
        Assert.Equal("realm=\"shadowdiff\"", challenge.Parameter);
    }

    private static HttpRequestMessage Get(string path, AuthenticationHeaderValue authorization) =>
        new(HttpMethod.Get, path) { Headers = { Authorization = authorization } };

    private static AuthenticationHeaderValue Basic(string user, string password) =>
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")));

    private sealed class DiagnosticsHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private DiagnosticsHost(WebApplication app, HttpClient client)
        {
            _app = app;
            Client = client;
        }

        public HttpClient Client { get; }

        public static async Task<DiagnosticsHost> StartAsync(string? diagnosticsKey)
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ShadowDiff:ShadowBaseUrl"] = "http://127.0.0.1:9/",
                ["ShadowDiff:DiagnosticsKey"] = diagnosticsKey,
            });
            builder.Services.AddShadowDiff(builder.Configuration);

            var app = builder.Build();
            app.MapShadowDiff();
            await app.StartAsync();

            var address = app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>()
                .Addresses.Single();
            var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(address) };
            return new DiagnosticsHost(app, client);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
