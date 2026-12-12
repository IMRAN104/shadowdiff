using ShadowDiff.Core.Diffing;
using ShadowDiff.Core.Paths;
using static ShadowDiff.Core.Tests.TestJson;

namespace ShadowDiff.Core.Tests;

public class ArrayTests
{
    private const string Users = """[{"id":1,"name":"Ann"},{"id":2,"name":"Bob"},{"id":3,"name":"Cy"}]""";
    private const string ReversedUsers = """[{"id":3,"name":"Cy"},{"id":2,"name":"Bob"},{"id":1,"name":"Ann"}]""";

    [Fact]
    public void Ordered_arrays_report_reordering_as_per_index_diffs()
    {
        var diffs = Diff(Users, ReversedUsers);
        Assert.Equal(["$[0].id", "$[0].name", "$[2].id", "$[2].name"], diffs.Select(d => d.Path));
        Assert.All(diffs, d => Assert.Equal(DiffKind.ValueMismatch, d.Kind));
    }

    [Fact]
    public void Order_insensitive_arrays_ignore_reordering() =>
        Assert.Empty(Diff(Users, ReversedUsers, Unordered("$")));

    [Fact]
    public void Order_insensitive_matching_ignores_key_order_and_number_format() =>
        Assert.Empty(Diff(
            """{"xs":[{"a":1.0,"b":"x"},{"a":2,"b":"y"}]}""",
            """{"xs":[{"b":"y","a":2.00},{"b":"x","a":1}]}""",
            Unordered("$.xs")));

    [Fact]
    public void Order_insensitive_pattern_only_applies_to_the_matching_array()
    {
        var rules = Unordered("$.a");
        Assert.Empty(Diff("""{"a":[1,2]}""", """{"a":[2,1]}""", rules));
        Assert.Equal(
            [
                new JsonDiff("$.b[0]", DiffKind.ValueMismatch, "1", "2"),
                new JsonDiff("$.b[1]", DiffKind.ValueMismatch, "2", "1"),
            ],
            Diff("""{"b":[1,2]}""", """{"b":[2,1]}""", rules));
        Assert.Equal(
            [
                new JsonDiff("$.a[0][0]", DiffKind.ValueMismatch, "1", "2"),
                new JsonDiff("$.a[0][1]", DiffKind.ValueMismatch, "2", "1"),
            ],
            Diff("""{"a":[[1,2]]}""", """{"a":[[2,1]]}""", rules));
    }

    [Fact]
    public void Order_insensitive_pattern_supports_wildcards() =>
        Assert.Empty(Diff(
            """{"orders":[{"tags":["a","b"]},{"tags":["c","d"]}]}""",
            """{"orders":[{"tags":["b","a"]},{"tags":["d","c"]}]}""",
            Unordered("$.orders[*].tags")));

    [Fact]
    public void Nested_order_insensitive_arrays_match_inside_order_insensitive_parent() =>
        Assert.Empty(Diff(
            """[{"id":1,"tags":["x","y"]},{"id":2,"tags":["z"]}]""",
            """[{"id":2,"tags":["z"]},{"id":1,"tags":["y","x"]}]""",
            Unordered("$", "$[*].tags")));

    [Fact]
    public void Order_insensitive_duplicates_are_counted_as_a_multiset()
    {
        Assert.Empty(Diff("[1,1,2]", "[1,2,1]", Unordered("$")));

        // Same length, different multiplicities: the unmatched pair is compared structurally.
        Assert.Equal(new JsonDiff("$[1]", DiffKind.ValueMismatch, "1", "2"), Single("[1,1,2]", "[1,2,2]", Unordered("$")));
    }

    [Fact]
    public void Order_insensitive_changed_element_is_reported_precisely()
    {
        var shadow = ReversedUsers.Replace("\"Bob\"", "\"Rob\"");
        Assert.Equal(
            new JsonDiff("$[1].name", DiffKind.ValueMismatch, "\"Bob\"", "\"Rob\""),
            Single(Users, shadow, Unordered("$")));
    }

    [Fact]
    public void Order_insensitive_length_mismatch_reports_length_and_missing_element()
    {
        var diffs = Diff("""["a","b","c"]""", """["c","a"]""", Unordered("$"));
        Assert.Equal(
            [
                new JsonDiff("$", DiffKind.ArrayLengthMismatch, "3", "2"),
                new JsonDiff("$[1]", DiffKind.MissingInShadow, "\"b\"", null),
            ],
            diffs);
    }

