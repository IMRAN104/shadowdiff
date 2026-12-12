using ShadowDiff.Core.Diffing;
using ShadowDiff.Core.Paths;

namespace ShadowDiff.Proxy.Options;

/// <summary>
/// Configuration bound from the <c>ShadowDiff</c> section (env override: <c>ShadowDiff__ShadowBaseUrl</c>, etc.).
/// Validated at startup by <see cref="ShadowDiffOptionsValidator"/>.
/// </summary>
/// <remarks>
/// List defaults live in <c>appsettings.json</c>, not in code: the configuration binder appends to
/// pre-populated collections instead of replacing them, so code defaults could never be removed.
/// Options are resolved through singleton <c>IOptions&lt;ShadowDiffOptions&gt;</c> and read once at startup;
/// changing configuration requires a restart.
/// </remarks>
public sealed class ShadowDiffOptions
{
    public const string SectionName = "ShadowDiff";

    /// <summary>Methods that may ever be shadowed. Anything else is rejected by validation.</summary>
    public static readonly IReadOnlyList<string> IdempotentMethods = [HttpMethods.Get, HttpMethods.Head, HttpMethods.Options];

    /// <summary>Base URL (scheme, host, port, optional base path) of the rewritten service.</summary>
    public string ShadowBaseUrl { get; set; } = string.Empty;

    /// <summary>Bounded queue capacity. When full, new shadow jobs are dropped and counted.</summary>
    public int QueueCapacity { get; set; } = 100;

    /// <summary>Maximum request or response body captured per side. Larger exchanges are not shadowed.</summary>
    public int MaxBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Methods to shadow. Empty means all of <see cref="IdempotentMethods"/>. Must be a subset of them:
    /// non-idempotent requests are never replayed against the shadow.
    /// </summary>
    public List<string> ShadowedMethods { get; set; } = [];

    /// <summary>JSON path patterns excluded from diffing (e.g. <c>$.meta.timestamp</c>).</summary>
    public List<string> IgnoredPaths { get; set; } = [];

    /// <summary>
    /// JSON path patterns that are compared but whose values are replaced by <c>"[REDACTED]"</c> in every diff
    /// example (e.g. <c>$.user.email</c>). Ignored paths are redacted the same way.
    /// </summary>
    public List<string> RedactedPaths { get; set; } = [];

    /// <summary>JSON path patterns of arrays compared without regard to order.</summary>
    public List<string> OrderInsensitiveArrayPaths { get; set; } = [];

    /// <summary>Absolute numeric tolerance; 0 means exact.</summary>
    public decimal NumericTolerance { get; set; }

    /// <summary>Per-comparison budget: most diffs emitted for one exchange (see <c>DiffRules.MaxDiffs</c>).</summary>
    public int MaxDiffsPerComparison { get; set; } = DiffRules.DefaultMaxDiffs;

    /// <summary>Per-comparison budget: cumulative path and example bytes (see <c>DiffRules.MaxOutputBytes</c>).</summary>
    public int MaxComparisonOutputBytes { get; set; } = DiffRules.DefaultMaxOutputBytes;

    /// <summary>Per-comparison budget: most nodes visited (see <c>DiffRules.MaxTraversalSteps</c>).</summary>
    public int MaxComparisonSteps { get; set; } = DiffRules.DefaultMaxTraversalSteps;

    /// <summary>
    /// Keep literal example values from both responses in the diff store (and so in the diagnostics output).
    /// Off by default: examples can contain other users' data. Redaction rules apply either way.
    /// </summary>
    public bool RetainExamples { get; set; }

    /// <summary>
    /// Shared secret for the <c>/shadowdiff</c> diagnostics routes, sent as the HTTP Basic password (the user name is
    /// ignored). When null or empty every diagnostics request is rejected with 401 (fail closed).
    /// </summary>
    public string? DiagnosticsKey { get; set; }

    /// <summary>Timeout for one shadow call.</summary>
    public TimeSpan ShadowTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The effective set of shadowed methods (applies the empty-means-default rule).</summary>
    public IReadOnlySet<string> EffectiveShadowedMethods =>
        new HashSet<string>(
            ShadowedMethods is null or { Count: 0 } ? IdempotentMethods : ShadowedMethods,
            StringComparer.OrdinalIgnoreCase);

    /// <summary>Builds and validates the immutable <see cref="DiffRules"/> described by these options.</summary>
    public DiffRules ToDiffRules()
    {
        var rules = new DiffRules
        {
            IgnoredPaths = PathPattern.ParseAll(IgnoredPaths ?? []),
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(OrderInsensitiveArrayPaths ?? []),
            RedactedPaths = PathPattern.ParseAll(RedactedPaths ?? []),
            NumericTolerance = NumericTolerance,
            MaxDiffs = MaxDiffsPerComparison,
            MaxOutputBytes = MaxComparisonOutputBytes,
            MaxTraversalSteps = MaxComparisonSteps,
        };
        rules.Validate();
        return rules;
    }
}
