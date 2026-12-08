using ShadowDiff.Core.Diffing;
using static ShadowDiff.Core.Tests.TestJson;

namespace ShadowDiff.Core.Tests;

public class NumericTests
{
    private static DiffRules Tolerance(decimal tolerance) => new() { NumericTolerance = tolerance };

    [Theory]
    [InlineData("1", "1.0")]
    [InlineData("1", "1.000")]
    [InlineData("100", "1e2")]
    [InlineData("100", "1E+2")]
    [InlineData("0.5", "5e-1")]
    [InlineData("0", "-0")]
    [InlineData("0", "0.0")]
    public void Numerically_equal_values_have_no_diff(string primary, string shadow) =>
        Assert.Empty(Diff($"[{primary}]", $"[{shadow}]"));

    [Fact]
    public void Zero_tolerance_is_exact() =>
        Assert.Single(Diff("[0.1]", "[0.10000000000000001]"));

    [Fact]
    public void Decimal_precision_avoids_binary_floating_point_artifacts() =>
        Assert.Empty(Diff("""{"v":0.3}""", """{"v":0.30}"""));

    [Fact]
    public void Rounding_drift_is_a_value_mismatch() =>
        Assert.Equal(new JsonDiff("$.total", DiffKind.ValueMismatch, "42.75", "43"), Single("""{"total":42.75}""", """{"total":43}"""));

    [Theory]
    [InlineData("10.00", "10.01")]   // exactly at the limit
    [InlineData("10.01", "10.00")]   // symmetric
    [InlineData("10.00", "10.005")]  // inside
    [InlineData("-5.00", "-4.99")]   // negatives
    public void Difference_within_tolerance_is_equal(string primary, string shadow) =>
        Assert.Empty(Diff($"[{primary}]", $"[{shadow}]", Tolerance(0.01m)));

    [Theory]
    [InlineData("10.00", "10.011")]
    [InlineData("10.00", "9.989")]
    public void Difference_above_tolerance_is_reported(string primary, string shadow) =>
        Assert.Equal(DiffKind.ValueMismatch, Single($"[{primary}]", $"[{shadow}]", Tolerance(0.01m)).Kind);

    [Fact]
    public void Tolerance_does_not_apply_to_numeric_strings() =>
        Assert.Single(Diff("""["10.00"]""", """["10.001"]""", Tolerance(1m)));

    [Fact]
    public void Numbers_beyond_decimal_range_fall_back_to_double()
    {
        Assert.Empty(Diff("[1e300]", "[1.0e300]"));
        Assert.Single(Diff("[1e300]", "[2e300]"));
    }

    [Fact]
    public void Tiny_magnitudes_are_not_rounded_to_zero() =>
        Assert.Single(Diff("[1e-50]", "[0]"));

    [Fact]
    public void Opposite_extremes_do_not_overflow()
    {
        var max = decimal.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Single(Diff($"[{max}]", $"[-{max}]", Tolerance(1m)));
    }

    [Fact]
    public void Large_integers_compare_exactly() =>
        Assert.Single(Diff("[9007199254740993]", "[9007199254740992]"));

    [Theory]
    [InlineData("1e400", "2e400")]
    [InlineData("-1e400", "1e400")]
    [InlineData("1e400", "1.0000000000000000000000000000001e400")]
    public void Overflow_exponents_compare_unequal(string primary, string shadow) =>
        Assert.Single(Diff($"[{primary}]", $"[{shadow}]"));

    [Theory]
    [InlineData("1e400", "10e399")]
    [InlineData("1.5e400", "15E+399")]
    [InlineData("-2.50e400", "-25e399")]
    public void Overflow_exponents_in_different_spellings_compare_equal(string primary, string shadow) =>
        Assert.Empty(Diff($"[{primary}]", $"[{shadow}]"));

    [Theory]
    [InlineData("1e-400", "0")]
    [InlineData("1e-400", "-0")]
    [InlineData("1e-400", "2e-400")]
    [InlineData("1e-400", "-1e-400")]
    public void Underflow_values_are_not_zero(string primary, string shadow) =>
        Assert.Single(Diff($"[{primary}]", $"[{shadow}]"));

    [Fact]
    public void Underflow_values_in_different_spellings_compare_equal() =>
        Assert.Empty(Diff("[1e-400]", "[0.1e-399]"));

    [Fact]
    public void Huge_exponents_compare_equal() =>
        Assert.Empty(Diff("[1e100000]", "[10e99999]"));

    [Theory]
    [InlineData("1e100000", "2e100000")]
    [InlineData("1e100000", "1e100001")]
    [InlineData("1e100000000", "1e100000001")]
    [InlineData("1e-100000000", "1e-100000001")]
    public void Huge_exponents_compare_unequal(string primary, string shadow) =>
        Assert.Single(Diff($"[{primary}]", $"[{shadow}]"));