    [Fact]
    public void Order_insensitive_extra_elements_are_reported_at_shadow_index() =>
        Assert.Equal(
            [
                new JsonDiff("$", DiffKind.ArrayLengthMismatch, "1", "3"),
                new JsonDiff("$[0]", DiffKind.ExtraInShadow, null, "2"),
                new JsonDiff("$[2]", DiffKind.ExtraInShadow, null, "3"),
            ],
            Diff("[1]", "[2,1,3]", Unordered("$")));

    [Fact]
    public void Order_insensitive_matching_respects_ignored_paths_inside_elements() =>
        Assert.Empty(Diff(
            """[{"id":1,"etag":"a"},{"id":2,"etag":"b"}]""",
            """[{"id":2,"etag":"x"},{"id":1,"etag":"y"}]""",
            DiffRules.Create(ignoredPaths: ["$[*].etag"], orderInsensitiveArrayPaths: ["$"])));

    [Fact]
    public void Order_insensitive_pairing_applies_numeric_tolerance()
    {
        var rules = DiffRules.Create(orderInsensitiveArrayPaths: ["$"], numericTolerance: 0.01m);
        Assert.Empty(Diff("[10.00, 20.00]", "[20.00, 10.005]", rules));
    }

    [Fact]
    public void Order_insensitive_distinguishes_strings_from_numbers() =>
        // Paired diffs are emitted in the engine's total order of the primary element
        // (canonical form first): the string "2" sorts before the number 1, so $[1]'s
        // diff precedes $[0]'s. The set of diffs is the point of this test.
        Assert.Equal(
            [
                new JsonDiff("$[1]", DiffKind.TypeMismatch, "\"2\"", "2"),
                new JsonDiff("$[0]", DiffKind.TypeMismatch, "1", "\"1\""),
            ],
            Diff("""[1,"2"]""", """["1",2]""", Unordered("$")));

    [Fact]
    public void Empty_arrays_are_equal_in_both_modes()
    {
        Assert.Empty(Diff("[]", "[]"));
        Assert.Empty(Diff("[]", "[]", Unordered("$")));
    }

    [Fact]
    public void Shadow_longer_than_primary_reports_length_only_for_ordered_arrays() =>
        Assert.Equal(new JsonDiff("$.xs", DiffKind.ArrayLengthMismatch, "1", "3"), Single("""{"xs":[1]}""", """{"xs":[1,2,3]}"""));

    [Theory]
    [InlineData("[1, 2]", "[2.05, 1.05]")]
    [InlineData("[2, 1]", "[1.05, 2.05]")]
    [InlineData("[2.05, 1.05]", "[1, 2]")]
    [InlineData("[1.05, 2.05]", "[2, 1]")]
    public void Order_insensitive_tolerance_matching_is_order_independent(string primary, string shadow) =>
        Assert.Empty(Diff(primary, shadow, DiffRules.Create(orderInsensitiveArrayPaths: ["$"], numericTolerance: 0.1m)));

    [Fact]
    public void Order_insensitive_tolerance_matching_reports_the_same_diffs_for_a_permuted_shadow()
    {
        // [1,1] is within tolerance 1 of BOTH shadow elements, so two maximum matchings
        // exist and they leave different leftovers: pairing [1,1] with [2,2] leaves
        // [3,4] vs [0,0] (2 diffs); pairing it with [0,0] leaves [3,4] vs [2,2] (1 diff).
        // The matching must be chosen from the two multisets alone (canonical order), never
        // from the shadow's element order — a permutation must not change the report.
        var rules = DiffRules.Create(orderInsensitiveArrayPaths: ["$"], numericTolerance: 1m);

        var forward = Diff("[[1,1],[3,4]]", "[[0,0],[2,2]]", rules);
        var reversed = Diff("[[1,1],[3,4]]", "[[2,2],[0,0]]", rules);

        var expected = new JsonDiff("$[1][1]", DiffKind.ValueMismatch, "4", "2");
        Assert.Equal(expected, Assert.Single(forward));
        Assert.Equal(expected, Assert.Single(reversed));
    }

