namespace Haruspex.SqlServer.Inference;

/// <summary>
/// A string holding JSON: what a JSON value becomes once a driver returns it as a column, once it passes through a
/// scalar function, or when FOR JSON builds it without its array wrapper; and what a column declared to hold JSON of a schema
/// holds.
/// </summary>
/// <param name="Content">
/// What the text parses to when it was built here or declared, which <c>json_query</c> makes live again; null when unknown.
/// </param>
internal sealed record JsonTextShape(Shape? Content = null) : Shape
{
    /// <summary>What the text parses to, never an <see cref="OpaqueShape"/>.</summary>
    public Shape? Content { get; init => field = value?.Stated(); } = Content?.Stated();

    /// <summary>
    /// The string the text is as a SQL value, when it is a column's, of the column's own type (a declared column's
    /// <c>varchar(4000)</c>), or an expression's over one, of the expression's; null for text that is <c>nvarchar(max)</c>, as JSON
    /// built here is. What an expression over it, such as <c>LEN</c> or a concatenation, is typed from, and what says whether a
    /// conversion may cut it.
    /// </summary>
    public ScalarShape? Text { get; init; }

    /// <summary>
    /// Whether the type is known. It isn't where an expression combined JSON that may be <c>nvarchar(max)</c> or <c>nvarchar(4000)</c>, as
    /// <c>json_query</c>'s is by its argument: <see cref="Text"/> is null then, and nothing is typed from it.
    /// </summary>
    public bool IsTypeKnown { get; init; } = true;
}
