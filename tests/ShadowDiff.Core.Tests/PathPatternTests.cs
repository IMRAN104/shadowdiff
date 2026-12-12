using ShadowDiff.Core.Paths;

namespace ShadowDiff.Core.Tests;

public class PathPatternTests
{
    [Theory]
    [InlineData("$", "$")]
    [InlineData("$.total", "$.total")]
    [InlineData("$.items[2].name", "$.items[2].name")]
    [InlineData("$['total']", "$.total")]
    [InlineData("$[\"total\"]", "$.total")]
    [InlineData("$.items[*].id", "$.items[*].id")]
    [InlineData("$.*.timestamp", "$.*.timestamp")]
    [InlineData("$.meta.request-id", "$.meta['request-id']")]
    [InlineData("  $.total  ", "$.total")]
    public void Parse_normalizes_pattern(string input, string normalized) =>
        Assert.Equal(normalized, PathPattern.Parse(input).Pattern);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("total")]
    [InlineData("$.")]
    [InlineData("$..a")]
    [InlineData("$[")]
    [InlineData("$[abc]")]
    [InlineData("$[-1]")]
    [InlineData("$[1")]
    [InlineData("$['a'")]
    [InlineData("$['a]")]
    [InlineData("$[99999999999]")]
    [InlineData("$x")]
    public void Parse_rejects_invalid_patterns(string input)
    {
        Assert.Throws<FormatException>(() => PathPattern.Parse(input));
        Assert.False(PathPattern.TryParse(input, out var result));
        Assert.Null(result);
    }

    [Fact]
    public void Parse_reads_back_a_rendered_special_key_path()
    {
        // JsonPath renders keys that are not identifier-safe in bracket form, escaping ' as \';
        // the pattern parser must accept the rendered form and match that same concrete path —
        // users copy dashboard paths into rule configuration.
        var rendered = @"$['a.b']['it\'s']";
        var pattern = PathPattern.Parse(rendered);
        Assert.True(pattern.IsMatch(rendered));
        Assert.False(pattern.IsMatch("$.a.b.it's"));
    }

    [Fact]
    public void TryParse_null_returns_false() => Assert.False(PathPattern.TryParse(null, out _));

    [Theory]
    [InlineData("$.total", "$.total", true)]
    [InlineData("$.total", "$.totals", false)]
    [InlineData("$.total", "$.Total", false)]
    [InlineData("$.meta", "$.meta.timestamp", false)]
    [InlineData("$.items[2]", "$.items[2]", true)]
    [InlineData("$.items[2]", "$.items[3]", false)]
    [InlineData("$.items[*]", "$.items[3]", true)]
    [InlineData("$.items[*]", "$.items.x", false)]
    [InlineData("$.items[*].id", "$.items[7].id", true)]
    [InlineData("$.items[*].id", "$.items[7].name", false)]
    [InlineData("$.*.timestamp", "$.meta.timestamp", true)]
    [InlineData("$.*.timestamp", "$[0].timestamp", true)]
    [InlineData("$.*.timestamp", "$.a.b.timestamp", false)]
    [InlineData("$.*", "$", false)]
    [InlineData("$['a b']", "$['a b']", true)]
    [InlineData("$['*']", "$['*']", true)]
    [InlineData("$['*']", "$.other", false)]
    public void IsMatch_requires_whole_path_to_match(string pattern, string path, bool expected) =>
        Assert.Equal(expected, PathPattern.Parse(pattern).IsMatch(path));

    [Theory]
    [InlineData("$", "$.anything[3].deep", true)]
    [InlineData("$.meta", "$.meta", true)]
    [InlineData("$.meta", "$.meta.timestamp", true)]
    [InlineData("$.meta", "$.metadata", false)]
    [InlineData("$.meta", "$", false)]
    [InlineData("$.items[*].audit", "$.items[4].audit.at", true)]
    [InlineData("$.items[*].audit", "$.items[4].price", false)]
    public void MatchesSelfOrDescendant_accepts_subtree(string pattern, string path, bool expected) =>
        Assert.Equal(expected, PathPattern.Parse(pattern).MatchesSelfOrDescendant(path));

    [Theory]
    [InlineData("$.*")]
    [InlineData("$[*]")]
    [InlineData("nope")]
    public void Matching_rejects_non_concrete_paths(string path) =>
        Assert.Throws<FormatException>(() => PathPattern.Parse("$").IsMatch(path));

    [Fact]
    public void Equality_is_by_normalized_pattern()
    {
        var a = PathPattern.Parse("$['total']");
        var b = PathPattern.Parse("$.total");
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, PathPattern.Parse("$.other"));
        Assert.Equal("$.total", a.ToString());
    }

    [Fact]
    public void ParseAll_throws_on_first_invalid_pattern() =>
        Assert.Throws<FormatException>(() => PathPattern.ParseAll(["$.ok", "bad"]));

    [Fact]
    public void TryParse_rejects_trailing_escape_in_quoted_property_and_succeeds_for_valid_pattern()
    {
        Assert.False(PathPattern.TryParse("$['unterminated\\", out var bad));
        Assert.Null(bad);

        Assert.True(PathPattern.TryParse("$.items[*].id", out var good));
        Assert.Equal("$.items[*].id", good.Pattern);
    }
}
