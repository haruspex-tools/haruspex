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

    /// <summary>The finding as one script that makes the schema and the rows, creates the procedure and calls it.</summary>
    public string Script(int seed)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"-- Query maker (QM1), seed {seed}, {Procedure.Name}, data set {Data.Name}{(Shrunk ? $", shrunk in {Tries} tries" : ", not shrunk")}.\n");
        text.Append(CultureInfo.InvariantCulture, $"-- {Message}\n");
        // The schema's persisted computed column needs QUOTED_IDENTIFIER on, which plain sqlcmd leaves off (1934).
        text.Append("SET QUOTED_IDENTIFIER ON;\nGO\n");
        text.Append(Schema.Script.TrimEnd()).Append('\n');
        foreach (var row in Data.Rows)
            text.Append(row.Insert).Append('\n');
        text.Append("GO\n").Append(Procedure.Create(Body)).Append("GO\n");
        text.Append("EXEC ").Append(Procedure.Name);
        text.Append(string.Join(",", Arguments.Select(a => $" {a.Name} = {a.Sql}")));
        text.Append(";\n");
        return text.ToString();
    }
}
