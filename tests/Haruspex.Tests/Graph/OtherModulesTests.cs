using Haruspex.GraphDocument;
using Haruspex.SqlServer.Graph;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources.Projects;

namespace Haruspex.Tests.Graph;

/// <summary>What the code of another database, whose project this one refers to, does to this one.</summary>
public class OtherModulesTests
{
    private const string Hives = """
        CREATE TABLE apiary.hive (id int NOT NULL);
        GO
        CREATE TABLE apiary.swarm (id int NOT NULL);
        GO
        CREATE PROCEDURE apiary.move AS EXEC [$(Ledger)].dbo.post;
        """;

    private const string Call = "apiary.move executes [$(Ledger)].dbo.post";
    private const string Outside = "! apiary.move other-database outside";
    private const string Any = "! apiary.move runs-elsewhere any";

    // The ledger's project doesn't say which database is this one, so what it names is only possible.
    [Theory]
    [InlineData("DELETE [$(Apiary)].apiary.hive", new[] { "apiary.move writes (delete) apiary.hive? through [$(Ledger)].dbo.post" })]
    [InlineData("DELETE apiary_db.apiary.hive", new[] { "apiary.move writes (delete) apiary.hive? through [$(Ledger)].dbo.post" })]
    [InlineData("TRUNCATE TABLE apiary_db.apiary.hive", new[] { "apiary.move writes (truncate) apiary.hive? through [$(Ledger)].dbo.post firing nothing" })]
    [InlineData("SELECT * FROM apiary_db.apiary.hive", new[] { "apiary.move reads apiary.hive? * through [$(Ledger)].dbo.post" })]
    [InlineData("SELECT h.id FROM far.apiary_db.apiary.hive AS h", new[] { "apiary.move reads apiary.hive? through [$(Ledger)].dbo.post" })]
    [InlineData("SELECT o.name FROM apiary_db.sys.objects AS o", new string[0])]
    [InlineData("SELECT d.name FROM master.dbo.hive AS d", new string[0])]
    [InlineData("INSERT dbo.entry (id) VALUES (1)", new string[0])]
    [InlineData("GRANT EXECUTE ON dbo.sweep TO teller", new string[0])]
    public void What_a_called_module_does_here_is_possible_and_no_more_is_in_doubt(string body, string[] here) =>
        Assert.Equal([.. here.Prepend(Call).Order(StringComparer.Ordinal), Outside], Moves($"""
            CREATE TABLE dbo.entry (id int NOT NULL);
            GO
            CREATE PROCEDURE dbo.sweep AS DELETE apiary_db.apiary.swarm;
            GO
            CREATE PROCEDURE dbo.post AS {body};
            """));

    [Fact]
    public void A_name_that_nothing_here_has_is_said() =>
        Assert.Equal([Call, "! apiary.move maybe-this-database names: apiary.frame", Outside], Moves("CREATE PROCEDURE dbo.post AS DELETE apiary_db.apiary.frame;"));

