using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using ShadowDiff.Core.Diffing;
using ShadowDiff.Core.Paths;

namespace ShadowDiff.Core.Tests;

/// <summary>Per-comparison budgets: emitted diffs, path/example bytes and traversal work are bounded.</summary>
public class ComparisonBudgetTests
{
    [Fact]
    public void Ignored_one_sided_members_still_cost_traversal_steps()
    {
        // 50 primary-only members under an ignored subtree: the walk inspects every one of them,
        // so the step budget must be charged even though none of them produces a diff.
        var members = new StringBuilder();
        for (var i = 0; i < 50; i++)
        {
            members.Append(CultureInfo.InvariantCulture, $"\"a{i}\":0,");
        }

        members.Length--; // trailing comma
        var primary = "{\"noise\":{" + members + "}}";
        var rules = new DiffRules
        {
            MaxTraversalSteps = 10,
            IgnoredPaths = PathPattern.ParseAll(["$.noise.*"]),
        };

        var result = JsonDiffEngine.CompareJson(primary, """{"noise":{}}""", rules);

        Assert.True(result.IsTruncated);
        Assert.Equal(ComparisonTruncationReason.MaxTraversalSteps, result.TruncationReason);
    }

    [Fact]
    public void Wide_document_with_long_common_path_prefix_is_truncated_within_the_byte_budget()
    {
        // Three nested 6,000-char property names put an ~18,000-char prefix on every descendant path.
        // 2,000 differing leaves would materialize ~72 MB of paths without a budget.
        var (primary, shadow) = LongPrefixDocuments(prefixLength: 6_000, levels: 3, leaves: 2_000);
        var rules = DiffRules.Default;

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var result = JsonDiffEngine.CompareJson(primary, shadow, rules);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        Assert.True(result.Compared);
        Assert.True(result.IsTruncated);
        Assert.False(result.IsEquivalent);
        Assert.Equal(ComparisonTruncationReason.MaxOutputBytes, result.TruncationReason);

        var marker = result.Diffs[^1];
        Assert.Equal(DiffKind.ComparisonTruncated, marker.Kind);
        Assert.Equal("$", marker.Path);

        var emitted = result.Diffs.Take(result.Diffs.Count - 1).ToList();
        Assert.NotEmpty(emitted);
        Assert.All(emitted, d => Assert.Equal(DiffKind.ValueMismatch, d.Kind));
        Assert.True(OutputBytes(emitted) <= rules.MaxOutputBytes, $"emitted {OutputBytes(emitted)} bytes");

        // Parsing two ~70 KB documents plus a 1 MiB output budget; generous headroom, far below the unbounded ~72 MB.
        Assert.True(allocated < 12 * 1024 * 1024, $"allocated {allocated:N0} bytes");
    }

    [Fact]
    public void Many_differing_descendants_stop_at_max_diffs()
    {
        var primary = Leaves(3_000, 1);
        var shadow = Leaves(3_000, 2);

        var result = JsonDiffEngine.CompareJson(primary, shadow);

        Assert.True(result.IsTruncated);
        Assert.Equal(ComparisonTruncationReason.MaxDiffs, result.TruncationReason);
        Assert.Equal(DiffRules.DefaultMaxDiffs + 1, result.Diffs.Count);
        Assert.Equal(DiffKind.ComparisonTruncated, result.Diffs[^1].Kind);
        Assert.Equal("$.k0", result.Diffs[0].Path);
    }

    [Fact]
    public void Custom_max_diffs_is_honoured_and_marker_names_the_budget()
    {
        var rules = new DiffRules { MaxDiffs = 5 };

        var diffs = JsonDiffEngine.Compare(JsonNode.Parse(Leaves(50, 1)), JsonNode.Parse(Leaves(50, 2)), rules);

        Assert.Equal(6, diffs.Count);
        Assert.Equal(
            new JsonDiff("$", DiffKind.ComparisonTruncated, nameof(ComparisonTruncationReason.MaxDiffs), null),
            diffs[^1]);
        Assert.Equal(["$.k0", "$.k1", "$.k2", "$.k3", "$.k4"], diffs.Take(5).Select(d => d.Path));
    }

