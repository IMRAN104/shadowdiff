using System.Text;
using System.Text.Json.Nodes;
using ShadowDiff.Core.Diffing;

namespace ShadowDiff.Core.Tests;

public class CompareJsonTests
{
    [Fact]
    public void Valid_payloads_are_compared()
    {
        var result = JsonDiffEngine.CompareJson("""{"total":42.75}""", """{"total":43}""");
        Assert.True(result.Compared);
        Assert.False(result.IsEquivalent);
        Assert.Equal("$.total", Assert.Single(result.Diffs).Path);
        Assert.Null(result.PrimaryParseError);
        Assert.Null(result.ShadowParseError);
    }

    [Fact]
    public void Equal_payloads_are_equivalent()
    {
        var result = JsonDiffEngine.CompareJson("""{"a":[1,2]}""", """ { "a" : [ 1.0, 2 ] } """);
        Assert.True(result.IsEquivalent);
    }

    [Fact]
    public void Utf8_overload_matches_string_overload()
    {
        const string primary = """{"name":"Zoë","n":1}""";
        const string shadow = """{"name":"Zoe","n":1}""";
        var fromBytes = JsonDiffEngine.CompareJson(Encoding.UTF8.GetBytes(primary), Encoding.UTF8.GetBytes(shadow));
        var fromString = JsonDiffEngine.CompareJson(primary, shadow);
        Assert.Equal(fromString.Diffs, fromBytes.Diffs);
        Assert.Equal("\"Zoë\"", Assert.Single(fromBytes.Diffs).PrimaryValue);
    }

    [Fact]
    public void Rules_are_applied() =>
        Assert.True(JsonDiffEngine.CompareJson(
            """{"meta":{"requestId":"a"}}""",
            """{"meta":{"requestId":"b"}}""",
            DiffRules.Create(ignoredPaths: ["$.meta.requestId"])).IsEquivalent);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<html>oops</html>")]
    [InlineData("{\"a\":")]
    [InlineData("{} trailing")]
    [InlineData("{'a':1}")]
    public void Invalid_shadow_is_a_parse_error_not_a_diff(string shadow)
    {
        var result = JsonDiffEngine.CompareJson("{}", shadow);
        Assert.False(result.Compared);
        Assert.False(result.IsEquivalent);
        Assert.Empty(result.Diffs);
        Assert.Null(result.PrimaryParseError);
        Assert.False(string.IsNullOrEmpty(result.ShadowParseError));
    }

    [Fact]
    public void Both_sides_parse_errors_are_reported()
    {
        var result = JsonDiffEngine.CompareJson("nope"u8, "{"u8);
        Assert.NotNull(result.PrimaryParseError);
        Assert.NotNull(result.ShadowParseError);
    }

    [Fact]
    public void Literal_null_documents_are_equal() =>
        Assert.True(JsonDiffEngine.CompareJson("null", "null").IsEquivalent);

    [Fact]
    public void Duplicate_keys_do_not_escape_as_exceptions()
    {
        var result = JsonDiffEngine.CompareJson("""{"a":1,"a":2}""", """{"a":2}""");
        Assert.True(result.Compared);
        Assert.True(result.IsEquivalent);
        Assert.Empty(result.Diffs);
    }

    [Fact]
    public void Duplicate_keys_resolve_last_value_wins()
    {
        Assert.True(JsonDiffEngine.CompareJson("""{"a":1,"a":2}""", """{"a":2}""").IsEquivalent);

        var result = JsonDiffEngine.CompareJson("""{"x":{"a":"first","b":0,"a":"last"}}"""u8, """{"x":{"a":"first","b":0}}"""u8);
        var diff = Assert.Single(result.Diffs);
        Assert.Equal("$.x.a", diff.Path);
        Assert.Equal(DiffKind.ValueMismatch, diff.Kind);
        Assert.Equal("\"last\"", diff.PrimaryValue);
        Assert.Equal("\"first\"", diff.ShadowValue);
    }

    private static string Nested(int depth) => new string('[', depth) + new string(']', depth);

    [Fact]
    public void Nesting_at_max_depth_is_compared() =>
        Assert.True(JsonDiffEngine.CompareJson(Nested(DiffRules.DefaultMaxDepth), Nested(DiffRules.DefaultMaxDepth)).IsEquivalent);

