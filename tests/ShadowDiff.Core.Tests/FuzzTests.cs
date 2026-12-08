using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ShadowDiff.Core.Diffing;
using ShadowDiff.Core.Paths;
using static ShadowDiff.Core.Tests.TestJson;

namespace ShadowDiff.Core.Tests;

/// <summary>
/// Seeded property tests for the diff engine (Round 4, angle a). Every case derives from a fixed seed plus the case
/// index, so a failure is reproducible from the reported seed. Each property collects all failing cases and reports
/// the smallest failing input (by text length) to make the counterexample easy to read.
/// </summary>
public class FuzzTests
{
    private const int Cases = 300;
    private const decimal Tolerance = 0.001m;

    private static readonly DiffRules ToleranceRules = new() { NumericTolerance = Tolerance };

    // ---------------------------------------------------------------- 1. self-comparison

    [Fact]
    public void Self_comparison_is_always_empty() =>
        ForAll(Cases, seed: 1001, r =>
        {
            var doc = Gen.Document(r, depth: 4);
            var text = Gen.Render(doc, new Random(r.Next()));
            var otherSpelling = Gen.Render(doc, new Random(r.Next())); // same values, different escapes/number forms
            return (Input: $"{text}\n{otherSpelling}", Check: () =>
            {
                foreach (var rules in new[] { DiffRules.Default, ToleranceRules })
                {
                    var same = Diff(text, text, rules);
                    if (same.Count != 0) return $"Diff(doc, doc) under tolerance {rules.NumericTolerance}: {Show(same)}";
                    var respelled = Diff(text, otherSpelling, rules);
                    if (respelled.Count != 0) return $"Diff(doc, respelled doc) under tolerance {rules.NumericTolerance}: {Show(respelled)}";
                }

                return null;
            });
        });

    // ---------------------------------------------------------------- 2. determinism

    [Fact]
    public void Diffing_the_same_inputs_twice_gives_identical_diffs() =>
        ForAll(Cases, seed: 2002, r =>
        {
            var a = Gen.Document(r, depth: 4);
            var b = r.Next(2) == 0 ? Gen.MutateLeaves(a, r, r.Next(1, 4)) : Gen.Document(r, depth: 4);
            var textA = Gen.Render(a, new Random(r.Next()));
            var textB = Gen.Render(b, new Random(r.Next()));
            var rules = r.Next(3) switch
            {
                0 => DiffRules.Default,
                1 => ToleranceRules,
                _ => DiffRules.Create(orderInsensitiveArrayPaths: ["$", "$[*]", "$.*"], numericTolerance: r.Next(2) * Tolerance),
            };
            return (Input: $"{textA}\n{textB}", Check: () =>
            {
                var first = Diff(textA, textB, rules);
                var second = Diff(textA, textB, rules);
                if (!first.SequenceEqual(second)) return $"Diff differs between runs:\n{Show(first)}\nvs\n{Show(second)}";

                var viaText1 = JsonDiffEngine.CompareJson(textA, textB, rules);
                var viaText2 = JsonDiffEngine.CompareJson(textA, textB, rules);
                if (!viaText1.Diffs.SequenceEqual(viaText2.Diffs) || viaText1.TruncationReason != viaText2.TruncationReason)
                {
                    return "CompareJson differs between runs";
                }

                return viaText1.Diffs.SequenceEqual(first) ? null : $"CompareJson and Compare disagree:\n{Show(viaText1.Diffs)}\nvs\n{Show(first)}";
            });
        });

    // ---------------------------------------------------------------- 3. canonical consistency

    [Fact]
    public void Equal_numbers_in_different_spellings_never_diff_in_either_order() =>
        ForAll(Cases, seed: 3003, r =>
        {
            var value = Gen.RandomNumber(r);
            var x = Gen.RenderNumber(value, r);
            var y = Gen.RenderNumber(value, r);
            return (Input: $"{x}\n{y}", Check: () =>
            {
                var cx = JsonNumber.Parse(x).ToCanonicalString();
                var cy = JsonNumber.Parse(y).ToCanonicalString();
                if (!string.Equals(cx, cy, StringComparison.Ordinal)) return $"canonical forms differ: {cx} vs {cy}";

                foreach (var (p, s) in ValueOnlyDocs(x, y))
                {
                    foreach (var rules in new[] { DiffRules.Default, ToleranceRules })
                    {
                        var ab = Diff(p, s, rules);
                        var ba = Diff(s, p, rules);
                        if (ab.Count != 0 || ba.Count != 0)
                        {
                            return $"{p} vs {s} (tolerance {rules.NumericTolerance}): a→b {Show(ab)}; b→a {Show(ba)}";
                        }
                    }
                }

                return null;
            });
        });

