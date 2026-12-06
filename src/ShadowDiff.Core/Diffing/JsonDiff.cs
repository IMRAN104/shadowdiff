namespace ShadowDiff.Core.Diffing;

/// <summary>A single difference found at a JSON path.</summary>
/// <param name="Path">Normalized JSON path of the difference, e.g. <c>$.items[2].name</c>.</param>
/// <param name="Kind">The category of the difference.</param>
/// <param name="PrimaryValue">
/// Compact JSON of the primary value (<c>"null"</c> for JSON null), or <see langword="null"/> when the
/// value is absent on the primary side. For <see cref="DiffKind.ArrayLengthMismatch"/> this is the array length.
/// Long values are truncated to <see cref="DiffRules.MaxValueLength"/>.
/// </param>
/// <param name="ShadowValue">Same as <paramref name="PrimaryValue"/>, for the shadow side.</param>
public sealed record JsonDiff(string Path, DiffKind Kind, string? PrimaryValue, string? ShadowValue);