    [Fact]
    public void Nesting_beyond_max_depth_is_a_parse_error()
    {
        var deep = Nested(DiffRules.DefaultMaxDepth + 1);
        var result = JsonDiffEngine.CompareJson(deep, deep);
        Assert.NotNull(result.PrimaryParseError);
        Assert.NotNull(result.ShadowParseError);
    }

    [Fact]
    public void Configured_max_depth_is_enforced_at_parse_time()
    {
        var rules = new DiffRules { MaxDepth = 3 };
        Assert.True(JsonDiffEngine.CompareJson("[[[1]]]", "[[[1]]]", rules).Compared);
        Assert.False(JsonDiffEngine.CompareJson("[[[[1]]]]", "[[[[1]]]]", rules).Compared);
    }

    [Fact]
    public void Programmatic_trees_deeper_than_max_depth_throw()
    {
        JsonNode Build(int depth)
        {
            var root = new JsonArray();
            var current = root;
            for (var i = 1; i < depth; i++)
            {
                var child = new JsonArray();
                current.Add(child);
                current = child;
            }

            current.Add(1);
            return root;
        }

        var rules = new DiffRules { MaxDepth = 10 };
        Assert.Empty(JsonDiffEngine.Compare(Build(10), Build(10), rules));

        var ex = Assert.Throws<JsonDiffDepthExceededException>(() => JsonDiffEngine.Compare(Build(11), Build(11), rules));
        Assert.Equal(10, ex.MaxDepth);
        Assert.StartsWith("$[0][0]", ex.Path, StringComparison.Ordinal);
    }

    [Fact]
    public void Programmatic_unordered_array_deeper_than_max_depth_throws_in_paired_comparison()
    {
        var primary = new JsonArray { new JsonObject { ["a"] = 1 } };
        var shadow = new JsonArray { new JsonObject { ["a"] = 2 } };
        var rules = new DiffRules
        {
            MaxDepth = 1,
            OrderInsensitiveArrayPaths = ShadowDiff.Core.Paths.PathPattern.ParseAll(["$"]),
        };

        var ex = Assert.Throws<JsonDiffDepthExceededException>(() => JsonDiffEngine.Compare(primary, shadow, rules));
        Assert.Equal(1, ex.MaxDepth);
        Assert.Equal("$[0].a", ex.Path);
    }

    [Fact]
    public void Lone_surrogate_escape_differs_from_the_ordinary_text_that_spells_it()
    {
        // The JSON string "\uD800" denotes one code unit (a lone surrogate). The ordinary
        // string "\"\\uD800\"" denotes eight characters: quote, backslash, u, D, 8, 0, 0,
        // quote. Comparing the raw source literal of the first against the decoded value of
        // the second made them falsely equal.
        var result = JsonDiffEngine.CompareJson(""" "\uD800" """, """ "\"\\uD800\"" """);

        Assert.True(result.Compared);
        var diff = Assert.Single(result.Diffs);
        Assert.Equal(DiffKind.ValueMismatch, diff.Kind);
    }

    [Fact]
    public void Lone_surrogate_property_name_is_a_parse_error_not_a_throw()
    {
        var result = JsonDiffEngine.CompareJson("""{"\uD800":1}""", """{"a":1}""");

        Assert.False(result.Compared);
        Assert.NotNull(result.PrimaryParseError);
        Assert.Null(result.ShadowParseError);
        Assert.Empty(result.Diffs);
    }

    [Fact]
    public void Lone_surrogate_with_escapes_and_valid_surrogate_pair_round_trips_in_diff_examples()
    {
        // Exercises DecodeStringLiteral escape branches and EncodeWith mixed valid-pair + lone-surrogate runs.
        const string primary = "{\"s\":\"a\\\"\\\\\\/\\b\\f\\n\\r\\t😀\\uD800z\"}";
        const string shadow = "{\"s\":\"other\"}";

        var result = JsonDiffEngine.CompareJson(primary, shadow);

        Assert.True(result.Compared);
        var diff = Assert.Single(result.Diffs);
        Assert.Equal("$.s", diff.Path);
        Assert.Equal(DiffKind.ValueMismatch, diff.Kind);
        Assert.Contains("\\uD83D\\uDE00", diff.PrimaryValue, StringComparison.Ordinal);
        Assert.Contains("\\uD800", diff.PrimaryValue, StringComparison.Ordinal);
    }

