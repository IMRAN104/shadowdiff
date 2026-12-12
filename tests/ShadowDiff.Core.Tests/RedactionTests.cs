using ShadowDiff.Core.Diffing;
using ShadowDiff.Core.Paths;
using static ShadowDiff.Core.Tests.TestJson;

namespace ShadowDiff.Core.Tests;

/// <summary>
/// Sensitive values must never reach a diff example: redaction is applied recursively while the example is
/// written, so it holds even when an enclosing value is reported wholesale (missing, extra, type or null mismatch).
/// </summary>
public class RedactionTests
{
    private const string Secret = "alice@example.com";
    private const string Redacted = DiffRules.RedactedPlaceholder;

    [Fact]
    public void Ignored_child_inside_a_missing_parent_is_redacted()
    {
        var diff = Single($$$"""{"user":{"name":"Alice","email":"{{{Secret}}}"}}""", "{}", Ignoring("$.user.email"));

        Assert.Equal(DiffKind.MissingInShadow, diff.Kind);
        Assert.Equal("$.user", diff.Path);
        Assert.Equal($$$"""{"name":"Alice","email":{{{Redacted}}}}""", diff.PrimaryValue);
    }

    [Fact]
    public void Ignored_child_inside_an_extra_parent_is_redacted()
    {
        var diff = Single("{}", $$$"""{"user":{"email":"{{{Secret}}}"}}""", Ignoring("$.user.email"));

        Assert.Equal(DiffKind.ExtraInShadow, diff.Kind);
        Assert.Equal($$$"""{"email":{{{Redacted}}}}""", diff.ShadowValue);
    }

    [Fact]
    public void Ignored_child_inside_a_type_mismatched_parent_is_redacted()
    {
        var diff = Single($$$"""{"user":{"email":"{{{Secret}}}"}}""", """{"user":"n/a"}""", Ignoring("$.user.email"));

        Assert.Equal(DiffKind.TypeMismatch, diff.Kind);
        Assert.DoesNotContain(Secret, diff.PrimaryValue, StringComparison.Ordinal);
        Assert.Equal($$$"""{"email":{{{Redacted}}}}""", diff.PrimaryValue);
    }

    [Fact]
    public void Ignored_child_inside_a_null_mismatched_parent_is_redacted()
    {
        var diff = Single("""{"user":null}""", $$$"""{"user":{"token":"{{{Secret}}}"}}""", Ignoring("$.user.token"));

        Assert.Equal(DiffKind.NullMismatch, diff.Kind);
        Assert.Equal($$$"""{"token":{{{Redacted}}}}""", diff.ShadowValue);
    }

    [Fact]
    public void Deeply_nested_and_wildcard_ignored_children_are_redacted()
    {
        var diff = Single(
            $$$"""{"a":{"items":[{"id":1,"secret":"{{{Secret}}}"},{"id":2,"secret":{"nested":"{{{Secret}}}"}}]}}""",
            "{}",
            Ignoring("$.a.items[*].secret"));

        Assert.DoesNotContain(Secret, diff.PrimaryValue, StringComparison.Ordinal);
        Assert.Equal($$$"""{"items":[{"id":1,"secret":{{{Redacted}}}},{"id":2,"secret":{{{Redacted}}}}]}""", diff.PrimaryValue);
    }

    [Fact]
    public void Extra_element_of_an_order_insensitive_array_is_redacted_at_its_own_index()
    {
        var rules = new DiffRules
        {
            IgnoredPaths = PathPattern.ParseAll(["$.users[1].email"]),
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$.users"]),
        };

        var diffs = Diff("""{"users":[{"id":1}]}""", $$$"""{"users":[{"id":1},{"id":2,"email":"{{{Secret}}}"}]}""", rules);

        var extra = Assert.Single(diffs, d => d.Kind == DiffKind.ExtraInShadow);
        Assert.Equal("$.users[1]", extra.Path);
        Assert.Equal($$$"""{"id":2,"email":{{{Redacted}}}}""", extra.ShadowValue);
    }