    [Fact]
    public void Exact_seeding_consumes_canonically_tied_shadow_elements_in_raw_text_order()
    {
        // 1 and 1.0 are canonically identical, so exact seeding can consume either. Which
        // one it takes decides the leftover's spelling — and under a tight output budget
        // the spelling decides whether the leftover diff fits at all. Seeding must consume
        // tied elements in raw-text order (a function of the multiset), never input order:
        // both shadow orders must produce the identical report.
        var rules = new DiffRules
        {
            MaxOutputBytes = 16,
            NumericTolerance = 1m,
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$.a"]),
        };

        var forward = JsonDiffEngine.CompareJson("""{"a":[1,3],"b":0}""", """{"a":[1,1.0],"b":3}""", rules);
        var reversed = JsonDiffEngine.CompareJson("""{"a":[1,3],"b":0}""", """{"a":[1.0,1],"b":3}""", rules);

        Assert.Equal(forward.Diffs, reversed.Diffs);

        // Raw-order consumption takes "1" in both orders, leaving "1.0" — whose example
        // does not fit the 16-byte budget alongside its path — so both orders report the
        // truncation marker alone. (Before the fix, the reversed order left "1" instead
        // and reported the $.a[1] mismatch as well.)
        var marker = Assert.Single(forward.Diffs);
        Assert.Equal(DiffKind.ComparisonTruncated, marker.Kind);
    }

    [Fact]
    public void Exact_seeding_processes_canonically_tied_primary_elements_in_raw_text_order()
    {
        // The mirror image of the shadow-side rule: with one shadow "1" and primary
        // [1, 1.0], input-order seeding lets whichever spelling comes first consume the
        // match, so permuting the PRIMARY changes the leftover — and, under a tight output
        // budget, the report. Seeding must process tied primary elements in raw-text
        // order too, leaving "1.0" in both orders. (The leftover's PATH follows its
        // position in the primary, which legitimately differs under permutation; the
        // kinds, examples and count must not.)
        var rules = new DiffRules
        {
            MaxOutputBytes = 24,
            NumericTolerance = 1m,
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$.a"]),
        };

        var forward = JsonDiffEngine.CompareJson("""{"a":[1,1.0],"b":0}""", """{"a":[1,3],"b":3}""", rules);
        var reversed = JsonDiffEngine.CompareJson("""{"a":[1.0,1],"b":0}""", """{"a":[1,3],"b":3}""", rules);

        Assert.Equal(
            forward.Diffs.Select(d => (d.Kind, d.PrimaryValue, d.ShadowValue)),
            reversed.Diffs.Select(d => (d.Kind, d.PrimaryValue, d.ShadowValue)));
        Assert.Equal(2, forward.Diffs.Count); // the $.a mismatch and the truncation marker
    }

    [Fact]
    public void Canonically_tied_elements_stay_distinguishable_by_raw_spelling_at_any_depth()
    {
        // The raw-form tiebreak must not give up at depth: a depth cap that truncates the
        // raw key makes elements differing only below the cap (1 vs 1.0 wrapped in 129
        // arrays) tie again, and seeding falls back to index order — the report flips
        // with the primary's element order. (MaxDepth is raised so the documents parse.)
        static string Wrap(string inner, int depth)
        {
            var s = inner;
            for (var i = 0; i < depth; i++)
            {
                s = "[" + s + "]";
            }

            return s;
        }

        var rules = new DiffRules
        {
            MaxDepth = 160,
            MaxOutputBytes = 786,
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$"]),
        };
        var shadow = "[" + Wrap("1", 129) + "," + Wrap("3", 129) + "]";

        var forward = JsonDiffEngine.CompareJson("[" + Wrap("1", 129) + "," + Wrap("1.0", 129) + "]", shadow, rules);
        var reversed = JsonDiffEngine.CompareJson("[" + Wrap("1.0", 129) + "," + Wrap("1", 129) + "]", shadow, rules);

        Assert.Equal(
            forward.Diffs.Select(d => (d.Kind, d.PrimaryValue, d.ShadowValue)),
            reversed.Diffs.Select(d => (d.Kind, d.PrimaryValue, d.ShadowValue)));
        var diff = Assert.Single(forward.Diffs);
        Assert.Equal(DiffKind.ValueMismatch, diff.Kind);
    }

