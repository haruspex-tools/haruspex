using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which definition of a procedure, function or view stands once a script that defines it more than once has run, batch by
/// batch as sqlcmd sends it: the rules <c>DefinitionsInEffect</c> in Haruspex.SqlServer.Sources rests on
/// (<c>docs/decisions/0080-the-last-definition-in-a-script-stands.md</c>).
/// </summary>
public partial class ExecObservationTests
{
    /// <summary>A script, as sqlcmd sends it: its batches in order, split at <c>GO</c>.</summary>
    private static string[] Script(string text) => [.. Deployer.Batches(text)];

    private const string Stub = "CREATE PROCEDURE dbo.obs_archive AS RETURN 0;";

    private const string Real = "ALTER PROCEDURE dbo.obs_archive @before int AS SELECT @before AS before;";

    [Fact]
    public async Task A_stub_altered_later_in_its_script_runs_the_alter_with_the_alters_parameters()
    {
        // ALTER replaces the whole definition, parameters included: the stub took none, the procedure now takes @before.
        Assert.Equal("before: 7", (await Run(Script($"{Stub}\nGO\n{Real}"), "EXEC dbo.obs_archive @before = 7;")).ToString());

        // The same when the stub is made by dynamic SQL, which only runs the CREATE when nothing of the name exists yet.
        var guarded = $"IF OBJECT_ID(N'dbo.obs_archive') IS NULL EXEC sp_executesql N'{Stub}';\nGO\n{Real}";
        Assert.Equal("before: 7", (await Run(Script(guarded), "EXEC dbo.obs_archive @before = 7;")).ToString());
        Assert.Equal("before: 7", (await Run([Stub, .. Script(guarded)], "EXEC dbo.obs_archive @before = 7;")).ToString());
    }

    [Fact]
    public async Task An_alter_of_a_procedure_that_does_not_exist_is_refused_and_leaves_none()
    {
        // So an ALTER that runs leaves its own definition, whatever stood before, and one that doesn't leaves no procedure
        // (208, invalid object name), never another definition. Only the result sets are compared: the error caught dooms the
        // test's own transaction, which the batch's end then reports (3998).
        Assert.Equal(
            ["refused: 208", "id: null"],
            (await Run([], $"BEGIN TRY EXEC sp_executesql N'{Real}'; END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS refused; END CATCH; SELECT OBJECT_ID(N'dbo.obs_archive') AS id;")).Sets);
    }

    [Theory]
    [InlineData("DROP PROCEDURE dbo.obs_archive;")]
    [InlineData("DROP PROCEDURE IF EXISTS dbo.obs_archive;")]
    [InlineData("IF OBJECT_ID(N'dbo.obs_archive') IS NOT NULL DROP PROCEDURE dbo.obs_archive;")]
    [InlineData("IF OBJECT_ID('dbo.obs_archive', 'P') IS NOT NULL BEGIN DROP PROCEDURE dbo.obs_archive; END")]
    public async Task A_procedure_dropped_and_created_again_runs_its_last_create(string drop)
    {
        var script = $"{Stub}\nGO\n{drop}\nGO\n{Real.Replace("ALTER", "CREATE", StringComparison.Ordinal)}";

        Assert.Equal("before: 7", (await Run(Script(script), "EXEC dbo.obs_archive @before = 7;")).ToString());
    }

    [Theory]
    [InlineData("dbo.obs_archive', 'V")]
    [InlineData("dbo.obs_archive', 'PC")]
    public async Task Object_id_with_a_type_finds_only_an_object_of_that_type_so_a_drop_it_guards_may_not_run(string tested)
    {
        // A T-SQL procedure is P: OBJECT_ID(…, 'V') or (…, 'PC') is null for it, the guarded drop doesn't run, and a CREATE after
        // it is refused (2714), so the first definition stands. Only the result sets are compared, as above.
        var outcome = await Run(
            ["CREATE PROCEDURE dbo.obs_archive AS SELECT 0 AS stub;", $"IF OBJECT_ID(N'{tested}') IS NOT NULL DROP PROCEDURE dbo.obs_archive;"],
            "BEGIN TRY EXEC sp_executesql N'CREATE PROCEDURE dbo.obs_archive AS SELECT 1 AS second;'; END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS refused; END CATCH; EXEC dbo.obs_archive;");

        Assert.Equal(["refused: 2714", "stub: 0"], outcome.Sets);
    }

