using System.Globalization;
using System.Text;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>A claim a call broke: the procedure, the data and arguments it broke on, and what broke.</summary>
/// <param name="Signature">
/// The claim and where, with row indexes and column names left out, by which failures are told apart and a shrunk case is held
/// to the same one: a claim broken in two columns of one procedure, or two procedures, is most likely one cause.
/// </param>
internal sealed record Finding(string Signature, string Message, GeneratedProcedure Procedure, Node Body, DataSet Data, IReadOnlyList<Argument> Arguments)
{
    public bool Shrunk { get; init; }

    public int Tries { get; init; }

    /// <summary>Whether SQL Server created the procedure, which a shrunk one must then be too: a crash alone would do for one it refuses.</summary>
    public bool Created { get; init; }

    /// <summary>Whether haruspex was told the options of the callers' sessions (<see cref="CallerSession"/>).</summary>
    public bool Declared { get; init; }

    /// <summary>Whether the finding, shrunk, is <paramref name="known"/>: the same claim, broken by a procedure of the same shape.</summary>
    public bool Is(KnownCase known, int seed) =>
        Batch.SameClaim(Signature, known.Claim) && CaseShape.Of(Script(seed)) == CaseShape.Of(known.Script);

    /// <summary>Whether the run's time was over before the finding was as small as it gets.</summary>
    public bool CutShort { get; init; }

    /// <summary>
    /// Whether nothing can say if the finding is one of <paramref name="cases"/>: the time was over before it was shrunk, so its shape
    /// isn't a case's yet, and an open case breaks the same claim. One whose claim no open case breaks is new whatever its shape, but for a module
    /// refused for another error than the one named: until it is shrunk, that may be a second fault of it.
    /// </summary>
    public bool IsNotJudged(IEnumerable<KnownCase> cases) => CutShort && (RefusalCheck.IsOfAnotherError(Signature) || cases.Any(k => k.IsOpen && Batch.SameClaim(k.Claim, Signature)));

    /// <summary>The finding as one script that makes the schema and the rows, creates the procedure and calls it, laid out as a case is kept.</summary>
    public string Script(int seed)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"-- Query maker, seed {seed}, {Procedure.Name}, data set {Data.Name}{(Shrunk ? $", shrunk in {Tries} tries" : ", not shrunk")}.\n");
        text.Append(CultureInfo.InvariantCulture, $"-- {Message}\n");
        // Kept as a case (KnownCase), it needs its reason and the server's answer, which only a person who ran it can write.
        text.Append(CultureInfo.InvariantCulture, $"-- claim: {Signature}\n-- status: open\n-- session: {(Declared ? "declared" : "undeclared")}\n-- reason:\n-- server:\n");
        // The schema's persisted computed column needs QUOTED_IDENTIFIER on, which plain sqlcmd leaves off (1934).
        text.Append("SET QUOTED_IDENTIFIER ON;\nGO\n");
        text.Append(Data.Schema.Script.TrimEnd()).Append('\n');
        foreach (var row in Data.Rows)
            text.Append(row.Insert).Append('\n');
        if (Data.Rows.Count > 0)
            text.Append("GO\n");
        text.Append(Procedure.Create(Body)).Append("GO\n");
        text.Append("EXEC ").Append(Procedure.Name);
        text.Append(string.Join(",", Arguments.Select(a => $" {a.Name} = {a.Sql}")));
        text.Append(";\n");
        return text.ToString();
    }
}
