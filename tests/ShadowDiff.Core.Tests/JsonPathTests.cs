using ShadowDiff.Core.Paths;

namespace ShadowDiff.Core.Tests;

public class JsonPathTests
{
    [Fact]
    public void Root_is_dollar() => Assert.Equal("$", JsonPath.Root);

    [Theory]
    [InlineData("total", "$.total")]
    [InlineData("_id", "$._id")]
    [InlineData("item2", "$.item2")]
    [InlineData("a b", "$['a b']")]
    [InlineData("a.b", "$['a.b']")]
    [InlineData("2nd", "$['2nd']")]
    [InlineData("request-id", "$['request-id']")]
    [InlineData("", "$['']")]
    [InlineData("*", "$['*']")]
    [InlineData("it's", @"$['it\'s']")]
    [InlineData(@"back\slash", @"$['back\\slash']")]
    [InlineData("café", "$['café']")]
    public void Property_uses_dot_form_for_identifiers_and_quotes_everything_else(string name, string expected) =>
        Assert.Equal(expected, JsonPath.Property(JsonPath.Root, name));

    [Fact]
    public void Index_appends_bracketed_index() =>
        Assert.Equal("$.items[2]", JsonPath.Index(JsonPath.Property(JsonPath.Root, "items"), 2));

    [Fact]
    public void Steps_compose_into_nested_paths()
    {
        var path = JsonPath.Property(JsonPath.Index(JsonPath.Property("$", "items"), 0), "unit price");
        Assert.Equal("$.items[0]['unit price']", path);
    }

    [Fact]
    public void Index_rejects_negative() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => JsonPath.Index("$", -1));

    [Theory]
    [InlineData("a b")]
    [InlineData("it's")]
    [InlineData(@"x\y")]
    [InlineData("[0]")]
    [InlineData("*")]
    public void Formatted_paths_round_trip_through_the_parser(string name)
    {
        var path = JsonPath.Index(JsonPath.Property("$", name), 3);
        Assert.True(PathPattern.Parse(path).IsMatch(path));
        Assert.Equal(path, PathPattern.Parse(path).Pattern);
    }
}