    // Each way that the ledger's own objects lead on from the procedure that is called.
    [Theory]
    [InlineData("EXEC dbo.next", "CREATE PROCEDURE dbo.next AS DELETE apiary_db.apiary.hive;", "writes (delete)")]
    [InlineData("SELECT v.id FROM dbo.v AS v", "CREATE VIEW dbo.v AS SELECT h.id FROM apiary_db.apiary.hive AS h;", "reads")]
    [InlineData("SELECT dbo.f() AS n", "CREATE FUNCTION dbo.f () RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM apiary_db.apiary.hive); END;", "reads")]
    [InlineData("SELECT s.id FROM dbo.s AS s", "CREATE SYNONYM dbo.s FOR apiary_db.apiary.hive;", "reads")]
    [InlineData("DELETE dbo.s", "CREATE SYNONYM dbo.s FOR apiary_db.apiary.hive;", "writes (delete)")]
    [InlineData("DELETE dbo.v", "CREATE VIEW dbo.v AS SELECT h.id FROM apiary_db.apiary.hive AS h;", "writes (delete)")]
    [InlineData("INSERT dbo.entry (id) VALUES (1)", "CREATE TRIGGER dbo.noted ON dbo.entry AFTER INSERT AS DELETE apiary_db.apiary.hive;", "writes (delete)")]
    [InlineData("DELETE dbo.entry", "CREATE TABLE dbo.line (id int NOT NULL, entry_id int NULL REFERENCES dbo.entry (id) ON DELETE CASCADE);\nGO\nCREATE TRIGGER dbo.noted ON dbo.line AFTER DELETE AS DELETE apiary_db.apiary.hive;", "writes (delete)")]
    [InlineData("CREATE TABLE dbo.fresh (id int NULL)", "CREATE TRIGGER watch ON DATABASE FOR CREATE_TABLE AS DELETE apiary_db.apiary.hive;", "writes (delete)")]
    [InlineData("INSERT dbo.line (id) VALUES (1)", "CREATE FUNCTION dbo.f () RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM apiary_db.apiary.hive); END;\nGO\nCREATE TABLE dbo.line (id int NOT NULL CHECK (dbo.f() > 0));", "reads")]
    public void What_the_module_leads_to_is_followed(string body, string also, string does)
    {
        var moves = Moves($"CREATE TABLE dbo.entry (id int NOT NULL PRIMARY KEY);\nGO\n{also}\nGO\nCREATE PROCEDURE dbo.post AS {body};");

        Assert.Contains($"apiary.move {does} apiary.hive? through [$(Ledger)].dbo.post", moves);
        Assert.DoesNotContain(Any, moves);
    }

    // What a use doesn't set off isn't there.
    [Theory]
    [InlineData("SELECT e.id FROM dbo.entry AS e", "CREATE TRIGGER dbo.noted ON dbo.entry AFTER INSERT AS DELETE apiary_db.apiary.hive;")]
    [InlineData("UPDATE dbo.entry SET id = 1", "CREATE TRIGGER dbo.noted ON dbo.entry AFTER INSERT AS DELETE apiary_db.apiary.hive;")]
    [InlineData("DROP PROCEDURE dbo.next", "CREATE PROCEDURE dbo.next AS DELETE apiary_db.apiary.hive;")]
    public void What_the_module_does_not_set_off_is_not_there(string body, string also) =>
        Assert.DoesNotContain(
            Moves($"CREATE TABLE dbo.entry (id int NOT NULL);\nGO\n{also}\nGO\nCREATE PROCEDURE dbo.post AS {body};"),
            l => l.Contains("apiary.hive", StringComparison.Ordinal));

    // Whatever can't be read, at any depth, may name anything here.
    [Theory]
    [InlineData("CREATE PROCEDURE dbo.post @sql nvarchar(max) = N'' AS EXEC (@sql);")]
    [InlineData("CREATE PROCEDURE dbo.post AS EXTERNAL NAME books.Post.Run;")]
    [InlineData("CREATE PROCEDURE dbo.post AS EXEC dbo.missing;")]
    [InlineData("CREATE PROCEDURE dbo.post AS SELECT m.id FROM dbo.missing AS m;")]
    [InlineData("CREATE PROCEDURE dbo.post AS SELECT w.id FROM #work AS w;")]
    [InlineData("CREATE PROCEDURE dbo.post AS EXEC apiary_db.apiary.tidy;")]
    [InlineData("CREATE PROCEDURE dbo.post AS EXEC far.apiary_db.apiary.tidy;")]
    [InlineData("CREATE PROCEDURE dbo.next @sql nvarchar(max) = N'' AS EXEC (@sql);\nGO\nCREATE PROCEDURE dbo.post AS EXEC dbo.next;")]
    [InlineData("CREATE SYNONYM dbo.next FOR apiary_db.apiary.tidy;\nGO\nCREATE PROCEDURE dbo.post AS EXEC dbo.next;")]
    [InlineData("CREATE PROCEDURE dbo.post AS RETURN;\nGO\nEXEC sp_MSforeachtable N'ALTER PROCEDURE dbo.post AS DELETE apiary_db.apiary.hive;';")]
    [InlineData("CREATE PROCEDURE dbo.other AS RETURN;")]
    [InlineData("CREATE PROCEDURE dbo.post AS THIS IS NOT SQL;")]
    public void A_call_that_leads_to_what_is_not_read_may_do_anything(string ledger) => Assert.Contains(Any, Moves(ledger));

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.post AS EXEC (N'DELETE apiary_db.apiary.hive;');")]
    [InlineData("CREATE PROCEDURE dbo.next AS EXEC (N'DELETE apiary_db.apiary.hive;');\nGO\nCREATE PROCEDURE dbo.post AS EXEC dbo.next;")]
    [InlineData("CREATE PROCEDURE dbo.post AS RETURN;\nGO\nEXEC (N'ALTER PROCEDURE dbo.post AS DELETE apiary_db.apiary.hive;');")]
    public void A_string_that_the_other_database_runs_is_followed(string ledger)
    {
        var moves = Moves(ledger);

        Assert.Contains("apiary.move writes (delete) apiary.hive? through [$(Ledger)].dbo.post", moves);
        Assert.DoesNotContain(Any, moves);
    }

