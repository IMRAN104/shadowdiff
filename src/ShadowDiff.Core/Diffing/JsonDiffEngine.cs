using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ShadowDiff.Core.Paths;

namespace ShadowDiff.Core.Diffing;

/// <summary>
/// Semantic, structural comparison of a primary and a shadow JSON document.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>Object property order is irrelevant; property names compare ordinally (case-sensitive).</item>
///   <item>Numbers compare by value (<c>1 == 1.0 == 1e0</c>), within <see cref="DiffRules.NumericTolerance"/>.</item>
///   <item>Arrays compare by index unless their path is in <see cref="DiffRules.OrderInsensitiveArrayPaths"/>.</item>
///   <item>Ignored paths are skipped before recursing, so nothing beneath them is visited.</item>
///   <item>
///     Output order is deterministic: depth-first, primary property order first, then shadow-only properties
///     in shadow order.
///   </item>
/// </list>
/// The engine is stateless and thread-safe.
/// </remarks>
public static class JsonDiffEngine
{
    /// <summary>Compares two already-parsed documents. <see langword="null"/> means JSON <c>null</c>.</summary>
    /// <remarks>
    /// When a per-comparison budget is exceeded the list ends with a <see cref="DiffKind.ComparisonTruncated"/>
    /// marker, so a partial result is never silent. <see cref="CompareJson(string, string, DiffRules?)"/> also
    /// reports it as <see cref="JsonComparisonResult.TruncationReason"/>.
    /// </remarks>
    /// <exception cref="JsonDiffDepthExceededException">A tree is nested deeper than <see cref="DiffRules.MaxDepth"/>.</exception>
    public static IReadOnlyList<JsonDiff> Compare(JsonNode? primary, JsonNode? shadow, DiffRules? rules = null)
    {
        var walker = new Walker(rules ?? DiffRules.Default);
        walker.Run(primary, shadow);
        return walker.Diffs;
    }

    /// <summary>
    /// Parses and compares two JSON texts. Invalid JSON (including empty input or nesting beyond
    /// <see cref="DiffRules.MaxDepth"/>) is reported via the result's parse errors, never thrown.
    /// </summary>
    public static JsonComparisonResult CompareJson(string primaryJson, string shadowJson, DiffRules? rules = null)
    {
        ArgumentNullException.ThrowIfNull(primaryJson);
        ArgumentNullException.ThrowIfNull(shadowJson);
        rules ??= DiffRules.Default;
        var options = new JsonDocumentOptions { MaxDepth = rules.MaxDepth };

        var primaryOk = TryParse(primaryJson, options, out var primary, out var primaryError);
        var shadowOk = TryParse(shadowJson, options, out var shadow, out var shadowError);
        return Finish(primaryOk && shadowOk, primary, shadow, primaryError, shadowError, rules);
    }

    /// <summary>UTF-8 overload of <see cref="CompareJson(string, string, DiffRules?)"/>, e.g. for raw HTTP bodies.</summary>
    public static JsonComparisonResult CompareJson(ReadOnlySpan<byte> primaryUtf8, ReadOnlySpan<byte> shadowUtf8, DiffRules? rules = null)
    {
        rules ??= DiffRules.Default;
        var options = new JsonDocumentOptions { MaxDepth = rules.MaxDepth };

        var primaryOk = TryParse(primaryUtf8, options, out var primary, out var primaryError);
        var shadowOk = TryParse(shadowUtf8, options, out var shadow, out var shadowError);
        return Finish(primaryOk && shadowOk, primary, shadow, primaryError, shadowError, rules);
    }

    private static bool TryParse(string json, JsonDocumentOptions options, out JsonNode? node, out string? error)
    {
        try
        {
            using var document = JsonDocument.Parse(json, options);
            node = ToNode(document.RootElement.Clone());
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            // JsonException: malformed JSON. InvalidOperationException: the grammar parsed but
            // the document cannot be materialized as a node tree — a property name holding a
            // lone surrogate has no .NET string representation (JsonProperty.Name throws), and
            // a string value whose literal bytes are not valid UTF-8 cannot be decoded.
            // ArgumentException: the input string itself holds an unpaired surrogate, which
            // System.Text.Json cannot transcode to UTF-8 JSON text. Either way the payload
            // is reported as a parse error, never thrown.
            node = null;
            error = ex.Message;
            return false;
        }
    }

