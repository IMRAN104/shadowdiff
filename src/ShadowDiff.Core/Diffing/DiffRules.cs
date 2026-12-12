using System.Collections.ObjectModel;
using ShadowDiff.Core.Paths;

namespace ShadowDiff.Core.Diffing;

/// <summary>
/// Immutable, validated configuration for <see cref="JsonDiffEngine"/>. Instances are safe to share across threads.
/// </summary>
public sealed class DiffRules
{
    /// <summary>Default maximum nesting depth, matching <see cref="System.Text.Json.JsonDocumentOptions.MaxDepth"/>.</summary>
    public const int DefaultMaxDepth = 64;

    /// <summary>Upper bound on <see cref="MaxDepth"/> to guard against stack exhaustion during tree materialization.</summary>
    public const int MaxAllowedDepth = 1024;

    /// <summary>Default maximum length of the example values carried by a <see cref="JsonDiff"/>.</summary>
    public const int DefaultMaxValueLength = 256;

    /// <summary>
    /// Shown instead of a value in a <see cref="JsonDiff"/> example when the value lies at or below a
    /// <see cref="RedactedPaths"/> or <see cref="IgnoredPaths"/> pattern.
    /// </summary>
    public const string RedactedPlaceholder = "\"[REDACTED]\"";

    /// <summary>Default for <see cref="MaxDiffs"/>.</summary>
    public const int DefaultMaxDiffs = 1_000;

    /// <summary>Default for <see cref="MaxOutputBytes"/> (1 MiB).</summary>
    public const int DefaultMaxOutputBytes = 1024 * 1024;

    /// <summary>Default for <see cref="MaxTraversalSteps"/>.</summary>
    public const int DefaultMaxTraversalSteps = 2_000_000;

    private readonly IReadOnlyList<PathPattern> _ignoredPaths = ReadOnlyCollection<PathPattern>.Empty;
    private readonly IReadOnlyList<PathPattern> _orderInsensitiveArrayPaths = ReadOnlyCollection<PathPattern>.Empty;
    private readonly IReadOnlyList<PathPattern> _redactedPaths = ReadOnlyCollection<PathPattern>.Empty;
    private readonly decimal _numericTolerance;
    private readonly int _maxDepth = DefaultMaxDepth;
    private readonly int _maxValueLength = DefaultMaxValueLength;
    private readonly int _maxDiffs = DefaultMaxDiffs;
    private readonly int _maxOutputBytes = DefaultMaxOutputBytes;
    private readonly int _maxTraversalSteps = DefaultMaxTraversalSteps;

    /// <summary>Exact comparison: nothing ignored, arrays ordered, zero numeric tolerance.</summary>
    public static DiffRules Default { get; } = new();

    /// <summary>
    /// Paths excluded from comparison, including everything beneath them. Use for known noise such as
    /// <c>$.meta.timestamp</c> or <c>$.items[*].etag</c>.
    /// </summary>
    public IReadOnlyList<PathPattern> IgnoredPaths
    {
        get => _ignoredPaths;
        init => _ignoredPaths = Snapshot(value, nameof(IgnoredPaths));
    }

    /// <summary>
    /// Paths of arrays compared as multisets rather than by index. The pattern must match the array's own
    /// path exactly (e.g. <c>$.users</c>, <c>$.orders[*].tags</c>); it does not apply to nested arrays.
    /// </summary>
    public IReadOnlyList<PathPattern> OrderInsensitiveArrayPaths
    {
        get => _orderInsensitiveArrayPaths;
        init => _orderInsensitiveArrayPaths = Snapshot(value, nameof(OrderInsensitiveArrayPaths));
    }

    /// <summary>
    /// Paths that are still compared but whose values never appear in diff examples, including everything beneath
    /// them (e.g. <c>$.user.email</c>, <c>$.items[*].token</c>). Examples show <see cref="RedactedPlaceholder"/> instead.
    /// Values beneath <see cref="IgnoredPaths"/> are redacted the same way when an enclosing value is shown.
    /// </summary>
    public IReadOnlyList<PathPattern> RedactedPaths
    {
        get => _redactedPaths;
        init => _redactedPaths = Snapshot(value, nameof(RedactedPaths));
    }