    [Fact]
    public void A_call_whose_schema_is_not_written_may_be_of_the_caller_s() =>
        Assert.Contains(Any, GraphText.From(Graph("CREATE PROCEDURE apiary.move AS EXEC [$(Ledger)]..post;", "CREATE PROCEDURE dbo.post AS RETURN;\nGO\nCREATE PROCEDURE own.post AS RETURN;"), "apiary.move"));

    // The other database's own table of the name, and its trigger, are not what the view reads (docs/decisions/0290-a-name-the-server-keeps-for-itself-is-never-the-project-s.md).
    [Fact]
    public void A_write_through_a_view_of_a_name_the_server_keeps_there_is_of_the_server_s_view()
    {
        var graph = Graph(
            Hives + "\nGO\nCREATE VIEW apiary.far AS SELECT o.id FROM [$(Ledger)].dbo.sysobjects AS o;\nGO\nCREATE PROCEDURE apiary.tidy AS DELETE apiary.far;",
            "CREATE TABLE dbo.sysobjects (id int NOT NULL);\nGO\nCREATE TRIGGER dbo.noted ON dbo.sysobjects AFTER DELETE AS DELETE apiary_db.apiary.hive;");

        var lines = GraphText.From(graph, "apiary.tidy");

        Assert.Contains("apiary.tidy writes (delete) [$(Ledger)].sys.sysobjects? through apiary.far", lines);
        Assert.DoesNotContain(lines, l => l.Contains("apiary.hive", StringComparison.Ordinal) || l.Contains("dbo.sysobjects", StringComparison.Ordinal));
    }

    // The write here goes on as one that the project's own statement makes does.
    [Fact]
    public void A_write_here_reaches_what_a_view_and_a_synonym_stand_for()
    {
        var graph = Graph(
            Hives + "\nGO\nCREATE VIEW apiary.v AS SELECT h.id FROM apiary.hive AS h;\nGO\nCREATE SYNONYM apiary.s FOR apiary.swarm;",
            "CREATE PROCEDURE dbo.post AS BEGIN DELETE apiary_db.apiary.v; DELETE apiary_db.apiary.s; END;");

        Assert.Equal(
            [
                Call,
                "apiary.move writes (delete) apiary.hive? through apiary.v",
                "apiary.move writes (delete) apiary.s? through [$(Ledger)].dbo.post",
                "apiary.move writes (delete) apiary.swarm? through apiary.s",
                "apiary.move writes (delete) apiary.v? through [$(Ledger)].dbo.post",
                Outside,
            ],
            GraphText.From(graph, "apiary.move"));
    }

