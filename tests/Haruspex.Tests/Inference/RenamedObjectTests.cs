using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// An object that <c>sp_rename</c>, <c>sp_changeobjectowner</c> or <c>ALTER SCHEMA … TRANSFER</c> renames or moves: what was claimed of it,
/// and of what then has its name, is unknown, and the reason names the statement and its place. The server's answers are observed by
/// RenamedObjectObservationTests.
/// </summary>
public class RenamedObjectTests
{
    public static TheoryData<string> Names => [.. RenameCases.All.Keys];

    /// <summary>A query file is no object of the source, so what a variable's name may have renamed leaves it known but for what it reads or writes.</summary>
    [Theory]
    [InlineData("INSERT dbo.plant VALUES ('7'); SELECT 1 AS n;", "unknown")]
    [InlineData("SELECT v FROM dbo.plant;", "v unknown")]
    [InlineData("SELECT v FROM plant;", "v unknown")]
    [InlineData("SELECT 1 AS n;", "one of n int")]
    public void A_query_reads_and_writes_what_a_script_may_have_renamed_by_a_variable(string query, string said)
    {
        const string Schema = "CREATE TABLE dbo.plant (v int NOT NULL);\nGO\nCREATE TABLE dbo.shrub (v varchar(9) NULL);\nGO\nCREATE TRIGGER dbo.told ON dbo.shrub AFTER INSERT AS SELECT 'fired' AS said;\nGO\n"
            + "DECLARE @old sysname = 'dbo.plant', @other sysname = 'dbo.shrub'; EXEC sp_rename @old, 'spare'; EXEC sp_rename @other, 'plant';\nGO\n";

        Assert.Equal(said, RenameCase.Say(InferQuery.Infer(Schema, query)));
    }

    /// <summary>A variable's name may have renamed any procedure there was, but a name nothing declares had none, so the reason says that.</summary>
    [Fact]
    public void A_procedure_nothing_declares_is_not_put_down_to_a_rename_by_a_variable()
    {
        const string Schema = "CREATE PROCEDURE dbo.plant AS SELECT 1 AS n;\nGO\nDECLARE @old sysname = 'dbo.plant'; EXEC sp_rename @old, 'spare';\nGO\n";
        static bool Blamed(string query) => InferQuery.Infer(Schema, query).Unknowns.Any(u => u.Detail.Contains("sp_rename", StringComparison.Ordinal));

        Assert.False(Blamed("EXEC weed;"));
        Assert.True(Blamed("EXEC plant;"));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void What_is_said_of_a_renamed_object_is_only_what_stays_true(string name)
    {
        var one = RenameCases.All[name];

        var document = InferProcedure.Infer(one.Reader, ("a.sql", one.Script));

        Assert.Equal(one.Said, RenameCase.Say(document));
        if (one.Named is not null && one.Said.Contains("unknown", StringComparison.Ordinal))
            Assert.Contains(document.Unknowns, u => u.Reason is IrUnknownReason.Redefined or IrUnknownReason.AmbiguousProcedure or IrUnknownReason.TriggerResults && u.Detail.Contains($"{one.Named} at a.sql:", StringComparison.Ordinal));
    }
}