    [Fact]
    public void Number_equality_verdict_is_symmetric_and_matches_the_canonical_form() =>
        ForAll(Cases, seed: 3004, r =>
        {
            // A small pool of values makes equal and unequal pairs both common.
            var pool = Enumerable.Range(0, 4).Select(_ => Gen.RandomNumber(r)).ToArray();
            var x = Gen.RenderNumber(pool[r.Next(pool.Length)], r);
            var y = Gen.RenderNumber(r.Next(4) == 0 ? Gen.Near(pool[0], r) : pool[r.Next(pool.Length)], r);
            return (Input: $"{x}\n{y}", Check: () =>
            {
                var canonicalEqual = string.Equals(
                    JsonNumber.Parse(x).ToCanonicalString(), JsonNumber.Parse(y).ToCanonicalString(), StringComparison.Ordinal);
                var parsedEqual = JsonNumber.Parse(x).Equals(JsonNumber.Parse(y));
                if (canonicalEqual != parsedEqual) return $"canonical equality {canonicalEqual} but parsed equality {parsedEqual}";

                foreach (var (p, s) in ValueOnlyDocs(x, y))
                {
                    foreach (var rules in new[] { DiffRules.Default, ToleranceRules })
                    {
                        var ab = Diff(p, s, rules).Count == 0;
                        var ba = Diff(s, p, rules).Count == 0;
                        if (ab != ba) return $"{p} vs {s} (tolerance {rules.NumericTolerance}): a→b empty={ab}, b→a empty={ba}";
                        if (rules.NumericTolerance == 0m && ab != parsedEqual)
                        {
                            return $"{p} vs {s}: diff empty={ab} but numbers parse equal={parsedEqual}";
                        }

                        if (rules.NumericTolerance > 0m && parsedEqual && !ab) return $"{p} vs {s}: equal numbers differ under tolerance";
                    }
                }

                return null;
            });
        });

    // ---------------------------------------------------------------- 4. permutation invariance

    [Fact]
    public void Permuting_an_order_insensitive_array_of_scalars_keeps_the_diff_count() =>
        PermutationProperty(seed: 4004, element: r => Gen.Scalar(r, smallPool: true));

    [Fact]
    public void Permuting_an_order_insensitive_array_of_containers_keeps_the_diff_count() =>
        PermutationProperty(seed: 4005, element: r => r.Next(4) == 0 ? Gen.Scalar(r, smallPool: true) : Gen.SmallContainer(r));

    private static void PermutationProperty(int seed, Func<Random, Gen.Node> element) =>
        ForAll(Cases, seed, r =>
        {
            var primary = Enumerable.Range(0, r.Next(0, 7)).Select(_ => element(r)).ToList();
            var shadow = primary.Select(e => r.Next(3) == 0 ? (r.Next(2) == 0 ? element(r) : Gen.MutateLeaves(e, r, 1)) : e).ToList();
            if (r.Next(4) == 0) shadow.Add(element(r));
            if (r.Next(4) == 0 && shadow.Count > 0) shadow.RemoveAt(r.Next(shadow.Count));

            var style = new Random(r.Next());
            var primaryText = "[" + string.Join(',', primary.Select(e => Gen.Render(e, style))) + "]";
            var shadowItems = shadow.Select(e => Gen.Render(e, style)).ToArray();
            var shadowText = "[" + string.Join(',', shadowItems) + "]";
            var permutations = Enumerable.Range(0, 6).Select(_ => "[" + string.Join(',', Gen.Shuffle(shadowItems, r)) + "]").ToArray();
            var selfPermutation = "[" + string.Join(',', Gen.Shuffle(primary.Select(e => Gen.Render(e, style)).ToArray(), r)) + "]";

            return (Input: $"{primaryText}\n{shadowText}", Check: () =>
            {
                var rules = Unordered("$");
                if (Diff(primaryText, selfPermutation, rules) is { Count: > 0 } self)
                {
                    return $"permutation of primary itself diffs against {selfPermutation}: {Show(self)}";
                }

                var expected = Diff(primaryText, shadowText, rules).Count;
                foreach (var permuted in permutations)
                {
                    var actual = Diff(primaryText, permuted, rules);
                    if (actual.Count != expected)
                    {
                        return $"unpermuted shadow gives {expected} diffs, permuted shadow {permuted} gives {actual.Count}: {Show(actual)}";
                    }
                }

                return null;
            });
        });