    [Fact]
    public void Paired_element_of_an_order_insensitive_array_is_redacted_at_the_shadow_index()
    {
        var rules = new DiffRules
        {
            RedactedPaths = PathPattern.ParseAll(["$.users[0].email"]),
            OrderInsensitiveArrayPaths = PathPattern.ParseAll(["$.users"]),
        };

        // primary[0] matches shadow[1] exactly and drops out of pairing; the changed element then pairs
        // primary[1] with shadow[0]. The diff is reported at the primary index, but the shadow value must
        // be redaction-checked at the index it actually came from (0), where the rule applies.
        var diffs = Diff(
            """{"users":[{"id":1,"email":"same@example.com"},{"id":2,"email":"old@example.com"}]}""",
            $$$"""{"users":[{"id":2,"email":"{{{Secret}}}"},{"id":1,"email":"same@example.com"}]}""",
            rules);

        var diff = Assert.Single(diffs, d => d.Kind == DiffKind.ValueMismatch);
        Assert.Equal("$.users[1].email", diff.Path);
        Assert.Equal("\"old@example.com\"", diff.PrimaryValue);
        Assert.Equal(Redacted, diff.ShadowValue);
        Assert.DoesNotContain(Secret, diff.ShadowValue, StringComparison.Ordinal);
    }

    [Fact]
    public void Redacted_array_length_mismatch_hides_both_counts()
    {
        var rules = new DiffRules { RedactedPaths = PathPattern.ParseAll(["$.tokens"]) };

        var diff = Single("""{"tokens":["a","b"]}""", """{"tokens":["a","b","c"]}""", rules);

        Assert.Equal(DiffKind.ArrayLengthMismatch, diff.Kind);
        Assert.Equal(Redacted, diff.PrimaryValue);
        Assert.Equal(Redacted, diff.ShadowValue);
    }

    [Fact]
    public void Redacted_paths_are_still_compared_but_their_values_are_hidden()
    {
        var rules = new DiffRules { RedactedPaths = PathPattern.ParseAll(["$.user.email"]) };

        var diff = Single($$$"""{"user":{"email":"{{{Secret}}}"}}""", """{"user":{"email":"bob@example.com"}}""", rules);

        Assert.Equal(new JsonDiff("$.user.email", DiffKind.ValueMismatch, Redacted, Redacted), diff);
    }

    [Fact]
    public void Redacted_subtree_hides_descendant_values_of_a_reported_diff()
    {
        var rules = new DiffRules { RedactedPaths = PathPattern.ParseAll(["$.account"]) };

        var diff = Single("""{"account":{"card":{"pan":""" + "\"" + Secret + "\"}}}", """{"account":{"card":"none"}}""", rules);

        Assert.Equal("$.account.card", diff.Path);
        Assert.Equal(Redacted, diff.PrimaryValue);
        Assert.Equal(Redacted, diff.ShadowValue);
    }

    [Fact]
    public void Redacted_child_inside_a_missing_parent_is_redacted()
    {
        var rules = new DiffRules { RedactedPaths = PathPattern.ParseAll(["$.user.email"]) };

        var diff = Single($$$"""{"user":{"name":"Alice","email":"{{{Secret}}}"}}""", "{}", rules);

        Assert.Equal($$$"""{"name":"Alice","email":{{{Redacted}}}}""", diff.PrimaryValue);
    }

    [Fact]
    public void Redaction_does_not_change_which_diffs_are_found()
    {
        const string primary = """{"a":1,"b":"secret-1","c":null}""";
        const string shadow = """{"a":2,"b":"secret-2","d":true}""";
        var rules = new DiffRules { RedactedPaths = PathPattern.ParseAll(["$.b"]) };

        var unredacted = Diff(primary, shadow);
        var redacted = Diff(primary, shadow, rules);

        Assert.Equal(
            unredacted.Select(d => (d.Path, d.Kind)),
            redacted.Select(d => (d.Path, d.Kind)));
        var redactedB = Assert.Single(redacted, d => d.Path == "$.b");
        Assert.Equal(Redacted, redactedB.PrimaryValue);
        Assert.Equal(Redacted, redactedB.ShadowValue);
        var unredactedA = Assert.Single(redacted, d => d.Path == "$.a");
        Assert.Equal("1", unredactedA.PrimaryValue);
        Assert.Equal("2", unredactedA.ShadowValue);
    }

    [Fact]
    public void Create_and_rules_expose_redacted_paths()
    {
        var rules = new DiffRules { RedactedPaths = PathPattern.ParseAll(["$.user.email", "$.items[*].token"]) };

        Assert.Equal(["$.user.email", "$.items[*].token"], rules.RedactedPaths.Select(p => p.Pattern));
        Assert.Empty(DiffRules.Default.RedactedPaths);
    }
}
