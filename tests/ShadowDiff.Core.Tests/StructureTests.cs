using System.Text.Json.Nodes;
using ShadowDiff.Core.Diffing;
using static ShadowDiff.Core.Tests.TestJson;

namespace ShadowDiff.Core.Tests;

public class StructureTests
{
    private const string Order = """
        {
          "id": 7,
          "total": 42.75,
          "currency": "USD",
          "couponCode": null,
          "items": [
            { "sku": "A-1", "qty": 2, "price": 10.5, "tags": ["new", "sale"] },
            { "sku": "B-2", "qty": 1, "price": 21.75, "tags": [] }
          ],
          "meta": { "timestamp": "2024-01-01T00:00:00Z", "requestId": "r-1" }
        }
        """;

    [Fact]
    public void Identical_documents_have_no_diffs() => Assert.Empty(Diff(Order, Order));

    [Fact]
    public void Property_order_is_irrelevant() =>
        Assert.Empty(Diff("""{"a":1,"b":{"x":true,"y":null}}""", """{"b":{"y":null,"x":true},"a":1}"""));

    [Fact]
    public void Both_null_documents_are_equal() => Assert.Empty(JsonDiffEngine.Compare(null, null));

    [Fact]
    public void Nested_array_and_object_paths_are_reported()
    {
        var shadow = Order.Replace("\"B-2\"", "\"B-3\"").Replace("\"sale\"", "\"SALE\"");
        Assert.Equal(
            [
                new JsonDiff("$.items[0].tags[1]", DiffKind.ValueMismatch, "\"sale\"", "\"SALE\""),
                new JsonDiff("$.items[1].sku", DiffKind.ValueMismatch, "\"B-2\"", "\"B-3\""),
            ],
            Diff(Order, shadow));
    }

    [Fact]
    public void Diffs_are_ordered_depth_first_with_shadow_only_keys_last()
    {
        var diffs = Diff(
            """{"a":1,"b":{"c":1,"d":2},"e":3}""",
            """{"z":0,"e":4,"b":{"d":3,"c":1,"y":0}}""");

        Assert.Equal(
            ["$.a", "$.b.d", "$.b.y", "$.e", "$.z"],
            diffs.Select(d => d.Path));
        Assert.Equal(
            [DiffKind.MissingInShadow, DiffKind.ValueMismatch, DiffKind.ExtraInShadow, DiffKind.ValueMismatch, DiffKind.ExtraInShadow],
            diffs.Select(d => d.Kind));
    }

    [Fact]
    public void Property_names_are_case_sensitive()
    {
        var diffs = Diff("""{"Total":1}""", """{"total":1}""");
        Assert.Equal(
            [
                new JsonDiff("$.Total", DiffKind.MissingInShadow, "1", null),
                new JsonDiff("$.total", DiffKind.ExtraInShadow, null, "1"),
            ],
            diffs);
    }

    [Fact]
    public void Null_vs_missing_is_MissingInShadow_not_NullMismatch() =>
        Assert.Equal(
            new JsonDiff("$.couponCode", DiffKind.MissingInShadow, "null", null),
            Single("""{"couponCode":null}""", """{}"""));

    [Fact]
    public void Missing_vs_null_is_ExtraInShadow() =>
        Assert.Equal(
            new JsonDiff("$.couponCode", DiffKind.ExtraInShadow, null, "null"),
            Single("""{}""", """{"couponCode":null}"""));

    [Fact]
    public void Null_array_elements_are_compared()
    {
        Assert.Empty(Diff("[null, 1]", "[null, 1]"));
        Assert.Equal(new JsonDiff("$[0]", DiffKind.NullMismatch, "null", "0"), Single("[null]", "[0]"));
    }

