using ShadowDiff.Core.Diffing;
using ShadowDiff.Core.Paths;

namespace ShadowDiff.Core.Tests;

public class DiffRulesTests
{
    [Fact]
    public void Default_is_exact()
    {
        var rules = DiffRules.Default;
        Assert.Empty(rules.IgnoredPaths);
        Assert.Empty(rules.OrderInsensitiveArrayPaths);
        Assert.Equal(0m, rules.NumericTolerance);
        Assert.Equal(DiffRules.DefaultMaxDepth, rules.MaxDepth);
        Assert.Equal(DiffRules.DefaultMaxValueLength, rules.MaxValueLength);
    }

    [Fact]
    public void Create_parses_patterns()
    {
        var rules = DiffRules.Create(["$.meta.timestamp"], ["$.users"], 0.01m);
        Assert.Equal("$.meta.timestamp", Assert.Single(rules.IgnoredPaths).Pattern);
        Assert.Equal("$.users", Assert.Single(rules.OrderInsensitiveArrayPaths).Pattern);
        Assert.Equal(0.01m, rules.NumericTolerance);
    }

    [Fact]
    public void Create_rejects_invalid_pattern() =>
        Assert.Throws<FormatException>(() => DiffRules.Create(ignoredPaths: ["meta"]));

    [Theory]
    [InlineData("$.items[0].etag", null, "$.items")]
    [InlineData(null, "$.items[1]", "$.items")]
    [InlineData("$.orders[0].tags[1]", null, "$.orders[*].tags")]
    public void Create_rejects_index_specific_rule_beneath_order_insensitive_array(
        string? ignored, string? redacted, string unordered)
    {
        var ex = Assert.Throws<ArgumentException>(() => DiffRules.Create(
            ignoredPaths: ignored is null ? [] : [ignored],
            orderInsensitiveArrayPaths: [unordered],
            redactedPaths: redacted is null ? [] : [redacted]));
        Assert.Contains(ignored ?? redacted!, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_accepts_index_specific_rules_outside_order_insensitive_arrays()
    {
        DiffRules.Create(ignoredPaths: ["$.items[0].etag"], orderInsensitiveArrayPaths: ["$.other"]);
        DiffRules.Create(ignoredPaths: ["$.orders[0].id"], orderInsensitiveArrayPaths: ["$.orders[*].tags"]);
        DiffRules.Create(ignoredPaths: ["$.items[*].etag"], orderInsensitiveArrayPaths: ["$.items"]);
    }

    [Theory]
    [InlineData("$.*[0].v", null, "$.items")]
    [InlineData(null, "$.*[1]", "$.items")]
    [InlineData("$.*[0]", null, "$.*")]
    [InlineData("$.*[1].v", null, "$[*]")]
    [InlineData("$.items[*].tags[0]", null, "$.items[3].tags")]
    [InlineData("$.items.*.tags[0]", null, "$.items[*].tags")]
    [InlineData(null, "$.a.*.c[2].d", "$.a.b.*")]
    public void Create_rejects_index_rule_whose_wildcard_prefix_unifies_with_order_insensitive_array(
        string? ignored, string? redacted, string unordered)
    {
        var ex = Assert.Throws<ArgumentException>(() => DiffRules.Create(
            ignoredPaths: ignored is null ? [] : [ignored],
            orderInsensitiveArrayPaths: [unordered],
            redactedPaths: redacted is null ? [] : [redacted]));
        Assert.Contains(ignored ?? redacted!, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_rejects_order_insensitive_pattern_whose_wildcard_prefix_unifies_with_another() =>
        Assert.Throws<ArgumentException>(() => DiffRules.Create(
            orderInsensitiveArrayPaths: ["$.items", "$.*[0].tags"]));

    [Theory]
    [InlineData("$.*[*].v", "$.items")]
    [InlineData("$.other[0].v", "$.items")]
    [InlineData("$.items[*].sub[2].v", "$.items")]
    [InlineData("$[*][0]", "$.items")]
    [InlineData("$.*.x[0]", "$.items")]
    [InlineData("$.items[1].tags[0]", "$.items[2].tags")]
    public void Create_accepts_index_rule_whose_prefix_does_not_unify_with_order_insensitive_array(
        string ignored, string unordered) =>
        DiffRules.Create(ignoredPaths: [ignored], orderInsensitiveArrayPaths: [unordered]);

    // Segment-alignment cases around an order-insensitive pattern's own [*] segment.
    // The array a concrete [n] indexes is the value at the pattern prefix before [n];
    // rejection is due exactly when that prefix can name an order-insensitive array.
    [Theory]
    [InlineData("$[0].v", "$")]            // [0] indexes the root array itself, declared order-insensitive
    [InlineData("$[0][1]", "$[*]")]        // [1] indexes the array inside root element 0, covered by $[*]
    [InlineData("$.a.*[0]", "$.a.b")]      // [0] indexes $.a.*, which can be the order-insensitive $.a.b
    public void Create_rejects_index_rule_at_an_order_insensitive_patterns_own_wildcard(
        string ignored, string unordered) =>
        Assert.Throws<ArgumentException>(() => DiffRules.Create(
            ignoredPaths: [ignored], orderInsensitiveArrayPaths: [unordered]));

    [Theory]
    [InlineData("$[0].v", "$[*]")]         // [0] indexes the ORDERED root array; $[*] covers arrays inside elements
    [InlineData("$.items[0]", "$.a[*].b")] // a longer pattern elsewhere does not cover $.items
    public void Create_accepts_index_rule_beside_an_order_insensitive_patterns_own_wildcard(
        string ignored, string unordered) =>
        DiffRules.Create(ignoredPaths: [ignored], orderInsensitiveArrayPaths: [unordered]);

    [Fact]
    public void Negative_tolerance_is_rejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new DiffRules { NumericTolerance = -0.001m });

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Non_positive_limits_are_rejected(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DiffRules { MaxDepth = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DiffRules { MaxValueLength = value });
    }

    [Fact]
    public void Null_pattern_lists_and_elements_are_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => new DiffRules { IgnoredPaths = null! });
        Assert.Throws<ArgumentNullException>(() => new DiffRules { RedactedPaths = null! });
        Assert.Throws<ArgumentException>(() => new DiffRules { OrderInsensitiveArrayPaths = [null!] });
        Assert.Throws<ArgumentException>(() => new DiffRules { RedactedPaths = [null!] });
    }

    [Fact]
    public void Pattern_lists_are_snapshotted()
    {
        var source = new List<PathPattern> { PathPattern.Parse("$.a") };
        var rules = new DiffRules { IgnoredPaths = source };

        source.Add(PathPattern.Parse("$.b"));

        Assert.Single(rules.IgnoredPaths);
    }

    [Fact]
    public void Pattern_lists_cannot_be_mutated_via_downcast()
    {
        var rules = DiffRules.Create(
            ignoredPaths: ["$.a"],
            orderInsensitiveArrayPaths: ["$.b"],
            redactedPaths: ["$.c"]);

        Assert.IsNotType<PathPattern[]>(rules.IgnoredPaths);
        Assert.IsNotType<PathPattern[]>(rules.OrderInsensitiveArrayPaths);
        Assert.IsNotType<PathPattern[]>(rules.RedactedPaths);
        Assert.Throws<NotSupportedException>(() => ((IList<PathPattern>)rules.IgnoredPaths)[0] = PathPattern.Parse("$.x"));
        Assert.Throws<NotSupportedException>(() => ((IList<PathPattern>)rules.OrderInsensitiveArrayPaths)[0] = PathPattern.Parse("$.x"));
        Assert.Throws<NotSupportedException>(() => ((IList<PathPattern>)rules.RedactedPaths)[0] = PathPattern.Parse("$.x"));
        Assert.IsNotType<PathPattern[]>(DiffRules.Default.IgnoredPaths);
    }

    [Fact]
    public void Validate_rejects_object_initializer_index_beneath_order_insensitive_array()
    {
        var invalid = new DiffRules
        {
            IgnoredPaths = PathPattern.ParseAll(["$.items[0].etag"]),
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$.items"]),
        };

        Assert.Throws<ArgumentException>(() => invalid.Validate());

        var valid = new DiffRules
        {
            IgnoredPaths = PathPattern.ParseAll(["$.items[*].etag"]),
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$.items"]),
        };
        valid.Validate();
    }

    [Fact]
    public void Max_depth_above_limit_is_rejected()
    {
        var max = new DiffRules { MaxDepth = DiffRules.MaxAllowedDepth };
        Assert.Equal(DiffRules.MaxAllowedDepth, max.MaxDepth);
        Assert.Throws<ArgumentOutOfRangeException>(() => new DiffRules { MaxDepth = DiffRules.MaxAllowedDepth + 1 });
    }
}