    [Fact]
    public async Task A_second_create_is_refused_so_the_first_stands_and_create_or_alter_replaces_it()
    {
        // As above, only the result sets are compared.
        Assert.Equal(
            ["refused: 2714", "stub: 0"],
            (await Run(
                ["CREATE PROCEDURE dbo.obs_archive AS SELECT 0 AS stub;"],
                $"BEGIN TRY EXEC sp_executesql N'{Real.Replace("ALTER", "CREATE", StringComparison.Ordinal)}'; END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS refused; END CATCH; EXEC dbo.obs_archive;")).Sets);
        Assert.Equal(
            "before: 7",
            (await Run(Script($"CREATE OR ALTER PROCEDURE dbo.obs_archive AS RETURN 0;\nGO\n{Real.Replace("ALTER", "CREATE OR ALTER", StringComparison.Ordinal)}"), "EXEC dbo.obs_archive @before = 7;")).ToString());
    }

    /// <summary>What defines <c>obs_item</c> after <c>obs_Item</c>, giving 'a' and not 1, and how each is read.</summary>
    public static TheoryData<string, string, string> InAnotherCase { get; } = new()
    {
        { "CREATE PROCEDURE dbo.obs_Item AS SELECT 1 AS v;", "CREATE OR ALTER PROCEDURE dbo.obs_item AS SELECT 'a' AS v;", "EXEC dbo.obs_Item;" },
        { "CREATE VIEW dbo.obs_Item AS SELECT 1 AS v;", "CREATE OR ALTER VIEW dbo.obs_item AS SELECT 'a' AS v;", "SELECT v FROM dbo.obs_Item;" },
        { "CREATE FUNCTION dbo.obs_Item() RETURNS int AS BEGIN RETURN 1 END;", "CREATE OR ALTER FUNCTION dbo.obs_item() RETURNS varchar(5) AS BEGIN RETURN 'a' END;", "SELECT dbo.obs_Item() AS v;" },
        { "CREATE PROCEDURE dbo.obs_Item AS SELECT 1 AS v;", "DROP PROCEDURE IF EXISTS dbo.obs_item;\nGO\nCREATE PROCEDURE dbo.obs_item AS SELECT 'a' AS v;", "EXEC dbo.obs_Item;" },
        { "CREATE VIEW dbo.obs_Item AS SELECT 1 AS v;", "IF OBJECT_ID('dbo.obs_item') IS NOT NULL DROP VIEW dbo.obs_item;\nGO\nCREATE VIEW dbo.obs_item AS SELECT 'a' AS v;", "SELECT v FROM dbo.obs_Item;" },
        { "CREATE PROCEDURE dbo.obs_Item AS SELECT 1 AS v;", "EXEC('CREATE OR ALTER PROCEDURE dbo.obs_item AS SELECT ''a'' AS v');", "EXEC dbo.obs_Item;" },
        { "EXEC('CREATE VIEW dbo.obs_Item AS SELECT 1 AS v');", "CREATE OR ALTER VIEW dbo.obs_item AS SELECT 'a' AS v;", "SELECT v FROM dbo.obs_Item;" },
        { "CREATE PROCEDURE dbo.obs_Item AS SELECT 1 AS v;", "IF OBJECT_ID('dbo.obs_item') IS NULL EXEC('CREATE PROCEDURE dbo.obs_item AS RETURN 0');\nGO\nALTER PROCEDURE dbo.obs_item AS SELECT 'a' AS v;", "EXEC dbo.obs_Item;" },
        { "EXEC('CREATE SCHEMA obs_x CREATE VIEW Item AS SELECT 1 AS v');", "CREATE OR ALTER VIEW obs_x.item AS SELECT 'a' AS v;", "SELECT v FROM obs_x.Item;" },
    };

    [Theory]
    [MemberData(nameof(InAnotherCase))]
    public async Task A_definition_in_another_case_replaces_the_first_or_makes_a_second_object_by_the_collation(string first, string second, string read)
    {
        // No statement fails either way, so nothing but the collation says which a script does.
        var script = $"{first}\nGO\n{second}";
        Assert.Equal("a", await ReadUnder("Latin1_General_100_CI_AS", script, read));
        Assert.Equal("1", await ReadUnder("Latin1_General_100_CS_AS", script, read));
    }

