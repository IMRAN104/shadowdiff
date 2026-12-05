using System.Text.Json.Nodes;
using ShadowDiff.Core.Diffing;

namespace ShadowDiff.Core.Tests;

internal static class TestJson
{
    /// <summary>Parses both texts with <see cref="JsonNode.Parse(string, JsonNodeOptions?, System.Text.Json.JsonDocumentOptions)"/> and diffs them.</summary>
    public static IReadOnlyList<JsonDiff> Diff(string primary, string shadow, DiffRules? rules = null) =>
        JsonDiffEngine.Compare(JsonNode.Parse(primary), JsonNode.Parse(shadow), rules);

    public static JsonDiff Single(string primary, string shadow, DiffRules? rules = null) =>
        Assert.Single(Diff(primary, shadow, rules));

    public static DiffRules Ignoring(params string[] patterns) => DiffRules.Create(ignoredPaths: patterns);

    public static DiffRules Unordered(params string[] patterns) => DiffRules.Create(orderInsensitiveArrayPaths: patterns);
}