    [Theory]
    [InlineData("1e400", "1e400")]
    [InlineData("1e400", "10e399")]
    [InlineData("1e100000000", "1e100000000")]
    [InlineData("1e-400", "2e-400")]
    [InlineData("1e-100000000", "0")]
    [InlineData("5", "5.000000000000000000000000000000000001")]
    public void Tolerance_applies_at_extreme_scale(string primary, string shadow) =>
        Assert.Empty(Diff($"[{primary}]", $"[{shadow}]", Tolerance(0.01m)));

    [Theory]
    [InlineData("1e400", "2e400")]
    [InlineData("1e100000000", "2e100000000")]
    [InlineData("1e100000000", "-1e100000000")]
    [InlineData("1e100000000", "5")]
    public void Distinct_extremes_exceed_any_decimal_tolerance(string primary, string shadow) =>
        Assert.Single(Diff($"[{primary}]", $"[{shadow}]", Tolerance(decimal.MaxValue)));

    [Fact]
    public void Tolerance_boundary_is_exact_beside_a_negligible_term()
    {
        // |0.01 - 1e-100000000| < 0.01 and |0.01 + 1e-100000000| > 0.01, both decided exactly.
        Assert.Empty(Diff("[0.01]", "[1e-100000000]", Tolerance(0.01m)));
        Assert.Single(Diff("[0.01]", "[-1e-100000000]", Tolerance(0.01m)));
    }

    [Fact]
    public void Unordered_matching_distinguishes_overflow_values()
    {
        Assert.Single(Diff("[1e400, 2e400]", "[2e400, 3e400]", Unordered("$")));
        Assert.Empty(Diff("[1e400, 2e400]", "[20e399, 1.0e400]", Unordered("$")));
    }

    [Theory]
    [InlineData("1e40000000000000000000", "1e40000000000000000001")]
    [InlineData("1e40000000000000000000", "2e40000000000000000000")]
    [InlineData("-1e40000000000000000000", "1e40000000000000000000")]
    [InlineData("1e-40000000000000000000", "0")]
    [InlineData("1e-40000000000000000000", "2e-40000000000000000000")]
    [InlineData("9e39999999999999999999", "1e40000000000000000000")]
    [InlineData("1e99999999999999999999", "2e99999999999999999999")]
    public void Exponents_beyond_the_long_range_compare_unequal(string primary, string shadow) =>
        Assert.Single(Diff($"[{primary}]", $"[{shadow}]"));

    [Theory]
    [InlineData("1e40000000000000000000", "10e39999999999999999999")]
    [InlineData("1e40000000000000000000", "1.0e40000000000000000000")]
    [InlineData("25e39999999999999999999", "2.5e40000000000000000000")]
    [InlineData("1e99999999999999999999", "10e99999999999999999998")]
    public void Exponents_beyond_the_long_range_in_different_spellings_compare_equal(string primary, string shadow) =>
        Assert.Empty(Diff($"[{primary}]", $"[{shadow}]"));

    [Fact]
    public void Unordered_matching_distinguishes_exponents_beyond_the_long_range()
    {
        Assert.Single(Diff("[1e40000000000000000000]", "[1e40000000000000000001]", Unordered("$")));
        Assert.Empty(Diff("[1e40000000000000000000]", "[10e39999999999999999999]", Unordered("$")));
    }

    [Theory]
    [InlineData("999", "1000", 1)]
    [InlineData("95", "102", 7)]
    [InlineData("999999", "1000000", 1)]
    [InlineData("123456789", "123456790", 1)]
    public void Tolerance_carry_chains_stay_within(string primary, string shadow, int tolerance) =>
        Assert.Empty(Diff($"[{primary}]", $"[{shadow}]", Tolerance(tolerance)));

    [Theory]
    [InlineData("999", "1001", 1)]
    [InlineData("95", "103", 7)]
    [InlineData("999999", "1000001", 1)]
    public void Tolerance_carry_chains_exceed_beyond(string primary, string shadow, int tolerance) =>
        Assert.Single(Diff($"[{primary}]", $"[{shadow}]", Tolerance(tolerance)));

    // Adversarial shapes for the exact tolerance walk (fix F1): ~20k-digit significands
    // with ~20k-digit exponents. Work and space must stay linear in the token digit
    // counts; the allocation bound is far below digits × exponent-width.
    private const int HugeDigits = 20_000;
    private const long LinearAllocationBudget = 32L * 1024 * 1024;

