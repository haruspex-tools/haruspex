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
    private const string Looks = "dbo.obs_vn_look";
    private const string Look = $"CREATE PROCEDURE {Looks} AS ";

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

    private async Task Changes(string defines, string through, string body, string look = Looks)
    {
        (string File, string Sql)[] files = [("a.sql", Bin), ("b.sql", defines), ("c.sql", $"CREATE PROCEDURE {look} AS {body}")];
        var observed = await Run([.. files, ("d.sql", through)], look);

        // Without the statement the claim is another, which the result breaks: so the statement is what changes it.
        Assert.NotEmpty(Violations(files, observed, look));
        Assert.Empty(Violations([.. files, ("d.sql", through)], observed, look));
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

    /// <summary>What <c>dbo</c> and <c>obs_vn_far</c> define, and a script's statement about the second.</summary>
    public static TheoryData<string, string> InTheModulesSchema => new()
    {
        { "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_tray;\nGO\nCREATE SYNONYM obs_vn_far.obs_vn FOR dbo.obs_vn_bin;", "DROP SYNONYM obs_vn_far.obs_vn;" },
        { "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_tray;\nGO\nCREATE VIEW obs_vn_far.obs_vn AS SELECT id FROM dbo.obs_vn_bin;", "DROP VIEW obs_vn_far.obs_vn;" },
        { "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_tray;\nGO\nCREATE SYNONYM obs_vn_far.obs_vn FOR dbo.obs_vn_bin;", "EXEC sp_rename N'obs_vn_far.obs_vn', N'obs_vn_old';" },
        { "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;", "EXEC ('CREATE VIEW obs_vn_far.obs_vn AS SELECT id FROM dbo.obs_vn_tray');" },
        { "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;", "EXEC ('CREATE TABLE obs_vn_far.obs_vn (id varchar(5) NULL); INSERT obs_vn_far.obs_vn VALUES (NULL)');" },
        {
            "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;",
            "CREATE FUNCTION obs_vn_far.obs_vn() RETURNS TABLE AS RETURN SELECT 1 AS id;\nGO\nDROP FUNCTION obs_vn_far.obs_vn;\nGO\nEXEC ('CREATE VIEW obs_vn_far.obs_vn AS SELECT id FROM dbo.obs_vn_tray');"
        },
        { "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;", "ALTER SCHEMA obs_vn_far TRANSFER dbo.obs_vn_tray;\nGO\nEXEC sp_rename N'obs_vn_far.obs_vn_tray', N'obs_vn';" },
    };

    [Theory]
    [MemberData(nameof(InTheModulesSchema))]
    public Task A_name_without_a_schema_reads_what_a_script_leaves_in_the_modules_own_schema(string defines, string script) =>
        Changes($"CREATE SCHEMA obs_vn_far;\nGO\n{defines}", script, "SELECT id FROM obs_vn;", "obs_vn_far.obs_vn_look");

    private const string Leak = "AS SELECT 7 AS leaked";

    [Theory]
    [InlineData("CREATE SYNONYM dbo.obs_vn FOR dbo.obs_vn_bin;", $"DROP SYNONYM dbo.obs_vn;\nGO\nEXEC ('CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin');\nGO\nEXEC ('CREATE TRIGGER dbo.obs_vn_leak ON dbo.obs_vn INSTEAD OF INSERT {Leak}');")]
    [InlineData("CREATE SYNONYM dbo.obs_vn FOR dbo.obs_vn_bin;", $"DROP SYNONYM dbo.obs_vn;\nGO\nEXEC ('CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_tray');\nGO\nCREATE TRIGGER dbo.obs_vn_leak ON dbo.obs_vn_tray AFTER INSERT {Leak};")]
    [InlineData("CREATE TABLE dbo.obs_vn (id int NOT NULL);", $"DROP TABLE dbo.obs_vn;\nGO\nEXEC ('CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_tray');\nGO\nCREATE TRIGGER dbo.obs_vn_leak ON dbo.obs_vn_tray AFTER INSERT {Leak};")]
    public Task A_write_to_a_name_that_a_script_gives_to_a_view_fires_the_triggers_underneath(string defines, string script) =>
        Changes(defines, script, "INSERT dbo.obs_vn VALUES (2);");

    [Fact]
    public Task A_write_without_a_schema_fires_the_triggers_of_what_a_script_leaves() =>
        Changes(
            $"CREATE SCHEMA obs_vn_far;\nGO\nCREATE TABLE obs_vn_far.obs_vn (id int);\nGO\nCREATE TABLE dbo.obs_vn (id int);\nGO\nCREATE TRIGGER dbo.obs_vn_leak ON dbo.obs_vn AFTER INSERT {Leak};",
            "DROP TABLE obs_vn_far.obs_vn;",
            "INSERT obs_vn VALUES (2);",
            "obs_vn_far.obs_vn_look");

    [Theory]
    [InlineData("EXEC ('ALTER TABLE dbo.obs_vn ADD FOREIGN KEY (id) REFERENCES dbo.obs_vn_bin ON DELETE CASCADE');")]
    [InlineData("EXEC ('EXEC (''ALTER TABLE dbo.obs_vn ADD FOREIGN KEY (id) REFERENCES dbo.obs_vn_bin ON DELETE CASCADE'')');")]
    public Task A_foreign_key_a_string_adds_fires_the_triggers_of_its_table(string script) =>
        Changes($"CREATE TABLE dbo.obs_vn (id int NOT NULL);\nGO\nINSERT dbo.obs_vn VALUES (1);\nGO\nCREATE TRIGGER dbo.obs_vn_leak ON dbo.obs_vn AFTER DELETE {Leak};", script, "DELETE dbo.obs_vn_bin WHERE id = 1;");

    /// <summary>With <c>NOCOUNT</c> for the option, each of these strings runs.</summary>
    [Theory]
    [InlineData("CREATE SYNONYM dbo.obs_vn FOR dbo.obs_vn_bin;", "EXEC ('DROP SYNONYM dbo.obs_vn; CREATE SYNONYM dbo.obs_vn FOR dbo.obs_vn_tray; SET $(O) ON');", "SELECT id FROM dbo.obs_vn;")]
    [InlineData("CREATE SEQUENCE dbo.obs_vn AS int START WITH 1;", "EXEC ('DROP SEQUENCE dbo.obs_vn; CREATE SEQUENCE dbo.obs_vn AS bigint START WITH 9000000000; SET $(O) ON');", "SELECT NEXT VALUE FOR dbo.obs_vn AS id;")]
    [InlineData("CREATE TYPE dbo.obs_vn FROM int NOT NULL;", "EXEC ('DROP TYPE dbo.obs_vn; CREATE TYPE dbo.obs_vn FROM varchar(5) NULL; SET $(O) ON');", "DECLARE @id dbo.obs_vn = 1; SELECT @id AS id;")]
    [InlineData("CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;", "EXEC ('EXEC (''ALTER VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_tray''); SET $(O) ON');", "SELECT id FROM dbo.obs_vn;")]
    [InlineData("CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;", $"EXEC ('EXEC (''CREATE TRIGGER dbo.obs_vn_leak ON dbo.obs_vn_bin AFTER INSERT {Leak}''); SET $(O) ON');", "INSERT dbo.obs_vn_bin VALUES (2);")]
    public Task A_string_that_can_t_be_read_does_what_it_and_the_strings_in_it_say(string defines, string script, string body) => Changes(defines, script, body);

    [Fact]
    public Task A_write_without_a_schema_fires_the_trigger_of_a_table_that_a_string_which_can_t_be_read_makes() =>
        Changes(
            "CREATE SCHEMA obs_vn_far;\nGO\nCREATE TABLE dbo.obs_vn (id int);",
            $"EXEC ('CREATE TABLE obs_vn_far.obs_vn (id int); SET $(O) ON');\nGO\nEXEC ('CREATE TRIGGER obs_vn_far.obs_vn_leak ON obs_vn_far.obs_vn AFTER INSERT {Leak}');",
            "INSERT obs_vn VALUES (2);",
            "obs_vn_far.obs_vn_look");

    [Theory]
    [InlineData("EXEC ('CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin');")]
    [InlineData("EXEC sp_rename N'dbo.obs_vn_bin', N'obs_vn';")]
    public Task A_string_that_can_t_be_read_may_take_away_a_name_that_another_gives_to_a_view(string makes) =>
        Changes(
            $"CREATE TABLE dbo.obs_vn (id int);\nGO\nCREATE TRIGGER dbo.obs_vn_leak ON dbo.obs_vn_bin AFTER INSERT {Leak};",
            $"EXEC ('DROP TABLE dbo.obs_vn; SET $(O) ON');\nGO\n{makes}",
            "INSERT dbo.obs_vn VALUES (2);");

    [Fact]
    public Task A_trigger_through_a_variable_may_be_on_a_table_that_only_a_string_makes() =>
        Changes(
            "CREATE SYNONYM dbo.obs_vn FOR dbo.obs_vn_bin;",
            $"DROP SYNONYM dbo.obs_vn;\nGO\nEXEC ('CREATE TABLE dbo.obs_vn (id int)');\nGO\nCREATE TRIGGER dbo.obs_vn_leak ON [$(S)].obs_vn AFTER INSERT {Leak};",
            "INSERT dbo.obs_vn VALUES (2);");

    [Fact]
    public Task A_string_that_can_t_be_read_may_add_a_key_from_a_table_with_another_s_name() =>
        Changes(
            $"CREATE TABLE dbo.obs_vn_old (id int);\nGO\nINSERT dbo.obs_vn_old VALUES (1);\nGO\nCREATE TRIGGER dbo.obs_vn_leak ON dbo.obs_vn_old AFTER DELETE {Leak};",
            "EXEC sp_rename N'dbo.obs_vn_old', N'obs_vn';\nGO\nEXEC ('ALTER TABLE dbo.obs_vn ADD FOREIGN KEY (id) REFERENCES dbo.obs_vn_bin ON DELETE CASCADE; SET $(O) ON');",
            "DELETE dbo.obs_vn_bin WHERE id = 1;");

    [Theory]
    [InlineData("ON DELETE CASCADE; SET $(O) ON")]
    [InlineData("ON DELETE SET NULL; SET $(O) ON")]
    public Task A_string_that_can_t_be_read_may_add_a_foreign_key_with_an_action(string rest) =>
        Changes(
            $"CREATE TABLE dbo.obs_vn (id int NULL);\nGO\nINSERT dbo.obs_vn VALUES (1);\nGO\nCREATE TRIGGER dbo.obs_vn_leak ON dbo.obs_vn AFTER DELETE, UPDATE {Leak};",
            $"EXEC ('ALTER TABLE dbo.obs_vn ADD FOREIGN KEY (id) REFERENCES dbo.obs_vn_bin {rest}');",
            "DELETE dbo.obs_vn_bin WHERE id = 1;");

    [Theory]
    [InlineData("CREATE SYNONYM dbo.obs_vn FOR dbo.obs_vn_bin; SET $(O) ON")]
    [InlineData("EXEC (''CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin''); SET $(O) ON")]
    public Task A_string_that_can_t_be_read_may_give_a_written_name_to_a_table_with_a_trigger(string text) =>
        Changes($"CREATE TRIGGER dbo.obs_vn_leak ON dbo.obs_vn_bin AFTER INSERT {Leak};", $"EXEC ('{text}');", "INSERT dbo.obs_vn VALUES (2);");

    [Theory]
    [InlineData("EXEC sp_rename [dbo.obs_vn], 'obs_vn_old'; EXEC sp_rename \"dbo.obs_vn_2\", [obs_vn];")]
    [InlineData("EXEC ('EXEC sp_rename \"dbo.obs_vn\", \"obs_vn_old\"; EXEC sp_rename [dbo.obs_vn_2], \"obs_vn\"; SET $(O) ON');")]
    public Task A_rename_s_arguments_may_be_written_as_names(string script) =>
        Changes("CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;\nGO\nCREATE VIEW dbo.obs_vn_2 AS SELECT id FROM dbo.obs_vn_tray;", script, "SELECT id FROM dbo.obs_vn;");

    [Theory]
    [InlineData("obs vn")]
    [InlineData("obs-vn")]
    public Task A_name_in_a_string_needs_no_brackets(string name) =>
        Changes(
            $"CREATE VIEW dbo.[{name}] AS SELECT id FROM dbo.obs_vn_bin;\nGO\nCREATE VIEW dbo.obs_vn_2 AS SELECT id FROM dbo.obs_vn_tray;",
            $"EXEC ('EXEC sp_rename ''dbo.{name}'', ''obs_vn_old''; EXEC sp_rename ''dbo.obs_vn_2'', ''{name}''; SET $(O) ON');",
            $"SELECT id FROM dbo.[{name}];");

    [Fact]
    public Task A_string_in_quotation_marks_in_a_string_is_run_with_the_setting_off() =>
        Changes(
            "CREATE VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_bin;",
            "SET QUOTED_IDENTIFIER OFF;\nGO\nEXEC ('EXEC (\"ALTER VIEW dbo.obs_vn AS SELECT id FROM dbo.obs_vn_tray\")');\nGO\nSET QUOTED_IDENTIFIER ON;",
            "SELECT id FROM dbo.obs_vn;");

    [Fact]
    public async Task A_trigger_that_inserts_and_deletes_through_a_synonym_fires_the_triggers_of_each()
    {
        (string File, string Sql)[] files =
        [
            ("a.sql", Bin),
            ("b.sql", $"CREATE TABLE dbo.obs_vn_first (id int);\nGO\nCREATE SYNONYM dbo.obs_vn FOR dbo.obs_vn_bin;\nGO\nCREATE TRIGGER dbo.obs_vn_leak ON dbo.obs_vn_bin AFTER DELETE {Leak};"),
            ("c.sql", Look + "INSERT dbo.obs_vn_first VALUES (2);"),
            ("d.sql", "CREATE TRIGGER dbo.obs_vn_both ON dbo.obs_vn_first AFTER INSERT AS SET NOCOUNT ON; INSERT dbo.obs_vn VALUES (2); DELETE dbo.obs_vn;"),
        ];

        var observed = await Run(files);

        Assert.Equal(["leaked"], Assert.Single(observed).Columns);
        Assert.Empty(Violations(files, observed));
    }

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
    private static IEnumerable<object> Violations((string File, string Sql)[] files, IReadOnlyList<ObservedResultSet> observed, string look = Looks) =>
        IrValidator.Validate(InferProcedure.Infer(look, files), look, observed).Violations;

    /// <summary>Deploys the files in order, with <c>dbo</c> for the variable of a schema and <c>NOCOUNT</c> for that of an option, and runs the procedure; all of it rolled back.</summary>
    private async Task<IReadOnlyList<ObservedResultSet>> Run((string File, string Sql)[] files, string look = Looks)
    {
        await server.RequireAsync();
        await using var session = await server.WriteAsync(TestContext.Current.CancellationToken);
        foreach (var batch in files.SelectMany(f => f.Sql.Split("\nGO\n")))
        {
            await using var command = session.Command(batch.Replace("$(S)", "dbo", StringComparison.Ordinal).Replace("$(O)", "NOCOUNT", StringComparison.Ordinal));
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        return await ProcedureRunner.RunAsync(session, new ProcedureRun(look, "none", look, new Dictionary<string, RunArgument>()));
    }
}