    [Fact]
    public void Exactly_max_diffs_is_not_truncated()
    {
        var rules = new DiffRules { MaxDiffs = 5 };

        var result = JsonDiffEngine.CompareJson(Leaves(5, 1), Leaves(5, 2), rules);

        Assert.False(result.IsTruncated);
        Assert.Equal(5, result.Diffs.Count);
        Assert.DoesNotContain(result.Diffs, d => d.Kind == DiffKind.ComparisonTruncated);
    }

    [Fact]
    public void Traversal_work_is_bounded_even_without_diffs()
    {
        var array = "[" + string.Join(",", Enumerable.Range(0, 1_000)) + "]";
        var rules = new DiffRules { MaxTraversalSteps = 100 };

        var result = JsonDiffEngine.CompareJson(array, array, rules);

        Assert.True(result.IsTruncated);
        Assert.Equal(ComparisonTruncationReason.MaxTraversalSteps, result.TruncationReason);
        Assert.False(result.IsEquivalent);
        Assert.Equal(DiffKind.ComparisonTruncated, Assert.Single(result.Diffs).Kind);
    }

    [Fact]
    public void Traversal_budget_covers_order_insensitive_canonicalization()
    {
        var array = "{\"a\":[" + string.Join(",", Enumerable.Range(0, 1_000).Select(i => $"{{\"v\":{i}}}")) + "]}";
        var rules = new DiffRules
        {
            OrderInsensitiveArrayPaths = DiffRules.Create(orderInsensitiveArrayPaths: ["$.a"]).OrderInsensitiveArrayPaths,
            MaxTraversalSteps = 500,
        };

        var result = JsonDiffEngine.CompareJson(array, array, rules);

        Assert.Equal(ComparisonTruncationReason.MaxTraversalSteps, result.TruncationReason);
    }

    [Fact]
    public void A_single_path_larger_than_the_byte_budget_is_never_materialized()
    {
        var name = new string('p', 500_000);
        var primary = new JsonObject { [name] = 1 };
        var shadow = new JsonObject { [name] = 2 };
        var rules = new DiffRules { MaxOutputBytes = 4_096 };
        _ = JsonDiffEngine.Compare(new JsonObject { ["a"] = 1 }, new JsonObject { ["a"] = 2 }, rules); // warm-up

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var result = JsonDiffEngine.Compare(primary, shadow, rules);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        var marker = Assert.Single(result);
        Assert.Equal(DiffKind.ComparisonTruncated, marker.Kind);
        Assert.Equal(nameof(ComparisonTruncationReason.MaxOutputBytes), marker.PrimaryValue);
        // Materializing the 500,000-char path string would allocate at least ~1 MB.
        Assert.True(allocated < 128 * 1024, $"allocated {allocated:N0} bytes");
    }

    [Fact]
    public void Small_documents_are_unchanged_and_not_truncated()
    {
        var result = JsonDiffEngine.CompareJson("""{"id":1,"total":42.75,"c":null}""", """{"id":1,"total":43,"c":""}""");

        Assert.False(result.IsTruncated);
        Assert.Equal(ComparisonTruncationReason.None, result.TruncationReason);
        Assert.Equal(
            [
                new JsonDiff("$.total", DiffKind.ValueMismatch, "42.75", "43"),
                new JsonDiff("$.c", DiffKind.NullMismatch, "null", "\"\""),
            ],
            result.Diffs);
    }

    [Fact]
    public void Speculative_pairing_does_not_consume_the_output_budget()
    {
        // [1,2] vs [3,4] unordered: no canonical matches, so both elements go through
        // speculative leftover pairing. The two real diffs cost exactly 24 bytes under the
        // documented formula (two 4-char paths + four 1-char examples, at 2 bytes per char),
        // so a 24-byte budget must admit both. Speculation is throwaway: it must restore the
        // accounting it touched (output bytes, segment lengths, path length) instead of
        // eating the real comparison's budget. Traversal steps stay charged by design.
        var rules = new DiffRules
        {
            MaxOutputBytes = 24,
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$"]),
        };

        var result = JsonDiffEngine.CompareJson("[1,2]", "[3,4]", rules);

        Assert.False(result.IsTruncated);
        Assert.Equal(
            [
                new JsonDiff("$[0]", DiffKind.ValueMismatch, "1", "3"),
                new JsonDiff("$[1]", DiffKind.ValueMismatch, "2", "4"),
            ],
            result.Diffs);
    }

