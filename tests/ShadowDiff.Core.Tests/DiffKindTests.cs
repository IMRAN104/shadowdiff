using System.Text.Json.Nodes;
using ShadowDiff.Core.Diffing;
using static ShadowDiff.Core.Tests.TestJson;

namespace ShadowDiff.Core.Tests;

/// <summary>One focused test per <see cref="DiffKind"/>, asserting path, kind and example values.</summary>
public class DiffKindTests
{
    [Fact]
    public void ValueMismatch_for_different_strings() =>
        Assert.Equal(
            new JsonDiff("$.currency", DiffKind.ValueMismatch, "\"USD\"", "\"EUR\""),
            Single("""{"currency":"USD"}""", """{"currency":"EUR"}"""));

    [Fact]
    public void ValueMismatch_for_different_numbers() =>
        Assert.Equal(
            new JsonDiff("$.total", DiffKind.ValueMismatch, "42.75", "43"),
            Single("""{"total":42.75}""", """{"total":43}"""));

    [Fact]
    public void ValueMismatch_for_different_booleans() =>
        Assert.Equal(
            new JsonDiff("$.active", DiffKind.ValueMismatch, "true", "false"),
            Single("""{"active":true}""", """{"active":false}"""));

    [Theory]
    [InlineData("\"1\"", "1", "\"1\"", "1")]
    [InlineData("true", "\"true\"", "true", "\"true\"")]
    [InlineData("{}", "[]", "{}", "[]")]
    [InlineData("[1]", "1", "[1]", "1")]
    [InlineData("0", "false", "0", "false")]
    [InlineData("{\"a\":1}", "\"{\\\"a\\\":1}\"", "{\"a\":1}", "\"{\\\"a\\\":1}\"")]
    public void TypeMismatch_for_different_json_types(string primary, string shadow, string expectedPrimary, string expectedShadow)
    {
        var diff = Single($$"""{"v":{{primary}}}""", $$"""{"v":{{shadow}}}""");
        Assert.Equal(new JsonDiff("$.v", DiffKind.TypeMismatch, expectedPrimary, expectedShadow), diff);
    }

    [Fact]
    public void TypeMismatch_does_not_recurse_into_children()
    {
        var diff = Single("""{"v":{"a":1,"b":2}}""", """{"v":[1,2]}""");
        Assert.Equal(new JsonDiff("$.v", DiffKind.TypeMismatch, """{"a":1,"b":2}""", "[1,2]"), diff);
    }

    [Fact]
    public void MissingInShadow_when_property_absent_in_shadow() =>
        Assert.Equal(
            new JsonDiff("$.discount", DiffKind.MissingInShadow, "5", null),
            Single("""{"id":1,"discount":5}""", """{"id":1}"""));

    [Fact]
    public void ExtraInShadow_when_property_only_in_shadow() =>
        Assert.Equal(
            new JsonDiff("$.debug", DiffKind.ExtraInShadow, null, """{"node":"b"}"""),
            Single("""{"id":1}""", """{"id":1,"debug":{"node":"b"}}"""));

    [Fact]
    public void ArrayLengthMismatch_reports_lengths_then_compares_common_prefix()
    {
        var diffs = Diff("""{"items":[1,2,3]}""", """{"items":[1,9]}""");
        Assert.Equal(
            [
                new JsonDiff("$.items", DiffKind.ArrayLengthMismatch, "3", "2"),
                new JsonDiff("$.items[1]", DiffKind.ValueMismatch, "2", "9"),
            ],
            diffs);
    }

    [Fact]
    public void NullMismatch_when_primary_null_and_shadow_empty_string() =>
        Assert.Equal(
            new JsonDiff("$.couponCode", DiffKind.NullMismatch, "null", "\"\""),
            Single("""{"couponCode":null}""", """{"couponCode":""}"""));

    [Fact]
    public void NullMismatch_when_shadow_null_and_primary_object() =>
        Assert.Equal(
            new JsonDiff("$.address", DiffKind.NullMismatch, """{"city":"X"}""", "null"),
            Single("""{"address":{"city":"X"}}""", """{"address":null}"""));

    [Fact]
    public void Every_diff_kind_is_produced_by_engine()
    {
        var produced = new HashSet<DiffKind>();
        var main = Diff(
            """{"val":1,"type":1,"missing":1,"arr":[1,2],"nil":null}""",
            """{"val":2,"type":"1","extra":1,"arr":[1],"nil":""}""");
        foreach (var diff in main)
        {
            produced.Add(diff.Kind);
        }

        var truncated = JsonDiffEngine.CompareJson(
            """{"a":1,"b":1}""",
            """{"a":2,"b":2}""",
            new DiffRules { MaxDiffs = 1 });
        foreach (var diff in truncated.Diffs)
        {
            produced.Add(diff.Kind);
        }

        Assert.Equal(Enum.GetValues<DiffKind>().ToHashSet(), produced);
    }