    private static string Digits(int count, int seed)
    {
        var random = new Random(seed);
        var chars = new char[count];
        for (var k = 0; k < count; k++) chars[k] = (char)('0' + random.Next(10));
        chars[0] = (char)('1' + random.Next(9));
        chars[^1] = (char)('1' + random.Next(9));
        return new string(chars);
    }

    private static readonly string HugeExponent = Digits(HugeDigits, 1);
    private static readonly string SignificandA = Digits(HugeDigits, 2);
    private static readonly string SignificandB = SignificandA[..^1] + (SignificandA[^1] == '9' ? '8' : (char)(SignificandA[^1] + 1));
    private static readonly string Nines = new('9', HugeDigits);

    private static IReadOnlyList<JsonDiff> DiffLinear(string primary, string shadow, DiffRules rules)
    {
        // Warm up JIT/static state on a tiny input so the measurement covers only the comparison.
        Diff("[1]", "[2]", rules);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var diffs = Diff($"[{primary}]", $"[{shadow}]", rules);
        watch.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < LinearAllocationBudget, $"allocated {allocated:N0} bytes");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
        return diffs;
    }

    [Fact]
    public void Huge_significands_with_huge_exponents_unequal_exceed_a_small_tolerance() =>
        Assert.Single(DiffLinear($"{SignificandA}e{HugeExponent}", $"{SignificandB}e{HugeExponent}", Tolerance(0.01m)));

    [Fact]
    public void Huge_significands_with_huge_exponents_opposite_signs_exceed_a_small_tolerance() =>
        Assert.Single(DiffLinear($"{SignificandA}e{HugeExponent}", $"-{SignificandA}e{HugeExponent}", Tolerance(0.01m)));

    [Fact]
    public void Huge_significands_with_huge_exponents_in_equal_spellings_compare_equal() =>
        Assert.Empty(DiffLinear($"{SignificandA}e{HugeExponent}", $"{SignificandA}0e{HugeExponent[..^1]}{(char)(HugeExponent[^1] - 1)}", Tolerance(0.01m)));

    [Fact]
    public void Huge_significands_with_huge_negative_exponents_unequal_are_within_a_small_tolerance() =>
        Assert.Empty(DiffLinear($"{SignificandA}e-{HugeExponent}", $"{SignificandB}e-{HugeExponent}", Tolerance(0.01m)));

    [Fact]
    public void Huge_significands_with_huge_negative_exponents_opposite_signs_are_within_a_small_tolerance() =>
        Assert.Empty(DiffLinear($"{SignificandA}e-{HugeExponent}", $"-{SignificandB}e-{HugeExponent}", Tolerance(0.01m)));

    [Fact]
    public void Huge_negative_exponent_beside_a_normal_value_exceeds_a_smaller_tolerance() =>
        Assert.Single(DiffLinear($"{SignificandA}e-{HugeExponent}", "0.5", Tolerance(0.01m)));

    [Fact]
    public void Huge_negative_exponent_beside_a_normal_value_same_sign_is_within_the_exact_boundary() =>
        Assert.Empty(DiffLinear($"{SignificandA}e-{HugeExponent}", "0.5", Tolerance(0.5m)));

    [Fact]
    public void Huge_negative_exponent_beside_a_normal_value_opposite_sign_exceeds_the_exact_boundary() =>
        Assert.Single(DiffLinear($"-{SignificandA}e-{HugeExponent}", "0.5", Tolerance(0.5m)));

    [Fact]
    public void Tolerance_carry_crosses_a_long_run_of_nines_and_stays_within() =>
        Assert.Empty(DiffLinear($"{Nines}.9999999999", $"1e{HugeDigits}", Tolerance(0.0000000001m)));

    [Fact]
    public void Tolerance_carry_crosses_a_long_run_of_nines_and_exceeds_beyond() =>
        Assert.Single(DiffLinear($"{Nines}.9999999999", $"1{new string('0', HugeDigits - 1)}1", Tolerance(0.0000000001m)));

    [Fact]
    public void Tolerance_without_the_carry_falls_short_across_a_long_run_of_nines() =>
        Assert.Single(DiffLinear($"{Nines}.9999999999", $"1e{HugeDigits}", Tolerance(0.00000000009m)));

    [Fact]
    public void Sum_carry_out_of_a_long_run_into_a_gap_exceeds_the_tolerance() =>
        Assert.Single(DiffLinear($"{Nines}.9999999999", "-0.0000000001", Tolerance(decimal.MaxValue)));

    [Fact]
    public void Sum_carry_across_a_long_run_with_a_huge_negative_exponent_stays_within() =>
        Assert.Empty(DiffLinear($"{Nines}e-{HugeExponent}", $"-1e-{HugeExponent}", Tolerance(0.01m)));
}