    // A view, a function and a table's trigger of the other database run code of its own too, whoever names them.
    [Theory]
    [InlineData("SELECT v.id FROM [$(Ledger)].dbo.v AS v", "reads", "[$(Ledger)].dbo.v")]
    [InlineData("SELECT f.id FROM [$(Ledger)].dbo.f() AS f", "reads", "[$(Ledger)].dbo.f")]
    [InlineData("DELETE [$(Ledger)].dbo.entry", "writes (insert)", "[$(Ledger)].dbo.entry")]
    [InlineData("DELETE [$(Ledger)].dbo.entries", "writes (insert)", "[$(Ledger)].dbo.entries")]
    [InlineData("DELETE [$(Ledger)].dbo.v", "writes (delete)", "[$(Ledger)].dbo.v")]
    [InlineData("DELETE apiary.far_entry", "writes (insert)", "apiary.far_entry")]
    [InlineData("EXEC apiary.far_post", "writes (update)", "apiary.far_post")]
    public void What_a_statement_here_sets_off_there_is_followed_back(string body, string does, string through)
    {
        var graph = Graph(
            $"""
            CREATE TABLE apiary.hive (id int NOT NULL);
            GO
            CREATE SYNONYM apiary.far_entry FOR [$(Ledger)].dbo.entry;
            GO
            CREATE SYNONYM apiary.far_post FOR [$(Ledger)].dbo.post;
            GO
            CREATE PROCEDURE apiary.move AS {body};
            """,
            """
            CREATE TABLE dbo.entry (id int NOT NULL);
            GO
            CREATE TRIGGER dbo.noted ON dbo.entry AFTER DELETE AS INSERT apiary_db.apiary.hive (id) VALUES (1);
            GO
            CREATE VIEW dbo.v AS SELECT h.id FROM apiary_db.apiary.hive AS h;
            GO
            CREATE VIEW dbo.entries AS SELECT e.id FROM dbo.entry AS e;
            GO
            CREATE FUNCTION dbo.f () RETURNS TABLE AS RETURN SELECT h.id FROM apiary_db.apiary.hive AS h;
            GO
            CREATE PROCEDURE dbo.post AS UPDATE apiary_db.apiary.hive SET id = 1;
            """);
        var moves = GraphText.From(graph, "apiary.move");

        Assert.Contains($"apiary.move {does} apiary.hive? through {through}", moves);
        Assert.Contains(Outside, moves);
        Assert.DoesNotContain(Any, moves);
    }

    // A third database that this project holds by its name is followed into, and one that a variable names there may be any, though a variable here has the name.
    [Theory]
    [InlineData("reports", "DatabaseVariableLiteralValue=\"reports\"", false)]
    [InlineData("[$(Reports)]", "DatabaseSqlCmdVariable=\"Reports\"", true)]
    public void A_call_on_to_a_third_database_is_followed_by_its_name(string third, string here, bool isAny)
    {
        using var dir = new TempDirectory();
        dir.File("own/own.sqlproj", $"""<Project Sdk="Microsoft.Build.Sql/2.3.0"><ItemGroup><ProjectReference Include="../ledger/ledger.sqlproj" DatabaseSqlCmdVariable="Ledger" /><ProjectReference Include="../reports/reports.sqlproj" {here} /></ItemGroup></Project>""");
        dir.File("own/a.sql", Hives);
        dir.File("ledger/ledger.sqlproj", """<Project Sdk="Microsoft.Build.Sql/2.3.0" />""");
        dir.File("ledger/a.sql", $"CREATE PROCEDURE dbo.post AS EXEC {third}.dbo.sum_up;");
        dir.File("reports/reports.sqlproj", """<Project Sdk="Microsoft.Build.Sql/2.3.0" />""");
        dir.File("reports/a.sql", "CREATE PROCEDURE dbo.sum_up AS SELECT h.id FROM apiary_db.apiary.hive AS h;");
        var moves = GraphText.From(ObjectGraph.Of(Model(dir)), "apiary.move");

        Assert.Equal(isAny, moves.Contains(Any));
        Assert.Equal(!isAny, moves.Contains("apiary.move reads apiary.hive? through [$(Ledger)].dbo.post"));
    }

