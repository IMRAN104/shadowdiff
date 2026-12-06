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
/// collapsing to infinity or zero (Astra Major §4). The exponent is a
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

