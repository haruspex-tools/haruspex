using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What a statement that names its object through a SQLCMD variable, <c>ALTER VIEW [$(Schema)].stock</c>, does to an object the project names otherwise, once
/// the variable has its value (<c>docs/decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md</c>). The deployment is imitated as in
/// <see cref="SqlcmdVariableObservationTests"/>: the value put in as text, each batch sent, and all of it rolled back.
/// </summary>
public class VariableNameObservationTests(SqlServerFixture server)
{
    private const string Bin = "CREATE TABLE dbo.obs_vn_bin (id int NOT NULL PRIMARY KEY)\nGO\nCREATE TABLE dbo.obs_vn_tray (id varchar(5) NULL)\nGO\nINSERT dbo.obs_vn_bin VALUES (1); INSERT dbo.obs_vn_tray VALUES ('x');";
    private const string Look = "CREATE PROCEDURE dbo.obs_vn_look AS ";

    /// <summary>What the project defines, the statement through the variable, and the procedure whose result it changes.</summary>
    public static TheoryData<string, string, string> Statements => new()
    {
        { "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;", "ALTER VIEW [$(S)].obs_vn AS SELECT id FROM dbo.obs_vn_tray;", "SELECT id FROM dbo.obs_vn;" },
        { "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;", "CREATE OR ALTER VIEW [$(S)].obs_vn AS SELECT id FROM dbo.obs_vn_tray;", "SELECT id FROM dbo.obs_vn;" },
        { "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;", "DROP VIEW IF EXISTS [$(S)].obs_vn;\nGO\nCREATE VIEW [$(S)].obs_vn AS SELECT id FROM dbo.obs_vn_tray;", "SELECT id FROM dbo.obs_vn;" },
        { "CREATE VIEW [$(S)].obs_vn AS SELECT id FROM dbo.obs_vn_bin;", "ALTER VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_tray;", "SELECT id FROM [$(S)].obs_vn;" },
        { "CREATE FUNCTION dbo.obs_vn() RETURNS TABLE AS RETURN SELECT id FROM dbo.obs_vn_bin;", "ALTER FUNCTION [$(S)].obs_vn() RETURNS TABLE AS RETURN SELECT id FROM dbo.obs_vn_tray;", "SELECT id FROM dbo.obs_vn();" },
        { "CREATE TABLE dbo.obs_vn (id int NOT NULL);", "DROP TABLE IF EXISTS [$(S)].obs_vn;\nCREATE TABLE [$(S)].obs_vn (id varchar(5) NULL); INSERT [$(S)].obs_vn VALUES (NULL);", "SELECT id FROM dbo.obs_vn;" },
        { "CREATE SYNONYM dbo.obs_vn FOR dbo.obs_vn_bin;", "DROP SYNONYM IF EXISTS [$(S)].obs_vn;\nCREATE SYNONYM [$(S)].obs_vn FOR dbo.obs_vn_tray;", "SELECT id FROM dbo.obs_vn;" },
        { "CREATE SEQUENCE dbo.obs_vn AS int START WITH 1;", "DROP SEQUENCE IF EXISTS [$(S)].obs_vn;\nCREATE SEQUENCE [$(S)].obs_vn AS bigint START WITH 9000000000;", "SELECT NEXT VALUE FOR dbo.obs_vn AS id;" },
        { "CREATE TYPE dbo.obs_vn FROM int NOT NULL;", "DROP TYPE IF EXISTS [$(S)].obs_vn;\nCREATE TYPE [$(S)].obs_vn FROM varchar(5) NULL;", "DECLARE @id dbo.obs_vn = 1; SELECT @id AS id;" },
        { "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;", "CREATE TRIGGER [$(S)].obs_vn_leak ON [$(S)].obs_vn_bin AFTER INSERT AS SELECT 7 AS leaked;", "INSERT dbo.obs_vn_bin VALUES (2);" },
        {
            "CREATE TABLE dbo.obs_vn (id int NOT NULL);\nGO\nINSERT dbo.obs_vn VALUES (1);\nGO\nCREATE TRIGGER dbo.obs_vn_leak ON dbo.obs_vn AFTER DELETE AS SELECT 7 AS leaked;",
            "ALTER TABLE [$(S)].obs_vn ADD FOREIGN KEY (id) REFERENCES [$(S)].obs_vn_bin ON DELETE CASCADE;", "DELETE dbo.obs_vn_bin WHERE id = 1;"
        },
    };

