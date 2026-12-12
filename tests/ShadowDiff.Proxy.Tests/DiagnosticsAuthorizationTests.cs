using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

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

    [Fact]
    public void Long_key_over_stack_buffer_is_evaluated_correctly()
    {
        var longKey = new string('k', 300);
        var matching = new DefaultHttpContext();
        matching.Request.Headers.Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"ops:{longKey}"));
        var mismatching = new DefaultHttpContext();
        mismatching.Request.Headers.Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"ops:{longKey}x"));

        Assert.True(DiagnosticsAuthorization.IsAuthorized(matching.Request, longKey));
        Assert.False(DiagnosticsAuthorization.IsAuthorized(mismatching.Request, longKey));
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
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "   ")]
    [InlineData("\t", "\t")]
    public void Fails_closed_when_configured_key_is_missing_or_whitespace(string? configuredKey, string presentedPassword)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"ops:{presentedPassword}"));

        Assert.False(DiagnosticsAuthorization.IsAuthorized(context.Request, configuredKey));
        Assert.False(DiagnosticsAuthorization.ContainsCredential(context.Request, configuredKey));
    }

    [Fact]
    public void Multi_value_authorization_headers_are_rejected_for_auth_but_detected_for_stripping()
    {
        var diag = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"ops:{Key}"));
        var other = "Bearer upstream-token";

        var firstContext = new DefaultHttpContext();
        firstContext.Request.Headers.Authorization = new StringValues([diag, other]);

        var secondContext = new DefaultHttpContext();
        secondContext.Request.Headers.Authorization = new StringValues([other, diag]);

        var combinedContext = new DefaultHttpContext();
        combinedContext.Request.Headers.Authorization = $"{other}, {diag}";

        Assert.False(DiagnosticsAuthorization.IsAuthorized(firstContext.Request, Key));
        Assert.False(DiagnosticsAuthorization.IsAuthorized(secondContext.Request, Key));
        Assert.False(DiagnosticsAuthorization.IsAuthorized(combinedContext.Request, Key));

        Assert.True(DiagnosticsAuthorization.ContainsCredential(firstContext.Request, Key));
        Assert.True(DiagnosticsAuthorization.ContainsCredential(secondContext.Request, Key));
        Assert.True(DiagnosticsAuthorization.ContainsCredential(combinedContext.Request, Key));
    }

    [Fact]
    public void Multi_value_authorization_headers_without_diagnostics_key_are_not_flagged()
    {
        var otherBasic = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("alice:her-real-password"));
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = new StringValues(["Bearer upstream-token", otherBasic]);

        Assert.False(DiagnosticsAuthorization.IsAuthorized(context.Request, Key));
        Assert.False(DiagnosticsAuthorization.ContainsCredential(context.Request, Key));
    }

    [Fact]
    public void Multi_value_and_comma_headers_with_empty_entries_and_extra_spaces_are_handled_safely()
    {
        var diag = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"ops:{Key}"));
        var other = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("ops:other"));

        var emptyThenDiag = new DefaultHttpContext();
        emptyThenDiag.Request.Headers.Authorization = new StringValues(["", null, "  " + diag + "  "]);
        Assert.False(DiagnosticsAuthorization.IsAuthorized(emptyThenDiag.Request, Key));
        Assert.True(DiagnosticsAuthorization.ContainsCredential(emptyThenDiag.Request, Key));

        var commaNoMatch = new DefaultHttpContext();
        commaNoMatch.Request.Headers.Authorization = $"{other}, Bearer something";
        Assert.False(DiagnosticsAuthorization.IsAuthorized(commaNoMatch.Request, Key));
        Assert.False(DiagnosticsAuthorization.ContainsCredential(commaNoMatch.Request, Key));

        var leadingSpaceSingle = new DefaultHttpContext();
        leadingSpaceSingle.Request.Headers.Authorization = " " + diag;
        Assert.False(DiagnosticsAuthorization.IsAuthorized(leadingSpaceSingle.Request, Key));
        Assert.True(DiagnosticsAuthorization.ContainsCredential(leadingSpaceSingle.Request, Key));
    }
}
