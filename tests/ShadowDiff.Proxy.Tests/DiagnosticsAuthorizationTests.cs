using System.Text;
using Microsoft.AspNetCore.Http;

namespace ShadowDiff.Proxy.Tests;

/// <summary>Unit tests for <see cref="DiagnosticsAuthorization"/> without a listening socket.</summary>
public class DiagnosticsAuthorizationTests
{
    private const string Key = "test-diagnostics-key";

    [Theory]
    [InlineData("Basic", "ops", Key, true)]
    [InlineData("Basic", "", Key, true)]
    [InlineData("basic", "ops", Key, true)]
    [InlineData("BASIC", "ops", Key, true)]
    [InlineData("Basic", "ops", "wrong-key", false)]
    [InlineData("Basic", "ops", Key + "x", false)]
    public void Evaluates_basic_credentials(string scheme, string user, string password, bool expected)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = $"{scheme} {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"))}";

        Assert.Equal(expected, DiagnosticsAuthorization.IsAuthorized(context.Request, Key));
    }

    [Fact]
    public void Key_containing_colons_is_accepted()
    {
        const string colonKey = "a:b:c";
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"ops:{colonKey}"));

        Assert.True(DiagnosticsAuthorization.IsAuthorized(context.Request, colonKey));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Bearer test-diagnostics-key")]
    [InlineData("Basic !!!not-base64!!!")]
    [InlineData("Basic bm9jb2xvbg==")] // "nocolon"
    [InlineData("Basic")]
    public void Rejects_missing_non_basic_and_malformed_headers(string? header)
    {
        var context = new DefaultHttpContext();
        if (header is not null)
        {
            context.Request.Headers.Authorization = header;
        }

        Assert.False(DiagnosticsAuthorization.IsAuthorized(context.Request, Key));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Fails_closed_when_configured_key_is_missing(string? configuredKey)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("ops:"));

        Assert.False(DiagnosticsAuthorization.IsAuthorized(context.Request, configuredKey));
    }
}
