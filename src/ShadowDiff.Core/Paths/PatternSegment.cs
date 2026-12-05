namespace ShadowDiff.Core.Paths;

internal enum PatternSegmentKind
{
    /// <summary>Matches a property with an exact (ordinal) name.</summary>
    Property,

    /// <summary>Matches one specific array index, e.g. <c>[2]</c>.</summary>
    Index,

    /// <summary><c>[*]</c>: matches any array index.</summary>
    AnyIndex,

    /// <summary><c>.*</c>: matches any single segment, property or index.</summary>
    Wildcard,
}

/// <summary>One step of a <see cref="PathPattern"/>.</summary>
internal readonly record struct PatternSegment(PatternSegmentKind Kind, string? Name = null, int Index = -1)
{
    public static readonly PatternSegment AnyIndex = new(PatternSegmentKind.AnyIndex);
    public static readonly PatternSegment Wildcard = new(PatternSegmentKind.Wildcard);

    public bool IsConcrete => Kind is PatternSegmentKind.Property or PatternSegmentKind.Index;

    public bool Matches(PathSegment segment) => Kind switch
    {
        PatternSegmentKind.Property => !segment.IsIndex && string.Equals(Name, segment.PropertyName, StringComparison.Ordinal),
        PatternSegmentKind.Index => segment.IsIndex && segment.Index == Index,
        PatternSegmentKind.AnyIndex => segment.IsIndex,
        PatternSegmentKind.Wildcard => true,
        _ => false,
    };

    /// <summary><see langword="true"/> when some concrete segment is matched by both <paramref name="a"/> and <paramref name="b"/>.</summary>
    public static bool Unify(PatternSegment a, PatternSegment b) => (a.Kind, b.Kind) switch
    {
        (PatternSegmentKind.Wildcard, _) or (_, PatternSegmentKind.Wildcard) => true,
        (PatternSegmentKind.Property, PatternSegmentKind.Property) => string.Equals(a.Name, b.Name, StringComparison.Ordinal),
        (PatternSegmentKind.Index, PatternSegmentKind.Index) => a.Index == b.Index,
        (PatternSegmentKind.Index or PatternSegmentKind.AnyIndex, PatternSegmentKind.Index or PatternSegmentKind.AnyIndex) => true,
        _ => false,
    };

    public PathSegment ToPathSegment() => Kind switch
    {
        PatternSegmentKind.Property => PathSegment.Property(Name!),
        PatternSegmentKind.Index => PathSegment.Item(Index),
        _ => throw new InvalidOperationException($"Pattern segment '{Kind}' is not concrete."),
    };
}
