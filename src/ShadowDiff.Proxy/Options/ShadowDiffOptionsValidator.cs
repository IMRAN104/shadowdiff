using Microsoft.Extensions.Options;
using ShadowDiff.Core.Diffing;

namespace ShadowDiff.Proxy.Options;

/// <summary>Validates <see cref="ShadowDiffOptions"/>; registered with <c>ValidateOnStart</c> so bad config fails fast.</summary>
public sealed class ShadowDiffOptionsValidator : IValidateOptions<ShadowDiffOptions>
{
    internal const int MaxQueueCapacity = 100_000;
    internal const int MaxBodyLimit = 64 * 1024 * 1024;
    internal static readonly TimeSpan MaxTimeout = TimeSpan.FromMinutes(5);

    public ValidateOptionsResult Validate(string? name, ShadowDiffOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new List<string>();

        if (!Uri.TryCreate(options.ShadowBaseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            errors.Add("ShadowDiff:ShadowBaseUrl must be an absolute http(s) URL.");
        }
        else if (!string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || options.ShadowBaseUrl.Contains('?', StringComparison.Ordinal)
            || options.ShadowBaseUrl.Contains('#', StringComparison.Ordinal))
        {
            errors.Add("ShadowDiff:ShadowBaseUrl must not contain userinfo, a query string, or a fragment.");
        }

        if (options.QueueCapacity is < 1 or > MaxQueueCapacity)
        {
            errors.Add($"ShadowDiff:QueueCapacity must be between 1 and {MaxQueueCapacity}.");
        }

        if (options.MaxBodyBytes is < 1 or > MaxBodyLimit)
        {
            errors.Add($"ShadowDiff:MaxBodyBytes must be between 1 and {MaxBodyLimit}.");
        }

        if (options.ShadowTimeout <= TimeSpan.Zero || options.ShadowTimeout > MaxTimeout)
        {
            errors.Add($"ShadowDiff:ShadowTimeout must be positive and at most {MaxTimeout}.");
        }

        if (options.ShadowedMethods is null)
        {
            errors.Add("ShadowDiff:ShadowedMethods must not be null.");
        }
        else
        {
            var unsafeMethods = options.ShadowedMethods
                .Where(m => string.IsNullOrWhiteSpace(m)
                    || !ShadowDiffOptions.IdempotentMethods.Contains(m, StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (unsafeMethods.Count > 0)
            {
                errors.Add($"ShadowDiff:ShadowedMethods may only contain {string.Join(", ", ShadowDiffOptions.IdempotentMethods)}; "
                    + $"refusing to shadow {string.Join(", ", unsafeMethods.Select(m => string.IsNullOrWhiteSpace(m) ? "(empty)" : m))}.");
            }
        }

        try
        {
            _ = BuildRules(options);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            errors.Add($"ShadowDiff diff rules are invalid: {ex.Message}");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    /// <summary>Builds the immutable diff rules from validated options.</summary>
    public static DiffRules BuildRules(ShadowDiffOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var patterns = DiffRules.Create(
            options.IgnoredPaths, options.OrderInsensitiveArrayPaths, options.NumericTolerance, options.RedactedPaths);
        return new DiffRules
        {
            IgnoredPaths = patterns.IgnoredPaths,
            OrderInsensitiveArrayPaths = patterns.OrderInsensitiveArrayPaths,
            NumericTolerance = patterns.NumericTolerance,
            RedactedPaths = patterns.RedactedPaths,
            MaxDiffs = options.MaxDiffsPerComparison,
            MaxOutputBytes = options.MaxComparisonOutputBytes,
            MaxTraversalSteps = options.MaxComparisonSteps,
        };
    }
}
