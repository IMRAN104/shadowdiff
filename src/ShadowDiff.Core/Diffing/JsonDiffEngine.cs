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

                Push(PathSegment.Property(name));
                Step();
                if (!rules.IsIgnored(_path))
                {
                    ReportExtra(shadowValue);
                }

                Pop();
            }
        }

        private void CompareArrays(JsonArray primary, JsonArray shadow)
        {
            if (primary.Count != shadow.Count)
            {
                if (rules.IsHidden(_path))
                {
                    // The lengths are example values too: a redacted array does not disclose its cardinality.
                    ReportText(DiffKind.ArrayLengthMismatch, DiffRules.RedactedPlaceholder, DiffRules.RedactedPlaceholder);
                }
                else
                {
                    ReportText(
                        DiffKind.ArrayLengthMismatch,
                        primary.Count.ToString(CultureInfo.InvariantCulture),
                        shadow.Count.ToString(CultureInfo.InvariantCulture));
                }
            }

            if (rules.IsOrderInsensitive(_path))
            {
                CompareUnordered(primary, shadow);
                return;
            }

            var common = Math.Min(primary.Count, shadow.Count);
            for (var i = 0; i < common; i++)
            {
                Push(PathSegment.Item(i));
                Compare(primary[i], shadow[i]);
                Pop();
            }
        }

        /// <summary>
        /// Multiset comparison. Elements are paired by a maximum matching under <see cref="Equivalent"/>
        /// (<see cref="MatchUnordered"/>), so the outcome never depends on element order: if every element can be
        /// paired with an equivalent one, no diffs are reported. Matched elements produce no diffs. Still-unmatched
        /// elements are paired by a deterministic, order-independent rule (see <see cref="PairLeftovers"/>)
        /// and compared structurally, so the reported diffs — not just the equivalence verdict — are independent
        /// of either side's element order, and a single changed field still surfaces as a precise diff (reported
        /// at the primary element's index). Elements left over after pairing are reported as missing / extra.
        /// </summary>
        private void CompareUnordered(JsonArray primary, JsonArray shadow)
        {
            MatchUnordered(primary, shadow, stopOnFirstFailure: false, out var matchOfPrimary, out var matchOfShadow);
            var unmatchedPrimary = Enumerable.Range(0, primary.Count).Where(i => matchOfPrimary[i] < 0).ToList();
            var unmatchedShadow = Enumerable.Range(0, shadow.Count).Where(j => matchOfShadow[j] < 0).ToList();

            var (pairs, missing, extra) = PairLeftovers(primary, shadow, unmatchedPrimary, unmatchedShadow);
            foreach (var (i, j) in pairs)
            {
                // The diff is reported at the primary index, but the shadow element is tracked at its
                // own index so redaction of its example is checked against the path it came from.
                PushPair(PathSegment.Item(i), PathSegment.Item(j));
                Compare(primary[i], shadow[j]);
                Pop();
            }

            foreach (var i in missing)
            {
                Push(PathSegment.Item(i));
                if (!rules.IsIgnored(_path))
                {
                    ReportMissing(primary[i]);
                }

                Pop();
            }

            foreach (var j in extra)
            {
                Push(PathSegment.Item(j));
                if (!rules.IsIgnored(_path))
                {
                    ReportExtra(shadow[j]);
                }

                Pop();
            }
        }

        /// <summary>
        /// Pairs leftover (unmatched) elements of an order-insensitive array deterministically from the two
        /// leftover multisets alone, never from either side's element order: primary leftovers are processed in
        /// canonical-form order and each takes the remaining shadow leftover whose structural comparison would
        /// report the fewest diffs (ties prefer a pair containing a type/null mismatch — it pinpoints a type
        /// change — then canonical order). With many leftovers the speculative comparisons are capped and the
        /// pairing falls back to canonical order on both sides. Pairs, missing and extra are all returned
        /// in the engine's total order (canonical form, raw text, index) so that even their emission
        /// order — which decides what fits under the output budget — is a function of the two multisets,
        /// never of element order. (A diff's PATH still names the element's own index, on whichever
        /// side it was reported.)
        /// </summary>
        private (List<(int Primary, int Shadow)> Pairs, List<int> Missing, List<int> Extra) PairLeftovers(
            JsonArray primary, JsonArray shadow, List<int> unmatchedPrimary, List<int> unmatchedShadow)
        {
            var pairs = new List<(int Primary, int Shadow)>();
            var remainingShadow = unmatchedShadow
                .OrderBy(j => CanonicalElement(shadow[j], j), StringComparer.Ordinal)
                .ThenBy(j => RawForm(shadow[j]), StringComparer.Ordinal).ThenBy(j => j).ToList();

            // Taken-set instead of List.Remove: removing the head element shifts the whole
            // remaining list per pair (quadratic slot moves at body-cap array sizes). Each
            // pairing decision charges the traversal budget like every other loop.
            var taken = new HashSet<int>();
            var speculate = (long)unmatchedPrimary.Count * remainingShadow.Count <= 256;
            var head = 0;

            foreach (var i in unmatchedPrimary
                .OrderBy(i => CanonicalElement(primary[i], i), StringComparer.Ordinal)
                .ThenBy(i => RawForm(primary[i]), StringComparer.Ordinal).ThenBy(i => i))
            {
                while (head < remainingShadow.Count && taken.Contains(remainingShadow[head]))
                {
                    head++;
                }

                if (head >= remainingShadow.Count)
                {
                    break;
                }

                Step();
                var best = remainingShadow[head];
                if (speculate && remainingShadow.Count - taken.Count > 1)
                {
                    var bestCost = int.MaxValue;
                    var bestTyped = false;
                    foreach (var j in remainingShadow)
                    {
                        if (taken.Contains(j))
                        {
                            continue;
                        }

                        var (count, typed) = SpeculativeDiffCount(primary[i], shadow[j], i, j);
                        if (count < bestCost || (count == bestCost && typed && !bestTyped))
                        {
                            best = j;
                            bestCost = count;
                            bestTyped = typed;
                        }
                    }
                }

                pairs.Add((i, best));
                taken.Add(best);
            }

            var pairedPrimary = pairs.Select(p => p.Primary).ToHashSet();
            var missing = unmatchedPrimary.Where(i => !pairedPrimary.Contains(i))
                .OrderBy(i => CanonicalElement(primary[i], i), StringComparer.Ordinal)
                .ThenBy(i => RawForm(primary[i]), StringComparer.Ordinal).ThenBy(i => i).ToList();

            // No final sort for the pairs: the loop above visits primary leftovers in the
            // engine's total order and appends each pair as it is decided, so the list is
            // already in emission order. (Re-deriving the keys here would re-canonicalize
            // every paired element — charged traversal steps spent on no new information.)
            return (pairs, missing, remainingShadow.Where(j => !taken.Contains(j))
                .OrderBy(j => CanonicalElement(shadow[j], j), StringComparer.Ordinal)
                .ThenBy(j => RawForm(shadow[j]), StringComparer.Ordinal).ThenBy(j => j).ToList());
        }

        /// <summary>
        /// Runs a throwaway structural comparison of a leftover pair and reports how many diffs it would
        /// produce and whether any is a type/null mismatch. The speculative diffs are removed afterwards and
        /// every piece of accounting they touched is restored — path stacks, segment lengths, path length
        /// and output bytes — so speculation never consumes the real comparison's budgets. Only traversal
        /// steps stay charged (conservative). A budget exception during speculation counts as "many".
        /// </summary>
        private (int Count, bool HasTypeMismatch) SpeculativeDiffCount(JsonNode? primary, JsonNode? shadow, int primaryIndex, int shadowIndex)
        {
            var diffsBefore = _diffs.Count;
            var pathBefore = _path.Count;
            var shadowPathBefore = _shadowPath.Count;
            var segmentLengthsBefore = _segmentLengths.Count;
            var pathLengthBefore = _pathLength;
            var outputBytesBefore = _outputBytes;
            var truncated = false;
            PushPair(PathSegment.Item(primaryIndex), PathSegment.Item(shadowIndex));
            try
            {
                Compare(primary, shadow);
            }
            catch (BudgetExceededException)
            {
                truncated = true;
            }
            finally
            {
                while (_path.Count > pathBefore) _path.RemoveAt(_path.Count - 1);
                while (_shadowPath.Count > shadowPathBefore) _shadowPath.RemoveAt(_shadowPath.Count - 1);
                while (_segmentLengths.Count > segmentLengthsBefore) _segmentLengths.RemoveAt(_segmentLengths.Count - 1);
                _pathLength = pathLengthBefore;
                _outputBytes = outputBytesBefore;
            }

            var added = _diffs.GetRange(diffsBefore, _diffs.Count - diffsBefore);
            _diffs.RemoveRange(diffsBefore, _diffs.Count - diffsBefore);
            return (truncated ? int.MaxValue / 2 : added.Count,
                added.Any(d => d.Kind is DiffKind.TypeMismatch or DiffKind.NullMismatch));
        }

        /// <summary>
        /// Maximum matching of the elements of two order-insensitive arrays under <see cref="Equivalent"/>: per element
        /// of each side, the index of its partner on the other side or -1. Returns whether every primary element is
        /// matched.
        /// </summary>
        /// <remarks>
        /// The matching is seeded with exact canonical matches (key order and number formatting normalized, ignored
        /// sub-paths excluded), which settles the common case in linear work. At tolerance 0 canonical equality is
        /// equivalence, so the seed is already maximum. With a tolerance, Kuhn's augmenting paths are then searched
        /// from every unmatched primary element; an augmenting path may re-pair seeded elements, so the result is a
        /// true maximum matching rather than "exact first, then whatever is left". Roots and candidates are examined
        /// in canonical-form order, so when several maximum matchings exist the chosen one depends only on the two
        /// element multisets — never on either array's element order. Every candidate examination in the
        /// augmenting-path search (including candidates skipped as already visited) charges the traversal-step
        /// budget, so adversarial inputs truncate instead of hanging. With
        /// <paramref name="stopOnFirstFailure"/> the search returns <see langword="false"/> as soon as a primary element
        /// cannot be matched, leaving the matching partial (for callers that only need to know whether every primary
        /// element can be matched).
        /// </remarks>
        private bool MatchUnordered(
            JsonArray primary, JsonArray shadow, bool stopOnFirstFailure, out int[] matchOfPrimary, out int[] matchOfShadow)
        {
            // Locals (not the out parameters) so the augmenting-path local function can capture them.
            var ofPrimary = matchOfPrimary = new int[primary.Count];
            var ofShadow = matchOfShadow = new int[shadow.Count];
            Array.Fill(ofPrimary, -1);
            Array.Fill(ofShadow, -1);

            var shadowKeys = new string[shadow.Count];
            var shadowRaw = new string[shadow.Count];
            var available = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
            var groups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (var j = 0; j < shadow.Count; j++)
            {
                var key = shadowKeys[j] = CanonicalElement(shadow[j], j);
                shadowRaw[j] = RawForm(shadow[j]);
                if (!groups.TryGetValue(key, out var indices))
                {
                    groups[key] = indices = new List<int>();
                }

                indices.Add(j);
            }

            // Canonically tied shadow elements (1 vs 1.0) are interchangeable as matches but
            // NOT as leftovers: the survivor's spelling decides its example cost, so under a
            // tight output budget the report would follow input order. Consume each group in
            // raw-text order — a function of the multiset — so the leftover set is too.
            foreach (var (key, indices) in groups)
            {
                indices.Sort((a, b) =>
                {
                    var byRaw = string.CompareOrdinal(shadowRaw[a], shadowRaw[b]);
                    return byRaw != 0 ? byRaw : a.CompareTo(b);
                });
                available[key] = new Queue<int>(indices);
            }

            var primaryKeys = new string[primary.Count];
            var primaryRaw = new string[primary.Count];
            for (var i = 0; i < primary.Count; i++)
            {
                primaryKeys[i] = CanonicalElement(primary[i], i);
                primaryRaw[i] = RawForm(primary[i]);
            }