    [Fact]
    public void Deep_subtree_in_example_renders_too_deep_sentinel()
    {
        JsonNode current = JsonValue.Create(1);
        for (var i = 0; i < 6; i++)
        {
            current = new JsonArray(current);
        }

        var rules = new DiffRules { MaxDepth = 3 };
        var diff = Assert.Single(JsonDiffEngine.Compare(current, JsonValue.Create("x"), rules));

        Assert.Equal("$", diff.Path);
        Assert.Equal(DiffKind.TypeMismatch, diff.Kind);
        Assert.Equal("<value too deep to display>", diff.PrimaryValue);
        Assert.Equal("\"x\"", diff.ShadowValue);
    }

    [Fact]
    public void Lone_surrogate_escapes_with_different_casing_denote_the_same_code_unit()
    {
        // \uD800 and \ud800 are the same code unit spelled two ways; both must decode to it.
        var result = JsonDiffEngine.CompareJson("\"\\uD800\"", "\"\\ud800\"");

        Assert.True(result.Compared);
        Assert.Empty(result.Diffs);
    }

    [Fact]
    public void Unordered_matching_never_throws_on_a_lone_surrogate_element()
    {
        // The raw-form tiebreak in MatchUnordered must be built from the engine's own
        // surrogate-safe primitives: JsonNode.ToJsonString() rejects lone surrogates and
        // would break CompareJson's never-throws contract during seeding.
        var rules = DiffRules.Create(orderInsensitiveArrayPaths: ["$.a"]);
        var result = JsonDiffEngine.CompareJson("""{"a":["\uD800"]}""", """{"a":["\uD800"]}""", rules);

        Assert.True(result.Compared);
        Assert.Empty(result.Diffs);
    }

    [Fact]
    public void Unpaired_surrogate_in_the_input_string_is_a_parse_error_not_a_throw()
    {
        // A .NET string holding an actual unpaired surrogate cannot be transcoded to UTF-8
        // JSON text by System.Text.Json (ArgumentException). The contract is: reported, never thrown.
        var result = JsonDiffEngine.CompareJson("\"\uD800\"", "\"\uD800\"");

        Assert.False(result.Compared);
        Assert.NotNull(result.PrimaryParseError);
    }

    [Fact]
    public void Invalid_utf8_inside_a_string_is_a_parse_error_not_a_throw()
    {
        // 0xFF is not valid UTF-8. JsonDocument.Parse is lazy about string content, so the
        // scalar survives parsing; materializing it during comparison must not throw either —
        // the document is reported as a parse error.
        byte[] doc = [0x22, 0xFF, 0x22];

        var result = JsonDiffEngine.CompareJson(doc, doc);

        Assert.False(result.Compared);
        Assert.NotNull(result.PrimaryParseError);
    }

    [Fact]
    public void Null_text_arguments_throw()
    {
        Assert.Throws<ArgumentNullException>(() => JsonDiffEngine.CompareJson(null!, "{}"));
        Assert.Throws<ArgumentNullException>(() => JsonDiffEngine.CompareJson("{}", null!));
    }

    [Fact]
    public void Returned_diffs_cannot_be_mutated_via_downcast()
    {
        var fromNode = JsonDiffEngine.Compare(JsonNode.Parse("""{"a":1}"""), JsonNode.Parse("""{"a":2}"""));
        var fromText = JsonDiffEngine.CompareJson("""{"a":1}""", """{"a":2}""").Diffs;
        var fromError = JsonDiffEngine.CompareJson("{", "{}").Diffs;

        Assert.IsNotType<List<JsonDiff>>(fromNode);
        Assert.IsNotType<List<JsonDiff>>(fromText);
        Assert.IsNotType<JsonDiff[]>(fromError);
        Assert.Throws<NotSupportedException>(() => ((IList<JsonDiff>)fromNode).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<JsonDiff>)fromText).Clear());
    }
}
