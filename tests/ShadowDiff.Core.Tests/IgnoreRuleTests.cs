using ShadowDiff.Core.Diffing;
using static ShadowDiff.Core.Tests.TestJson;

namespace ShadowDiff.Core.Tests;

public class IgnoreRuleTests
{
    private const string Primary = """
        {"id":1,"total":10,"meta":{"timestamp":"t1","requestId":"r1","version":"1"},
         "items":[{"id":"a","etag":"e1","audit":{"at":"x"}},{"id":"b","etag":"e2","audit":{"at":"y"}}]}
        """;

    private const string Shadow = """
        {"id":1,"total":10,"meta":{"timestamp":"t2","requestId":"r2","version":"2"},
         "items":[{"id":"a","etag":"e3","audit":{"at":"z"}},{"id":"b","etag":"e4","audit":{"at":"w"}}]}
        """;

    [Fact]
    public void Without_rules_all_noise_is_reported() =>
        Assert.Equal(
            [
                "$.items[0].audit.at",
                "$.items[0].etag",
                "$.items[1].audit.at",
                "$.items[1].etag",
                "$.meta.requestId",
                "$.meta.timestamp",
                "$.meta.version",
            ],
            Diff(Primary, Shadow).Select(d => d.Path).OrderBy(p => p, StringComparer.Ordinal));

    [Fact]
    public void Exact_ignore_skips_only_that_path()
    {
        var diffs = Diff(Primary, Shadow, Ignoring("$.meta.timestamp", "$.meta.requestId"));
        Assert.Contains(diffs, d => d.Path == "$.meta.version");
        Assert.DoesNotContain(diffs, d => d.Path is "$.meta.timestamp" or "$.meta.requestId");
        Assert.Equal(5, diffs.Count);
    }

    [Fact]
    public void Prefix_ignore_skips_the_whole_subtree() =>
        Assert.DoesNotContain(Diff(Primary, Shadow, Ignoring("$.meta")), d => d.Path.StartsWith("$.meta", StringComparison.Ordinal));

    [Fact]
    public void Quoted_key_with_a_dot_is_one_key_not_a_path()
    {
        // $['a.b'] ignores the key literally named "a.b"; the nested a -> b is a different path.
        var diffs = Diff(
            """{"a.b":1,"a":{"b":1}}""",
            """{"a.b":2,"a":{"b":2}}""",
            Ignoring("$['a.b']"));
        var diff = Assert.Single(diffs);
        Assert.Equal("$.a.b", diff.Path);
    }

    [Fact]
    public void Ignoring_the_root_ignores_everything() =>
        Assert.Empty(Diff(Primary, Shadow, Ignoring("$")));

    [Fact]
    public void A_path_that_is_both_ignored_and_redacted_is_not_compared_at_all()
    {
        // Ignore wins: the value never enters the comparison, so there is no diff for
        // redaction to hide.
        var rules = DiffRules.Create(ignoredPaths: ["$.total"], redactedPaths: ["$.total"]);
        Assert.Empty(Diff("""{"total":1}""", """{"total":2}""", rules));
    }

    [Fact]
    public void Index_wildcard_ignore_applies_to_every_element()
    {
        var diffs = Diff(Primary, Shadow, Ignoring("$.meta", "$.items[*].etag"));
        Assert.Equal(["$.items[0].audit.at", "$.items[1].audit.at"], diffs.Select(d => d.Path));
    }

    [Fact]
    public void Wildcard_with_prefix_ignores_nested_subtrees() =>
        Assert.Empty(Diff(Primary, Shadow, Ignoring("$.meta", "$.items[*].etag", "$.items[*].audit")));

    [Fact]
    public void Any_segment_wildcard_matches_properties_and_indices()
    {
        Assert.Empty(Diff(
            """{"meta":{"timestamp":1},"page":{"timestamp":2}}""",
            """{"meta":{"timestamp":3},"page":{"timestamp":4}}""",
            Ignoring("$.*.timestamp")));
        Assert.Empty(Diff("""[{"timestamp":1}]""", """[{"timestamp":2}]""", Ignoring("$.*.timestamp")));
    }

    [Fact]
    public void Specific_index_ignore_skips_only_that_element()
    {
        var diffs = Diff("[1,2,3]", "[9,9,9]", Ignoring("$[1]"));
        Assert.Equal(["$[0]", "$[2]"], diffs.Select(d => d.Path));
    }

    [Fact]
    public void Ignored_missing_and_extra_properties_are_not_reported() =>
        Assert.Empty(Diff(
            """{"id":1,"legacyOnly":true}""",
            """{"id":1,"debug":{"host":"b"}}""",
            Ignoring("$.legacyOnly", "$.debug")));

    [Fact]
    public void Ignored_type_and_null_mismatches_are_not_reported() =>
        Assert.Empty(Diff("""{"a":null,"b":"1"}""", """{"a":"","b":1}""", Ignoring("$.a", "$.b")));

    [Fact]
    public void Ignoring_root_ignores_everything() =>
        Assert.Empty(Diff("""{"a":1}""", """[1,2]""", Ignoring("$")));

    [Fact]
    public void Ignoring_an_array_skips_its_length_check() =>
        Assert.Empty(Diff("""{"xs":[1]}""", """{"xs":[1,2]}""", Ignoring("$.xs")));

    [Fact]
    public void Ignore_is_not_a_string_prefix_match() =>
        Assert.Single(Diff("""{"metadata":1}""", """{"metadata":2}""", Ignoring("$.meta")));

    [Fact]
    public void Quoted_names_in_patterns_match_special_keys() =>
        Assert.Empty(Diff("""{"x-request-id":"a"}""", """{"x-request-id":"b"}""", Ignoring("$['x-request-id']")));
}