    [Fact]
    public void Paired_leftovers_are_emitted_in_canonical_order_not_primary_index_order()
    {
        // Paired mismatches emitted in primary index order make the report depend on the
        // primary's element order under a tight output budget: the expensive pair
        // (12345 vs 7) eats the budget when it happens to come first. Emission follows
        // the engine's total order, so both orders report the cheap mismatch and the
        // marker. (Paths follow the primary positions and legitimately differ.)
        var rules = new DiffRules
        {
            MaxOutputBytes = 16,
            NumericTolerance = 1m,
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$.a"]),
        };

        var forward = JsonDiffEngine.CompareJson("""{"a":[1,12345]}""", """{"a":[5,7]}""", rules);
        var reversed = JsonDiffEngine.CompareJson("""{"a":[12345,1]}""", """{"a":[5,7]}""", rules);

        Assert.Equal(
            forward.Diffs.Select(d => (d.Kind, d.PrimaryValue, d.ShadowValue)),
            reversed.Diffs.Select(d => (d.Kind, d.PrimaryValue, d.ShadowValue)));
        Assert.Equal(2, forward.Diffs.Count); // the 1-vs-5 mismatch and the truncation marker
    }

    [Fact]
    public void Extra_leftovers_are_emitted_in_canonical_order_not_shadow_index_order()
    {
        // Under a tight output budget, emitting extras in shadow index order makes the
        // report depend on the shadow's element order: the expensive example ("12345")
        // eats the budget when it happens to come first. Emission follows the engine's
        // total order (canonical, raw, index), so both orders report the same diffs.
        var rules = new DiffRules
        {
            MaxOutputBytes = 24,
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$.a"]),
        };

        var forward = JsonDiffEngine.CompareJson("""{"a":[]}""", """{"a":[1,12345]}""", rules);
        var reversed = JsonDiffEngine.CompareJson("""{"a":[]}""", """{"a":[12345,1]}""", rules);

        Assert.Equal(
            forward.Diffs.Select(d => (d.Kind, d.ShadowValue)),
            reversed.Diffs.Select(d => (d.Kind, d.ShadowValue)));
        Assert.Equal(
            [
                (DiffKind.ArrayLengthMismatch, "2"),
                (DiffKind.ExtraInShadow, "1"),
                (DiffKind.ComparisonTruncated, (string?)null),
            ],
            forward.Diffs.Select(d => (d.Kind, d.ShadowValue)));
    }

    [Theory]
    [InlineData("[1, 2]", "[2.5, 1.05]")]
    [InlineData("[1, 2]", "[1.05, 2.5]")]
    [InlineData("[2, 1]", "[2.5, 1.05]")]
    [InlineData("[2, 1]", "[1.05, 2.5]")]
    public void Order_insensitive_partial_tolerance_match_reports_one_value_mismatch(string primary, string shadow)
    {
        var diff = Single(primary, shadow, DiffRules.Create(orderInsensitiveArrayPaths: ["$"], numericTolerance: 0.1m));
        Assert.Equal(DiffKind.ValueMismatch, diff.Kind);
        Assert.Equal("2", diff.PrimaryValue);
        Assert.Equal("2.5", diff.ShadowValue);
    }

    [Fact]
    public void Order_insensitive_tolerance_matching_is_permutation_invariant_with_duplicates()
    {
        // Only perfect matching: 1.1-1.15, 1.0-1.05, 1.0-0.95, 2-2.05. First-fit fails for some orders.
        var rules = DiffRules.Create(orderInsensitiveArrayPaths: ["$"], numericTolerance: 0.1m);
        foreach (var p in Permutations(["1.1", "1.0", "1.0", "2"]))
        {
            foreach (var s in Permutations(["1.05", "1.15", "0.95", "2.05"]))
            {
                var primary = "[" + string.Join(",", p) + "]";
                var shadow = "[" + string.Join(",", s) + "]";
                Assert.True(Diff(primary, shadow, rules).Count == 0, $"{primary} vs {shadow}");
            }
        }
    }

