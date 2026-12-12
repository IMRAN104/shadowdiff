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
/// Seeded property tests for the diff engine. Every case derives from a fixed seed plus the case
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
            }
            );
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
            }
            );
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
            }
            );
        });

    [Fact]
    public void Number_equality_verdict_is_symmetric_and_matches_the_canonical_form() =>
        ForAll(Cases, seed: 3004, r =>
        {
            // A small pool of values makes equal and unequal pairs both common.
            var pool = Enumerable.Range(0, 4).Select(_ => Gen.RandomNumber(r)).ToArray();
            var nx = pool[r.Next(pool.Length)];
            var ny = r.Next(4) == 0 ? Gen.Near(pool[0], r) : pool[r.Next(pool.Length)];
            var x = Gen.RenderNumber(nx, r);
            var y = Gen.RenderNumber(ny, r);
            var modelEqual = ModelEqual(nx, ny);
            return (Input: $"{x}\n{y}", Check: () =>
            {
                var canonicalEqual = string.Equals(
                    JsonNumber.Parse(x).ToCanonicalString(), JsonNumber.Parse(y).ToCanonicalString(), StringComparison.Ordinal);
                var parsedEqual = JsonNumber.Parse(x).Equals(JsonNumber.Parse(y));
                if (parsedEqual != modelEqual) return $"model equality {modelEqual} but parsed equality {parsedEqual}";
                if (canonicalEqual != modelEqual) return $"model equality {modelEqual} but canonical equality {canonicalEqual}";

                foreach (var (p, s) in ValueOnlyDocs(x, y))
                {
                    foreach (var rules in new[] { DiffRules.Default, ToleranceRules })
                    {
                        var ab = Diff(p, s, rules).Count == 0;
                        var ba = Diff(s, p, rules).Count == 0;
                        if (ab != ba) return $"{p} vs {s} (tolerance {rules.NumericTolerance}): a→b empty={ab}, b→a empty={ba}";
                        if (rules.NumericTolerance == 0m && ab != modelEqual)
                        {
                            return $"{p} vs {s}: diff empty={ab} but model equal={modelEqual}";
                        }

                        if (rules.NumericTolerance > 0m && modelEqual && !ab) return $"{p} vs {s}: equal numbers differ under tolerance";
                    }
                }

                return null;
            }
            );
        });

    private static bool ModelEqual(Gen.NumberValue a, Gen.NumberValue b)
    {
        static (int Sign, string Digits, BigInteger Exp) Normalize(Gen.NumberValue n)
        {
            var digits = n.Digits.TrimStart('0');
            if (digits.Length == 0)
            {
                return (0, string.Empty, BigInteger.Zero);
            }

            var trimmed = digits.TrimEnd('0');
            var trailingZeros = digits.Length - trimmed.Length;
            return (n.Negative ? -1 : 1, trimmed, n.Exponent + trailingZeros);
        }

        return Normalize(a) == Normalize(b);
    }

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
            }
            );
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
            }
            );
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

    [Fact]
    public void Pathological_strings_and_numbers_only_fail_in_documented_ways()
    {
        string[] values =
        [
            Quote(new string('a', 200_000)),
            Quote(string.Concat(Enumerable.Repeat("\\u0000", 20_000))),
            Quote(string.Concat(Enumerable.Repeat("\\uD83D\\uDE00", 10_000))),
            Quote(string.Concat(Enumerable.Repeat("\U0001F600", 10_000))),
            Quote("\\u0001\\u001F\\b\\f\\n\\r\\t\\\"\\\\\\/"),
            Quote("\\uFEFF\\uFFFE\\uFFFF\\u2028\\u2029"),
            Quote("e\\u0301\\u0301\\u0301\\u0301\\u0301"),
            Quote("$.a['b'][0].*..[*]"),
            "1e999999999999999999999",
            "-1E-999999999999999999999",
            "-0",
            "0e-99999999999",
            new string('9', 10_000),
            "0." + new string('0', 5_000) + "1",
            "1" + new string('0', 5_000) + ".0e-5000",
            "123456789012345678901234567890.123456789e-30",
        ];

        var rulesList = new[]
        {
            DiffRules.Default,
            ToleranceRules,
            new DiffRules { NumericTolerance = 79_228_162_514_264_337_593_543_950_335m },
            new DiffRules { MaxValueLength = 1, MaxDiffs = 1, MaxOutputBytes = 64 },
        };

        foreach (var a in values)
        {
            foreach (var b in values)
            {
                foreach (var rules in rulesList)
                {
                    foreach (var (p, s) in ValueOnlyDocs(a, b))
                    {
                        NoUnexpectedException(() => JsonDiffEngine.CompareJson(p, s, rules));
                        NoUnexpectedException(() => JsonDiffEngine.Compare(JsonNode.Parse(p), JsonNode.Parse(s), rules), allowDepthExceeded: true);
                    }

                    NoUnexpectedException(() => JsonDiffEngine.CompareJson($"{{{Key(a)}:{a}}}", $"{{{Key(b)}:{b}}}", rules));
                    NoUnexpectedException(() => JsonDiffEngine.CompareJson($"[{a},{b},{a}]", $"[{b},{a},{b}]", DiffRules.Create(orderInsensitiveArrayPaths: ["$"], redactedPaths: ["$[*]"])));
                }
            }
        }

        static string Quote(string inner) => "\"" + inner + "\"";
        static string Key(string value) => value.StartsWith('"') ? value : "\"" + value + "\"";
    }

    [Fact]
    public void Lone_surrogate_escapes_only_fail_in_documented_ways()
    {
        // RFC 8259 grammar allows any \uXXXX escape, including unpaired surrogates; a hostile backend can send them.
        string[] values = ["\"\\uD800\"", "\"\\uDC00\"", "\"\\uDE00\\uD83D\"", "\"a\\uDBFFb\"", "\"\\uD83D\""];
        foreach (var a in values)
        {
            foreach (var b in values)
            {
                foreach (var (p, s) in ValueOnlyDocs(a, b))
                {
                    NoUnexpectedException(() => JsonDiffEngine.CompareJson(p, s), input: $"{p} vs {s}");
                }

                NoUnexpectedException(() => JsonDiffEngine.CompareJson($"{{{a}:1}}", $"{{{b}:1}}"), input: $"keys {a} vs {b}");
            }
        }
    }

    [Fact]
    public void Random_documents_with_budgets_only_fail_in_documented_ways() =>
        ForAll(Cases, seed: 5005, r =>
        {
            var a = Gen.Render(Gen.Document(r, depth: 5), new Random(r.Next()));
            var b = Gen.Render(Gen.Document(r, depth: 5), new Random(r.Next()));
            var rules = new DiffRules
            {
                MaxDepth = r.Next(1, 8),
                MaxDiffs = r.Next(1, 5),
                MaxValueLength = r.Next(1, 20),
                MaxOutputBytes = r.Next(1, 400),
                MaxTraversalSteps = r.Next(1, 200),
                NumericTolerance = r.Next(2) * Tolerance,
                OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$", "$.*", "$[*]"]),
            };
            return (Input: $"{a}\n{b}", Check: () =>
            {
                var result = JsonDiffEngine.CompareJson(a, b, rules);
                if (result.IsTruncated && result.Diffs[^1].Kind != DiffKind.ComparisonTruncated) return "truncated without marker";
                try
                {
                    JsonDiffEngine.Compare(JsonNode.Parse(a), JsonNode.Parse(b), rules);
                }
                catch (JsonDiffDepthExceededException)
                {
                    // documented
                }

                return null;
            }
            );
        });

    // ---------------------------------------------------------------- 6. mutation sanity

    [Fact]
    public void Changing_one_scalar_leaf_gives_one_to_three_diffs_at_that_path() =>
        ForAll(Cases, seed: 6006, r =>
        {
            Gen.Node doc;
            List<(IReadOnlyList<object> Path, string Display)> leaves;
            do
            {
                doc = Gen.Document(r, depth: 4);
                leaves = Gen.LeafPaths(doc);
            }
            while (leaves.Count == 0); // a document of empty containers has no scalar to change
            var (path, display) = leaves[r.Next(leaves.Count)];
            var mutated = Gen.ReplaceAt(doc, path, 0, old => Gen.DifferentScalar(old, r));
            var style = new Random(r.Next());
            var before = Gen.Render(doc, style);
            var after = Gen.Render(mutated, style);
            return (Input: $"{before}\n{after}\npath {display}", Check: () =>
            {
                foreach (var rules in new[] { DiffRules.Default, ToleranceRules })
                {
                    foreach (var diffs in new[] { Diff(before, after, rules), Diff(after, before, rules) })
                    {
                        if (diffs.Count is < 1 or > 3) return $"expected 1..3 diffs, got {diffs.Count}: {Show(diffs)}";
                        if (!diffs.Any(d => string.Equals(d.Path, display, StringComparison.Ordinal)))
                        {
                            return $"no diff at {display}: {Show(diffs)}";
                        }
                    }
                }

                return null;
            }
            );
        });

    // ---------------------------------------------------------------- helpers

    private static IEnumerable<(string Primary, string Shadow)> ValueOnlyDocs(string x, string y)
    {
        yield return (x, y);
        yield return ($"[{x}]", $"[{y}]");
        yield return ($"{{\"v\":{x}}}", $"{{\"v\":{y}}}");
    }

    private static string Nested(int depth, string shape, string leaf)
    {
        var open = new StringBuilder();
        var close = new StringBuilder();
        for (var i = 0; i < depth; i++)
        {
            var asArray = shape == "array" || (shape == "mixed" && i % 2 == 0);
            open.Append(asArray ? "[" : "{\"k\":");
            close.Insert(0, asArray ? "]" : "}");
        }

        return open + leaf + close;
    }

    private static JsonNode NestedNode(int depth, string shape, int leaf)
    {
        JsonNode node = JsonValue.Create(leaf);
        for (var i = depth - 1; i >= 0; i--)
        {
            var asArray = shape == "array" || (shape == "mixed" && i % 2 == 0);
            node = asArray ? new JsonArray(node) : new JsonObject { ["k"] = node };
        }

        return node;
    }

    private static T? NoUnexpectedException<T>(Func<T> action, bool allowDepthExceeded = false, string? input = null)
    {
        try
        {
            return action();
        }
        catch (JsonDiffDepthExceededException) when (allowDepthExceeded)
        {
            return default;
        }
        catch (Exception ex) when (ex is not Xunit.Sdk.XunitException)
        {
            Assert.Fail($"Unexpected {ex.GetType().Name}{(input is null ? "" : $" for {input}")}: {ex.Message}");
            return default;
        }
    }

    private static string Show(IEnumerable<JsonDiff> diffs) =>
        "[" + string.Join("; ", diffs.Select(d => $"{d.Path} {d.Kind} {Clip(d.PrimaryValue)} / {Clip(d.ShadowValue)}")) + "]";

    private static string Clip(string? text) => text is null ? "null" : text.Length <= 60 ? text : text[..60] + "…";

    /// <summary>
    /// Runs <paramref name="count"/> cases seeded with <c>seed + i</c>. The generator returns the input description and
    /// a check that returns <see langword="null"/> on success or a failure reason; exceptions count as failures.
    /// </summary>
    private static void ForAll(int count, int seed, Func<Random, (string Input, Func<string?> Check)> generate)
    {
        var failures = new List<(int Seed, string Input, string Reason)>();
        for (var i = 0; i < count; i++)
        {
            var caseSeed = seed + i;
            var (input, check) = generate(new Random(caseSeed));
            string? reason;
            try
            {
                reason = check();
            }
            catch (Exception ex)
            {
                reason = $"{ex.GetType().Name}: {ex.Message}";
            }

            if (reason is not null)
            {
                failures.Add((caseSeed, input, reason));
            }
        }

        if (failures.Count > 0)
        {
            var smallest = failures.MinBy(f => f.Input.Length);
            Assert.Fail(
                $"{failures.Count}/{count} cases failed. Smallest (seed {smallest.Seed}):\n{smallest.Input}\n{smallest.Reason}");
        }
    }

    /// <summary>Random JSON generation over a small tree model, so leaves can be addressed and mutated by path.</summary>
    private static class Gen
    {
        internal abstract record Node;

        internal sealed record Obj(IReadOnlyList<KeyValuePair<string, Node>> Members) : Node;

        internal sealed record Arr(IReadOnlyList<Node> Items) : Node;

        internal sealed record Str(string Value) : Node;

        /// <summary>A number as (sign, significand digits, exponent); rendered in a random but equal spelling.</summary>
        internal sealed record Num(NumberValue Value) : Node;

        internal sealed record Bool(bool Value) : Node;

        internal sealed record Null : Node;

        internal readonly record struct NumberValue(bool Negative, string Digits, BigInteger Exponent);

        private const string Specials = "é中ß\u0301\u2028\u2029\uFEFF\uFFFD\uFFFF\u00A0";

        private static readonly string[] SmallKeys = ["a", "b", "c"];

        private static readonly string[] PoolStrings = ["", "a", "A", "é", "\U0001F600", "\n", "1"];

        public static Node Document(Random r, int depth)
        {
            if (depth == 0 || r.Next(4) == 0)
            {
                return Scalar(r, smallPool: false);
            }

            var count = r.Next(0, 5);
            if (r.Next(2) == 0)
            {
                return new Arr(Enumerable.Range(0, count).Select(_ => Document(r, depth - 1)).ToList());
            }

            var keys = new HashSet<string>(StringComparer.Ordinal);
            var members = new List<KeyValuePair<string, Node>>();
            for (var i = 0; i < count; i++)
            {
                var key = r.Next(3) == 0 ? RandomString(r, 6) : "k" + r.Next(10).ToString(CultureInfo.InvariantCulture);
                if (keys.Add(key))
                {
                    members.Add(new(key, Document(r, depth - 1)));
                }
            }

            return new Obj(members);
        }

        public static Node SmallContainer(Random r)
        {
            // Few distinct keys and values, so near-equal elements are common.
            if (r.Next(3) == 0)
            {
                return new Arr(Enumerable.Range(0, r.Next(0, 3)).Select(_ => Scalar(r, smallPool: true)).ToList());
            }

            var members = SmallKeys.Where(_ => r.Next(3) != 0)
                .Select(k => new KeyValuePair<string, Node>(k, r.Next(5) == 0 ? SmallContainer(r) : Scalar(r, smallPool: true)))
                .ToList();
            return new Obj(members);
        }

        public static Node Scalar(Random r, bool smallPool) => r.Next(10) switch
        {
            < 4 => new Num(smallPool ? new NumberValue(false, r.Next(1, 4).ToString(CultureInfo.InvariantCulture), 0) : RandomNumber(r)),
            < 7 => new Str(smallPool ? PoolStrings[r.Next(PoolStrings.Length)] : RandomString(r, 12)),
            < 9 => new Bool(r.Next(2) == 0),
            _ => new Null(),
        };

        public static NumberValue RandomNumber(Random r)
        {
            if (r.Next(8) == 0)
            {
                return new NumberValue(r.Next(2) == 0, "0", 0);
            }

            var length = r.Next(10) == 0 ? r.Next(20, 60) : r.Next(1, 18);
            var digits = new StringBuilder();
            digits.Append((char)('1' + r.Next(9)));
            for (var i = 1; i < length; i++)
            {
                digits.Append((char)('0' + r.Next(10)));
            }

            var exponent = r.Next(10) switch
            {
                < 5 => new BigInteger(r.Next(-8, 9)),
                < 7 => new BigInteger(r.Next(-30, 31)),
                < 9 => new BigInteger(r.Next(-1000, 1001)),
                _ => BigInteger.Parse("1" + new string('0', r.Next(19, 25)), CultureInfo.InvariantCulture) * (r.Next(2) == 0 ? 1 : -1),
            };

            return new NumberValue(r.Next(3) == 0, digits.ToString().TrimEnd('0'), exponent + (length - digits.ToString().TrimEnd('0').Length));
        }

        /// <summary>A value differing from <paramref name="value"/> in its last significant digit.</summary>
        public static NumberValue Near(NumberValue value, Random r)
        {
            if (value.Digits == "0")
            {
                return new NumberValue(false, "1", r.Next(-4, 1));
            }

            var last = value.Digits[^1] - '0';
            var changed = (last + r.Next(1, 9)) % 10;
            var digits = (value.Digits[..^1] + (char)('0' + changed)).TrimEnd('0');
            return digits.Length == 0
                ? new NumberValue(value.Negative, "1", value.Exponent + value.Digits.Length)
                : value with { Digits = digits, Exponent = value.Exponent + (value.Digits.Length - digits.Length) };
        }

        /// <summary>Renders sign × digits × 10^exponent with random trailing zeros, point position and exponent spelling.</summary>
        public static string RenderNumber(NumberValue value, Random r)
        {
            var sb = new StringBuilder();
            if (value.Negative)
            {
                sb.Append('-');
            }

            if (value.Digits == "0")
            {
                sb.Append('0');
                if (r.Next(2) == 0) sb.Append('.').Append('0', r.Next(1, 4));
                if (r.Next(2) == 0) AppendExponent(sb, r.Next(-20, 21), r);
                return sb.ToString();
            }

            var zeros = r.Next(0, 4);
            var mantissa = value.Digits + new string('0', zeros);
            var exponent = value.Exponent - zeros;
            var point = r.Next(-2, mantissa.Length + 1); // digits before the point; <= 0 means "0.000ddd"
            int fracDigits;
            if (point <= 0)
            {
                sb.Append("0.").Append('0', -point).Append(mantissa);
                fracDigits = mantissa.Length - point;
            }
            else
            {
                sb.Append(mantissa, 0, point);
                fracDigits = mantissa.Length - point;
                if (fracDigits > 0) sb.Append('.').Append(mantissa, point, fracDigits);
            }

            var written = exponent + fracDigits;
            if (!written.IsZero || r.Next(3) == 0)
            {
                AppendExponent(sb, written, r);
            }

            return sb.ToString();
        }

        private static void AppendExponent(StringBuilder sb, BigInteger exponent, Random r)
        {
            sb.Append(r.Next(2) == 0 ? 'e' : 'E');
            if (exponent.Sign < 0) sb.Append('-');
            else if (r.Next(2) == 0) sb.Append('+');
            if (r.Next(5) == 0) sb.Append('0', r.Next(1, 3)); // leading zeros are legal in the exponent
            sb.Append(BigInteger.Abs(exponent).ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>A valid UTF-16 string mixing ASCII, controls, JSON metacharacters, BMP text and surrogate pairs.</summary>
        public static string RandomString(Random r, int maxLength)
        {
            var sb = new StringBuilder();
            var length = r.Next(0, maxLength + 1);
            for (var i = 0; i < length; i++)
            {
                switch (r.Next(10))
                {
                    case < 4:
                        sb.Append((char)r.Next(0x20, 0x7F));
                        break;
                    case 4:
                        sb.Append(r.Next(8) == 0 ? '\u007F' : (char)r.Next(0x00, 0x20));
                        break;
                    case 5:
                        sb.Append("\"\\/"[r.Next(3)]);
                        break;
                    case 6:
                        sb.Append(Specials[r.Next(Specials.Length)]);
                        break;
                    case 7:
                        sb.Append((char)r.Next(0x0080, 0xD800));
                        break;
                    default:
                        sb.Append(char.ConvertFromUtf32(r.Next(0x10000, 0x110000)));
                        break;
                }
            }

            return sb.ToString();
        }

        public static string Render(Node node, Random style)
        {
            var sb = new StringBuilder();
            Write(node, sb, style);
            return sb.ToString();
        }

        private static void Write(Node node, StringBuilder sb, Random style)
        {
            switch (node)
            {
                case Obj o:
                    sb.Append('{');
                    for (var i = 0; i < o.Members.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        Whitespace(sb, style);
                        WriteString(o.Members[i].Key, sb, style);
                        Whitespace(sb, style);
                        sb.Append(':');
                        Whitespace(sb, style);
                        Write(o.Members[i].Value, sb, style);
                    }

                    sb.Append('}');
                    break;
                case Arr a:
                    sb.Append('[');
                    for (var i = 0; i < a.Items.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        Whitespace(sb, style);
                        Write(a.Items[i], sb, style);
                    }

                    sb.Append(']');
                    break;
                case Str s:
                    WriteString(s.Value, sb, style);
                    break;
                case Num n:
                    sb.Append(RenderNumber(n.Value, style));
                    break;
                case Bool b:
                    sb.Append(b.Value ? "true" : "false");
                    break;
                default:
                    sb.Append("null");
                    break;
            }
        }

        private static void Whitespace(StringBuilder sb, Random style)
        {
            if (style.Next(6) == 0) sb.Append(" \t\n\r"[style.Next(4)]);
        }

        private static void WriteString(string value, StringBuilder sb, Random style)
        {
            sb.Append('"');
            foreach (var rune in value.EnumerateRunes())
            {
                var v = rune.Value;
                if (v == '"') sb.Append("\\\"");
                else if (v == '\\') sb.Append("\\\\");
                else if (v < 0x20)
                {
                    var shortForm = v switch { '\b' => "\\b", '\f' => "\\f", '\n' => "\\n", '\r' => "\\r", '\t' => "\\t", _ => null };
                    sb.Append(shortForm is not null && style.Next(2) == 0 ? shortForm : Escape(v, style));
                }
                else if (v == '/' && style.Next(2) == 0) sb.Append("\\/");
                else if (style.Next(4) == 0)
                {
                    // Escape the whole rune; supplementary characters become an escaped surrogate pair.
                    var units = rune.ToString();
                    foreach (var unit in units) sb.Append(Escape(unit, style));
                }
                else sb.Append(rune.ToString());
            }

            sb.Append('"');
        }

        private static string Escape(int unit, Random style) =>
            "\\u" + unit.ToString(style.Next(2) == 0 ? "x4" : "X4", CultureInfo.InvariantCulture);

        public static List<(IReadOnlyList<object> Path, string Display)> LeafPaths(Node root)
        {
            var result = new List<(IReadOnlyList<object> Path, string Display)>();
            Walk(root, [], JsonPath.Root);
            return result;

            void Walk(Node node, List<object> path, string display)
            {
                switch (node)
                {
                    case Obj o when o.Members.Count > 0:
                        foreach (var (key, child) in o.Members) Walk(child, [.. path, key], JsonPath.Property(display, key));
                        break;
                    case Arr a when a.Items.Count > 0:
                        for (var i = 0; i < a.Items.Count; i++) Walk(a.Items[i], [.. path, i], JsonPath.Index(display, i));
                        break;
                    case Obj or Arr:
                        break; // empty containers are not scalar leaves
                    default:
                        result.Add((path, display));
                        break;
                }
            }
        }

        public static Node ReplaceAt(Node node, IReadOnlyList<object> path, int at, Func<Node, Node> replace)
        {
            if (at == path.Count) return replace(node);
            return (node, path[at]) switch
            {
                (Obj o, string key) => new Obj(o.Members
                    .Select(m => string.Equals(m.Key, key, StringComparison.Ordinal) ? new(m.Key, ReplaceAt(m.Value, path, at + 1, replace)) : m)
                    .ToList()),
                (Arr a, int index) => new Arr(a.Items.Select((item, i) => i == index ? ReplaceAt(item, path, at + 1, replace) : item).ToList()),
                _ => throw new InvalidOperationException("path does not match the tree"),
            };
        }

        /// <summary>A scalar the engine is guaranteed to see as different from <paramref name="old"/>.</summary>
        public static Node DifferentScalar(Node old, Random r) => (old, r.Next(3)) switch
        {
            (Str s, < 2) => new Str(s.Value + "\u00A7"),
            (Num n, < 2) => new Num(FarFrom(n.Value)),
            (Bool b, < 2) => new Bool(!b.Value),
            (Str, _) => new Num(RandomNumber(r)),
            (Null, _) => new Bool(r.Next(2) == 0),
            _ => r.Next(2) == 0 ? new Null() : new Str(RandomString(r, 4)),
        };

        /// <summary>
        /// 7 × 10^k with k above the leading digit of <paramref name="value"/> (and at least 1): differs from it by more
        /// than 60, so no tolerance used here can absorb the change.
        /// </summary>
        private static NumberValue FarFrom(NumberValue value)
        {
            var top = value.Digits == "0" ? BigInteger.Zero : value.Exponent + value.Digits.Length - 1;
            return new NumberValue(false, "7", BigInteger.Max(top + 1, BigInteger.One));
        }

        /// <summary>Applies <paramref name="count"/> single-leaf changes (containers without leaves are left as is).</summary>
        public static Node MutateLeaves(Node node, Random r, int count)
        {
            for (var i = 0; i < count; i++)
            {
                var leaves = LeafPaths(node);
                if (leaves.Count == 0) return node;
                node = ReplaceAt(node, leaves[r.Next(leaves.Count)].Path, 0, old => DifferentScalar(old, r));
            }

            return node;
        }

        public static string[] Shuffle(string[] items, Random r)
        {
            var copy = (string[])items.Clone();
            for (var i = copy.Length - 1; i > 0; i--)
            {
                var j = r.Next(i + 1);
                (copy[i], copy[j]) = (copy[j], copy[i]);
            }

            return copy;
        }
    }
}
