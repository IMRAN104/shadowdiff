using System.Globalization;
using System.Text;

namespace ShadowDiff.Core.Paths;

/// <summary>
/// Parses the path/pattern syntax produced by <see cref="JsonPath"/>:
/// <code>
/// path    := '$' step*
/// step    := '.' name | '.*' | '[' digits ']' | '[*]' | '[' quoted ']'
/// name    := one or more characters other than '.' and '['
/// quoted  := "'" chars "'" | '"' chars '"'      (backslash escapes the next character)
/// </code>
/// Wildcards (<c>.*</c>, <c>[*]</c>) are only accepted when parsing patterns.
/// </summary>
internal static class PathParser
{
    public static bool TryParse(
        string? text,
        bool allowWildcards,
        out IReadOnlyList<PatternSegment> segments,
        out string? error)
    {
        segments = Array.Empty<PatternSegment>();
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Path is empty.";
            return false;
        }

        var span = text.AsSpan().Trim();
        if (span[0] != '$')
        {
            error = "Path must start with '$'.";
            return false;
        }

        var result = new List<PatternSegment>();
        var pos = 1;
        while (pos < span.Length)
        {
            var ok = span[pos] switch
            {
                '.' => TryReadDotStep(span, ref pos, result, out error),
                '[' => TryReadBracketStep(span, ref pos, result, out error),
                _ => Fail($"Unexpected character '{span[pos]}' at position {pos}.", out error),
            };

            if (!ok)
            {
                return false;
            }

            if (!allowWildcards && !result[^1].IsConcrete)
            {
                error = $"Wildcards are not allowed in a concrete path (position {pos}).";
                return false;
            }
        }

        segments = result;
        return true;
    }

    private static bool TryReadDotStep(ReadOnlySpan<char> span, ref int pos, List<PatternSegment> result, out string? error)
    {
        var start = ++pos; // skip '.'
        while (pos < span.Length && span[pos] is not ('.' or '['))
        {
            pos++;
        }

        var name = span[start..pos];
        if (name.IsEmpty)
        {
            return Fail($"Empty property name at position {start}.", out error);
        }

        result.Add(name is "*" ? PatternSegment.Wildcard : new PatternSegment(PatternSegmentKind.Property, name.ToString()));
        error = null;
        return true;
    }

    private static bool TryReadBracketStep(ReadOnlySpan<char> span, ref int pos, List<PatternSegment> result, out string? error)
    {
        var open = pos++; // skip '['
        if (pos >= span.Length)
        {
            return Fail($"Unterminated '[' at position {open}.", out error);
        }

        if (span[pos] is '\'' or '"')
        {
            if (!TryReadQuoted(span, ref pos, out var name, out error))
            {
                return false;
            }

            result.Add(new PatternSegment(PatternSegmentKind.Property, name));
        }
        else
        {
            var close = span[pos..].IndexOf(']');
            if (close < 0)
            {
                return Fail($"Unterminated '[' at position {open}.", out error);
            }

            var inner = span.Slice(pos, close);
            if (inner is "*")
            {
                result.Add(PatternSegment.AnyIndex);
            }
            else if (inner.Length > 0 && IsAllDigits(inner)
                     && int.TryParse(inner, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                result.Add(new PatternSegment(PatternSegmentKind.Index, Index: index));
            }
            else
            {
                return Fail($"Invalid array index '{inner.ToString()}' at position {pos}.", out error);
            }

            pos += close;
        }

        if (pos >= span.Length || span[pos] != ']')
        {
            return Fail($"Expected ']' at position {pos}.", out error);
        }

        pos++; // skip ']'
        error = null;
        return true;
    }

    private static bool TryReadQuoted(ReadOnlySpan<char> span, ref int pos, out string name, out string? error)
    {
        var quote = span[pos++];
        var builder = new StringBuilder();
        while (pos < span.Length)
        {
            var c = span[pos++];
            if (c == quote)
            {
                name = builder.ToString();
                error = null;
                return true;
            }

            if (c == '\\')
            {
                if (pos >= span.Length)
                {
                    break;
                }

                c = span[pos++];
            }

            builder.Append(c);
        }

        name = string.Empty;
        return Fail("Unterminated quoted property name.", out error);
    }

    private static bool IsAllDigits(ReadOnlySpan<char> span)
    {
        foreach (var c in span)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Fail(string message, out string? error)
    {
        error = message;
        return false;
    }
}