    [Fact]
    public void Permuting_an_order_insensitive_array_keeps_the_diff_count_under_tolerance() =>
        ForAll(Cases, 4006, r =>
        {
            // Elements are pairs of small ints and the tolerance is 1, so most elements are
            // within tolerance of several others: maximum matchings are plentiful and their
            // tie-breaking decides the leftover report. The count must still be a function
            // of the two multisets alone (the zero-tolerance properties above cannot see
            // this — canonical seeding settles them before the search starts). Numbers are
            // sometimes spelled with a trailing .0: canonically tied spellings (1 vs 1.0)
            // must also be consumed in raw-text order, never input order.
            string Num() => r.Next(3) == 0 ? $"{r.Next(0, 5)}.0" : $"{r.Next(0, 5)}";
            string Pair() => $"[{Num()},{Num()}]";
            var primary = Enumerable.Range(0, r.Next(0, 7)).Select(_ => Pair()).ToList();
            var shadow = primary.Select(p => r.Next(3) == 0 ? Pair() : p).ToList();
            if (r.Next(4) == 0) shadow.Add(Pair());
            if (r.Next(4) == 0 && shadow.Count > 0) shadow.RemoveAt(r.Next(shadow.Count));

            var primaryText = "[" + string.Join(',', primary) + "]";
            var shadowText = "[" + string.Join(',', shadow) + "]";
            var permutations = Enumerable.Range(0, 6)
                .Select(_ => "[" + string.Join(',', Gen.Shuffle(shadow.ToArray(), r)) + "]").ToArray();
            var selfPermutation = "[" + string.Join(',', Gen.Shuffle(primary.ToArray(), r)) + "]";

            return (Input: $"{primaryText}\n{shadowText}", Check: () =>
            {
                var rules = DiffRules.Create(orderInsensitiveArrayPaths: ["$"], numericTolerance: 1m);
                if (Diff(primaryText, selfPermutation, rules) is { Count: > 0 } self)
                {
                    return $"permutation of primary itself diffs against {selfPermutation}: {Show(self)}";
                }

                var expected = Diff(primaryText, shadowText, rules).Count;
                foreach (var permuted in permutations)
                {
                    var actual = Diff(primaryText, permuted, rules);
                    if (actual.Count != expected)
                    {
                        return $"unpermuted shadow gives {expected} diffs, permuted shadow {permuted} gives {actual.Count}: {Show(actual)}";
                    }
                }

                // Permuting the PRIMARY must not change the count either: tied primary
                // elements are seeded in raw-text order, so the leftover multiset — and
                // with it the report — is a function of the two multisets alone.
                foreach (var permutedPrimary in Enumerable.Range(0, 3)
                    .Select(_ => "[" + string.Join(',', Gen.Shuffle(primary.ToArray(), r)) + "]"))
                {
                    var actual = Diff(permutedPrimary, shadowText, rules);
                    if (actual.Count != expected)
                    {
                        return $"unpermuted primary gives {expected} diffs, permuted primary {permutedPrimary} gives {actual.Count}: {Show(actual)}";
                    }
                }

                return null;
            });
        });

    // ---------------------------------------------------------------- 5. robustness

    [Theory]
    [InlineData(65)]
    [InlineData(200)]
    [InlineData(1000)]
    public void Deeply_nested_documents_only_fail_in_documented_ways(int depth)
    {
        foreach (var shape in new[] { "array", "object", "mixed" })
        {
            var text = Nested(depth, shape, leaf: "1");
            var changed = Nested(depth, shape, leaf: "2");
            var deepRules = new DiffRules { MaxDepth = depth + 8 };

            // Text API: nesting beyond MaxDepth is a parse error, never an exception.
            var tooDeep = NoUnexpectedException(() => JsonDiffEngine.CompareJson(text, changed));
            Assert.NotNull(tooDeep);
            Assert.False(tooDeep.Compared);

            var self = NoUnexpectedException(() => JsonDiffEngine.CompareJson(text, text, deepRules));
            Assert.NotNull(self);
            Assert.True(self.IsEquivalent);

            var leafChange = NoUnexpectedException(() => JsonDiffEngine.CompareJson(text, changed, deepRules));
            Assert.NotNull(leafChange);
            Assert.True(leafChange.Compared);
            Assert.Single(leafChange.Diffs);

            // Node API: a tree deeper than MaxDepth may throw JsonDiffDepthExceededException, nothing else.
            var deepNode = NestedNode(depth, shape, 1);
            var otherNode = NestedNode(depth, shape, 2);
            NoUnexpectedException(() => JsonDiffEngine.Compare(deepNode, otherNode), allowDepthExceeded: true);
            NoUnexpectedException(() => JsonDiffEngine.Compare(deepNode, deepNode), allowDepthExceeded: true);
            Assert.Single(NoUnexpectedException(() => JsonDiffEngine.Compare(deepNode, otherNode, deepRules))!);

            // A root type mismatch renders the deep side as an example; display has its own depth limit.
            var mismatch = NoUnexpectedException(() => JsonDiffEngine.Compare(deepNode, JsonValue.Create("x")));
            Assert.Equal(DiffKind.TypeMismatch, Assert.Single(mismatch!).Kind);

            // Order-insensitive near the root: canonicalization recurses through the whole remaining tree.
            NoUnexpectedException(() => JsonDiffEngine.CompareJson(text, changed, DiffRules.Create(orderInsensitiveArrayPaths: ["$", "$[*]"])));
            var unorderedDeep = new DiffRules { MaxDepth = depth + 8, OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$", "$[*]", "$[*][*]"]) };
            NoUnexpectedException(() => JsonDiffEngine.CompareJson(text, changed, unorderedDeep));
        }
    }