    /// <summary>The other database's own level decides what its call by a built-in rowset function's name runs.</summary>
    [Theory]
    [InlineData("150", true)]
    [InlineData("160", false)]
    public void A_call_there_by_a_built_in_rowset_function_s_name_is_followed_below_its_level(string level, bool isFollowed)
    {
        const string Post = "CREATE PROCEDURE dbo.post AS SELECT s.id FROM generate_series(1, 2) AS s;";
        const string Own = "CREATE FUNCTION dbo.generate_series (@a int, @b int) RETURNS TABLE AS RETURN SELECT h.id FROM apiary_db.apiary.hive AS h;\nGO\n";

        Assert.Equal(isFollowed, AtLevel(level, Own + Post).Contains("apiary.move reads apiary.hive? through [$(Ledger)].dbo.post"));
        Assert.DoesNotContain(Any, AtLevel(level, Own + Post));

        // One that finds nothing there may run what its project doesn't have.
        Assert.Equal(isFollowed, AtLevel(level, Post).Contains(Any));
    }

    private static IReadOnlyList<string> AtLevel(string level, string ledger)
    {
        using var dir = new TempDirectory();
        dir.File("own/own.sqlproj", """<Project Sdk="Microsoft.Build.Sql/2.3.0"><ItemGroup><ProjectReference Include="../ledger/ledger.sqlproj" DatabaseSqlCmdVariable="Ledger" /></ItemGroup></Project>""");
        dir.File("own/a.sql", Hives);
        dir.File("ledger/ledger.sqlproj", $"""<Project Sdk="Microsoft.Build.Sql/2.3.0"><PropertyGroup><DSP>Microsoft.Data.Tools.Schema.Sql.Sql{level}DatabaseSchemaProvider</DSP></PropertyGroup></Project>""");
        dir.File("ledger/a.sql", ledger);
        return GraphText.From(ObjectGraph.Of(Model(dir)), "apiary.move");
    }

    [Fact]
    public void Modules_that_call_each_other_are_followed_once() =>
        Assert.Equal(
            [Call, "apiary.move writes (delete) apiary.hive? through [$(Ledger)].dbo.post", Outside],
            Moves("CREATE PROCEDURE dbo.post AS EXEC dbo.next;\nGO\nCREATE PROCEDURE dbo.next AS BEGIN DELETE apiary_db.apiary.hive; EXEC dbo.post; END;"));

    // The ledger comes back by a synonym here for a procedure of its own, and that by another.
    [Fact]
    public void Synonyms_that_lead_back_and_forth_are_followed_once()
    {
        var graph = Graph(
            Hives + "\nGO\nCREATE SYNONYM apiary.s FOR [$(Ledger)].dbo.entry;",
            "CREATE TABLE dbo.entry (id int NOT NULL);\nGO\nCREATE TRIGGER dbo.noted ON dbo.entry AFTER DELETE AS BEGIN DELETE apiary_db.apiary.s; DELETE apiary_db.apiary.hive; END;\nGO\nCREATE PROCEDURE dbo.post AS DELETE apiary_db.apiary.s;");

        Assert.Equal(
            [
                Call,
                "apiary.move writes (delete) [$(Ledger)].dbo.entry? through apiary.s",
                "apiary.move writes (delete) apiary.hive? through apiary.s",
                "apiary.move writes (delete) apiary.s? through [$(Ledger)].dbo.post",
                "apiary.move writes (delete) apiary.s? through apiary.s",
                Outside,
            ],
            GraphText.From(graph, "apiary.move"));
    }

    // A trigger on the server runs for a statement in any of its databases.
    [Fact]
    public void A_trigger_on_the_server_that_another_database_defines_runs_here()
    {
        var graph = Graph(
            "CREATE TABLE apiary.hive (id int NOT NULL);\nGO\nCREATE PROCEDURE apiary.move AS CREATE TABLE apiary.fresh (id int NULL);",
            "CREATE TRIGGER watch ON ALL SERVER FOR CREATE_TABLE AS DELETE apiary_db.apiary.hive;");
        var moves = GraphText.From(graph, "apiary.move");

        Assert.Contains("apiary.move fires server-trigger:watch? in ddl-trigger", moves);
        Assert.Contains("apiary.move writes (delete) apiary.hive? through server-trigger:watch", moves);
        Assert.Contains(Outside, moves);
        Assert.Contains(graph.Nodes, n => n is { Id: "server-trigger:watch", Kind: "ddl-trigger", Database: "$(Ledger)" });
    }

