namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>A generated procedure: its name, parameters and body, and the forms it uses (for the batch's counts).</summary>
internal sealed record GeneratedProcedure(string Name, IReadOnlyList<Parameter> Parameters, Node Body, IReadOnlyList<string> Forms)
{
    /// <summary>The procedure's <c>CREATE PROCEDURE</c>.</summary>
    public string Text => Create(Body);

    /// <summary>The <c>CREATE PROCEDURE</c> with <paramref name="body"/> in place of the generated one, as the shrinker tries it.</summary>
    public string Create(Node body)
    {
        var parameters = Parameters.Count == 0 ? "" : "\n    " + string.Join(",\n    ", Parameters.Select(p => $"{p.Name} {p.Type}"));
        return $"CREATE PROCEDURE {Name}{parameters}\nAS\nSET NOCOUNT ON;\n{body}\n";
    }

    /// <summary>Whether the procedure uses a form haruspex doesn't model, put there on purpose (<see cref="Generator.UnmodelledShare"/>).</summary>
    public bool Unmodelled => Forms.Any(f => f.StartsWith("unmodelled:", StringComparison.Ordinal));

    /// <summary>Whether the procedure writes, so a call runs in a transaction rolled back after it (<see cref="Batch"/>).</summary>
    public bool Writes => Forms.Any(f => f.StartsWith("write:", StringComparison.Ordinal));

    /// <summary>Whether it holds a form the server is likely to refuse, or a pair of types it may (<see cref="Generator.CreationShare"/>).</summary>
    public bool InDoubt => Forms.Any(f => f.StartsWith("refused:", StringComparison.Ordinal) || f.StartsWith("pair:", StringComparison.Ordinal));
}