    private static bool TryParse(ReadOnlySpan<byte> utf8, JsonDocumentOptions options, out JsonNode? node, out string? error)
    {
        try
        {
            // JsonDocument.Parse needs ReadOnlyMemory; the copy keeps parsing (BOM, trailing data, depth)
            // identical to the string overload.
            using var document = JsonDocument.Parse(utf8.ToArray(), options);
            node = ToNode(document.RootElement.Clone());
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // See the string overload: unmaterializable documents (e.g. lone-surrogate
            // property names) are parse errors, never thrown.
            node = null;
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Materializes a parsed element as a mutable node tree.
    /// </summary>
    /// <remarks>
    /// Duplicate object keys are legal per RFC 8259 but undefined in meaning, and <c>JsonNode.Parse</c> throws
    /// lazily (on first enumeration) when it meets them. Incoming payloads must never crash a comparison, so
    /// duplicates are resolved deterministically here with <b>last-value-wins</b> semantics (as in
    /// JavaScript's <c>JSON.parse</c>): the property keeps the position of its first occurrence and takes
    /// the value of its last. Recursion is bounded because the parser already enforced
    /// <see cref="DiffRules.MaxDepth"/>. <paramref name="element"/> must outlive the call (pass a clone).
    /// </remarks>
    private static JsonNode? ToNode(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var obj = new JsonObject();
                foreach (var property in element.EnumerateObject())
                {
                    obj[property.Name] = ToNode(property.Value); // indexer set replaces: last value wins
                }

                return obj;
            case JsonValueKind.Array:
                var array = new JsonArray();
                foreach (var item in element.EnumerateArray())
                {
                    array.Add(ToNode(item));
                }

                return array;
            case JsonValueKind.Null:
                return null;
            default:
                // Element-backed so numbers keep their raw text for exact decimal comparison.
                // A string whose literal bytes are not valid UTF-8 cannot be decoded at all;
                // reject it here so the document is a parse error rather than throwing when
                // the comparison later materializes the value.
                if (element.ValueKind == JsonValueKind.String)
                {
                    JsonValues.EnsureDecodable(element);
                }

                return JsonValue.Create(element);
        }
    }

    private static JsonComparisonResult Finish(
        bool parsed, JsonNode? primary, JsonNode? shadow, string? primaryError, string? shadowError, DiffRules rules)
    {
        if (!parsed)
        {
            return JsonComparisonResult.FromParseErrors(primaryError, shadowError);
        }

        var walker = new Walker(rules);
        walker.Run(primary, shadow);
        return JsonComparisonResult.FromDiffs(walker.Diffs, walker.Truncation);
    }

    /// <summary>
    /// Per-call state: the rules, the current path (a stack of segments with its formatted length), the collected
    /// diffs and the budget counters.
    /// </summary>
    /// <remarks>
    /// Budgets are checked before anything is materialized: the formatted length of the current path is tracked
    /// segment by segment, so a diff whose path would cross <see cref="DiffRules.MaxOutputBytes"/> is never built.
    /// Exceeding a budget unwinds the recursion with <see cref="BudgetExceededException"/>, which <see cref="Run"/>
    /// turns into the <see cref="DiffKind.ComparisonTruncated"/> marker.
    /// </remarks>
    private sealed class Walker(DiffRules rules)
    {
        private const string TooDeepToDisplay = "<value too deep to display>";

        private readonly List<PathSegment> _path = [];
        private readonly List<PathSegment> _shadowPath = [];
        private readonly List<int> _segmentLengths = [];
        private readonly List<JsonDiff> _diffs = [];
        private int _pathLength = JsonPath.Root.Length;
        private long _outputBytes;
        private long _steps;
        private bool _formattingShadow;

        public IReadOnlyList<JsonDiff> Diffs => _diffs;

        public ComparisonTruncationReason Truncation { get; private set; }

        public void Run(JsonNode? primary, JsonNode? shadow)
        {
            try
            {
                Compare(primary, shadow);
            }
            catch (BudgetExceededException ex)
            {
                Truncation = ex.Reason;
                _diffs.Add(new JsonDiff(JsonPath.Root, DiffKind.ComparisonTruncated, ex.Reason.ToString(), null));
            }
        }

        private void Compare(JsonNode? primary, JsonNode? shadow)
        {
            Step();
            if (rules.IsIgnored(_path))
            {
                return;
            }

            var primaryType = JsonValues.TypeOf(primary);
            var shadowType = JsonValues.TypeOf(shadow);

            if (primaryType == JsonType.Null || shadowType == JsonType.Null)
            {
                if (primaryType != shadowType)
                {
                    Report(DiffKind.NullMismatch, primary, shadow);
                }

                return;
            }

            if (primaryType != shadowType)
            {
                Report(DiffKind.TypeMismatch, primary, shadow);
                return;
            }

            switch (primaryType)
            {
                case JsonType.Object:
                    CompareObjects(primary!.AsObject(), shadow!.AsObject());
                    break;
                case JsonType.Array:
                    CompareArrays(primary!.AsArray(), shadow!.AsArray());
                    break;
                case JsonType.Number:
                    if (!JsonValues.ReadNumber(primary!).IsWithin(JsonValues.ReadNumber(shadow!), rules.NumericTolerance))
                    {
                        Report(DiffKind.ValueMismatch, primary, shadow);
                    }

                    break;
                case JsonType.String:
                    if (!string.Equals(JsonValues.ReadString(primary!), JsonValues.ReadString(shadow!), StringComparison.Ordinal))
                    {
                        Report(DiffKind.ValueMismatch, primary, shadow);
                    }

                    break;
                case JsonType.Boolean:
                    if (JsonValues.ReadBoolean(primary!) != JsonValues.ReadBoolean(shadow!))
                    {
                        Report(DiffKind.ValueMismatch, primary, shadow);
                    }

                    break;
            }
        }

        private void CompareObjects(JsonObject primary, JsonObject shadow)
        {
            foreach (var (name, primaryValue) in primary)
            {
                Push(PathSegment.Property(name));
                Step(); // inspecting a member costs traversal work even when it is ignored or one-sided
                if (shadow.TryGetPropertyValue(name, out var shadowValue))
                {
                    Compare(primaryValue, shadowValue);
                }
                else if (!rules.IsIgnored(_path))
                {
                    ReportMissing(primaryValue);
                }

                Pop();
            }

            foreach (var (name, shadowValue) in shadow)
            {
                if (primary.ContainsKey(name))
                {
                    continue;
                }