    [Fact]
    public void A_trigger_on_the_server_that_is_not_read_may_do_anything() =>
        Assert.Contains(Any, GraphText.From(
            Graph(
                "CREATE PROCEDURE apiary.move AS CREATE TABLE apiary.fresh (id int NULL);",
                "CREATE TRIGGER watch ON ALL SERVER FOR CREATE_TABLE AS DECLARE @sql nvarchar(99) = N'DELETE apiary_db.apiary.hive;'; EXEC (@sql);"),
            "apiary.move"));

    [Fact]
    public void A_trigger_on_the_server_that_this_project_defines_runs_for_the_other_database_s_statement() =>
        Assert.Equal(
            [Call, "apiary.move fires server-trigger:watch? in ddl-trigger through [$(Ledger)].dbo.post", Outside],
            GraphText.From(
                Graph(
                    Hives + "\nGO\nCREATE TRIGGER watch ON ALL SERVER FOR CREATE_TABLE AS DELETE apiary.hive;",
                    "CREATE PROCEDURE dbo.post AS CREATE TABLE dbo.fresh (id int NULL);"),
                "apiary.move"));

    // A trigger on a database runs for a statement about an object of that database, whichever one the statement is in.
    [Theory]
    [InlineData("CREATE_TABLE", "CREATE TABLE apiary_db.apiary.fresh (id int NULL)", true)]
    [InlineData("CREATE_TABLE", "SELECT 1 AS id INTO apiary_db.apiary.fresh", true)]
    [InlineData("ALTER_TABLE", "ALTER TABLE apiary_db.apiary.hive ADD note int NULL", true)]
    [InlineData("DROP_TABLE", "DROP TABLE apiary_db.apiary.hive", true)]
    [InlineData("CREATE_STATISTICS", "CREATE STATISTICS s ON apiary_db.apiary.hive (id)", true)]
    [InlineData("DROP_TABLE", "CREATE TABLE apiary_db.apiary.fresh (id int NULL)", false)]
    [InlineData("CREATE_TABLE", "CREATE TABLE dbo.fresh (id int NULL)", false)]
    [InlineData("CREATE_TABLE", "CREATE TABLE master.dbo.fresh (id int NULL)", false)]
    public void A_trigger_on_this_database_runs_for_what_the_other_does_to_its_objects(string of, string statement, bool isFired)
    {
        var moves = GraphText.From(Graph($"{Hives}\nGO\nCREATE TRIGGER watch ON DATABASE FOR {of} AS DELETE apiary.swarm;", $"CREATE PROCEDURE dbo.post AS {statement};"), "apiary.move");

        Assert.Equal(isFired, moves.Contains("apiary.move fires ddl-trigger:watch? in ddl-trigger through [$(Ledger)].dbo.post"));
        Assert.Contains(Outside, moves);
    }

