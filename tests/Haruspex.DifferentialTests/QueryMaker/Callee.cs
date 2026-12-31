namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>A procedure of the schema that generated ones call. Its text is part of the schema's script, so haruspex and the server both see it.</summary>
/// <param name="Procedure">The procedure.</param>
/// <param name="Columns">The columns of the one result set it returns, in order; empty when that is <c>FOR JSON</c>.</param>
internal sealed record Callee(GeneratedProcedure Procedure, IReadOnlyList<(string Name, Family Family)> Columns)
{
    public string Name => Procedure.Name;

    /// <summary>Whether its rows can be written by <c>INSERT … EXEC</c> and declared by <c>WITH RESULT SETS</c>, as those of <c>FOR JSON</c> can't.</summary>
    public bool ReturnsRows => Columns.Count > 0;

    /// <summary>The batch that creates it.</summary>
    public string Script => $"\n{Procedure.Text}GO\n";

    /// <summary>Every callee one move smaller, whose columns may no longer be the ones listed: only the generator reads those.</summary>
    public IEnumerable<Callee> Smaller()
    {
        foreach (var body in Shrinker.Smaller(Procedure.Body))
            yield return this with { Procedure = Procedure with { Body = body } };
    }
}