    [Theory]
    [MemberData(nameof(Statements))]
    public Task A_statement_through_a_variable_changes_the_object_its_value_names(string defines, string through, string body) => Changes(defines, through, body);

    private async Task Changes(string defines, string through, string body)
    {
        (string File, string Sql)[] files = [("a.sql", Bin), ("b.sql", defines), ("c.sql", Look + body)];
        var observed = await Run([.. files, ("d.sql", through)]);

        // Without the statement the claim is another, which the result breaks: so the statement is what changes it.
        Assert.NotEmpty(Violations(files, observed));
        Assert.Empty(Violations([.. files, ("d.sql", through)], observed));
    }

    /// <summary>What a script does by plain names to an object that another defines, by a string or by an object of another kind.</summary>
    public static TheoryData<string, string> Replacements => new()
    {
        { "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;", "EXEC ('ALTER VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_tray');" },
        { "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;", "DROP VIEW dbo.obs_vn;\nGO\nEXEC ('CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_tray');" },
        { "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;", "DROP VIEW dbo.obs_vn;\nGO\nCREATE SYNONYM dbo.obs_vn FOR dbo.obs_vn_tray;" },
        { "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;", "DROP VIEW dbo.obs_vn;\nGO\nSELECT id INTO dbo.obs_vn FROM dbo.obs_vn_tray;" },
        { "CREATE SYNONYM dbo.obs_vn FOR dbo.obs_vn_bin;", "DROP SYNONYM dbo.obs_vn;\nGO\nCREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_tray;" },
        { "CREATE SYNONYM dbo.obs_vn FOR dbo.obs_vn_bin;", "DROP SYNONYM dbo.obs_vn;\nGO\nCREATE TABLE dbo.obs_vn (id varchar(5) NULL);\nGO\nINSERT dbo.obs_vn VALUES (NULL);" },
        { "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;", "EXEC sp_rename N'dbo.obs_vn', N'obs_vn_old';\nGO\nCREATE VIEW [$(S)].obs_vn AS SELECT id FROM dbo.obs_vn_tray;" },
    };

    [Theory]
    [MemberData(nameof(Replacements))]
    public Task A_name_that_a_script_gives_to_an_object_of_another_kind_reads_that_object(string defines, string replaces) =>
        Changes(defines, replaces, "SELECT id FROM dbo.obs_vn;");

    [Fact]
    public async Task A_synonym_made_again_through_a_variable_is_written_through_to_its_new_table()
    {
        (string File, string Sql)[] files =
        [
            ("a.sql", Bin),
            ("b.sql", "CREATE SYNONYM dbo.obs_vn FOR dbo.obs_vn_bin;"),
            ("c.sql", Look + "INSERT dbo.obs_vn VALUES (2);"),
            ("e.sql", "CREATE TRIGGER dbo.obs_vn_leak ON dbo.obs_vn_tray AFTER INSERT AS SELECT 7 AS leaked;"),
        ];
        (string File, string Sql)[] all = [.. files, ("d.sql", "DROP SYNONYM IF EXISTS [$(S)].obs_vn;\nCREATE SYNONYM [$(S)].obs_vn FOR dbo.obs_vn_tray;")];

        var observed = await Run(all);

        Assert.Equal(["leaked"], Assert.Single(observed).Columns);
        Assert.NotEmpty(Violations(files, observed));
        Assert.Empty(Violations(all, observed));
    }

    /// <summary>What the claims that haruspex makes of the files as written say is wrong with a result.</summary>
    private static IEnumerable<object> Violations((string File, string Sql)[] files, IReadOnlyList<ObservedResultSet> observed) =>
        IrValidator.Validate(InferProcedure.Infer("dbo.obs_vn_look", files), "dbo.obs_vn_look", observed).Violations;

    /// <summary>Deploys the files in order, with <c>dbo</c> for the variable, and runs the procedure; all of it rolled back.</summary>
    private async Task<IReadOnlyList<ObservedResultSet>> Run((string File, string Sql)[] files)
    {
        await server.RequireAsync();
        await using var session = await server.WriteAsync(TestContext.Current.CancellationToken);
        foreach (var batch in files.SelectMany(f => f.Sql.Split("\nGO\n")))
        {
            await using var command = session.Command(batch.Replace("$(S)", "dbo", StringComparison.Ordinal));
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        return await ProcedureRunner.RunAsync(session, new ProcedureRun("dbo.obs_vn_look", "none", "dbo.obs_vn_look", new Dictionary<string, RunArgument>()));
    }
}