    // Which event CREATE STATISTICS raises isn't known here, so it may be any, in either database.
    [Theory]
    [InlineData("CREATE TABLE [$(Ledger)].dbo.fresh (id int NULL)", true, false)]
    [InlineData("SELECT 1 AS id INTO [$(Ledger)].dbo.fresh", true, false)]
    [InlineData("CREATE STATISTICS s ON [$(Ledger)].dbo.entry (id)", true, true)]
    [InlineData("DROP TABLE [$(Ledger)].dbo.entry", false, false)]
    [InlineData("CREATE TABLE apiary.fresh (id int NULL)", false, true)]
    public void A_trigger_on_the_other_database_runs_for_what_is_done_to_its_objects(string statement, bool isFiredThere, bool isFiredHere)
    {
        var graph = Graph(
            $"CREATE TABLE apiary.hive (id int NOT NULL);\nGO\nCREATE TRIGGER own_watch ON DATABASE FOR CREATE_TABLE AS RETURN;\nGO\nCREATE PROCEDURE apiary.move AS {statement};",
            "CREATE TABLE dbo.entry (id int NOT NULL);\nGO\nCREATE TRIGGER watch ON DATABASE FOR CREATE_TABLE AS DELETE apiary_db.apiary.hive;");
        var moves = GraphText.From(graph, "apiary.move");

        Assert.Equal(isFiredThere, moves.Contains("apiary.move fires ddl-trigger:[$(Ledger)].[].watch? in ddl-trigger"));
        Assert.Equal(isFiredThere, moves.Contains("apiary.move writes (delete) apiary.hive? through ddl-trigger:[$(Ledger)].[].watch"));
        Assert.Equal(isFiredHere, moves.Any(m => m.Contains("ddl-trigger:own_watch", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_script_that_calls_the_other_database_does_what_its_code_does_here() => Assert.Contains(
        "script:a.sql writes (delete) apiary.hive? through [$(Ledger)].dbo.post",
        GraphText.From(
            Graph("CREATE TABLE apiary.hive (id int NOT NULL);\nGO\nEXEC [$(Ledger)].dbo.post;", "CREATE PROCEDURE dbo.post AS DELETE apiary_db.apiary.hive;"),
            "script:a.sql"));

    // The project doesn't say what this database is called, so a database that a name is of may be this one, and its trigger is only possible.
    [Fact]
    public void A_trigger_on_this_database_is_possible_for_a_name_that_may_be_of_this_one() =>
        Assert.Contains("apiary.move fires ddl-trigger:watch? in ddl-trigger", GraphText.From(
            GraphText.Of("CREATE TRIGGER watch ON DATABASE FOR CREATE_TABLE AS RETURN;\nGO\nCREATE PROCEDURE apiary.move AS CREATE TABLE apiary_db.apiary.fresh (id int NULL);"),
            "apiary.move"));

    [Fact]
    public void A_trigger_on_a_third_database_runs_for_what_the_other_does_to_its_objects()
    {
        using var dir = new TempDirectory();
        dir.File("own/own.sqlproj", """<Project Sdk="Microsoft.Build.Sql/2.3.0"><ItemGroup><ProjectReference Include="../ledger/ledger.sqlproj" DatabaseSqlCmdVariable="Ledger" /><ProjectReference Include="../reports/reports.sqlproj" DatabaseVariableLiteralValue="reports" /></ItemGroup></Project>""");
        dir.File("own/a.sql", Hives);
        dir.File("ledger/ledger.sqlproj", """<Project Sdk="Microsoft.Build.Sql/2.3.0" />""");
        dir.File("ledger/a.sql", "CREATE PROCEDURE dbo.post AS CREATE TABLE reports.dbo.fresh (id int NULL);");
        dir.File("reports/reports.sqlproj", """<Project Sdk="Microsoft.Build.Sql/2.3.0" />""");
        dir.File("reports/a.sql", "CREATE TRIGGER watch ON DATABASE FOR CREATE_TABLE AS DELETE apiary_db.apiary.hive;");

        Assert.Contains("apiary.move writes (delete) apiary.hive? through [$(Ledger)].dbo.post", GraphText.From(ObjectGraph.Of(Model(dir)), "apiary.move"));
    }

    [Fact]
    public void A_trigger_on_the_other_database_that_is_not_read_may_do_anything() =>
        Assert.Contains(Any, GraphText.From(
            Graph(
                "CREATE PROCEDURE apiary.move AS CREATE TABLE [$(Ledger)].dbo.fresh (id int NULL);",
                "CREATE TRIGGER watch ON DATABASE FOR CREATE_TABLE AS DECLARE @sql nvarchar(99) = N'DELETE apiary_db.apiary.hive;'; EXEC (@sql);"),
            "apiary.move"));

    // The rows of an earlier time come from the history of each table that a view is made of, in whichever database the view is.
    [Theory]
    [InlineData("SELECT v.id FROM [$(Ledger)].dbo.v FOR SYSTEM_TIME ALL AS v", "[$(Ledger)].dbo.v")]
    [InlineData("SELECT v.id FROM [$(Ledger)].dbo.outer_v FOR SYSTEM_TIME ALL AS v", "[$(Ledger)].dbo.outer_v")]
    [InlineData("SELECT v.id FROM [$(Ledger)].dbo.s FOR SYSTEM_TIME ALL AS v", "[$(Ledger)].dbo.s")]
    [InlineData("SELECT v.id FROM apiary.own_v FOR SYSTEM_TIME ALL AS v", "apiary.own_v")]
    [InlineData("EXEC [$(Ledger)].dbo.look", "[$(Ledger)].dbo.look")]
    [InlineData("EXEC [$(Ledger)].dbo.look_by_synonym", "[$(Ledger)].dbo.look_by_synonym")]
    public void A_read_over_time_through_the_other_database_reads_the_history(string body, string through)
    {
        var graph = Graph(
            $"""
            CREATE TABLE apiary.hive (id int NOT NULL PRIMARY KEY, a datetime2 GENERATED ALWAYS AS ROW START NOT NULL, b datetime2 GENERATED ALWAYS AS ROW END NOT NULL, PERIOD FOR SYSTEM_TIME (a, b)) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = apiary.past));
            GO
            CREATE TABLE apiary.past (id int NOT NULL, a datetime2 NOT NULL, b datetime2 NOT NULL);
            GO
            CREATE VIEW apiary.own_v AS SELECT v.id FROM [$(Ledger)].dbo.v AS v;
            GO
            CREATE PROCEDURE apiary.move AS {body};
            """,
            """
            CREATE VIEW dbo.v AS SELECT h.id FROM apiary_db.apiary.hive AS h;
            GO
            CREATE VIEW dbo.outer_v AS SELECT v.id FROM dbo.v AS v;
            GO
            CREATE SYNONYM dbo.s FOR apiary_db.apiary.hive;
            GO
            CREATE VIEW dbo.of_synonym AS SELECT s.id FROM dbo.s AS s;
            GO
            CREATE PROCEDURE dbo.look AS SELECT v.id FROM dbo.outer_v FOR SYSTEM_TIME ALL AS v;
            GO
            CREATE PROCEDURE dbo.look_by_synonym AS SELECT v.id FROM dbo.of_synonym FOR SYSTEM_TIME ALL AS v;
            """);

        Assert.Contains($"apiary.move reads apiary.past? through apiary.hive", GraphText.From(graph, "apiary.move"));
        Assert.Contains($"apiary.move reads apiary.hive? through {through}", GraphText.From(graph, "apiary.move"));
    }

    // A package that the other database lacks may have changed any of its objects.
    [Fact]
    public void A_database_that_is_not_all_read_may_do_anything()
    {
        using var dir = new TempDirectory();
        Project(dir, Hives, "CREATE PROCEDURE dbo.post AS RETURN;", """<ItemGroup><ArtifactReference Include="../lib/lost.dacpac" /></ItemGroup>""");

        Assert.Contains(Any, GraphText.From(ObjectGraph.Of(Model(dir)), "apiary.move"));
    }

    private static IReadOnlyList<string> Moves(string ledger) => GraphText.From(Graph(Hives, ledger), "apiary.move");

    private static DependencyGraph Graph(string own, string ledger)
    {
        using var dir = new TempDirectory();
        Project(dir, own, ledger);
        return ObjectGraph.Of(Model(dir));
    }

    private static void Project(TempDirectory dir, string own, string ledger, string references = "")
    {
        dir.File("own/own.sqlproj", """<Project Sdk="Microsoft.Build.Sql/2.3.0"><ItemGroup><ProjectReference Include="../ledger/ledger.sqlproj" DatabaseSqlCmdVariable="Ledger" /></ItemGroup></Project>""");
        dir.File("own/a.sql", own);
        dir.File("ledger/ledger.sqlproj", $"""<Project Sdk="Microsoft.Build.Sql/2.3.0">{references}</Project>""");
        dir.File("ledger/a.sql", ledger);
    }

    private static DatabaseModel Model(TempDirectory dir) => SqlProjectReader.Read(Path.Combine(dir.Path, "own", "own.sqlproj"), statements: true).Model;
}
