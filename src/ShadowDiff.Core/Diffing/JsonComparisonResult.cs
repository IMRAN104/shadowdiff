using System.Collections.ObjectModel;

namespace ShadowDiff.Core.Diffing;

/// <summary>
/// Outcome of comparing two raw JSON payloads. A payload that is not valid JSON is reported as a
/// parse error rather than as a diff, so callers can count "not comparable" separately from "drifted".
/// </summary>
public sealed class JsonComparisonResult
{
    private JsonComparisonResult(
        IReadOnlyList<JsonDiff> diffs,
        string? primaryParseError,
        string? shadowParseError,
        ComparisonTruncationReason truncationReason = ComparisonTruncationReason.None)
    {
        Diffs = diffs;
        PrimaryParseError = primaryParseError;
        ShadowParseError = shadowParseError;
        TruncationReason = truncationReason;
    }

    /// <summary>
    /// Differences found. Always empty when either side failed to parse. When <see cref="IsTruncated"/>, the last
    /// entry is a <see cref="DiffKind.ComparisonTruncated"/> marker.
    /// </summary>
    public IReadOnlyList<JsonDiff> Diffs { get; }

    /// <summary>Parser error message for the primary payload, or <see langword="null"/> if it parsed.</summary>
    public string? PrimaryParseError { get; }

    /// <summary>Parser error message for the shadow payload, or <see langword="null"/> if it parsed.</summary>
    public string? ShadowParseError { get; }

    /// <summary><see langword="true"/> when both payloads parsed and were compared.</summary>
    public bool Compared => PrimaryParseError is null && ShadowParseError is null;

    /// <summary>
    /// <see langword="true"/> when both payloads parsed, the comparison ran to completion and found no differences.
    /// </summary>
    public bool IsEquivalent => Compared && !IsTruncated && Diffs.Count == 0;

    /// <summary>
    /// <see langword="true"/> when the comparison stopped early because a per-comparison budget was exceeded.
    /// <see cref="Diffs"/> then ends with a <see cref="DiffKind.ComparisonTruncated"/> marker.
    /// </summary>
    public bool IsTruncated => TruncationReason != ComparisonTruncationReason.None;

    /// <summary>The budget that stopped the comparison, or <see cref="ComparisonTruncationReason.None"/>.</summary>
    public ComparisonTruncationReason TruncationReason { get; }

    internal static JsonComparisonResult FromDiffs(IReadOnlyList<JsonDiff> diffs, ComparisonTruncationReason truncation) =>
        new(diffs, null, null, truncation);

    internal static JsonComparisonResult FromParseErrors(string? primaryError, string? shadowError) =>
        new(ReadOnlyCollection<JsonDiff>.Empty, primaryError, shadowError);
}