    [Theory]
    [InlineData(
        """[{"id":1,"price":10.0,"tags":["a","b"]},{"id":2,"price":20.0,"tags":["c"]}]""",
        """[{"id":2,"price":20.04,"tags":["c"]},{"id":1,"price":10.03,"tags":["b","a"]}]""")]
    [InlineData(
        """[{"id":2,"price":20.0,"tags":["c"]},{"id":1,"price":10.0,"tags":["a","b"]}]""",
        """[{"id":1,"price":10.03,"tags":["b","a"]},{"id":2,"price":20.04,"tags":["c"]}]""")]
    public void Order_insensitive_objects_match_by_tolerance_on_numeric_field(string primary, string shadow) =>
        Assert.Empty(Diff(primary, shadow, DiffRules.Create(
            orderInsensitiveArrayPaths: ["$", "$[*].tags"], numericTolerance: 0.05m)));

    [Fact]
    public void Nested_order_insensitive_arrays_match_at_both_levels() =>
        Assert.Empty(Diff("[[1,2],[3]]", "[[3],[2,1]]",
            DiffRules.Create(orderInsensitiveArrayPaths: ["$", "$[*]"])));

    [Fact]
    public void Nested_order_insensitive_array_mismatch_and_ignored_shadow_properties_behave_consistently()
    {
        // Exercises stopOnFirstFailure at tolerance 0, ignored elements inside unordered arrays,
        // and shadow-only properties inside tolerant unordered object matching.
        var nestedMismatch = Diff(
            "[[1,2],[3,4]]",
            "[[1,9],[3,4]]",
            DiffRules.Create(orderInsensitiveArrayPaths: ["$", "$[*]"], numericTolerance: 0.1m));
        Assert.Equal(new JsonDiff("$[0][1]", DiffKind.ValueMismatch, "2", "9"), Assert.Single(nestedMismatch));

        var shadowIgnored = Diff(
            """[{"v":1.0},{"v":2.0}]""",
            """[{"v":2.05,"noise":"x"},{"v":1.05,"noise":"y"}]""",
            DiffRules.Create(
                ignoredPaths: ["$[*].noise"],
                orderInsensitiveArrayPaths: ["$"],
                numericTolerance: 0.1m));
        Assert.Empty(shadowIgnored);

        var shadowExtraUnignored = Diff(
            """[{"v":1.0}]""",
            """[{"v":1.05,"extra":1}]""",
            DiffRules.Create(orderInsensitiveArrayPaths: ["$"], numericTolerance: 0.1m));
        Assert.Equal(new JsonDiff("$[0].extra", DiffKind.ExtraInShadow, null, "1"), Assert.Single(shadowExtraUnignored));

        var ignoredElement = Diff(
            "[1,2]",
            "[9,8]",
            DiffRules.Create(ignoredPaths: ["$[*]"], orderInsensitiveArrayPaths: ["$"]));
        Assert.Empty(ignoredElement);
    }

    [Fact]
    public void Order_insensitive_tolerance_matching_charges_every_candidate_examination()
    {
        // primary[i] = 10i+3 is within tolerance of shadow[j] = -10j iff i + j <= n - 2: distinct canonical forms, no
        // exact seeds, no perfect matching. Augmenting-path searches examine ~n^3/6 candidates (mostly visited skips)
        // but compare only ~n^2/2 pairs, so the step budget must count every examination.
        const int n = 40;
        var primary = "[" + string.Join(",", Enumerable.Range(0, n).Select(i => 10 * i + 3)) + "]";
        var shadow = "[" + string.Join(",", Enumerable.Range(0, n).Select(j => -10 * j)) + "]";
        var rules = new DiffRules
        {
            OrderInsensitiveArrayPaths = ShadowDiff.Core.Paths.PathPattern.ParseAll(["$"]),
            NumericTolerance = 10m * (n - 2) + 3,
            MaxTraversalSteps = 5_000,
        };

        var result = JsonDiffEngine.CompareJson(primary, shadow, rules);

        Assert.True(result.IsTruncated);
        Assert.Equal(ComparisonTruncationReason.MaxTraversalSteps, result.TruncationReason);
    }

    private static IEnumerable<string[]> Permutations(string[] items)
    {
        if (items.Length <= 1)
        {
            yield return items;
            yield break;
        }

        for (var i = 0; i < items.Length; i++)
        {
            var rest = items.Where((_, k) => k != i).ToArray();
            foreach (var tail in Permutations(rest))
            {
                yield return [items[i], .. tail];
            }
        }
    }
}
