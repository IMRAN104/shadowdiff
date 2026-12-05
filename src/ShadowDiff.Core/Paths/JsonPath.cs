using System.Globalization;
using System.Text;

namespace ShadowDiff.Core.Paths;

/// <summary>
/// Builds normalized JSONPath-style strings: <c>$</c>, <c>$.prop</c>, <c>$.items[2]</c>, and the bracket-quoted
/// form <c>$['a b']</c> for property names that are not plain identifiers.
/// </summary>
/// <remarks>
/// A name is written in dot form only if it matches <c>[A-Za-z_][A-Za-z0-9_]*</c>; anything else (spaces,
/// dots, brackets, quotes, <c>*</c>, non-ASCII, empty) is quoted, with <c>\</c> and <c>'</c> backslash-escaped.
/// This makes every path unambiguous and round-trippable through <see cref="PathPattern.Parse"/>.
/// </remarks>
public static class JsonPath
{
    /// <summary>The path of the document root.</summary>
    public const string Root = "$";

    /// <summary>Appends a property step to <paramref name="parentPath"/>.</summary>
    public static string Property(string parentPath, string propertyName)
    {
        ArgumentNullException.ThrowIfNull(parentPath);
        ArgumentNullException.ThrowIfNull(propertyName);
        var builder = new StringBuilder(parentPath, parentPath.Length + propertyName.Length + 4);
        AppendProperty(builder, propertyName);
        return builder.ToString();
    }

    /// <summary>Appends an array index step to <paramref name="parentPath"/>.</summary>
    public static string Index(string parentPath, int index)
    {
        ArgumentNullException.ThrowIfNull(parentPath);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        return string.Create(CultureInfo.InvariantCulture, $"{parentPath}[{index}]");
    }

    internal static string Format(IEnumerable<PathSegment> segments)
    {
        var builder = new StringBuilder(Root);
        foreach (var segment in segments)
        {
            if (segment.IsIndex)
            {
                builder.Append('[').Append(segment.Index.ToString(CultureInfo.InvariantCulture)).Append(']');
            }
            else
            {
                AppendProperty(builder, segment.PropertyName!);
            }
        }

        return builder.ToString();
    }

    internal static string Format(IEnumerable<PatternSegment> segments)
    {
        var builder = new StringBuilder(Root);
        foreach (var segment in segments)
        {
            switch (segment.Kind)
            {
                case PatternSegmentKind.Property:
                    AppendProperty(builder, segment.Name!);
                    break;
                case PatternSegmentKind.Index:
                    builder.Append('[').Append(segment.Index.ToString(CultureInfo.InvariantCulture)).Append(']');
                    break;
                case PatternSegmentKind.AnyIndex:
                    builder.Append("[*]");
                    break;
                case PatternSegmentKind.Wildcard:
                    builder.Append(".*");
                    break;
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Number of characters <paramref name="segment"/> adds to a path formatted by <see cref="Format(IEnumerable{PathSegment})"/>,
    /// computed without building the text.
    /// </summary>
    internal static int FormattedLength(PathSegment segment)
    {
        if (segment.IsIndex)
        {
            var digits = 1;
            for (var value = segment.Index; value >= 10; value /= 10)
            {
                digits++;
            }

            return digits + 2; // [n]
        }

        var name = segment.PropertyName!;
        if (IsIdentifier(name))
        {
            return name.Length + 1; // .name
        }

        var escapes = 0;
        foreach (var c in name)
        {
            if (c is '\\' or '\'')
            {
                escapes++;
            }
        }

        return name.Length + escapes + 4; // ['name']
    }

    internal static bool IsIdentifier(string name)
    {
        if (name.Length == 0 || !IsIdentifierStart(name[0]))
        {
            return false;
        }

        for (var i = 1; i < name.Length; i++)
        {
            if (!IsIdentifierStart(name[i]) && !char.IsAsciiDigit(name[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsIdentifierStart(char c) => char.IsAsciiLetter(c) || c == '_';

    private static void AppendProperty(StringBuilder builder, string name)
    {
        if (IsIdentifier(name))
        {
            builder.Append('.').Append(name);
            return;
        }

        builder.Append("['");
        foreach (var c in name)
        {
            if (c is '\\' or '\'')
            {
                builder.Append('\\');
            }

            builder.Append(c);
        }

        builder.Append("']");
    }
}
