namespace ShadowDiff.Core.Diffing;

/// <summary>The category of a difference between a primary and a shadow JSON document.</summary>
public enum DiffKind
{
    /// <summary>Both sides hold a value of the same JSON type, but the values differ.</summary>
    ValueMismatch,

    /// <summary>Both sides hold non-null values of different JSON types (e.g. string vs number).</summary>
    TypeMismatch,

    /// <summary>
    /// An object property exists in the primary response but not in the shadow response, or (for an
    /// order-insensitive array) a primary element has no counterpart in the shadow array.
    /// </summary>
    MissingInShadow,

    /// <summary>
    /// An object property exists in the shadow response but not in the primary response, or (for an
    /// order-insensitive array) a shadow element has no counterpart in the primary array.
    /// </summary>
    ExtraInShadow,

    /// <summary>Both sides hold arrays of different lengths.</summary>
    ArrayLengthMismatch,

    /// <summary>Exactly one side holds JSON <c>null</c> at a path where the other holds a value.</summary>
    NullMismatch,

    /// <summary>
    /// Not a difference in the documents: the comparison stopped early because a per-comparison budget
    /// (<see cref="DiffRules.MaxDiffs"/>, <see cref="DiffRules.MaxOutputBytes"/> or
    /// <see cref="DiffRules.MaxTraversalSteps"/>) was exceeded. Always the last entry, at path <c>$</c>, with the
    /// exceeded budget's name as the primary value. The diffs before it are a correct but incomplete prefix.
    /// </summary>
    ComparisonTruncated,
}
