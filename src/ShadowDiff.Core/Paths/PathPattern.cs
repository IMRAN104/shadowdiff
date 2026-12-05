using System.Diagnostics.CodeAnalysis;

namespace ShadowDiff.Core.Paths;

/// <summary>
/// A compiled JSON path pattern used by <see cref="Diffing.DiffRules"/>.
/// </summary>
/// <remarks>
/// <para>Syntax is the same as the paths reported in diffs, plus two wildcards that each match exactly one segment:</para>
/// <list type="bullet">
///   <item><c>[*]</c> matches any array index: <c>$.items[*].id</c>.</item>
///   <item><c>.*</c> matches any property or index: <c>$.*.timestamp</c>.</item>
/// </list>
/// <para>A concrete index such as <c>[2]</c> matches only that index. Property names compare ordinally.</para>
/// <para>
/// <see cref="IsMatch"/> requires the whole path to match. <see cref="MatchesSelfOrDescendant"/> also accepts
/// any path below a match, which is how ignore rules work: ignoring <c>$.meta</c> ignores <c>$.meta.requestId</c>.
/// </para>
/// </remarks>
public sealed class PathPattern : IEquatable<PathPattern>
{
    private readonly PatternSegment[] _segments;

    private PathPattern(IReadOnlyList<PatternSegment> segments)
    {
        _segments = [.. segments];
        Pattern = JsonPath.Format(_segments);
    }

    /// <summary>The pattern in normalized form (e.g. <c>$["a"]</c> becomes <c>$.a</c>).</summary>
    public string Pattern { get; }

    /// <summary>Parses a pattern, throwing <see cref="FormatException"/> if it is invalid.</summary>
    public static PathPattern Parse(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        return PathParser.TryParse(pattern, allowWildcards: true, out var segments, out var error)
            ? new PathPattern(segments)
            : throw new FormatException($"Invalid path pattern '{pattern}': {error}");
    }

    /// <summary>Parses a pattern, returning <see langword="false"/> if it is invalid.</summary>
    public static bool TryParse([NotNullWhen(true)] string? pattern, [NotNullWhen(true)] out PathPattern? result)
    {
        if (PathParser.TryParse(pattern, allowWildcards: true, out var segments, out _))
        {
            result = new PathPattern(segments);
            return true;
        }

        result = null;
        return false;
    }

    /// <summary>Parses each pattern in <paramref name="patterns"/>; throws on the first invalid one.</summary>
    public static IReadOnlyList<PathPattern> ParseAll(IEnumerable<string> patterns)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        return patterns.Select(Parse).ToArray();
    }

    /// <summary>Returns <see langword="true"/> if the concrete <paramref name="path"/> matches this pattern exactly.</summary>
    /// <exception cref="FormatException"><paramref name="path"/> is not a valid concrete path.</exception>
    public bool IsMatch(string path) => IsMatch(ParseConcrete(path));

    /// <summary>
    /// Returns <see langword="true"/> if the concrete <paramref name="path"/> matches this pattern or lies beneath a match.
    /// </summary>
    /// <exception cref="FormatException"><paramref name="path"/> is not a valid concrete path.</exception>
    public bool MatchesSelfOrDescendant(string path) => MatchesSelfOrDescendant(ParseConcrete(path));

    internal bool IsMatch(IReadOnlyList<PathSegment> path) =>
        path.Count == _segments.Length && MatchesPrefix(path);

    internal bool MatchesSelfOrDescendant(IReadOnlyList<PathSegment> path) =>
        path.Count >= _segments.Length && MatchesPrefix(path);

    /// <summary>
    /// <see langword="true"/> when some concrete index segment (<c>[n]</c>) of this pattern can index an array matched
    /// by <paramref name="arrayPattern"/>: the prefix before <c>[n]</c> unifies with <paramref name="arrayPattern"/>.
    /// </summary>
    internal bool HasIndexSegmentBeneath(PathPattern arrayPattern)
    {
        var length = arrayPattern._segments.Length;
        return length < _segments.Length
            && _segments[length].Kind == PatternSegmentKind.Index
            && PrefixUnifiesWith(arrayPattern);
    }

    /// <summary>
    /// <see langword="true"/> when the first <c>other.Length</c> segments of this pattern and all segments of
    /// <paramref name="other"/> can match the same concrete path, segment by segment.
    /// </summary>
    private bool PrefixUnifiesWith(PathPattern other)
    {
        for (var i = 0; i < other._segments.Length; i++)
        {
            if (!PatternSegment.Unify(_segments[i], other._segments[i]))
            {
                return false;
            }
        }

        return true;
    }

    public bool Equals(PathPattern? other) =>
        other is not null && string.Equals(Pattern, other.Pattern, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as PathPattern);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Pattern);

    public override string ToString() => Pattern;

    private bool MatchesPrefix(IReadOnlyList<PathSegment> path)
    {
        for (var i = 0; i < _segments.Length; i++)
        {
            if (!_segments[i].Matches(path[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static PathSegment[] ParseConcrete(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return PathParser.TryParse(path, allowWildcards: false, out var segments, out var error)
            ? segments.Select(s => s.ToPathSegment()).ToArray()
            : throw new FormatException($"Invalid JSON path '{path}': {error}");
    }
}
