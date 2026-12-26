namespace Haruspex.SqlServer.Inference;

/// <summary>What is known of every value a column sends, whatever its type (<c>Typer.NullColumns.cs</c>).</summary>
internal enum SentContent
{
    /// <summary>Nothing: any value of its type.</summary>
    Any,

    /// <summary>NULL alone, which fits every type.</summary>
    Null,

    /// <summary>The empty string alone, or NULL, which fits every type but a decimal and a <c>uniqueidentifier</c> (8114).</summary>
    Empty,
}
