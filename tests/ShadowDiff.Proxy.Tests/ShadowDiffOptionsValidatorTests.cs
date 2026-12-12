using ShadowDiff.Proxy.Options;

namespace ShadowDiff.Proxy.Tests;

public class ShadowDiffOptionsValidatorTests
{
    private readonly ShadowDiffOptionsValidator _validator = new();

    [Fact]
    public void Valid_options_pass()
    {
        Assert.True(_validator.Validate(null, Valid()).Succeeded);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("/relative")]
    [InlineData("ftp://shadow")]
    public void Shadow_base_url_must_be_absolute_http(string url)
    {
        var options = Valid();
        options.ShadowBaseUrl = url;

        Assert.True(_validator.Validate(null, options).Failed);
    }

    [Theory]
    [InlineData("http://user:secret@localhost:8082/")]
    [InlineData("http://localhost:8082/?a=1")]
    [InlineData("http://localhost:8082/?")]
    [InlineData("http://localhost:8082/#frag")]
    [InlineData("http://localhost:8082/#")]
    public void Shadow_base_url_rejects_userinfo_query_and_fragment(string url)
    {
        var options = Valid();
        options.ShadowBaseUrl = url;

        var result = _validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.DoesNotContain("secret", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_shadow_base_url_error_does_not_echo_embedded_credentials()
    {
        var options = Valid();
        options.ShadowBaseUrl = "ftp://user:topsecret@shadow:8082/";

        var result = _validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.DoesNotContain("topsecret", result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://localhost:8082/v2")]
    [InlineData("https://shadow.example/api/")]
    public void Shadow_base_url_with_base_path_passes(string url)
    {
        var options = Valid();
        options.ShadowBaseUrl = url;

        Assert.True(_validator.Validate(null, options).Succeeded);
    }

    [Fact]
    public void Null_shadowed_methods_fails_validation_and_effective_methods_falls_back_safely()
    {
        var options = Valid();
        options.ShadowedMethods = null!;

        var result = _validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Equal(["GET", "HEAD", "OPTIONS"], options.EffectiveShadowedMethods.Order());
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public void Non_idempotent_methods_cannot_be_configured_for_shadowing(string method)
    {
        var options = Valid();
        options.ShadowedMethods = ["GET", method];

        var result = _validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(method, result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_method_list_means_all_idempotent_methods()
    {
        var options = Valid();

        Assert.Equal(["GET", "HEAD", "OPTIONS"], options.EffectiveShadowedMethods.Order());
        Assert.Contains("get", options.EffectiveShadowedMethods);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100_001)]
    public void Queue_capacity_is_bounded(int capacity)
    {
        var options = Valid();
        options.QueueCapacity = capacity;

        Assert.True(_validator.Validate(null, options).Failed);
    }

    [Fact]
    public void Body_cap_and_timeout_must_be_within_bounds()
    {
        var low = Valid();
        low.MaxBodyBytes = 0;
        low.ShadowTimeout = TimeSpan.Zero;
        Assert.Equal(2, _validator.Validate(null, low).Failures!.Count());

        var high = Valid();
        high.MaxBodyBytes = ShadowDiffOptionsValidator.MaxBodyLimit + 1;
        high.ShadowTimeout = ShadowDiffOptionsValidator.MaxTimeout + TimeSpan.FromTicks(1);
        Assert.Equal(2, _validator.Validate(null, high).Failures!.Count());

        var negative = Valid();
        negative.ShadowTimeout = TimeSpan.FromSeconds(-1);
        Assert.True(_validator.Validate(null, negative).Failed);
    }

    [Fact]
    public void Invalid_path_pattern_is_reported()
    {
        var options = Valid();
        options.IgnoredPaths = ["meta.timestamp"]; // missing leading $

        Assert.True(_validator.Validate(null, options).Failed);
    }

    [Fact]
    public void Negative_numeric_tolerance_is_reported()
    {
        var options = Valid();
        options.NumericTolerance = -1;

        Assert.True(_validator.Validate(null, options).Failed);
    }

    [Fact]
    public void Rules_are_built_from_options()
    {
        var options = Valid();
        options.IgnoredPaths = ["$.meta.timestamp"];
        options.OrderInsensitiveArrayPaths = ["$.users"];
        options.NumericTolerance = 0.01m;

        var rules = ShadowDiffOptionsValidator.BuildRules(options);

        Assert.Single(rules.IgnoredPaths);
        Assert.Single(rules.OrderInsensitiveArrayPaths);
        Assert.Equal(0.01m, rules.NumericTolerance);
    }

    [Fact]
    public void Comparison_budgets_are_built_from_options_with_safe_defaults()
    {
        var defaults = ShadowDiffOptionsValidator.BuildRules(Valid());
        Assert.Equal(1_000, defaults.MaxDiffs);
        Assert.Equal(1024 * 1024, defaults.MaxOutputBytes);
        Assert.Equal(2_000_000, defaults.MaxTraversalSteps);

        var options = Valid();
        options.MaxDiffsPerComparison = 7;
        options.MaxComparisonOutputBytes = 4_096;
        options.MaxComparisonSteps = 10_000;

        var rules = ShadowDiffOptionsValidator.BuildRules(options);

        Assert.Equal(7, rules.MaxDiffs);
        Assert.Equal(4_096, rules.MaxOutputBytes);
        Assert.Equal(10_000, rules.MaxTraversalSteps);
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(1, 0, 1)]
    [InlineData(1, 1, 0)]
    public void Comparison_budgets_must_be_positive(int maxDiffs, int maxBytes, int maxSteps)
    {
        var options = Valid();
        options.MaxDiffsPerComparison = maxDiffs;
        options.MaxComparisonOutputBytes = maxBytes;
        options.MaxComparisonSteps = maxSteps;

        Assert.True(_validator.Validate(null, options).Failed);
    }

    [Fact]
    public void Redacted_paths_are_built_from_options_and_validated()
    {
        var options = Valid();
        options.RedactedPaths = ["$.user.email", "$.items[*].token"];

        var rules = ShadowDiffOptionsValidator.BuildRules(options);

        Assert.Equal(["$.user.email", "$.items[*].token"], rules.RedactedPaths.Select(p => p.Pattern));

        options.RedactedPaths = ["user.email"]; // missing leading $
        Assert.True(_validator.Validate(null, options).Failed);
    }

    [Fact]
    public void Examples_are_off_by_default() => Assert.False(Valid().RetainExamples);

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("secret-key", true)]
    [InlineData("   ", false)]
    [InlineData("\t\r\n", false)]
    public void Whitespace_only_diagnostics_key_is_rejected_while_null_and_empty_remain_valid(string? key, bool expectedValid)
    {
        var options = Valid();
        options.DiagnosticsKey = key;

        var result = _validator.Validate(null, options);

        Assert.Equal(expectedValid, result.Succeeded);
        if (!expectedValid)
        {
            Assert.Contains("DiagnosticsKey", result.FailureMessage, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Idempotent_methods_cannot_be_mutated_via_downcast()
    {
        Assert.IsNotType<string[]>(ShadowDiffOptions.IdempotentMethods);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)ShadowDiffOptions.IdempotentMethods)[0] = "POST");
    }

    [Fact]
    public void Exact_max_boundaries_and_lowercase_idempotent_methods_pass_validation()
    {
        var options = Valid();
        options.QueueCapacity = ShadowDiffOptionsValidator.MaxQueueCapacity;
        options.MaxBodyBytes = ShadowDiffOptionsValidator.MaxBodyLimit;
        options.ShadowTimeout = ShadowDiffOptionsValidator.MaxTimeout;
        options.ShadowedMethods = ["get", "head", "options"];

        Assert.True(_validator.Validate(null, options).Succeeded);
    }

    [Fact]
    public void Null_shadow_base_url_and_whitespace_shadowed_method_fail_validation()
    {
        var options = Valid();
        options.ShadowBaseUrl = null!;
        options.ShadowedMethods = ["GET", "   "];

        var result = _validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("ShadowBaseUrl", result.FailureMessage, StringComparison.Ordinal);
        Assert.Contains("(empty)", result.FailureMessage, StringComparison.Ordinal);
    }

    private static ShadowDiffOptions Valid() => new() { ShadowBaseUrl = "http://localhost:8082/" };
}
