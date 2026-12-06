namespace ShadowDiff.Core.Diffing;

/// <summary>Which per-comparison budget stopped a comparison early, if any.</summary>
public enum ComparisonTruncationReason
{
    /// <summary>The comparison ran to completion.</summary>
    None,

    /// <summary><see cref="DiffRules.MaxDiffs"/> diffs were emitted and another one was found.</summary>
    MaxDiffs,

    /// <summary>Emitting the next diff would exceed <see cref="DiffRules.MaxOutputBytes"/> of path and example text.</summary>
    MaxOutputBytes,

    /// <summary>The walk visited more than <see cref="DiffRules.MaxTraversalSteps"/> nodes.</summary>
    MaxTraversalSteps,
}
