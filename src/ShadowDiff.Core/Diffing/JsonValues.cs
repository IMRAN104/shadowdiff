using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShadowDiff.Core.Diffing;

internal enum JsonType
{
    Null,
    Object,
    Array,
    String,
    Number,
    Boolean,
}

/// <summary>
/// An exact JSON number: sign + normalized significand digit string + base-10 exponent
/// (value = sign × digits-as-integer × 10^exp; digits carry no leading/trailing zeros).
/// Equality and tolerance checks are exact at any magnitude — values beyond the decimal
/// and double ranges (1e400, 1e-400, 1e100000000) keep their true identity instead of
/// collapsing to infinity or zero. The exponent is a
/// <see cref="BigInteger"/>, so it stays exact for exponent digit strings of any length
/// (a saturated <see cref="long"/> would re-introduce false equality beyond ~4e18, and a
/// naive accumulator overflows). All work is bounded by the digit counts of the input
/// tokens, never by an exponent's value.
/// </summary>
internal readonly struct JsonNumber : IEquatable<JsonNumber>
{
    private readonly int _sign;      // -1, 0, +1; 0 iff the value is zero
    private readonly string _digits; // significand digits, no leading/trailing zeros; "" iff zero
    private readonly BigInteger _exp; // value = _sign * int(_digits) * 10^_exp

    private JsonNumber(int sign, string digits, BigInteger exp)
    {
        _sign = sign;
        _digits = digits;
        _exp = exp;
    }

    public static JsonNumber Parse(string text)
    {
        var i = 0;
        var sign = 1;
        if (i < text.Length && text[i] == '-') { sign = -1; i++; }

        var mantissa = new StringBuilder();
        while (i < text.Length && text[i] >= '0' && text[i] <= '9') mantissa.Append(text[i++]);
        long fracDigits = 0;
        if (i < text.Length && text[i] == '.')
        {
            i++;
            var before = mantissa.Length;
            while (i < text.Length && text[i] >= '0' && text[i] <= '9') mantissa.Append(text[i++]);
            fracDigits = mantissa.Length - before;
        }

        var exponent = BigInteger.Zero;
        if (i < text.Length && (text[i] == 'e' || text[i] == 'E'))
        {
            i++;
            var negative = false;
            if (i < text.Length && (text[i] == '+' || text[i] == '-')) { negative = text[i] == '-'; i++; }
            var start = i;
            while (i < text.Length && text[i] >= '0' && text[i] <= '9') i++;
            if (i > start)
            {
                // Exact for exponent digit strings of any length (BigInteger.Parse is
                // bounded by the digit count, never by the exponent's value).
                exponent = BigInteger.Parse(text.AsSpan(start, i - start), CultureInfo.InvariantCulture);
                if (negative) exponent = -exponent;
            }
        }

        if (mantissa.Length == 0) throw new FormatException($"'{text}' is not a JSON number.");

        var digits = mantissa.ToString();
        var exp = exponent - fracDigits;

        var lead = 0;
        while (lead < digits.Length && digits[lead] == '0') lead++;
        if (lead == digits.Length) return new JsonNumber(0, "", 0);
        if (lead > 0) digits = digits[lead..];

        var trail = 0;
        while (trail < digits.Length - 1 && digits[digits.Length - 1 - trail] == '0') trail++;
        if (trail > 0)
        {
            digits = digits[..^trail];
            exp += trail;
        }

        return new JsonNumber(sign, digits, exp);
    }

    private static JsonNumber FromDecimal(decimal value) =>
        Parse(value.ToString(CultureInfo.InvariantCulture));

    private BigInteger TopPosition => _exp + (_digits.Length - 1); // power of ten of the leading digit

    private JsonNumber Abs() => _sign < 0 ? new JsonNumber(1, _digits, _exp) : this;

    public bool Equals(JsonNumber other) =>
        _sign == other._sign && _exp == other._exp &&
        string.Equals(_digits, other._digits, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is JsonNumber other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_sign, _digits, _exp);

    /// <summary>Compares magnitudes (absolute values) of two numbers.</summary>
    private static int CompareMagnitude(JsonNumber a, JsonNumber b)
    {
        if (a._sign == 0) return b._sign == 0 ? 0 : -1;
        if (b._sign == 0) return 1;
        if (a.TopPosition != b.TopPosition) return a.TopPosition.CompareTo(b.TopPosition);
        var n = Math.Max(a._digits.Length, b._digits.Length);
        for (var k = 0; k < n; k++)
        {
            var da = k < a._digits.Length ? a._digits[k] : '0';
            var db = k < b._digits.Length ? b._digits[k] : '0';
            if (da != db) return da < db ? -1 : 1;
        }
        return 0;
    }

    /// <summary>
    /// Returns the sign of (y + t) − x for non-negative y, t, x, computed exactly with a
    /// digit-position walk in O(total significand digits) time and space. Each operand's
    /// digits occupy one run of consecutive positions [exp, exp + digits). The run
    /// boundaries (at most six) split the position axis into segments, each covered by a
    /// fixed subset of the operands or by none (a gap). Only a constant number of
    /// <see cref="BigInteger"/> operations touch the exponents (boundaries and per-segment
    /// offsets); the walk itself uses int offsets into the digit strings. A carry cannot
    /// survive a gap (both addends are 0 there), so gaps of any size cost O(1), and the
    /// carry store holds one entry per covered position.
    /// </summary>
    private static int CompareSumMinusNumber(JsonNumber y, JsonNumber t, JsonNumber x)
    {
        JsonNumber[] ops = [y, t, x];
        var lo = new BigInteger[3];
        var hi = new BigInteger[3]; // exclusive
        var bounds = new List<BigInteger>(6);
        for (var i = 0; i < 3; i++)
        {
            if (ops[i]._sign == 0) continue;
            lo[i] = ops[i]._exp;
            hi[i] = ops[i]._exp + ops[i]._digits.Length;
            bounds.Add(lo[i]);
            bounds.Add(hi[i]);
        }
        if (bounds.Count == 0) return 0;
        bounds.Sort();
        var distinct = new List<BigInteger>(bounds.Count) { bounds[0] };
        for (var k = 1; k < bounds.Count; k++)
            if (bounds[k] != distinct[^1]) distinct.Add(bounds[k]);

        // Segment k spans [distinct[k], distinct[k + 1]), ascending. A covered segment's
        // length and offsets fit in int: both are bounded by a covering operand's digit count.
        var segments = distinct.Count - 1;
        var length = new int[segments];     // 0 for a gap
        var offset = new int[segments * 3]; // bottom position's offset within operand i's run, or -1
        var total = 0;
        for (var k = 0; k < segments; k++)
        {
            var bottom = distinct[k];
            for (var i = 0; i < 3; i++)
            {
                var covers = ops[i]._sign != 0 && lo[i] <= bottom && bottom < hi[i];
                offset[k * 3 + i] = covers ? (int)(bottom - lo[i]) : -1;
                if (covers && length[k] == 0) length[k] = (int)(distinct[k + 1] - bottom);
            }
            total += length[k];
        }

        // Digit of operand i at position j (0 = bottom) of segment k.
        int Digit(int k, int i, int j)
        {
            var off = offset[k * 3 + i];
            if (off < 0) return 0;
            var digits = ops[i]._digits;
            return digits[digits.Length - 1 - (off + j)] - '0';
        }

        // Bottom-up pass: carry into each covered position for the sum y + t, plus the
        // carry out of each segment that tops a contiguous covered block.
        var carryIn = new byte[total];
        var blockCarryOut = new bool[segments];
        var idx = 0;
        var carry = 0;
        for (var k = 0; k < segments; k++)
        {
            if (length[k] == 0) { carry = 0; continue; } // a gap breaks the carry chain
            for (var j = 0; j < length[k]; j++)
            {
                carryIn[idx++] = (byte)carry;
                carry = Digit(k, 0, j) + Digit(k, 1, j) + carry >= 10 ? 1 : 0;
            }
            var topsBlock = k == segments - 1 || length[k + 1] == 0;
            if (topsBlock) blockCarryOut[k] = carry == 1;
        }

        // Top-down walk: the first differing position decides the sign. A carry out of a
        // block lands on an uncovered position (sum digit 1, x digit 0), above which all
        // digits agree, so it decides +1 when reached.
        idx = total;
        for (var k = segments - 1; k >= 0; k--)
        {
            if (length[k] == 0) continue;
            if (blockCarryOut[k]) return 1;
            for (var j = length[k] - 1; j >= 0; j--)
            {
                idx--;
                var sumDigit = (Digit(k, 0, j) + Digit(k, 1, j) + carryIn[idx]) % 10;
                var xDigit = Digit(k, 2, j);
                if (sumDigit != xDigit) return sumDigit > xDigit ? 1 : -1;
            }
        }
        return 0;
    }

    public bool IsWithin(JsonNumber other, decimal tolerance)
    {
        if (tolerance < 0) return false;
        if (Equals(other)) return true;
        var tol = FromDecimal(tolerance);
        if (tol._sign == 0) return false;
        if (_sign == 0) return CompareMagnitude(other, tol) <= 0;
        if (other._sign == 0) return CompareMagnitude(this, tol) <= 0;
        if (_sign != other._sign)
            // |a − b| = |a| + |b| ≤ tol  ⟺  (|a| + |b|) − tol ≤ 0
            return CompareSumMinusNumber(Abs(), other.Abs(), tol) <= 0;
        // Same sign: |a − b| ≤ tol  ⟺  max ≤ min + tol  ⟺  (min + tol) − max ≥ 0
        var (min, max) = CompareMagnitude(this, other) <= 0 ? (this, other) : (other, this);
        return CompareSumMinusNumber(min, tol, max) >= 0;
    }

    /// <summary>A representation where numerically equal values produce identical text (1, 1.0 and 1e0 all give "1").</summary>
    public string ToCanonicalString()
    {
        if (_sign == 0) return "0";
        var top = TopPosition;
        var bottom = _exp;
        var plainLength = bottom >= 0 ? _digits.Length + bottom
            : top >= 0 ? _digits.Length + 1
            : 2 + (-top - 1) + _digits.Length;

        var sb = new StringBuilder();
        if (_sign < 0) sb.Append('-');
        if (plainLength <= 64)
        {
            // plainLength ≤ 64 bounds every cast below (zero counts and the split point
            // are all differences of plainLength and the digit count).
            if (bottom >= 0)
            {
                sb.Append(_digits);
                sb.Append('0', (int)bottom);
            }
            else if (top >= 0)
            {
                var intLen = (int)(top + 1);
                sb.Append(_digits, 0, intLen).Append('.').Append(_digits, intLen, _digits.Length - intLen);
            }
            else
            {
                sb.Append("0.").Append('0', (int)(-top - 1)).Append(_digits);
            }
        }
        else
        {
            sb.Append(_digits[0]);
            if (_digits.Length > 1) sb.Append('.').Append(_digits.AsSpan(1));
            sb.Append('e').Append(top.ToString(CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }
}

/// <summary>Uniform read access to <see cref="JsonNode"/> values, whether parsed or built from CLR values.</summary>
internal static class JsonValues
{
    private static readonly JsonSerializerOptions DisplayOptions = new()
    {
        // Values are data for logs/dashboards; consumers HTML-encode on render.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public static JsonType TypeOf(JsonNode? node) => node switch
    {
        null => JsonType.Null,
        JsonObject => JsonType.Object,
        JsonArray => JsonType.Array,
        _ => node.GetValueKind() switch
        {
            JsonValueKind.String => JsonType.String,
            JsonValueKind.Number => JsonType.Number,
            JsonValueKind.True or JsonValueKind.False => JsonType.Boolean,
            JsonValueKind.Null or JsonValueKind.Undefined => JsonType.Null,
            var other => throw new NotSupportedException($"Unsupported JSON value kind '{other}'."),
        },
    };

    public static string ReadString(JsonNode node)
    {
        try
        {
            if (node.AsValue().TryGetValue<string>(out var value))
            {
                return value;
            }

            return JsonSerializer.Deserialize<string>(node.ToJsonString())!; // CLR-backed values such as char or Guid
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            // A parsed string holding a lone surrogate cannot be materialized by
            // System.Text.Json (it refuses incomplete UTF-16 — TryGetValue itself throws,
            // as does re-serializing the node). Decode the source literal code unit by
            // code unit instead: the result is the exact code-unit sequence the JSON text
            // denotes, so "\uD800" and "\ud800" decode identically and neither can collide
            // with a decoded ordinary string (the earlier raw-literal fallback did both —
            // it compared quoted source text against decoded values).
            return node.AsValue().TryGetValue<JsonElement>(out var element)
                ? DecodeStringLiteral(element.GetRawText())
                : node.ToJsonString(DisplayOptions);
        }
    }

    /// <summary>
    /// Decodes a JSON string literal (including its surrounding quotes) into the code-unit
    /// sequence it denotes, preserving lone surrogates that <see cref="JsonElement.GetString"/>
    /// refuses. Only called for parser-validated literals, so escapes are well-formed.
    /// </summary>
    internal static string DecodeStringLiteral(string rawLiteral)
    {
        var builder = new StringBuilder(rawLiteral.Length);
        for (var i = 1; i < rawLiteral.Length - 1; i++)
        {
            var c = rawLiteral[i];
            if (c != '\\')
            {
                builder.Append(c);
                continue;
            }

            var escaped = rawLiteral[++i];
            switch (escaped)
            {
                case '"': builder.Append('"'); break;
                case '\\': builder.Append('\\'); break;
                case '/': builder.Append('/'); break;
                case 'b': builder.Append('\b'); break;
                case 'f': builder.Append('\f'); break;
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case 'u':
                    builder.Append((char)int.Parse(rawLiteral.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i += 4;
                    break;
                default: builder.Append(escaped); break; // unreachable for validated JSON
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> when a parsed string element cannot be
    /// decoded at all — its literal bytes are not valid UTF-8, so even the raw text cannot be
    /// transcoded. Lone-surrogate escapes decode fine and do not throw. Called at parse time
    /// so an undecodable document is reported as a parse error instead of throwing mid-comparison.
    /// </summary>
    internal static void EnsureDecodable(JsonElement element)
    {
        try
        {
            _ = element.GetString();
            return;
        }
        catch (InvalidOperationException)
        {
            // Lone surrogates land here too; the lenient decode below separates them from
            // genuinely undecodable content.
        }

        try
        {
            _ = DecodeStringLiteral(element.GetRawText());
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException(
                "A JSON string value cannot be decoded (its literal bytes are not valid UTF-8).", ex);
        }
    }

    public static bool ReadBoolean(JsonNode node) => node.GetValueKind() == JsonValueKind.True;

    public static JsonNumber ReadNumber(JsonNode node)
    {
        var value = node.AsValue();
        var text = value.TryGetValue<JsonElement>(out var element)
            ? element.GetRawText()
            : value.ToJsonString();
        return JsonNumber.Parse(text);
    }

    /// <summary>Compact JSON text of a number or boolean leaf (raw token text for parsed numbers).</summary>
    public static string FormatScalar(JsonNode node) => node.ToJsonString(DisplayOptions);

    /// <summary>JSON-string-escapes <paramref name="value"/> with the display encoder (no HTML escaping).</summary>
    public static string Encode(ReadOnlySpan<char> value) =>
        EncodeWith(JavaScriptEncoder.UnsafeRelaxedJsonEscaping, value);

    /// <summary>JSON-string-escapes <paramref name="value"/> with the default encoder (canonical forms).</summary>
    internal static string EncodeDefault(ReadOnlySpan<char> value) =>
        EncodeWith(JavaScriptEncoder.Default, value);

    /// <summary>
    /// Encodes with <paramref name="encoder"/>, except that lone surrogates are emitted as
    /// <c>\uXXXX</c> escapes by hand: <see cref="JsonEncodedText.Encode(ReadOnlySpan{char}, JavaScriptEncoder)"/>
    /// transcodes its input to UTF-8 and throws on unpaired surrogates, while a decoded JSON
    /// string may legitimately hold them (see <see cref="DecodeStringLiteral"/>). Valid
    /// surrogate pairs pass through the encoder untouched.
    /// </summary>
    private static string EncodeWith(JavaScriptEncoder encoder, ReadOnlySpan<char> value)
    {
        if (!ContainsLoneSurrogate(value))
        {
            return JsonEncodedText.Encode(value, encoder).Value;
        }

        var builder = new StringBuilder(value.Length + 8);
        var runStart = 0;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++; // valid pair: stays in the clean run
                continue;
            }

            if (!char.IsSurrogate(c))
            {
                continue;
            }

            if (i > runStart)
            {
                builder.Append(JsonEncodedText.Encode(value[runStart..i], encoder).Value);
            }

            builder.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
            runStart = i + 1;
        }

        if (runStart < value.Length)
        {
            builder.Append(JsonEncodedText.Encode(value[runStart..], encoder).Value);
        }

        return builder.ToString();
    }

    private static bool ContainsLoneSurrogate(ReadOnlySpan<char> value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]))
            {
                if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    i++;
                    continue;
                }

                return true;
            }

            if (char.IsLowSurrogate(value[i]))
            {
                return true;
            }
        }

        return false;
    }

    public static string Truncate(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        var cut = char.IsHighSurrogate(text[maxLength - 1]) ? maxLength - 1 : maxLength;
        return string.Concat(text.AsSpan(0, cut), "…");
    }

    /// <summary>
    /// The node's own JSON text, assembled from this class's surrogate-safe primitives
    /// (never <see cref="JsonNode.ToJsonString()"/>, which rejects lone surrogates the
    /// reader accepts). Used as a deterministic tiebreak between canonically identical
    /// elements: numbers keep their source spelling (1 vs 1.0), strings are re-encoded
    /// from their decoded value, containers keep their stored member order.
    /// </summary>
    internal static string RawForm(JsonNode? node) => RawForm(node, tryStep: null, out _);

    /// <summary>
    /// Like <see cref="RawForm(JsonNode?)"/>, but invokes <paramref name="tryStep"/> for each
    /// visited node and sets <paramref name="budgetExceeded"/> when it returns <see langword="false"/>.
    /// </summary>
    internal static string RawForm(JsonNode? node, Func<bool>? tryStep, out bool budgetExceeded)
    {
        budgetExceeded = false;
#pragma warning disable CA1031 // A tiebreak must never throw; see the fallback below.
        try
        {
            var builder = new StringBuilder();
            if (!WriteRawForm(node, builder, tryStep))
            {
                budgetExceeded = true;
                return string.Empty;
            }

            return builder.ToString();
        }
        catch (Exception)
        {
            // Last-resort guard (the writer below already degrades per node): the
            // tiebreak must never throw, so fall back to a fixed sentinel.
            return string.Empty;
        }
#pragma warning restore CA1031
    }

    private enum RawFrameKind
    {
        Node,
        Array,
        Object,
    }

    private readonly struct RawFrame
    {
        private RawFrame(
            RawFrameKind kind,
            JsonNode? node,
            bool stepCharged,
            JsonArray? array,
            int index,
            int count,
            IEnumerator<KeyValuePair<string, JsonNode?>>? properties,
            bool hasPendingCurrent,
            bool hasWritten)
        {
            Kind = kind;
            Node = node;
            StepCharged = stepCharged;
            Array = array;
            Index = index;
            Count = count;
            Properties = properties;
            HasPendingCurrent = hasPendingCurrent;
            HasWritten = hasWritten;
        }

        public RawFrameKind Kind { get; }
        public JsonNode? Node { get; }
        public bool StepCharged { get; }
        public JsonArray? Array { get; }
        public int Index { get; }
        public int Count { get; }
        public IEnumerator<KeyValuePair<string, JsonNode?>>? Properties { get; }
        public bool HasPendingCurrent { get; }
        public bool HasWritten { get; }

        public static RawFrame ForNode(JsonNode? node, bool stepCharged) =>
            new(RawFrameKind.Node, node, stepCharged, null, 0, 0, null, false, false);

        public static RawFrame ForArray(JsonArray array, int index, int count) =>
            new(RawFrameKind.Array, null, false, array, index, count, null, false, false);

        public static RawFrame ForObject(
            IEnumerator<KeyValuePair<string, JsonNode?>> properties,
            bool hasPendingCurrent,
            bool hasWritten) =>
            new(RawFrameKind.Object, null, false, null, 0, 0, properties, hasPendingCurrent, hasWritten);
    }

    // Iterative, with an explicit work stack: programmatic subtrees are not depth-capped
    // by a parser, and a recursive writer would need a depth cap that erases raw
    // distinctions below the cap and hands tied elements back to index order. Container
    // children are visited incrementally so a wide container stops as soon as the step
    // budget runs out, without copying or encoding its remaining children. Each node is
    // processed atomically: classification, scalar formatting, and container setup run
    // before anything is appended for it, so a node that defies classification or
    // materialization (such as a JsonValue wrapping a CLR array or a JsonObject with
    // duplicate names) degrades to a "?" marker for that node only, and the rest of the
    // element's raw form survives.
    private static bool WriteRawForm(JsonNode? root, StringBuilder builder, Func<bool>? tryStep)
    {
        var frames = new Stack<RawFrame>();
        frames.Push(RawFrame.ForNode(root, stepCharged: false));
        try
        {
            while (frames.Count > 0)
            {
                var frame = frames.Pop();
                switch (frame.Kind)
                {
                    case RawFrameKind.Array:
                        if (frame.Index < frame.Count)
                        {
                            if (tryStep is not null && !tryStep())
                            {
                                return false;
                            }

                            if (frame.Index > 0)
                            {
                                builder.Append(',');
                            }

                            var item = frame.Array![frame.Index];
                            frames.Push(RawFrame.ForArray(frame.Array, frame.Index + 1, frame.Count));
                            frames.Push(RawFrame.ForNode(item, stepCharged: true));
                        }
                        else
                        {
                            builder.Append(']');
                        }

                        break;

                    case RawFrameKind.Object:
                        var enumerator = frame.Properties!;
                        bool hasNext;
                        try
                        {
                            hasNext = frame.HasPendingCurrent || enumerator.MoveNext();
                        }
                        catch
                        {
                            enumerator.Dispose();
                            throw;
                        }

                        if (!hasNext)
                        {
                            enumerator.Dispose();
                            builder.Append('}');
                            break;
                        }

                        if (tryStep is not null && !tryStep())
                        {
                            enumerator.Dispose();
                            return false;
                        }

                        var (key, value) = enumerator.Current;
                        frames.Push(RawFrame.ForObject(enumerator, hasPendingCurrent: false, hasWritten: true));
                        if (frame.HasWritten)
                        {
                            builder.Append(',');
                        }

                        builder.Append('"').Append(EncodeDefault(key)).Append("\":");
                        frames.Push(RawFrame.ForNode(value, stepCharged: true));
                        break;

                    case RawFrameKind.Node:
                        if (!frame.StepCharged && tryStep is not null && !tryStep())
                        {
                            return false;
                        }

                        string? scalar = null;
                        JsonArray? array = null;
                        var arrayCount = 0;
                        IEnumerator<KeyValuePair<string, JsonNode?>>? properties = null;
#pragma warning disable CA1031 // Per-node degradation is the design; see the comment above.
                        try
                        {
                            switch (TypeOf(frame.Node))
                            {
                                case JsonType.Null:
                                    scalar = "null";
                                    break;
                                case JsonType.Boolean:
                                    scalar = frame.Node!.GetValue<bool>() ? "true" : "false";
                                    break;
                                case JsonType.Number:
                                    scalar = FormatScalar(frame.Node!);
                                    break;
                                case JsonType.String:
                                    scalar = "\"" + EncodeDefault(ReadString(frame.Node!)) + "\"";
                                    break;
                                case JsonType.Array:
                                    array = frame.Node!.AsArray();
                                    arrayCount = array.Count;
                                    if (arrayCount == 0)
                                    {
                                        array = null;
                                        scalar = "[]";
                                    }

                                    break;
                                case JsonType.Object:
                                    var candidate = frame.Node!.AsObject().GetEnumerator();
                                    try
                                    {
                                        if (candidate.MoveNext())
                                        {
                                            properties = candidate;
                                        }
                                        else
                                        {
                                            candidate.Dispose();
                                            scalar = "{}";
                                        }
                                    }
                                    catch
                                    {
                                        candidate.Dispose();
                                        throw;
                                    }

                                    break;
                            }
                        }
                        catch (Exception)
                        {
                            builder.Append('?');
                            break;
                        }
#pragma warning restore CA1031

                        if (scalar is not null)
                        {
                            builder.Append(scalar);
                        }
                        else if (array is not null)
                        {
                            builder.Append('[');
                            frames.Push(RawFrame.ForArray(array, index: 0, count: arrayCount));
                        }
                        else if (properties is not null)
                        {
                            builder.Append('{');
                            frames.Push(RawFrame.ForObject(properties, hasPendingCurrent: true, hasWritten: false));
                        }
                        else
                        {
                            builder.Append('?');
                        }

                        break;
                }
            }

            return true;
        }
        finally
        {
            while (frames.Count > 0)
            {
                frames.Pop().Properties?.Dispose();
            }
        }
    }
}