    [Fact]
    public void Leftover_pairing_speculates_at_the_256_pair_cap()
    {
        // 16 x 16 = 256 leftover pairs is at the cap, so speculative fewest-diffs pairing runs:
        // k00..k14 each pair with their matching id (1 diff on .w) and k15 pairs with a00 (3 diffs).
        const int n = 16;
        var (primary, shadow) = ShiftedLeftovers(n);
        var rules = DiffRules.Create(orderInsensitiveArrayPaths: ["$"]);

        var diffs = JsonDiffEngine.CompareJson(primary, shadow, rules).Diffs;

        Assert.Equal(18, diffs.Count);
        Assert.DoesNotContain(diffs, d => d.Path == "$[0].id");
        Assert.Contains(new JsonDiff("$[0].w", DiffKind.ValueMismatch, "1", "2"), diffs);
        Assert.Contains(new JsonDiff("$[15].id", DiffKind.ValueMismatch, "\"k15\"", "\"a00\""), diffs);
        Assert.Contains(new JsonDiff("$[15].v", DiffKind.ValueMismatch, "1", "9"), diffs);
        Assert.Contains(new JsonDiff("$[15].w", DiffKind.ValueMismatch, "1", "9"), diffs);
    }

    [Fact]
    public void Leftover_pairing_falls_back_to_canonical_order_above_the_256_pair_cap()
    {
        // 17 x 17 = 289 leftover pairs exceeds the 256 cap, so speculation is skipped up front
        // and leftovers pair directly in canonical order: k00 pairs with a00 (3 diffs) and each
        // remaining k_i pairs with k_(i-1) (2 diffs each).
        const int n = 17;
        var (primary, shadow) = ShiftedLeftovers(n);
        var rules = DiffRules.Create(orderInsensitiveArrayPaths: ["$"]);

        var diffs = JsonDiffEngine.CompareJson(primary, shadow, rules).Diffs;

        Assert.Equal(35, diffs.Count);
        Assert.Contains(new JsonDiff("$[0].id", DiffKind.ValueMismatch, "\"k00\"", "\"a00\""), diffs);
        Assert.Contains(new JsonDiff("$[0].v", DiffKind.ValueMismatch, "1", "9"), diffs);
        Assert.Contains(new JsonDiff("$[0].w", DiffKind.ValueMismatch, "1", "9"), diffs);
        Assert.Contains(new JsonDiff("$[1].id", DiffKind.ValueMismatch, "\"k01\"", "\"k00\""), diffs);
        Assert.Contains(new JsonDiff("$[1].w", DiffKind.ValueMismatch, "1", "2"), diffs);
    }

    private static (string Primary, string Shadow) ShiftedLeftovers(int count)
    {
        var primary = "[" + string.Join(',', Enumerable.Range(0, count).Select(i => $$"""{"id":"k{{i:D2}}","v":1,"w":1}""")) + "]";
        var shadowItems = new List<string>(count) { """{"id":"a00","v":9,"w":9}""" };
        for (var i = 0; i < count - 1; i++)
        {
            shadowItems.Add($$"""{"id":"k{{i:D2}}","v":1,"w":2}""");
        }

        return (primary, "[" + string.Join(',', shadowItems) + "]");
    }