    /// <summary>The first value a procedure gives that reads what a script leaves in a database of a collation.</summary>
    private async Task<string?> ReadUnder(string collation, string script, string read)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(collation);
        foreach (var batch in Script($"{script}\nGO\nCREATE PROCEDURE dbo.obs_read AS {read}"))
            await scratch.ExecuteAsync(batch, token);
        await using var connection = await scratch.OpenAsync(token);
        await using var command = new SqlCommand("EXEC dbo.obs_read;", connection);
        return Convert.ToString(await command.ExecuteScalarAsync(token), CultureInfo.InvariantCulture);
    }

    [Theory]
    [InlineData("PROCEDURE", "EXEC dbo.obs_item;")]
    [InlineData("VIEW", "SELECT v FROM dbo.obs_item;")]
    public async Task An_altered_object_that_already_stands_is_a_second_one_beside_one_in_another_case_that_a_string_makes_where_case_counts(string kind, string read)
    {
        // The ALTER is of the object that stood before, so the server runs it whether the string made another or did nothing.
        var stands = $"CREATE {kind} dbo.obs_Item AS SELECT 0 AS v;";
        var altered = $"ALTER {kind} dbo.obs_Item AS SELECT 1 AS v;";
        var made = $"IF OBJECT_ID('dbo.obs_item') IS NULL EXEC('CREATE {kind} dbo.obs_item AS SELECT ''a'' AS v');";
        foreach (var script in new[] { $"{stands}\nGO\n{altered}\nGO\n{made}", $"{stands}\nGO\n{made}\nGO\n{altered}" })
        {
            Assert.Equal("1", await ReadUnder("Latin1_General_100_CI_AS", script, read));
            Assert.Equal("a", await ReadUnder("Latin1_General_100_CS_AS", script, read));
        }
    }

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.obs_Item AS SELECT 1 AS v;", "CREATE PROCEDURE dbo.obs_item AS SELECT ''a'' AS v", "EXEC dbo.obs_item;")]
    [InlineData("CREATE VIEW dbo.obs_Item AS SELECT 1 AS v;", "CREATE VIEW dbo.obs_item AS SELECT ''a'' AS v", "SELECT v FROM dbo.obs_item;")]
    [InlineData("CREATE TABLE dbo.obs_Item (v int NOT NULL); INSERT dbo.obs_Item VALUES (1);", "CREATE VIEW dbo.obs_item AS SELECT ''a'' AS v", "SELECT v FROM dbo.obs_item;")]
    public async Task A_string_run_where_no_object_of_a_name_is_found_makes_a_second_one_in_another_case_where_case_counts(string first, string made, string read)
    {
        // No statement fails under either.
        var script = $"{first}\nGO\nIF OBJECT_ID('dbo.obs_item') IS NULL EXEC('{made}');";
        Assert.Equal("1", await ReadUnder("Latin1_General_100_CI_AS", script, read));
        Assert.Equal("a", await ReadUnder("Latin1_General_100_CS_AS", script, read));
    }

    [Theory]
    [InlineData("PROCEDURE dbo.{0} AS SELECT {1} AS v;", "EXEC dbo.obs_Item;")]
    [InlineData("VIEW dbo.{0} AS SELECT {1} AS v;", "SELECT v FROM dbo.obs_Item;")]
    [InlineData("FUNCTION dbo.{0}() RETURNS varchar(5) AS BEGIN RETURN {1} END;", "SELECT dbo.obs_Item();")]
    public async Task An_alter_in_another_case_changes_an_object_that_stood_before_the_script_where_case_counts(string definition, string read)
    {
        string As(string verb, string name, string value) => $"{verb} {string.Format(CultureInfo.InvariantCulture, definition, name, value)}";
        var (created, altered, other) = (As("CREATE", "obs_Item", "1"), As("ALTER", "obs_Item", "1"), As("ALTER", "obs_item", "'a'"));

        // The other stood before. The script then creates the first, or alters one that stood too, and no statement fails.
        var stood = As("CREATE", "obs_item", "0");
        Assert.Equal("1", await ReadUnder("Latin1_General_100_CS_AS", $"{stood}\nGO\n{created}\nGO\n{other}", read));
        Assert.Equal("1", await ReadUnder("Latin1_General_100_CS_AS", $"{stood}\nGO\n{As("CREATE", "obs_Item", "0")}\nGO\n{altered}\nGO\n{other}", read));

        // Where case is ignored there is one object, which each ALTER replaces.
        Assert.Equal("a", await ReadUnder("Latin1_General_100_CI_AS", $"{created}\nGO\n{other}", read));
        Assert.Equal("a", await ReadUnder("Latin1_General_100_CI_AS", $"{stood}\nGO\n{altered}\nGO\n{other}", read));

        // haruspex is given the script alone. An altered function is unknown in any case (decision 0080).
        foreach (var script in new[] { $"{created}\nGO\n{other}", $"{altered}\nGO\n{other}" })
        {
            using var dir = new TempDirectory();
            dir.File("a.sql", script);
            Assert.Equal(SourceCodes.DefinedTwice, Assert.Single(SqlScriptFolder.Read(dir.Path, collation: "Latin1_General_100_CS_AS", catalogCollation: CatalogCollations.DatabaseDefault).Diagnostics).Code);
            var either = SqlScriptFolder.Read(dir.Path);
            Assert.Empty(either.Diagnostics);
            Assert.NotNull(Assert.Single([.. either.Model.Procedures.Select(p => p.Redefinition), .. either.Model.Functions.Select(f => f.Redefinition), .. either.Model.Views.Select(v => v.Redefinition)]));
        }
    }

    [Theory]
    [InlineData("ALTER PROCEDURE dbo.obs_item AS SELECT 'a' AS v;", 208)]
    [InlineData("DROP PROCEDURE dbo.obs_item;", 3701)]
    public async Task An_alter_or_a_drop_in_another_case_is_refused_where_case_counts_and_no_other_object_stands(string statement, int refused)
    {
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CS_AS");
        var token = TestContext.Current.CancellationToken;
        await scratch.ExecuteAsync("CREATE PROCEDURE dbo.obs_Item AS SELECT 1 AS v;", token);
        Assert.Equal(refused, (await Assert.ThrowsAsync<SqlException>(() => scratch.ExecuteAsync(statement, token))).Number);
    }

    [Fact]
    public async Task An_alter_keeps_the_ansi_nulls_setting_in_force_when_it_runs()
    {
        // Not the stub's: an ALTER records its own settings, as a CREATE does.
        const string Compare = "ALTER PROCEDURE dbo.obs_archive AS SELECT CASE WHEN NULL = NULL THEN 1 ELSE 0 END AS equal;";
        Assert.Equal("equal: 0", (await Run(["SET ANSI_NULLS OFF;", Stub, "SET ANSI_NULLS ON;", Compare], "EXEC dbo.obs_archive;")).ToString());
        Assert.Equal("equal: 1", (await Run([Stub, "SET ANSI_NULLS OFF;", Compare, "SET ANSI_NULLS ON;"], "EXEC dbo.obs_archive;")).ToString());
    }

    [Theory]
    [InlineData("ALTER FUNCTION dbo.obs_total() RETURNS TABLE AS RETURN SELECT 2 AS total;", "SELECT dbo.obs_total() AS total;")]
    [InlineData("CREATE OR ALTER FUNCTION dbo.obs_total() RETURNS TABLE AS RETURN SELECT 2 AS total;", "SELECT dbo.obs_total() AS total;")]
    [InlineData("ALTER FUNCTION dbo.obs_lines() RETURNS @t TABLE (total int) AS BEGIN INSERT @t VALUES (2); RETURN; END", "SELECT total FROM dbo.obs_lines();")]
    public async Task A_function_s_kind_cannot_change_by_alter(string change, string read)
    {
        // Scalar to inline, or inline to multi-statement, by ALTER or CREATE OR ALTER: refused (2010), and the earlier stands.
        string[] stubs =
        [
            "CREATE FUNCTION dbo.obs_total() RETURNS int AS BEGIN RETURN 1; END",
            "CREATE FUNCTION dbo.obs_lines() RETURNS TABLE AS RETURN SELECT 1 AS total;",
        ];
        var outcome = await Run(stubs, $"BEGIN TRY EXEC sp_executesql N'{change.Replace("'", "''", StringComparison.Ordinal)}'; END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS refused; END CATCH; {read}");

        // Only the result sets are compared, as above.
        Assert.Equal(["refused: 2010", "total: 1"], outcome.Sets);
    }

    [Fact]
    public async Task A_function_and_a_view_altered_or_recreated_in_their_script_have_their_last_definition()
    {
        var script = """
            CREATE FUNCTION dbo.obs_total() RETURNS int AS BEGIN RETURN 0; END
            GO
            ALTER FUNCTION dbo.obs_total() RETURNS decimal(9,2) AS BEGIN RETURN 1.5; END
            GO
            CREATE VIEW dbo.obs_open AS SELECT 1 AS stub;
            GO
            DROP VIEW IF EXISTS dbo.obs_open;
            GO
            CREATE VIEW dbo.obs_open AS SELECT 2 AS order_id;
            GO
            """;

        Assert.Equal("total,order_id: 1.50,2", (await Run(Script(script), "SELECT dbo.obs_total() AS total, v.order_id FROM dbo.obs_open AS v;")).ToString());
    }

    // ---- QUOTED_IDENTIFIER: where a SET takes effect (ScriptParser) -----------------------------------------------------

    private const string Pot = "CREATE TABLE dbo.obs_pot (id int NOT NULL PRIMARY KEY, glaze int NULL); INSERT dbo.obs_pot VALUES (1, 7);";

    /// <summary>Every option <c>SET ANSI_DEFAULTS OFF</c> turns off, on again as a connection has them, outside a transaction's start.</summary>
    private const string Defaults = "SET ANSI_DEFAULTS ON; SET IMPLICIT_TRANSACTIONS OFF; SET CURSOR_CLOSE_ON_COMMIT OFF;";

    [Theory]
    [InlineData("SET QUOTED_IDENTIFIER OFF;")]
    [InlineData("SET ANSI_NULLS, QUOTED_IDENTIFIER OFF;")]
    [InlineData("IF 1 = 0 SET QUOTED_IDENTIFIER OFF;")]
    [InlineData("SET ANSI_DEFAULTS OFF;")]
    public async Task A_quoted_identifier_set_outside_a_body_takes_effect_where_it_is_parsed(string set)
    {
        // It takes effect when the batch is parsed, not when it runs, so under an IF that is false too, and in every batch after:
        // the procedure keeps it, its "glaze" is a string, and the server describes it as one. SET ANSI_DEFAULTS OFF turns it off
        // with the others.
        string[] setup = [Pot, set, "CREATE PROCEDURE dbo.obs_qo AS SELECT \"glaze\" AS g, [glaze] AS g2 FROM dbo.obs_pot;", Defaults];

        Assert.Equal("g,g2: glaze,7", (await Run(setup, "EXEC dbo.obs_qo;")).ToString());
        Assert.Equal(
            "name,system_type_name: g,varchar(5);g2,int",
            (await Run(setup, "SELECT name, system_type_name FROM sys.dm_exec_describe_first_result_set(N'dbo.obs_qo', NULL, 0) ORDER BY column_ordinal;")).ToString());
    }

    [Fact]
    public async Task A_quoted_identifier_set_takes_effect_in_its_own_batch_after_it()
    {
        string[] setup = ["CREATE TABLE dbo.obs_named (id int NOT NULL, glaze AS \"id\"); SET QUOTED_IDENTIFIER OFF; CREATE TABLE dbo.obs_label (id int NOT NULL, glaze AS \"id\"); SET QUOTED_IDENTIFIER ON;"];

        Assert.Equal(
            "named,label: 1,id",
            (await Run([.. setup, "INSERT dbo.obs_named (id) VALUES (1); INSERT dbo.obs_label (id) VALUES (1);"], "SELECT n.glaze AS named, l.glaze AS label FROM dbo.obs_named AS n CROSS JOIN dbo.obs_label AS l;")).ToString());
    }

    [Fact]
    public async Task A_quoted_identifier_set_in_a_body_changes_neither_the_body_nor_the_session()
    {
        // The body is parsed with the setting in force where it is created, and the SET in it, which runs, is undone when it returns.
        string[] setup = [Pot, "CREATE PROCEDURE dbo.obs_body AS SET QUOTED_IDENTIFIER OFF; SELECT \"glaze\" AS g FROM dbo.obs_pot;"];

        Assert.Equal("g: 7 | qi: 1", (await Run(setup, "EXEC dbo.obs_body; SELECT SESSIONPROPERTY('QUOTED_IDENTIFIER') AS qi;")).ToString());
    }

    // ---- synonyms (ScriptReader) ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("DROP SYNONYM dbo.obs_bin;")]
    [InlineData("DROP SYNONYM IF EXISTS dbo.obs_bin;")]
    [InlineData("IF OBJECT_ID(N'dbo.obs_bin') IS NOT NULL DROP SYNONYM dbo.obs_bin;")]
    [InlineData("IF OBJECT_ID('dbo.obs_bin', 'SN') IS NOT NULL BEGIN DROP SYNONYM dbo.obs_bin; END")]
    public async Task A_synonym_dropped_and_created_again_stands_for_its_last_target(string drop)
    {
        // A procedure that reads through it reads the last target, whose column is a nullable varchar, not the first's tinyint.
        string[] setup = [
            "CREATE TABLE dbo.obs_bin_small (weight tinyint NOT NULL); INSERT dbo.obs_bin_small VALUES (3);",
            "CREATE TABLE dbo.obs_bin_large (weight varchar(20) NULL); INSERT dbo.obs_bin_large VALUES (NULL);",
            "CREATE SYNONYM dbo.obs_bin FOR dbo.obs_bin_small;",
            "CREATE PROCEDURE dbo.obs_bins AS SELECT weight FROM dbo.obs_bin;",
            drop,
            "CREATE SYNONYM dbo.obs_bin FOR dbo.obs_bin_large;",
        ];

        Assert.Equal("weight: null", (await Run(setup, "EXEC dbo.obs_bins;")).ToString());
        Assert.Equal(
            "system_type_name,is_nullable: varchar(20),True",
            (await Run(setup, "SELECT system_type_name, is_nullable FROM sys.dm_exec_describe_first_result_set(N'dbo.obs_bins', NULL, 0);")).ToString());
    }

    [Fact]
    public async Task A_synonym_created_in_a_body_stands_for_the_body_s_target()
    {
        // A procedure may drop and create a synonym, and when it runs the synonym moves, as it does under an IF.
        Assert.Equal(
            "target: [dbo].[obs_bin_large] | target: [dbo].[obs_bin_large]",
            (await Run(
                [
                    "CREATE SYNONYM dbo.obs_bin FOR dbo.obs_bin_small;",
                    "CREATE PROCEDURE dbo.obs_move AS DROP SYNONYM dbo.obs_bin; CREATE SYNONYM dbo.obs_bin FOR dbo.obs_bin_large;",
                ],
                "EXEC dbo.obs_move; SELECT base_object_name AS target FROM sys.synonyms WHERE name = N'obs_bin'; "
                + "IF 1 = 1 BEGIN DROP SYNONYM dbo.obs_bin; CREATE SYNONYM dbo.obs_bin FOR dbo.obs_bin_large; END; SELECT base_object_name AS target FROM sys.synonyms WHERE name = N'obs_bin';")).ToString());
    }

    [Fact]
    public async Task A_synonym_created_again_without_a_drop_is_refused()
    {
        // So the first target stands (2714), as a second CREATE of a procedure is refused.
        Assert.Equal(
            ["refused: 2714", "target: [dbo].[obs_bin_small]"],
            (await Run(
                ["CREATE SYNONYM dbo.obs_bin FOR dbo.obs_bin_small;"],
                "BEGIN TRY EXEC sp_executesql N'CREATE SYNONYM dbo.obs_bin FOR dbo.obs_bin_large;'; END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS refused; END CATCH; SELECT base_object_name AS target FROM sys.synonyms WHERE name = N'obs_bin';")).Sets);
    }

    [Fact]
    public async Task A_name_in_full_width_letters_runs_the_procedure_of_that_name()
    {
        // As long as sp_executesql, which it isn't. In full-width letters that one runs a string where the server's collation ignores width
        // (RenamedObjectObservationTests).
        const string Saplings = "\uFF54\uFF41\uFF4C\uFF4C\uFF3F\uFF53\uFF41\uFF50\uFF4C\uFF49\uFF4E\uFF47\uFF53";

        Assert.Equal("n: 1", (await Run([$"CREATE PROCEDURE dbo.{Saplings} AS SELECT 1 AS n;"], $"EXEC dbo.{Saplings}")).ToString());
    }
}
