namespace Haruspex.SqlServer.Inference;

/// <summary>What is known of every value a column sends, whatever its type (<c>Typer.NullColumns.cs</c>).</summary>
internal enum SentContent
{
    /// <summary>Nothing: any value of its type.</summary>
    Any,

    /// <summary>NULL alone, which is never cut and never fails to fit: only its type can be refused (11538).</summary>
    Null,

    /// <summary>The empty string alone, or NULL, which is never cut, and fits no decimal and no <c>uniqueidentifier</c> (8114), nor a <c>json</c> (13609).</summary>
    Empty,
}
