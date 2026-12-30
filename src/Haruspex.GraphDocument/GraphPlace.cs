namespace Haruspex.GraphDocument;

/// <summary>A place in a source file.</summary>
/// <param name="File">The path relative to the source's root, with <c>/</c> on every platform.</param>
/// <param name="Line">The 1-based line.</param>
/// <param name="Column">The 1-based column.</param>
public sealed record GraphPlace(string File, int Line, int Column)
{
    /// <summary>By file, ordinally, then by line and column.</summary>
    public static IComparer<GraphPlace?> InSourceOrder { get; } = Comparer<GraphPlace?>.Create((a, b) =>
    {
        if (a is null || b is null)
            return (a is null ? 0 : 1).CompareTo(b is null ? 0 : 1);
        var file = string.CompareOrdinal(a.File, b.File);
        return file != 0 ? file : (a.Line, a.Column).CompareTo((b.Line, b.Column));
    });

    /// <summary><c>file:line:column</c>.</summary>
    public override string ToString() => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{File}:{Line}:{Column}");
}