    [Fact]
    public void Leftover_pairing_charges_the_traversal_budget()
    {
        // 2,000 disjoint scalars on each side of an order-insensitive array: nothing
        // matches, so every element goes through leftover pairing. Pairing is real work
        // and must charge the traversal budget like every other loop: with a 9,000-step
        // budget the comparison must truncate DURING pairing — before a single pair is
        // compared — leaving only the truncation marker. (Canonicalization of the 4,000
        // elements costs ~8,000 steps; uncharged pairing would spend the remaining ~1,000
        // on the first ~333 pair comparisons and report those diffs before truncating.)
        // Pairing must also be linear work (a taken-set), not a List.Remove per pair:
        // removing the head shifts the whole remaining list each time, which is quadratic
        // slot moves at body-cap array sizes and was likewise uncharged.
        const int n = 2_000;
        var primary = "[" + string.Join(',', Enumerable.Range(0, n)) + "]";
        var shadow = "[" + string.Join(',', Enumerable.Range(n, n)) + "]";
        var rules = new DiffRules
        {
            MaxDiffs = int.MaxValue,
            MaxOutputBytes = int.MaxValue,
            MaxTraversalSteps = 9_000,
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$"]),
        };

        var result = JsonDiffEngine.CompareJson(primary, shadow, rules);

        Assert.True(result.IsTruncated);
        Assert.Equal(ComparisonTruncationReason.MaxTraversalSteps, result.TruncationReason);
        var marker = Assert.Single(result.Diffs);
        Assert.Equal(DiffKind.ComparisonTruncated, marker.Kind);
    }

    [Fact]
    public void A_single_unordered_mismatch_fits_a_nine_step_budget()
    {
        // Leftover pairing must not spend steps on anything beyond the work itself:
        // re-deriving the pairs' sort keys after the pairing loop (which already visits
        // leftovers in the engine's total order) re-canonicalizes every paired element
        // and eats the budget that decides this comparison.
        var rules = new DiffRules
        {
            MaxTraversalSteps = 9,
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$"]),
        };

        var result = JsonDiffEngine.CompareJson("[1]", "[2]", rules);

        Assert.False(result.IsTruncated);
        var diff = Assert.Single(result.Diffs);
        Assert.Equal(DiffKind.ValueMismatch, diff.Kind);
    }

    [Fact]
    public void Max_diffs_of_one_keeps_one_real_diff_plus_truncation_marker()
    {
        var rules = new DiffRules { MaxDiffs = 1 };

        var result = JsonDiffEngine.CompareJson(Leaves(2, 1), Leaves(2, 2), rules);

        Assert.True(result.IsTruncated);
        Assert.Equal(ComparisonTruncationReason.MaxDiffs, result.TruncationReason);
        Assert.Equal(2, result.Diffs.Count);
        Assert.Equal("$.k0", result.Diffs[0].Path);
        Assert.Equal(DiffKind.ComparisonTruncated, result.Diffs[1].Kind);
        Assert.Equal(nameof(ComparisonTruncationReason.MaxDiffs), result.Diffs[1].PrimaryValue);
    }

    [Fact]
    public void Max_output_bytes_of_one_still_emits_truncation_marker()
    {
        var rules = new DiffRules { MaxOutputBytes = 1 };

        var result = JsonDiffEngine.CompareJson("""{"a":1}""", """{"a":2}""", rules);

        Assert.True(result.IsTruncated);
        Assert.Equal(ComparisonTruncationReason.MaxOutputBytes, result.TruncationReason);
        var marker = Assert.Single(result.Diffs);
        Assert.Equal(DiffKind.ComparisonTruncated, marker.Kind);
        Assert.Equal(nameof(ComparisonTruncationReason.MaxOutputBytes), marker.PrimaryValue);
    }

    [Fact]
    public void Raw_form_tiebreak_on_canonically_tied_ignored_subtrees_charges_traversal_steps()
    {
        var noise = "[" + string.Join(',', Enumerable.Range(0, 500)) + "]";
        var doc = $$"""[{"id":1,"noise":{{noise}}},{"id":1,"noise":{{noise}}}]""";
        var rules = new DiffRules
        {
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$"]),
            IgnoredPaths = PathPattern.ParseAll(["$[*].noise"]),
            MaxTraversalSteps = 200,
        };

        var result = JsonDiffEngine.CompareJson(doc, doc, rules);

        Assert.True(result.IsTruncated);
        Assert.Equal(ComparisonTruncationReason.MaxTraversalSteps, result.TruncationReason);
    }

