using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Inference;

/// <summary>
/// Reads a form again as <c>assume.scansFindEachKeyOnce</c> has it (docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md), for the classes whose forms lose a claim to a
/// scan: each comes back, unless its body or an object it names reads uncommitted, and none loses one it has without the setting.
/// </summary>
internal static class AssumedScans
{
    // Many rows whatever a scan does, or an object the project doesn't have, or a global temporary table, which another session may drop and make again without its key, or an UNPIVOT that another query reads, of whose scans nothing is assumed.
    private static readonly string[] StillMany = ["l CROSS JOIN dbo.stock AS s WHERE l.id", "not_in_the_project", "##", " AS u) AS v FROM ", " AS u) AS v) AS d;"];

    /// <param name="without">The rows without the setting.</param>
    /// <param name="files">The files, the procedure <c>dbo.p</c> last.</param>
    public static void ComesBack(IrCardinality without, params (string File, string Sql)[] files)
    {
        var results = InferProcedure.Infer("dbo.p", Assumptions.None with { ScansFindEachKeyOnce = true }, files).Objects[0].Results ?? throw new InvalidOperationException("Unknown results.");
        var with = results[^1].Cardinality;
        var body = files[^1].Sql;
        if (without == IrCardinality.One || Uncommitted(body) || StillMany.Any(s => body.Contains(s, StringComparison.Ordinal)))
            Assert.Equal(without, with);
        else if (!files.Any(f => Uncommitted(f.Sql)))
            Assert.NotEqual(IrCardinality.Many, with);
        else if (without != IrCardinality.Many)
            Assert.NotEqual(IrCardinality.Many, with);
    }

    private static bool Uncommitted(string sql) => sql.Contains("NOLOCK", StringComparison.Ordinal) || sql.Contains("UNCOMMITTED", StringComparison.Ordinal);
}
