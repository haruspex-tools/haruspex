namespace Haruspex.SqlServer.Inference;

/// <summary>What a parameter or variable is in the body of a scalar function the server inlines (<c>Typer.InlinedFunctions.cs</c>).</summary>
internal enum InlinedVariable
{
    /// <summary>A parameter whose argument is never folded.</summary>
    NeverFolded,

    /// <summary>A parameter whose argument is a literal other than NULL.</summary>
    NotNullLiteral,

    /// <summary>A parameter with any other argument, or a variable never set.</summary>
    MayFold,
}