    [Fact]
    public void Raw_form_tiebreak_on_wide_ignored_object_bounds_work_and_allocations()
    {
        var wide = new JsonObject();
        for (var i = 0; i < 50_000; i++)
        {
            wide[$"property{i}"] = "some string value";
        }

        var primary = new JsonArray
        {
            new JsonObject { ["id"] = 1, ["noise"] = new JsonObject() },
            new JsonObject { ["id"] = 1, ["noise"] = new JsonObject() },
        };
        var shadow = new JsonArray
        {
            new JsonObject { ["id"] = 1, ["noise"] = wide },
            new JsonObject { ["id"] = 1, ["noise"] = new JsonObject() },
        };
        var rules = new DiffRules
        {
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$"]),
            IgnoredPaths = PathPattern.ParseAll(["$[*].noise"]),
            MaxTraversalSteps = 10,
        };

        // Warm-up so JIT/type initialization allocations do not affect the measurement.
        _ = JsonDiffEngine.Compare(
            new JsonArray
            {
                new JsonObject { ["id"] = 1, ["noise"] = new JsonObject { ["a"] = 1 } },
                new JsonObject { ["id"] = 1, ["noise"] = new JsonObject() },
            },
            new JsonArray
            {
                new JsonObject { ["id"] = 1, ["noise"] = new JsonObject { ["a"] = 1 } },
                new JsonObject { ["id"] = 1, ["noise"] = new JsonObject() },
            },
            rules);

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var diffs = JsonDiffEngine.Compare(primary, shadow, rules);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        var marker = Assert.Single(diffs);
        Assert.Equal(DiffKind.ComparisonTruncated, marker.Kind);
        Assert.Equal(nameof(ComparisonTruncationReason.MaxTraversalSteps), marker.PrimaryValue);

        // Copying and scheduling all 50,000 properties with encoded keys would allocate megabytes.
        Assert.True(allocated < 128 * 1024, $"allocated {allocated:N0} bytes");
    }

    [Fact]
    public void Raw_form_stops_immediately_on_wide_containers_when_one_step_remains()
    {
        var wideObject = new JsonObject();
        var wideArray = new JsonArray();
        for (var i = 0; i < 50_000; i++)
        {
            wideObject[$"property{i}"] = i;
            wideArray.Add(i);
        }

        // Warm-up.
        _ = JsonValues.RawForm(new JsonObject { ["a"] = 1 }, () => false, out _);
        _ = JsonValues.RawForm(new JsonArray { 1 }, () => false, out _);

        var objectSteps = 0;
        var objectAllocBefore = GC.GetAllocatedBytesForCurrentThread();
        var objectRaw = JsonValues.RawForm(wideObject, () => ++objectSteps <= 1, out var objectExceeded);
        var objectAllocated = GC.GetAllocatedBytesForCurrentThread() - objectAllocBefore;

        Assert.True(objectExceeded);
        Assert.Equal(string.Empty, objectRaw);
        Assert.Equal(2, objectSteps);
        Assert.True(objectAllocated < 16 * 1024, $"allocated {objectAllocated:N0} bytes");

        var arraySteps = 0;
        var arrayAllocBefore = GC.GetAllocatedBytesForCurrentThread();
        var arrayRaw = JsonValues.RawForm(wideArray, () => ++arraySteps <= 1, out var arrayExceeded);
        var arrayAllocated = GC.GetAllocatedBytesForCurrentThread() - arrayAllocBefore;

        Assert.True(arrayExceeded);
        Assert.Equal(string.Empty, arrayRaw);
        Assert.Equal(2, arraySteps);
        Assert.True(arrayAllocated < 16 * 1024, $"allocated {arrayAllocated:N0} bytes");
    }

