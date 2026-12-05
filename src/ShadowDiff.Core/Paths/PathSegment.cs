namespace ShadowDiff.Core.Paths;

/// <summary>One step of a concrete JSON path: either an object property name or an array index.</summary>
internal readonly record struct PathSegment
{
    private PathSegment(string? propertyName, int index)
    {
        PropertyName = propertyName;
        Index = index;
    }

    /// <summary>Property name, or <see langword="null"/> when this segment is an array index.</summary>
    public string? PropertyName { get; }

    /// <summary>Array index; only meaningful when <see cref="IsIndex"/> is <see langword="true"/>.</summary>
    public int Index { get; }

    public bool IsIndex => PropertyName is null;

    public static PathSegment Property(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new PathSegment(name, -1);
    }

    public static PathSegment Item(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        return new PathSegment(null, index);
    }
}