    [Fact]
    public void JsonValue_holding_json_null_is_treated_as_null()
    {
        var explicitNull = JsonValue.Create(System.Text.Json.JsonDocument.Parse("null").RootElement);
        Assert.Empty(JsonDiffEngine.Compare(explicitNull, null));
    }

    [Fact]
    public void Unordered_matching_never_throws_on_an_exotic_programmatic_value_under_an_ignored_path()
    {
        // A JsonValue wrapping a CLR array has serialized kind Array but is not a JsonArray
        // node; TypeOf rejects it. It sits under an ignored path, so neither the walk nor
        // canonicalization ever classifies it — the raw-form tiebreak must not be the one
        // place that throws. (RawForm guards itself and falls back to a fixed sentinel.)
        var payload = new[] { 1, 2 };
        JsonArray Doc() => new() { new JsonObject { ["payload"] = JsonValue.Create(payload), ["id"] = 1 } };
        var rules = DiffRules.Create(orderInsensitiveArrayPaths: ["$"], ignoredPaths: ["$[*].payload"]);

        Assert.Empty(JsonDiffEngine.Compare(Doc(), Doc(), rules));
    }

    [Fact]
    public void An_exotic_child_must_not_erase_the_rest_of_an_elements_raw_form()
    {
        // The raw-form fallback is per node: when one child of an element cannot be
        // classified (the exotic payload), only that child degrades to a marker — the
        // visible sibling's spelling (v: 1 vs 1.0, JsonElement-backed so it survives)
        // must still break the canonical tie during seeding, in both element orders.
        var exotic = new[] { 1, 2 };
        JsonObject Element(string v)
        {
            var element = System.Text.Json.Nodes.JsonNode.Parse($$"""{"v":{{v}}}""")!.AsObject();
            element["payload"] = JsonValue.Create(exotic);
            return element;
        }

        var rules = DiffRules.Create(orderInsensitiveArrayPaths: ["$"], ignoredPaths: ["$[*].payload"]);

        var forward = JsonDiffEngine.Compare(
            new JsonArray { Element("1"), Element("1.0") },
            new JsonArray { Element("1"), Element("3") }, rules);
        var reversed = JsonDiffEngine.Compare(
            new JsonArray { Element("1.0"), Element("1") },
            new JsonArray { Element("1"), Element("3") }, rules);

        Assert.Equal(
            forward.Select(d => (d.Kind, d.PrimaryValue, d.ShadowValue)),
            reversed.Select(d => (d.Kind, d.PrimaryValue, d.ShadowValue)));

        // Raw order ({"v":1,...} before {"v":1.0,...}) consumes the plain-1 element in
        // both orders, leaving 1.0 to be reported against 3.
        var diff = Assert.Single(forward);
        Assert.Equal((DiffKind.ValueMismatch, "1.0", "3"), (diff.Kind, diff.PrimaryValue, diff.ShadowValue));
    }

    [Fact]
    public void A_node_that_defies_materialization_degrades_alone_not_the_whole_element()
    {
        // A JsonObject with duplicate property names throws when its members are
        // materialized. Buried deep under an ignored path inside an element, that failure
        // must degrade only that node to the raw-form marker: if it escaped and erased
        // the whole element's raw key, the visible v spelling (1 vs 1.0) would tie and
        // seeding would fall back to index order — the report would flip with the
        // primary's element order.
        JsonObject Element(string v)
        {
            var element = System.Text.Json.Nodes.JsonNode.Parse($$"""{"v":{{v}}}""")!.AsObject();
            JsonNode payload = System.Text.Json.Nodes.JsonNode.Parse("""{"x":1,"x":2}""")!;
            for (var i = 0; i < 129; i++)
            {
                payload = new JsonArray(payload);
            }

            element["payload"] = payload;
            return element;
        }

        var rules = DiffRules.Create(orderInsensitiveArrayPaths: ["$"], ignoredPaths: ["$[*].payload"]);

        var forward = JsonDiffEngine.Compare(
            new JsonArray { Element("1"), Element("1.0") },
            new JsonArray { Element("1"), Element("3") }, rules);
        var reversed = JsonDiffEngine.Compare(
            new JsonArray { Element("1.0"), Element("1") },
            new JsonArray { Element("1"), Element("3") }, rules);

        Assert.Equal(
            forward.Select(d => (d.Kind, d.PrimaryValue, d.ShadowValue)),
            reversed.Select(d => (d.Kind, d.PrimaryValue, d.ShadowValue)));
        var diff = Assert.Single(forward);
        Assert.Equal((DiffKind.ValueMismatch, "1.0", "3"), (diff.Kind, diff.PrimaryValue, diff.ShadowValue));
    }
}