    [Fact]
    public void Unique_unordered_elements_with_large_ignored_subtrees_do_not_trigger_raw_form()
    {
        var noise = "[" + string.Join(',', Enumerable.Range(0, 500)) + "]";
        var primary = $$"""[{"id":1,"noise":{{noise}}},{"id":2,"noise":{{noise}}}]""";
        var shadow = $$"""[{"id":2,"noise":{{noise}}},{"id":1,"noise":{{noise}}}]""";
        var rules = new DiffRules
        {
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$"]),
            IgnoredPaths = PathPattern.ParseAll(["$[*].noise"]),
            MaxTraversalSteps = 100,
        };

        var result = JsonDiffEngine.CompareJson(primary, shadow, rules);

        Assert.False(result.IsTruncated);
        Assert.True(result.IsEquivalent);
    }

    [Fact]
    public void Example_rendering_stops_at_max_value_length_instead_of_serializing_the_whole_subtree()
    {
        // A programmatically built object is fully materialized up front, so only example rendering allocates.
        var wide = new JsonObject();
        for (var i = 0; i < 50_000; i++)
        {
            wide[$"property{i}"] = "some string value";
        }

        var primary = new JsonObject { ["v"] = wide };
        var shadow = new JsonObject { ["v"] = 1 };
        _ = JsonDiffEngine.Compare(new JsonObject { ["v"] = 1 }, new JsonObject { ["v"] = 1 }); // warm-up

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var diff = Assert.Single(JsonDiffEngine.Compare(primary, shadow));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        Assert.Equal(DiffKind.TypeMismatch, diff.Kind);
        Assert.StartsWith("""{"property0":"some string value","property1":""", diff.PrimaryValue, StringComparison.Ordinal);
        Assert.EndsWith("…", diff.PrimaryValue, StringComparison.Ordinal);
        Assert.Equal(DiffRules.DefaultMaxValueLength + 1, diff.PrimaryValue!.Length);

        // Full serialization would be ~1.9 MB of text (≈3.8 MB as UTF-16) plus writer buffers.
        Assert.True(allocated < 256 * 1024, $"allocated {allocated:N0} bytes");
    }

    [Fact]
    public void Long_string_examples_are_truncated_without_encoding_the_whole_string()
    {
        var rules = new DiffRules { MaxValueLength = 10 };
        var diff = Assert.Single(JsonDiffEngine.CompareJson(
            $$"""{"v":"{{new string('a', 100_000)}}"}""", """{"v":1}""", rules).Diffs);

        Assert.Equal("\"aaaaaaaaa…", diff.PrimaryValue);
        Assert.Equal("1", diff.ShadowValue);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Budgets_must_be_positive(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DiffRules { MaxDiffs = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DiffRules { MaxOutputBytes = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DiffRules { MaxTraversalSteps = value });
    }

    [Fact]
    public void Budgets_have_safe_defaults()
    {
        Assert.Equal(1_000, DiffRules.Default.MaxDiffs);
        Assert.Equal(1024 * 1024, DiffRules.Default.MaxOutputBytes);
        Assert.Equal(2_000_000, DiffRules.Default.MaxTraversalSteps);
    }

    private static long OutputBytes(IEnumerable<JsonDiff> diffs) =>
        diffs.Sum(d => 2L * (d.Path.Length + (d.PrimaryValue?.Length ?? 0) + (d.ShadowValue?.Length ?? 0)));

    private static string Leaves(int count, int value) =>
        "{" + string.Join(",", Enumerable.Range(0, count).Select(i => $"\"k{i}\":{value}")) + "}";

    private static (string Primary, string Shadow) LongPrefixDocuments(int prefixLength, int levels, int leaves)
    {
        string Build(int value)
        {
            var builder = new StringBuilder();
            for (var level = 0; level < levels; level++)
            {
                builder.Append('"').Append((char)('a' + level), prefixLength).Append("\":{");
            }

            builder.Insert(0, '{');
            builder.Append(string.Join(",", Enumerable.Range(0, leaves).Select(i => $"\"k{i}\":{value}")));
            builder.Append('}', levels + 1);
            return builder.ToString();
        }

        return (Build(1), Build(2));
    }
}