    /// <summary>
    /// Absolute tolerance for numbers: values are equal when <c>|primary - shadow| &lt;= NumericTolerance</c>.
    /// Zero (the default) means exact numeric equality, so <c>1</c> and <c>1.0</c> are still equal.
    /// </summary>
    public decimal NumericTolerance
    {
        get => _numericTolerance;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value, nameof(NumericTolerance));
            _numericTolerance = value;
        }
    }

    /// <summary>
    /// Maximum nesting depth. Raw payloads deeper than this fail to parse; deeper <see cref="System.Text.Json.Nodes.JsonNode"/>
    /// trees cause <see cref="JsonDiffDepthExceededException"/>. Guards against stack exhaustion on hostile input.
    /// </summary>
    public int MaxDepth
    {
        get => _maxDepth;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1, nameof(MaxDepth));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxAllowedDepth, nameof(MaxDepth));
            _maxDepth = value;
        }
    }

    /// <summary>Example values longer than this are truncated and suffixed with an ellipsis.</summary>
    public int MaxValueLength
    {
        get => _maxValueLength;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1, nameof(MaxValueLength));
            _maxValueLength = value;
        }
    }

    /// <summary>
    /// Per-comparison budget: the most real diffs one comparison may emit. Finding one more stops the walk with
    /// <see cref="ComparisonTruncationReason.MaxDiffs"/> and appends a trailing <see cref="DiffKind.ComparisonTruncated"/>
    /// sentinel at <c>$</c> outside this limit (so a truncated result can contain up to <c>MaxDiffs + 1</c> entries).
    /// </summary>
    public int MaxDiffs
    {
        get => _maxDiffs;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1, nameof(MaxDiffs));
            _maxDiffs = value;
        }
    }

    /// <summary>
    /// Per-comparison budget: cumulative size of the emitted paths and example values, counted as UTF-16 bytes
    /// (2 per <see cref="char"/>, i.e. what the strings occupy in memory). Checked before each path or example is
    /// built, so a diff that would cross the budget is never materialized; the walk stops with
    /// <see cref="ComparisonTruncationReason.MaxOutputBytes"/> and appends an uncharged trailing
    /// <see cref="DiffKind.ComparisonTruncated"/> sentinel at <c>$</c> (so budgets down to 1 byte still report truncation).
    /// </summary>
    public int MaxOutputBytes
    {
        get => _maxOutputBytes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1, nameof(MaxOutputBytes));
            _maxOutputBytes = value;
        }
    }

    /// <summary>
    /// Per-comparison budget: the most nodes the walk may visit, counting structural comparison, canonicalization
    /// and tie-break raw formatting of order-insensitive arrays, and example rendering. Exceeding it stops the walk with
    /// <see cref="ComparisonTruncationReason.MaxTraversalSteps"/>.
    /// </summary>
    public int MaxTraversalSteps
    {
        get => _maxTraversalSteps;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1, nameof(MaxTraversalSteps));
            _maxTraversalSteps = value;
        }
    }

    /// <summary>Convenience factory that parses string patterns; throws <see cref="FormatException"/> on invalid ones.</summary>
    /// <remarks>
    /// Elements of an order-insensitive array are paired by match, not by position, so a rule naming a concrete
    /// index beneath one (e.g. ignoring <c>$.items[0].etag</c> while <c>$.items</c> is order-insensitive) is
    /// ambiguous and rejected with <see cref="ArgumentException"/>. Every ignored, redacted and order-insensitive
    /// pattern is checked: for each concrete <c>[n]</c> segment, the prefix before it is compared with each
    /// order-insensitive pattern of the same length, segment by segment. Segments unify when both are the same
    /// property name, either is <c>*</c>, or both are indices (<c>[*]</c> or <c>[n]</c>) other than two different
    /// concrete indices. If every segment unifies, some concrete path can match both, and the rule is rejected. So
    /// <c>$.*[0].v</c> is rejected while <c>$.items</c> is order-insensitive, whereas <c>$.*[*].v</c>,
    /// <c>$.other[0].v</c> and <c>$.items[*].sub[2].v</c> (whose <c>[2]</c> indexes <c>$.items[*].sub</c>) are accepted.
    /// </remarks>
    /// <exception cref="ArgumentException">A rule names a concrete index beneath an order-insensitive array.</exception>
    public static DiffRules Create(
        IEnumerable<string>? ignoredPaths = null,
        IEnumerable<string>? orderInsensitiveArrayPaths = null,
        decimal numericTolerance = 0m,
        IEnumerable<string>? redactedPaths = null)
    {
        var rules = new DiffRules
        {
            IgnoredPaths = PathPattern.ParseAll(ignoredPaths ?? []),
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(orderInsensitiveArrayPaths ?? []),
            NumericTolerance = numericTolerance,
            RedactedPaths = PathPattern.ParseAll(redactedPaths ?? []),
        };

        rules.Validate();
        return rules;
    }

    /// <summary>
    /// Validates cross-property invariants (such as rejecting concrete array indices beneath an
    /// order-insensitive array). Called automatically by <see cref="Create"/> and proxy options validation.
    /// </summary>
    /// <exception cref="ArgumentException">A rule names a concrete index beneath an order-insensitive array.</exception>
    public void Validate()
    {
        foreach (var pattern in _ignoredPaths.Concat(_orderInsensitiveArrayPaths).Concat(_redactedPaths))
        {
            if (_orderInsensitiveArrayPaths.Any(pattern.HasIndexSegmentBeneath))
            {
                throw new ArgumentException(
                    $"Rule pattern '{pattern.Pattern}' names a concrete array index beneath an order-insensitive array; "
                    + "elements there are paired by match, not position. Use [*] instead.");
            }
        }
    }

    internal bool IsIgnored(IReadOnlyList<PathSegment> path)
    {
        foreach (var pattern in _ignoredPaths)
        {
            if (pattern.MatchesSelfOrDescendant(path))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// <see langword="true"/> when a value at <paramref name="path"/> must not appear in an example: it lies at or
    /// below a redacted or an ignored pattern.
    /// </summary>
    internal bool IsHidden(IReadOnlyList<PathSegment> path)
    {
        foreach (var pattern in _redactedPaths)
        {
            if (pattern.MatchesSelfOrDescendant(path))
            {
                return true;
            }
        }

        return IsIgnored(path);
    }

    internal bool IsOrderInsensitive(IReadOnlyList<PathSegment> path)
    {
        foreach (var pattern in _orderInsensitiveArrayPaths)
        {
            if (pattern.IsMatch(path))
            {
                return true;
            }
        }

        return false;
    }

    private static ReadOnlyCollection<PathPattern> Snapshot(IReadOnlyList<PathPattern>? patterns, string name)
    {
        ArgumentNullException.ThrowIfNull(patterns, name);
        var copy = patterns.ToArray();
        if (copy.Any(p => p is null))
        {
            throw new ArgumentException("Patterns must not contain null.", name);
        }

        return Array.AsReadOnly(copy);
    }
}
