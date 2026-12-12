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
        private const int MaxSpeculativePairs = 256;

        private readonly List<PathSegment> _path = [];
        private readonly List<PathSegment> _shadowPath = [];
        private readonly List<int> _segmentLengths = [];
        private readonly List<JsonDiff> _diffs = [];
        private int _pathLength = JsonPath.Root.Length;
        private long _outputBytes;
        private long _steps;
        private bool _formattingShadow;

        public IReadOnlyList<JsonDiff> Diffs => _diffs.AsReadOnly();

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
            var remainingShadow = OrderByCanonicalAndRaw(shadow, unmatchedShadow);
            var sortedPrimary = OrderByCanonicalAndRaw(primary, unmatchedPrimary);

            // Taken-set instead of List.Remove: removing the head element shifts the whole
            // remaining list per pair (quadratic slot moves at body-cap array sizes). Each
            // pairing decision charges the traversal budget like every other loop.
            var taken = new HashSet<int>();
            var speculate = (long)sortedPrimary.Count * remainingShadow.Count <= MaxSpeculativePairs;
            var head = 0;

            foreach (var i in sortedPrimary)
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

            // sortedPrimary and remainingShadow are already in the engine's total order
            // (canonical form, raw text, index), so filtering preserves emission order without
            // re-canonicalizing or re-formatting every element.
            var missing = sortedPrimary.Where(i => !pairedPrimary.Contains(i)).ToList();
            var extra = remainingShadow.Where(j => !taken.Contains(j)).ToList();
            return (pairs, missing, extra);
        }

        private List<int> OrderByCanonicalAndRaw(JsonArray array, List<int> indices)
        {
            var keys = new Dictionary<int, string>(indices.Count);
            var groups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            foreach (var index in indices)
            {
                var key = CanonicalElement(array[index], index);
                keys[index] = key;
                if (!groups.TryGetValue(key, out var group))
                {
                    groups[key] = group = new List<int>();
                }

                group.Add(index);
            }

            var raw = ComputeRawForTies(array, groups);
            var ordered = new List<int>(indices);
            ordered.Sort((a, b) =>
            {
                var byKey = string.CompareOrdinal(keys[a], keys[b]);
                if (byKey != 0)
                {
                    return byKey;
                }

                var byRaw = string.CompareOrdinal(raw.GetValueOrDefault(a, string.Empty), raw.GetValueOrDefault(b, string.Empty));
                return byRaw != 0 ? byRaw : a.CompareTo(b);
            });
            return ordered;
        }

        private Dictionary<int, string> ComputeRawForTies(JsonArray array, Dictionary<string, List<int>> groups)
        {
            var raw = new Dictionary<int, string>();
            foreach (var key in groups.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                var group = groups[key];
                if (group.Count <= 1)
                {
                    continue;
                }

                foreach (var index in group)
                {
                    raw[index] = RawForm(array[index]);
                }
            }

            return raw;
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
            var available = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
            var shadowGroups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (var j = 0; j < shadow.Count; j++)
            {
                var key = shadowKeys[j] = CanonicalElement(shadow[j], j);
                if (!shadowGroups.TryGetValue(key, out var indices))
                {
                    shadowGroups[key] = indices = new List<int>();
                }

                indices.Add(j);
            }

            // Canonically tied shadow elements (1 vs 1.0) are interchangeable as matches but
            // NOT as leftovers: the survivor's spelling decides its example cost, so under a
            // tight output budget the report would follow input order. Compute RawForm lazily
            // only for tied groups (charging the step budget) and consume each group in raw-text
            // order so the leftover set is a function of the multiset.
            var shadowRaw = ComputeRawForTies(shadow, shadowGroups);
            foreach (var (key, indices) in shadowGroups)
            {
                if (indices.Count > 1)
                {
                    indices.Sort((a, b) =>
                    {
                        var byRaw = string.CompareOrdinal(shadowRaw[a], shadowRaw[b]);
                        return byRaw != 0 ? byRaw : a.CompareTo(b);
                    });
                }

                available[key] = new Queue<int>(indices);
            }

            var primaryKeys = new string[primary.Count];
            var primaryGroups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (var i = 0; i < primary.Count; i++)
            {
                var key = primaryKeys[i] = CanonicalElement(primary[i], i);
                if (!primaryGroups.TryGetValue(key, out var indices))
                {
                    primaryGroups[key] = indices = new List<int>();
                }

                indices.Add(i);
            }

            var primaryRaw = ComputeRawForTies(primary, primaryGroups);
            var primaryOrder = new int[primary.Count];
            for (var i = 0; i < primary.Count; i++)
            {
                primaryOrder[i] = i;
            }

            Array.Sort(primaryOrder, (a, b) =>
            {
                var byKey = string.CompareOrdinal(primaryKeys[a], primaryKeys[b]);
                if (byKey != 0)
                {
                    return byKey;
                }

                var byRaw = string.CompareOrdinal(primaryRaw.GetValueOrDefault(a, string.Empty), primaryRaw.GetValueOrDefault(b, string.Empty));
                return byRaw != 0 ? byRaw : a.CompareTo(b);
            });

            // Seeding processes primary elements in the same (canonical, raw, index) order
            // the search below uses: with tied primary elements ([1, 1.0]) competing for one
            // shadow match, input order would decide which spelling is left over — and with
            // it, under a tight output budget, the report. In this order the leftover set
            // is a function of the two multisets on BOTH sides.
            var freeShadow = shadow.Count;
            foreach (var i in primaryOrder)
            {
                if (available.TryGetValue(primaryKeys[i], out var indices) && indices.TryDequeue(out var j))
                {
                    ofPrimary[i] = j;
                    ofShadow[j] = i;
                    freeShadow--;
                }
                else if (stopOnFirstFailure && rules.NumericTolerance == 0m)
                {
                    return false;
                }
            }

            if (rules.NumericTolerance == 0m)
            {
                return !ofPrimary.Contains(-1);
            }

            // With a tolerance, several maximum matchings can exist and they leave different
            // leftovers — so the search order decides the report. Both the roots and the
            // candidates are examined in canonical-form order, ties broken by raw text
            // (index only between byte-identical elements), which makes the chosen matching
            // a function of the two multisets alone: permuting either array cannot change
            // which elements are left over, and therefore cannot change the report.
            if (freeShadow == 0 || !ofPrimary.Contains(-1))
            {
                // Nothing left to search: every primary element is seeded, or no shadow
                // element is free for an augmenting path to end at. (Also skips the sorts
                // below for fully seeded comparisons.)
                return !ofPrimary.Contains(-1);
            }

            var shadowOrder = new int[shadow.Count];
            for (var j = 0; j < shadow.Count; j++)
            {
                shadowOrder[j] = j;
            }

            Array.Sort(shadowOrder, (a, b) =>
            {
                var byKey = string.CompareOrdinal(shadowKeys[a], shadowKeys[b]);
                if (byKey != 0)
                {
                    return byKey;
                }

                var byRaw = string.CompareOrdinal(shadowRaw.GetValueOrDefault(a, string.Empty), shadowRaw.GetValueOrDefault(b, string.Empty));
                return byRaw != 0 ? byRaw : a.CompareTo(b);
            });

            var visitedStamp = new int[shadow.Count];
            var stamp = 0;
            var frames = new List<(int Primary, int Next, int Via)>();
            foreach (var root in primaryOrder)
            {
                if (freeShadow == 0)
                {
                    break;
                }

                if (ofPrimary[root] >= 0)
                {
                    continue;
                }

                if (Augment(root, ++stamp))
                {
                    freeShadow--;
                }
                else if (stopOnFirstFailure)
                {
                    return false;
                }
            }

            return !ofPrimary.Contains(-1);

            // Iterative DFS for an augmenting path from `start`, so long paths cannot exhaust the stack. Each frame is
            // a primary element, the next position in the canonical candidate order to try, and the shadow element
            // through which it was reached.
            bool Augment(int start, int currentStamp)
            {
                frames.Clear();
                frames.Add((start, 0, -1));
                while (frames.Count > 0)
                {
                    var top = frames.Count - 1;
                    var (node, nextPos, via) = frames[top];
                    if (nextPos >= shadowOrder.Length)
                    {
                        frames.RemoveAt(top);
                        continue;
                    }

                    frames[top] = (node, nextPos + 1, via);
                    var next = shadowOrder[nextPos];
                    Step(); // every candidate examination is charged, including visited/self skips
                    if (visitedStamp[next] == currentStamp || ofPrimary[node] == next)
                    {
                        continue;
                    }
                    PushPair(PathSegment.Item(node), PathSegment.Item(next));
                    var compatible = Equivalent(primary[node], shadow[next]);
                    Pop();
                    if (!compatible)
                    {
                        continue;
                    }

                    visitedStamp[next] = currentStamp;
                    if (ofShadow[next] >= 0)
                    {
                        frames.Add((ofShadow[next], 0, next));
                        continue;
                    }

                    // Each frame's primary element takes the shadow element through which the next frame was reached.
                    var take = next;
                    for (var k = top; k >= 0; k--)
                    {
                        ofPrimary[frames[k].Primary] = take;
                        ofShadow[take] = frames[k].Primary;
                        take = frames[k].Via;
                    }

                    return true;
                }

                return false;
            }
        }

        /// <summary>
        /// Whether <see cref="Compare"/> would report no diffs for the pair at the current path: numbers within
        /// <see cref="DiffRules.NumericTolerance"/>, other scalars exact, objects and arrays recursively (nested
        /// order-insensitive arrays by perfect matching), ignored sub-paths equal to anything. Charges the
        /// traversal-step budget like the walk itself.
        /// </summary>
        private bool Equivalent(JsonNode? primary, JsonNode? shadow)
        {
            Step();
            if (rules.IsIgnored(_path))
            {
                return true;
            }

            var type = JsonValues.TypeOf(primary);
            if (type != JsonValues.TypeOf(shadow))
            {
                return false;
            }

            return type switch
            {
                JsonType.Null => true,
                JsonType.Object => EquivalentObjects(primary!.AsObject(), shadow!.AsObject()),
                JsonType.Array => EquivalentArrays(primary!.AsArray(), shadow!.AsArray()),
                JsonType.Number => JsonValues.ReadNumber(primary!).IsWithin(JsonValues.ReadNumber(shadow!), rules.NumericTolerance),
                JsonType.String => string.Equals(JsonValues.ReadString(primary!), JsonValues.ReadString(shadow!), StringComparison.Ordinal),
                JsonType.Boolean => JsonValues.ReadBoolean(primary!) == JsonValues.ReadBoolean(shadow!),
                _ => true,
            };
        }

        private bool EquivalentObjects(JsonObject primary, JsonObject shadow)
        {
            foreach (var (name, primaryValue) in primary)
            {
                Push(PathSegment.Property(name));
                Step();
                var equivalent = shadow.TryGetPropertyValue(name, out var shadowValue)
                    ? Equivalent(primaryValue, shadowValue)
                    : rules.IsIgnored(_path);
                Pop();
                if (!equivalent)
                {
                    return false;
                }
            }

            foreach (var (name, _) in shadow)
            {
                if (primary.ContainsKey(name))
                {
                    continue;
                }

                Push(PathSegment.Property(name));
                Step();
                var ignored = rules.IsIgnored(_path);
                Pop();
                if (!ignored)
                {
                    return false;
                }
            }

            return true;
        }

        private bool EquivalentArrays(JsonArray primary, JsonArray shadow)
        {
            if (primary.Count != shadow.Count)
            {
                return false; // Compare reports the length mismatch
            }

            if (rules.IsOrderInsensitive(_path))
            {
                return MatchUnordered(primary, shadow, stopOnFirstFailure: true, out _, out _);
            }

            for (var i = 0; i < primary.Count; i++)
            {
                Push(PathSegment.Item(i));
                var equivalent = Equivalent(primary[i], shadow[i]);
                Pop();
                if (!equivalent)
                {
                    return false;
                }
            }

            return true;
        }

        private string CanonicalElement(JsonNode? element, int index)
        {
            var builder = new StringBuilder();
            Push(PathSegment.Item(index));
            WriteCanonical(element, builder);
            Pop();
            return builder.ToString();
        }

        /// <summary>
        /// The element's own JSON text, used only as a deterministic tiebreak between
        /// canonically identical elements (1 vs 1.0): parsed numbers keep their source
        /// spelling, so the text distinguishes spellings the canonical form unifies.
        /// Built by <see cref="JsonValues.RawForm(JsonNode?, Func{bool}?, out bool)"/> from
        /// surrogate-safe primitives — never <see cref="JsonNode.ToJsonString()"/>, which
        /// throws on lone surrogates — and charged against <see cref="DiffRules.MaxTraversalSteps"/>.
        /// </summary>
        private string RawForm(JsonNode? element)
        {
            var raw = JsonValues.RawForm(element, TryStep, out var budgetExceeded);
            if (budgetExceeded)
            {
                throw new BudgetExceededException(ComparisonTruncationReason.MaxTraversalSteps);
            }

            return raw;
        }

        private bool TryStep() => ++_steps <= rules.MaxTraversalSteps;

        private void WriteCanonical(JsonNode? node, StringBuilder builder)
        {
            Step();
            if (rules.IsIgnored(_path))
            {
                builder.Append('~'); // ignored values are equal to anything
                return;
            }

            switch (JsonValues.TypeOf(node))
            {
                case JsonType.Null:
                    builder.Append("null");
                    break;
                case JsonType.Boolean:
                    builder.Append(JsonValues.ReadBoolean(node!) ? "true" : "false");
                    break;
                case JsonType.Number:
                    builder.Append(JsonValues.ReadNumber(node!).ToCanonicalString());
                    break;
                case JsonType.String:
                    AppendQuoted(builder, JsonValues.ReadString(node!));
                    break;
                case JsonType.Object:
                    WriteCanonicalObject(node!.AsObject(), builder);
                    break;
                case JsonType.Array:
                    WriteCanonicalArray(node!.AsArray(), builder);
                    break;
            }
        }

        private void WriteCanonicalObject(JsonObject node, StringBuilder builder)
        {
            builder.Append('{');
            var first = true;
            foreach (var (name, value) in node.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                Push(PathSegment.Property(name));
                if (!rules.IsIgnored(_path))
                {
                    builder.Append(first ? "" : ",");
                    AppendQuoted(builder, name);
                    builder.Append(':');
                    WriteCanonical(value, builder);
                    first = false;
                }

                Pop();
            }

            builder.Append('}');
        }

        private void WriteCanonicalArray(JsonArray node, StringBuilder builder)
        {
            if (!rules.IsOrderInsensitive(_path))
            {
                // Ordered: write straight through instead of copying every element's text up a level.
                builder.Append('[');
                for (var i = 0; i < node.Count; i++)
                {
                    builder.Append(i == 0 ? "" : ",");
                    Push(PathSegment.Item(i));
                    WriteCanonical(node[i], builder);
                    Pop();
                }

                builder.Append(']');
                return;
            }

            var elements = new List<string>(node.Count);
            for (var i = 0; i < node.Count; i++)
            {
                var element = new StringBuilder();
                Push(PathSegment.Item(i));
                WriteCanonical(node[i], element);
                Pop();
                elements.Add(element.ToString());
            }

            // A nested order-insensitive array must canonicalize identically in any order.
            elements.Sort(StringComparer.Ordinal);
            builder.Append('[').AppendJoin(',', elements).Append(']');
        }

        private void Push(PathSegment segment)
        {
            PushUnchecked(segment);
            if (_path.Count > rules.MaxDepth)
            {
                throw new JsonDiffDepthExceededException(JsonPath.Format(_path), rules.MaxDepth);
            }
        }

        /// <summary>Push differing segments for the two sides (paired elements of an order-insensitive array).</summary>
        private void PushPair(PathSegment primarySegment, PathSegment shadowSegment)
        {
            var length = JsonPath.FormattedLength(primarySegment);
            _path.Add(primarySegment);
            _segmentLengths.Add(length);
            _pathLength += length;
            _shadowPath.Add(shadowSegment);
            if (_path.Count > rules.MaxDepth)
            {
                throw new JsonDiffDepthExceededException(JsonPath.Format(_path), rules.MaxDepth);
            }
        }

        /// <summary>Push without the depth check, for example rendering (which has its own depth limit).</summary>
        private void PushUnchecked(PathSegment segment)
        {
            var length = JsonPath.FormattedLength(segment);
            _path.Add(segment);
            _segmentLengths.Add(length);
            _pathLength += length;
            _shadowPath.Add(segment);
        }

        private void Pop()
        {
            var last = _path.Count - 1;
            _pathLength -= _segmentLengths[last];
            _segmentLengths.RemoveAt(last);
            _path.RemoveAt(last);
            _shadowPath.RemoveAt(last);
        }

        /// <summary>The path redaction is checked against: the shadow side's own path while its example is formatted.</summary>
        private List<PathSegment> ActivePath => _formattingShadow ? _shadowPath : _path;

        private void Step()
        {
            if (++_steps > rules.MaxTraversalSteps)
            {
                throw new BudgetExceededException(ComparisonTruncationReason.MaxTraversalSteps);
            }
        }

        private void ReportMissing(JsonNode? primary)
        {
            EnsureRoomForDiff();
            AddDiff(DiffKind.MissingInShadow, Format(primary, shadowSide: false), null);
        }

        private void ReportExtra(JsonNode? shadow)
        {
            EnsureRoomForDiff();
            AddDiff(DiffKind.ExtraInShadow, null, Format(shadow, shadowSide: true));
        }

        private void Report(DiffKind kind, JsonNode? primary, JsonNode? shadow)
        {
            EnsureRoomForDiff();
            AddDiff(kind, Format(primary, shadowSide: false), Format(shadow, shadowSide: true));
        }

        private void ReportText(DiffKind kind, string primaryValue, string shadowValue)
        {
            EnsureRoomForDiff();
            AddDiff(kind, primaryValue, shadowValue);
        }

        /// <summary>Checks the count and path-size budgets before any example or path text is built.</summary>
        private void EnsureRoomForDiff()
        {
            if (_diffs.Count >= rules.MaxDiffs)
            {
                throw new BudgetExceededException(ComparisonTruncationReason.MaxDiffs);
            }

            if (_outputBytes + (2L * _pathLength) > rules.MaxOutputBytes)
            {
                throw new BudgetExceededException(ComparisonTruncationReason.MaxOutputBytes);
            }
        }

        private void AddDiff(DiffKind kind, string? primaryValue, string? shadowValue)
        {
            var bytes = 2L * (_pathLength + (primaryValue?.Length ?? 0) + (shadowValue?.Length ?? 0));
            if (_outputBytes + bytes > rules.MaxOutputBytes)
            {
                throw new BudgetExceededException(ComparisonTruncationReason.MaxOutputBytes);
            }

            _outputBytes += bytes;
            _diffs.Add(new JsonDiff(JsonPath.Format(_path), kind, primaryValue, shadowValue));
        }

        /// <summary>
        /// Compact JSON for an example value at the current path (<c>"null"</c> for JSON null), written by a bounded
        /// writer that stops once <see cref="DiffRules.MaxValueLength"/> is exceeded, so a large subtree is never fully
        /// serialized.
        /// </summary>
        /// <remarks>
        /// Redaction happens here, before any example text exists: a value at or below a redacted or ignored path is
        /// written as <see cref="DiffRules.RedactedPlaceholder"/>, at any depth inside the reported value. This is what
        /// keeps a sensitive child out of the example when its parent is reported wholesale (missing, extra, type or
        /// null mismatch).
        /// </remarks>
        private string Format(JsonNode? node, bool shadowSide)
        {
            _formattingShadow = shadowSide;
            if (rules.IsHidden(ActivePath))
            {
                return DiffRules.RedactedPlaceholder;
            }

            var limit = rules.MaxValueLength;
            var builder = new StringBuilder(Math.Min(limit + 8, 64));
            return WriteDisplay(node, builder, limit, depth: 0)
                ? JsonValues.Truncate(builder.ToString(), limit)
                : TooDeepToDisplay;
        }

        /// <summary>
        /// Writes <paramref name="node"/> until <paramref name="builder"/> holds more than <paramref name="limit"/>
        /// characters (the caller truncates). Returns <see langword="false"/> if the value is nested too deeply.
        /// </summary>
        private bool WriteDisplay(JsonNode? node, StringBuilder builder, int limit, int depth)
        {
            Step();
            if (depth > rules.MaxDepth)
            {
                return false;
            }

            switch (JsonValues.TypeOf(node))
            {
                case JsonType.Null:
                    AppendBounded(builder, "null", limit);
                    return true;
                case JsonType.String:
                    AppendQuotedBounded(builder, JsonValues.ReadString(node!), limit);
                    return true;
                case JsonType.Number:
                case JsonType.Boolean:
                    AppendBounded(builder, JsonValues.FormatScalar(node!), limit);
                    return true;
                case JsonType.Object:
                    builder.Append('{');
                    var first = true;
                    foreach (var (name, value) in node!.AsObject())
                    {
                        if (builder.Length > limit)
                        {
                            return true;
                        }

                        builder.Append(first ? "" : ",");
                        first = false;
                        AppendQuotedBounded(builder, name, limit);
                        builder.Append(':');
                        PushUnchecked(PathSegment.Property(name));
                        var ok = WriteDisplayChild(value, builder, limit, depth + 1);
                        Pop();
                        if (!ok)
                        {
                            return false;
                        }
                    }

                    builder.Append('}');
                    return true;
                case JsonType.Array:
                    builder.Append('[');
                    var array = node!.AsArray();
                    for (var i = 0; i < array.Count; i++)
                    {
                        if (builder.Length > limit)
                        {
                            return true;
                        }

                        builder.Append(i == 0 ? "" : ",");
                        PushUnchecked(PathSegment.Item(i));
                        var ok = WriteDisplayChild(array[i], builder, limit, depth + 1);
                        Pop();
                        if (!ok)
                        {
                            return false;
                        }
                    }

                    builder.Append(']');
                    return true;
                default:
                    return true;
            }
        }

        /// <summary>Writes a child whose segment is already pushed, redacting it if its path is hidden.</summary>
        private bool WriteDisplayChild(JsonNode? node, StringBuilder builder, int limit, int depth)
        {
            if (rules.IsHidden(ActivePath))
            {
                AppendBounded(builder, DiffRules.RedactedPlaceholder, limit);
                return true;
            }

            return WriteDisplay(node, builder, limit, depth);
        }

        private static void AppendBounded(StringBuilder builder, string text, int limit)
        {
            var room = limit + 1 - builder.Length;
            if (room > 0)
            {
                builder.Append(text, 0, Math.Min(text.Length, room));
            }
        }

        /// <summary>Appends a JSON string literal, encoding only the prefix that can still be displayed.</summary>
        private static void AppendQuotedBounded(StringBuilder builder, string value, int limit)
        {
            builder.Append('"');
            var room = limit + 1 - builder.Length;
            if (room <= 0)
            {
                return;
            }

            var take = Math.Min(value.Length, room);
            if (take < value.Length && take > 0 && char.IsHighSurrogate(value[take - 1]))
            {
                take--; // never split a surrogate pair
            }

            builder.Append(JsonValues.Encode(value.AsSpan(0, take)));
            if (take == value.Length)
            {
                builder.Append('"');
            }
            else
            {
                // Content was omitted. The caller's truncator adds the ellipsis only when
                // the built text EXCEEDS the limit — but the surrogate backup above can
                // leave the builder at or under the limit despite the omission. Append the
                // ellipsis now as the overflow signal; the truncator normalizes the result.
                builder.Append('…');
            }
        }

        private static void AppendQuoted(StringBuilder builder, string value) =>
            builder.Append('"').Append(JsonValues.EncodeDefault(value)).Append('"');
    }

    /// <summary>Unwinds the walk when a per-comparison budget is exceeded; never escapes <see cref="Walker.Run"/>.</summary>
#pragma warning disable CA1032, CA1064 // Private control-flow exception: no public constructors or visibility needed.
    private sealed class BudgetExceededException(ComparisonTruncationReason reason) : Exception
#pragma warning restore CA1032, CA1064
    {
        public ComparisonTruncationReason Reason { get; } = reason;
    }
}