    [Theory]
    [InlineData("1", "2", DiffKind.ValueMismatch, "1", "2")]
    [InlineData("\"a\"", "\"b\"", DiffKind.ValueMismatch, "\"a\"", "\"b\"")]
    [InlineData("true", "false", DiffKind.ValueMismatch, "true", "false")]
    [InlineData("1", "\"1\"", DiffKind.TypeMismatch, "1", "\"1\"")]
    [InlineData("null", "1", DiffKind.NullMismatch, "null", "1")]
    [InlineData("[1]", "[1,2]", DiffKind.ArrayLengthMismatch, "1", "2")]
    public void Root_level_values_are_reported_at_dollar(
        string primary, string shadow, DiffKind kind, string expectedPrimary, string expectedShadow)
    {
        var diff = Single(primary, shadow);
        Assert.Equal(new JsonDiff("$", kind, expectedPrimary, expectedShadow), diff);
    }

    [Theory]
    [InlineData("1", "1")]
    [InlineData("\"x\"", "\"x\"")]
    [InlineData("false", "false")]
    [InlineData("[]", "[]")]
    [InlineData("{}", "{}")]
    public void Equal_root_values_have_no_diffs(string primary, string shadow) => Assert.Empty(Diff(primary, shadow));

    [Fact]
    public void Special_character_keys_are_quoted_in_paths()
    {
        var diffs = Diff(
            """{"unit price":1,"a.b":{"it's":true},"x-y":[1]}""",
            """{"unit price":2,"a.b":{"it's":false},"x-y":[2]}""");

        Assert.Equal(["$['unit price']", @"$['a.b']['it\'s']", "$['x-y'][0]"], diffs.Select(d => d.Path));
    }

    [Fact]
    public void String_comparison_is_ordinal_and_unicode_escapes_are_decoded()
    {
        Assert.Empty(Diff("""{"s":"caf\u00e9"}""", """{"s":"café"}"""));
        Assert.Single(Diff("""{"s":"Straße"}""", """{"s":"Strasse"}"""));
        Assert.Single(Diff("""{"s":"a"}""", """{"s":"A"}"""));
    }

    [Fact]
    public void Programmatically_built_nodes_compare_like_parsed_ones()
    {
        var built = new JsonObject
        {
            ["id"] = 7,
            ["price"] = 10.50m,
            ["name"] = "Widget",
            ["ok"] = true,
            ["code"] = 'X',
            ["tags"] = new JsonArray("a", "b"),
        };

        Assert.Empty(JsonDiffEngine.Compare(
            built,
            JsonNode.Parse("""{"id":7.0,"price":10.5,"name":"Widget","ok":true,"code":"X","tags":["a","b"]}""")));
    }

    [Fact]
    public void Example_values_are_compact_and_not_html_escaped()
    {
        var diff = Single("""{"v": { "html" : "<b>&'</b>" } }""", """{"v": 1}""");
        Assert.Equal("""{"html":"<b>&'</b>"}""", diff.PrimaryValue);
    }

    [Fact]
    public void Long_example_values_are_truncated()
    {
        var rules = new DiffRules { MaxValueLength = 10 };
        var diff = Single("""{"v":"0123456789ABCDEF"}""", """{"v":"x"}""", rules);
        Assert.Equal("\"012345678…", diff.PrimaryValue);
        Assert.Equal("\"x\"", diff.ShadowValue);
    }

    [Fact]
    public void Truncation_ellipsis_survives_a_surrogate_pair_at_the_boundary()
    {
        // The bounded writer backs up rather than split a surrogate pair; the backup must
        // not hide the truncation — the ellipsis is still owed.
        var rules = new DiffRules { MaxValueLength = 2 };
        var diff = Single("""{"v":"a😀b"}""", """{"v":"x"}""", rules);
        Assert.Equal("\"a…", diff.PrimaryValue);
    }

    [Fact]
    public void Truncation_ellipsis_survives_a_lone_surrogate_at_the_boundary()
    {
        // A lone high surrogate as the first character backs the writer up to zero taken
        // characters; the example must still show the ellipsis, not a bare opening quote.
        var rules = new DiffRules { MaxValueLength = 1 };
        var diff = Single("""{"v":"\uD800a"}""", """{"v":null}""", rules);
        Assert.Equal("\"…", diff.PrimaryValue);
    }
}
