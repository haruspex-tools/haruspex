using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>One reading of a scalar function's body as the server inlines it for a call (<c>Typer.InlinedFunctions.cs</c>).</summary>
/// <param name="parameters">What each parameter is, by name.</param>
internal sealed class InlinedBody(IReadOnlyDictionary<LocalName, InlinedVariable> parameters)
{
    /// <summary>What each parameter is, by name.</summary>
    public IReadOnlyDictionary<LocalName, InlinedVariable> Parameters { get; } = parameters;

    /// <summary>What is worked out of the body's expressions, which holds for this call's arguments only.</summary>
    public FoldingAnswers Folding { get; } = new();
}
