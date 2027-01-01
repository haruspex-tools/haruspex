using System.Globalization;
using Haruspex.GraphDocument;
using Haruspex.SqlServer.Graph;
using Haruspex.SqlServer.Sources.Projects;

namespace Haruspex.Tests.Graph;

/// <summary>The edges that a definition sets off and no statement writes, and what a statement does through a name that stands for another object.</summary>
public sealed class UnwrittenEdgeTests
{
    private const string Hives = "CREATE TABLE apiary.hive (id int NOT NULL PRIMARY KEY);\nGO\n";

    [Fact]
    public void A_table_fires_each_trigger_on_it_for_its_events() => Assert.Equal(
        [
            "apiary.hive fires apiary.counted in trigger on delete, insert",
            "apiary.hive fires apiary.kept in trigger on update instead",
        ],
        Edges(
            Hives + """
            CREATE TRIGGER apiary.counted ON apiary.hive AFTER INSERT, DELETE AS PRINT 'counted';
            GO
            CREATE TRIGGER apiary.kept ON apiary.hive INSTEAD OF UPDATE AS PRINT 'kept';
            """,
            GraphEdgeKind.Fires));

    [Fact]
    public void A_disabled_trigger_is_possible_since_any_statement_may_enable_it() => Assert.Equal(
        ["apiary.hive fires apiary.counted? in trigger on insert"],
        Edges(Hives + "CREATE TRIGGER apiary.counted ON apiary.hive AFTER INSERT AS PRINT 'counted';\nGO\nDISABLE TRIGGER apiary.counted ON apiary.hive;", GraphEdgeKind.Fires));

    [Fact]
    public void A_statement_fires_the_triggers_on_the_database_for_its_event_and_any_where_the_event_is_not_known()
    {
        var graph = GraphText.Of("""
            CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS PRINT 'made';
            GO
            CREATE TRIGGER gone ON DATABASE FOR DROP_TABLE AS PRINT 'gone';
            GO
            CREATE PROCEDURE apiary.build AS CREATE TABLE apiary.frame (id int NOT NULL);
            GO
            CREATE PROCEDURE apiary.scratch AS CREATE TABLE #frame (id int NOT NULL);
            GO
            CREATE PROCEDURE apiary.measure AS UPDATE STATISTICS apiary.hive;
            """);

        Assert.Equal(
            [
                "apiary.build fires ddl-trigger:made in ddl-trigger",
                "apiary.measure fires ddl-trigger:gone? in ddl-trigger",
                "apiary.measure fires ddl-trigger:made? in ddl-trigger",
            ],
            Edges(graph, GraphEdgeKind.Fires).Where(e => !e.StartsWith("script:", StringComparison.Ordinal)));
        Assert.Contains(GraphText.From(graph, "apiary.measure"), l => l.StartsWith("! apiary.measure ddl-event names", StringComparison.Ordinal));
    }

    // Each operation on the parent acts on the child: what the action says, or a look that refuses the change.
    [Theory]
    [InlineData("", new[] { "reads|delete", "reads|truncate", "reads|update" })]
    [InlineData("ON DELETE CASCADE", new[] { "reads|truncate", "reads|update", "writes (delete)|delete" })]
    [InlineData("ON DELETE SET NULL ON UPDATE CASCADE", new[] { "reads|truncate", "writes (update)|delete", "writes (update)|update" })]
    [InlineData("ON UPDATE SET DEFAULT", new[] { "reads|delete", "reads|truncate", "writes (update)|update" })]
    public void A_foreign_key_acts_on_the_rows_that_refer(string actions, string[] expected)
    {
        var graph = GraphText.Of(Hives + $"CREATE TABLE apiary.frame (id int NOT NULL, hive_id int NULL DEFAULT 1 CONSTRAINT fk_hive REFERENCES apiary.hive (id) {actions});");

        Assert.Equal(
            expected.Select(e => e.Split('|')).Select(e => $"apiary.hive {e[0]} apiary.frame in foreign-key on {e[1]}").Order(StringComparer.Ordinal),
            GraphText.From(graph, "apiary.hive").Order(StringComparer.Ordinal));
        Assert.Equal(["apiary.frame references apiary.hive"], GraphText.From(graph, "apiary.frame"));
    }

    [Fact]
    public void A_key_that_another_statement_adds_or_may_drop_is_an_edge()
    {
        const string Add = Hives + "CREATE TABLE apiary.frame (hive_id int NULL);\nGO\nALTER TABLE apiary.frame ADD CONSTRAINT fk_hive FOREIGN KEY (hive_id) REFERENCES apiary.hive (id) ON DELETE CASCADE;";

        Assert.Contains("apiary.hive writes (delete) apiary.frame in foreign-key on delete", GraphText.From(GraphText.Of(Add), "apiary.hive"));
        Assert.Contains(
            "apiary.hive writes (delete) apiary.frame? in foreign-key on delete",
            GraphText.From(GraphText.Of(Add + "\nGO\nALTER TABLE apiary.frame DROP CONSTRAINT fk_hive;"), "apiary.hive"));
    }

    [Fact]
    public void An_edge_constraint_acts_from_both_nodes_and_fires_nothing()
    {
        var graph = GraphText.Of("""
            CREATE TABLE apiary.hive (id int NOT NULL) AS NODE;
            GO
            CREATE TABLE apiary.meadow (id int NOT NULL) AS NODE;
            GO
            CREATE TABLE apiary.visits (CONSTRAINT ec_visits CONNECTION (apiary.hive TO apiary.meadow) ON DELETE CASCADE) AS EDGE;
            """);

        foreach (var node in new[] { "apiary.hive", "apiary.meadow" })
            Assert.Contains($"{node} writes (delete) apiary.visits in edge-constraint on delete firing nothing", GraphText.From(graph, node));
    }

    [Fact]
    public void A_temporal_table_writes_its_history_and_a_query_over_time_reads_it()
    {
        var graph = GraphText.Of("""
            CREATE TABLE apiary.hive_past (id int NOT NULL, since datetime2 NOT NULL, until datetime2 NOT NULL);
            GO
            CREATE TABLE apiary.hive
            (
                id int NOT NULL PRIMARY KEY,
                since datetime2 GENERATED ALWAYS AS ROW START NOT NULL,
                until datetime2 GENERATED ALWAYS AS ROW END NOT NULL,
                PERIOD FOR SYSTEM_TIME (since, until)
            )
            WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = apiary.hive_past));
            GO
            CREATE VIEW apiary.hives AS SELECT h.id FROM apiary.hive AS h;
            GO
            CREATE PROCEDURE apiary.before AS SELECT h.id FROM apiary.hive FOR SYSTEM_TIME ALL AS h;
            GO
            CREATE PROCEDURE apiary.before_view AS SELECT h.id FROM apiary.hives FOR SYSTEM_TIME ALL AS h;
            GO
            CREATE PROCEDURE apiary.now AS SELECT h.id FROM apiary.hive AS h;
            """);

        Assert.Contains("apiary.hive writes (insert) apiary.hive_past in history on delete, update firing nothing", GraphText.From(graph, "apiary.hive"));
        Assert.Equal(
            ["apiary.before reads apiary.hive", "apiary.before reads apiary.hive_past through apiary.hive"],
            GraphText.From(graph, "apiary.before"));
        Assert.Contains("apiary.before_view reads apiary.hive_past through apiary.hive", GraphText.From(graph, "apiary.before_view"));
        Assert.Equal(["apiary.now reads apiary.hive"], GraphText.From(graph, "apiary.now"));
    }

    [Fact]
    public void A_history_table_with_no_written_name_is_said() => Assert.Contains(
        "! apiary.hive history-not-named names",
        GraphText.From(
            GraphText.Of("""
                CREATE TABLE apiary.hive
                (
                    id int NOT NULL PRIMARY KEY,
                    since datetime2 GENERATED ALWAYS AS ROW START NOT NULL,
                    until datetime2 GENERATED ALWAYS AS ROW END NOT NULL,
                    PERIOD FOR SYSTEM_TIME (since, until)
                )
                WITH (SYSTEM_VERSIONING = ON);
                """),
            "apiary.hive"));

    [Fact]
    public void A_write_to_a_table_under_an_indexed_view_changes_the_view()
    {
        const string View = Hives + "CREATE VIEW apiary.hives WITH SCHEMABINDING AS SELECT h.id FROM apiary.hive AS h;\nGO\n";

        Assert.Equal(
            ["apiary.hive writes (delete, insert, update) apiary.hives in indexed-view on delete, insert, truncate, update firing nothing"],
            GraphText.From(GraphText.Of(View + "CREATE UNIQUE CLUSTERED INDEX ix_hives ON apiary.hives (id);"), "apiary.hive"));
        Assert.Empty(GraphText.From(GraphText.Of(View), "apiary.hive"));
    }

    [Fact]
    public void A_table_runs_what_its_checks_defaults_computed_columns_and_filters_call() => Assert.Equal(
        [
            "apiary.frame executes apiary.checked",
            "apiary.frame executes apiary.given",
            "apiary.frame executes apiary.worked_out",
            "apiary.frame references apiary.numbers",
        ],
        GraphText.From(
            GraphText.Of("""
                CREATE SEQUENCE apiary.numbers AS int;
                GO
                CREATE FUNCTION apiary.checked (@n int) RETURNS int AS BEGIN RETURN @n; END;
                GO
                CREATE FUNCTION apiary.given () RETURNS int AS BEGIN RETURN 1; END;
                GO
                CREATE FUNCTION apiary.worked_out (@n int) RETURNS int AS BEGIN RETURN @n; END;
                GO
                CREATE TABLE apiary.frame
                (
                    id int NOT NULL DEFAULT (NEXT VALUE FOR apiary.numbers),
                    size int NOT NULL DEFAULT (apiary.given()) CHECK (apiary.checked(size) > 0),
                    twice AS (apiary.worked_out(size))
                );
                """),
            "apiary.frame"));

    [Fact]
    public void A_write_through_a_view_is_one_of_the_table_underneath() => Assert.Equal(
        [
            "apiary.keep_one writes (insert) apiary.hive through apiary.hives",
            "apiary.keep_one writes (insert) apiary.hives",
        ],
        GraphText.From(
            GraphText.Of(Hives + "CREATE VIEW apiary.hives AS SELECT h.id FROM apiary.hive AS h;\nGO\nCREATE PROCEDURE apiary.keep_one AS INSERT INTO apiary.hives (id) VALUES (1);"),
            "apiary.keep_one"));

    // The trigger runs in place of the write only for the events it covers.
    [Theory]
    [InlineData("INSERT", "?")]
    [InlineData("DELETE", "")]
    public void A_write_that_an_instead_of_trigger_on_the_view_covers_is_possible_underneath(string covered, string doubt) => Assert.Contains(
        $"apiary.keep_one writes (insert) apiary.hive{doubt} through apiary.hives",
        GraphText.From(
            GraphText.Of(Hives + $"""
                CREATE VIEW apiary.hives AS SELECT h.id FROM apiary.hive AS h;
                GO
                CREATE TRIGGER apiary.kept ON apiary.hives INSTEAD OF {covered} AS PRINT 'kept';
                GO
                CREATE PROCEDURE apiary.keep_one AS INSERT INTO apiary.hives (id) VALUES (1);
                """),
            "apiary.keep_one"));

    [Fact]
    public void A_write_through_a_view_of_several_may_be_of_each_at_any_depth()
    {
        var lines = GraphText.From(
            GraphText.Of(Hives + """
                CREATE TABLE apiary.frame (id int NOT NULL, hive_id int NOT NULL);
                GO
                CREATE FUNCTION apiary.frames () RETURNS TABLE AS RETURN SELECT f.id, f.hive_id FROM apiary.frame AS f;
                GO
                CREATE SYNONYM apiary.home FOR apiary.hive;
                GO
                CREATE VIEW apiary.both AS SELECT f.id, h.id AS hive_id FROM apiary.frames() AS f JOIN apiary.home AS h ON h.id = f.hive_id;
                GO
                CREATE PROCEDURE apiary.move AS UPDATE apiary.both SET id = 2;
                """),
            "apiary.move");

        Assert.Contains("apiary.move writes (update) apiary.frame? through apiary.frames", lines);
        Assert.Contains("apiary.move writes (update) apiary.hive? through apiary.home", lines);
    }

    [Fact]
    public void A_write_through_a_view_of_another_databases_table_says_so()
    {
        var lines = GraphText.From(
            GraphText.Of("CREATE VIEW apiary.entries AS SELECT e.id FROM ledger.dbo.entry AS e;\nGO\nCREATE PROCEDURE apiary.keep_one AS INSERT INTO apiary.entries (id) VALUES (1);"),
            "apiary.keep_one");

        Assert.Contains("apiary.keep_one writes (insert) ledger.dbo.entry? through apiary.entries", lines);
        Assert.Contains("! apiary.keep_one other-database outside", lines);
    }

    [Fact]
    public void A_use_of_a_synonym_is_one_of_what_it_stands_for()
    {
        var graph = GraphText.Of(Hives + """
            CREATE SYNONYM apiary.home FOR apiary.hive;
            GO
            CREATE PROCEDURE apiary.tidy AS DELETE FROM apiary.home;
            """);

        Assert.Equal(["apiary.home references apiary.hive"], GraphText.From(graph, "apiary.home"));
        Assert.Equal(
            ["apiary.tidy writes (delete) apiary.hive through apiary.home", "apiary.tidy writes (delete) apiary.home"],
            GraphText.From(graph, "apiary.tidy"));
    }

    // A name that may be a system procedure's is as much in doubt through a synonym as it is in the call itself.
    [Theory]
    [InlineData("dbo.sp_keep", new[] { "apiary.tidy executes apiary.run", "apiary.tidy executes dbo.sp_keep? through apiary.run", "! apiary.tidy system-procedure any" })]
    [InlineData("sys.sp_executesql", new[] { "apiary.tidy executes apiary.run", "apiary.tidy executes sys.sp_executesql through apiary.run", "! apiary.tidy dynamic-sql any" })]
    [InlineData("apiary.sp_keep", new[] { "apiary.tidy executes apiary.run", "apiary.tidy executes apiary.sp_keep through apiary.run" })]
    [InlineData("dbo.xp_keep", new[] { "apiary.tidy executes apiary.run", "apiary.tidy executes dbo.xp_keep through apiary.run" })]
    public void A_synonym_for_what_may_be_a_system_procedure_says_so(string target, string[] expected)
    {
        var graph = GraphText.Of($"""
            {Hives}
            CREATE PROCEDURE dbo.sp_keep AS DELETE FROM apiary.hive;
            GO
            CREATE PROCEDURE apiary.sp_keep AS DELETE FROM apiary.hive;
            GO
            CREATE PROCEDURE dbo.xp_keep AS DELETE FROM apiary.hive;
            GO
            CREATE SYNONYM apiary.run FOR {target};
            GO
            CREATE PROCEDURE apiary.tidy AS EXEC apiary.run N'DELETE FROM apiary.hive;';
            """);

        Assert.Equal(expected, GraphText.From(graph, "apiary.tidy"));
    }

    // A name the server keeps means through a synonym what it means where a statement writes it. One of its views is under sys, where no project's table is.
    [Theory]
    [InlineData("SELECT o.id FROM {0} AS o", "dbo.sysobjects", "apiary.run references sys.sysobjects | apiary.direct reads sys.sysobjects | apiary.tidy reads apiary.run | apiary.tidy reads sys.sysobjects through apiary.run")]
    [InlineData("DELETE FROM {0}", "dbo.sysobjects", "apiary.run references sys.sysobjects | apiary.direct writes (delete) sys.sysobjects | apiary.tidy writes (delete) apiary.run | apiary.tidy writes (delete) sys.sysobjects through apiary.run")]
    [InlineData("SELECT o.id FROM {0} AS o", "sysobjects", "apiary.run references sys.sysobjects | apiary.direct reads sys.sysobjects | apiary.tidy reads apiary.run | apiary.tidy reads sys.sysobjects through apiary.run")]
    [InlineData("SELECT o.id FROM {0} AS o", "ledger.dbo.sysobjects", "apiary.run references ledger.sys.sysobjects? | ! apiary.run other-database outside | apiary.direct reads ledger.sys.sysobjects? | ! apiary.direct other-database outside | apiary.tidy reads apiary.run | apiary.tidy reads ledger.sys.sysobjects? through apiary.run | ! apiary.tidy other-database outside")]
    [InlineData("SELECT o.id FROM {0} AS o", "apiary.sysobjects", "apiary.run references apiary.sysobjects | apiary.direct reads apiary.sysobjects | apiary.tidy reads apiary.run | apiary.tidy reads apiary.sysobjects through apiary.run")]
    [InlineData("EXEC {0}", "dbo.sp_who", "apiary.run references dbo.sp_who? | apiary.direct executes dbo.sp_who? | apiary.tidy executes apiary.run | apiary.tidy executes dbo.sp_who? through apiary.run | ! apiary.tidy system-procedure any")]
    public void A_synonym_for_a_name_the_server_keeps_is_followed_as_the_name_is(string statement, string target, string expected)
    {
        var graph = GraphText.Of($"""
            {Hives}
            CREATE TABLE dbo.sysobjects (id int NOT NULL);
            GO
            CREATE TABLE apiary.sysobjects (id int NOT NULL);
            GO
            CREATE PROCEDURE dbo.sp_who AS DELETE FROM apiary.hive;
            GO
            CREATE SYNONYM apiary.run FOR {target};
            GO
            CREATE PROCEDURE apiary.direct AS {string.Format(CultureInfo.InvariantCulture, statement, target)};
            GO
            CREATE PROCEDURE apiary.tidy AS {string.Format(CultureInfo.InvariantCulture, statement, "apiary.run")};
            """);

        string[] lines = [.. GraphText.From(graph, "apiary.run"), .. GraphText.From(graph, "apiary.direct"), .. GraphText.From(graph, "apiary.tidy")];
        Assert.Equal(expected, string.Join(" | ", lines));
    }

    [Theory]
    [InlineData("TRUNCATE TABLE {0}", "dbo.sysobjects", "apiary.tidy writes (truncate) dbo.sysobjects")]
    [InlineData("TRUNCATE TABLE {0}", "ledger.dbo.sysobjects", "apiary.tidy writes (truncate) ledger.dbo.sysobjects?")]
    [InlineData("CREATE STATISTICS s ON {0} (id)", "dbo.sysobjects", "apiary.tidy references dbo.sysobjects")]
    [InlineData("CREATE STATISTICS s ON {0} (id)", "ledger.dbo.sysobjects", "apiary.tidy references ledger.dbo.sysobjects?")]
    [InlineData("UPDATE STATISTICS {0}", "dbo.sysobjects", "apiary.tidy references dbo.sysobjects")]
    [InlineData("UPDATE STATISTICS {0}", "ledger.dbo.sysobjects", "apiary.tidy references ledger.dbo.sysobjects?")]
    [InlineData("SET IDENTITY_INSERT {0} ON", "dbo.sysobjects", "apiary.tidy references dbo.sysobjects")]
    [InlineData("SET IDENTITY_INSERT {0} ON", "ledger.dbo.sysobjects", "apiary.tidy references ledger.dbo.sysobjects?")]
    public void A_statement_that_neither_reads_nor_changes_rows_means_the_project_s_table_whatever_its_name(string statement, string target, string expected)
    {
        var lines = GraphText.From(GraphText.Of($"""
            CREATE SCHEMA apiary;
            GO
            CREATE TABLE dbo.sysobjects (id int NOT NULL);
            GO
            CREATE PROCEDURE apiary.tidy AS {string.Format(CultureInfo.InvariantCulture, statement, target)};
            """), "apiary.tidy");

        Assert.Contains(lines, l => l.StartsWith(expected, StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("sys.sysobjects", StringComparison.Ordinal));
    }

    [Fact]
    public void A_synonym_for_a_synonym_is_not_followed()
    {
        var graph = GraphText.Of(Hives + """
            CREATE SYNONYM apiary.home FOR apiary.hive;
            GO
            CREATE SYNONYM apiary.house FOR apiary.home;
            GO
            CREATE PROCEDURE apiary.tidy AS DELETE FROM apiary.house;
            """);

        Assert.Contains("! apiary.house synonym-of-synonym names", GraphText.From(graph, "apiary.house"));
        Assert.Equal(["apiary.tidy writes (delete) apiary.house"], GraphText.From(graph, "apiary.tidy"));
    }

    [Fact]
    public void A_truncate_fires_nothing() => Assert.Equal(
        ["apiary.clear writes (truncate) apiary.hive firing nothing"],
        GraphText.From(GraphText.Of(Hives + "CREATE PROCEDURE apiary.clear AS TRUNCATE TABLE apiary.hive;"), "apiary.clear"));

    [Fact]
    public void A_column_a_parameter_a_returned_value_and_a_table_type_name_their_types()
    {
        var graph = GraphText.Of("""
            CREATE TYPE apiary.weight FROM int;
            GO
            CREATE FUNCTION apiary.checked (@n int) RETURNS int AS BEGIN RETURN @n; END;
            GO
            CREATE TABLE apiary.hive (weight apiary.weight NOT NULL);
            GO
            CREATE PROCEDURE apiary.weigh @weight apiary.weight AS SELECT 1 AS one;
            GO
            CREATE FUNCTION apiary.heaviest () RETURNS apiary.weight AS BEGIN RETURN 1; END;
            GO
            CREATE TYPE apiary.weights AS TABLE (weight apiary.weight NOT NULL CHECK (apiary.checked(weight) > 0));
            """);

        foreach (var from in new[] { "apiary.hive", "apiary.weigh", "apiary.heaviest", "type:apiary.weights" })
            Assert.Contains($"{from} references type:apiary.weight", GraphText.From(graph, from));
        Assert.Contains("type:apiary.weights executes apiary.checked", GraphText.From(graph, "type:apiary.weights"));
    }

    [Theory]
    [InlineData("ON", "")]
    [InlineData("OFF", "?")]
    public void A_policy_names_its_table_and_both_run_its_function(string state, string mark)
    {
        var graph = GraphText.Of(Hives + """
            CREATE FUNCTION apiary.seen (@id int) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS ok WHERE @id > 0;
            GO
            CREATE SECURITY POLICY apiary.guard ADD FILTER PREDICATE apiary.seen(id) ON apiary.hive WITH (STATE = $STATE);
            """.Replace("$STATE", state, StringComparison.Ordinal));

        Assert.Equal(["apiary.guard executes apiary.seen", "apiary.guard references apiary.hive"], GraphText.From(graph, "apiary.guard"));
        Assert.Equal([$"apiary.hive executes apiary.seen{mark} in security-policy"], GraphText.From(graph, "apiary.hive"));
    }

    // A name written in another case, or with the variable that gives this database's name, is the table's. A database that the source doesn't declare may be this one.
    [Theory]
    [InlineData("Apiary.FRAME", "")]
    [InlineData("[$(DatabaseName)].apiary.frame", "")]
    [InlineData("other.apiary.frame", "?")]
    [InlineData("master.apiary.frame", null)]
    public void A_key_is_of_the_table_its_statement_names(string table, string? doubt)
    {
        using var dir = new TempDirectory();
        dir.File("own.sqlproj", "<Project Sdk=\"Microsoft.Build.Sql/2.3.0\" />");
        dir.File("a.sql", Hives + "CREATE TABLE apiary.frame (hive_id int NULL);");
        dir.File("b.sql", $"ALTER TABLE {table} ADD CONSTRAINT fk_hive FOREIGN KEY (hive_id) REFERENCES apiary.hive (id) ON DELETE CASCADE;");

        var graph = ObjectGraph.Of(SqlProjectReader.Read(Path.Combine(dir.Path, "own.sqlproj"), statements: true).Model);

        Assert.Equal(
            doubt is null ? [] : [$"apiary.hive writes (delete) apiary.frame{doubt} in foreign-key on delete"],
            GraphText.From(graph, "apiary.hive").Where(l => l.Contains(" writes ", StringComparison.Ordinal)));
        Assert.All(graph.Edges, e => Assert.Contains(graph.Nodes, n => n.Id == e.From));
    }

    // What a body adds to an object is there once the body has run, so whoever then uses the object sets it off.
    [Theory]
    [InlineData("ALTER TABLE apiary.frame ADD CONSTRAINT fk_hive FOREIGN KEY (hive_id) REFERENCES apiary.hive (id) ON DELETE CASCADE", "apiary.hive writes (delete) apiary.frame? in foreign-key on delete")]
    [InlineData("ALTER TABLE frame ADD CONSTRAINT fk_hive FOREIGN KEY (hive_id) REFERENCES apiary.hive (id) ON DELETE CASCADE", "apiary.hive writes (delete) apiary.frame? in foreign-key on delete")]
    [InlineData("IF 1 = 1 BEGIN ALTER TABLE apiary.frame ADD CONSTRAINT fk_hive FOREIGN KEY (hive_id) REFERENCES apiary.hive (id); END", "apiary.hive reads apiary.frame? in foreign-key on delete")]
    [InlineData("CREATE TABLE apiary.fresh (hive_id int NULL REFERENCES apiary.hive (id) ON DELETE CASCADE)", "apiary.hive writes (delete) apiary.fresh? in foreign-key on delete")]
    [InlineData("ALTER TABLE apiary.hive SET (SYSTEM_VERSIONING = ON (HISTORY_TABLE = apiary.past))", "apiary.hive writes (insert) apiary.past? in history on delete, update firing nothing")]
    [InlineData("CREATE UNIQUE CLUSTERED INDEX ix_hives ON apiary.hives (id)", "apiary.hive writes (delete, insert, update) apiary.hives? in indexed-view on delete, insert, truncate, update firing nothing")]
    [InlineData("CREATE SECURITY POLICY apiary.guard ADD FILTER PREDICATE apiary.seen(id) ON apiary.hive", "apiary.hive executes apiary.seen? in security-policy")]
    [InlineData("ALTER TABLE apiary.hive ADD CHECK (apiary.counted() > 0)", "apiary.hive executes apiary.counted?")]
    public void What_a_body_adds_sets_off_what_a_script_s_does_and_is_possible(string statement, string expected)
    {
        string Script(string module) => $"""
            CREATE TABLE apiary.hive (id int NOT NULL PRIMARY KEY);
            GO
            CREATE TABLE apiary.frame (hive_id int NULL);
            GO
            CREATE TABLE apiary.past (id int NOT NULL);
            GO
            CREATE VIEW apiary.hives WITH SCHEMABINDING AS SELECT h.id FROM apiary.hive AS h;
            GO
            CREATE FUNCTION apiary.seen (@id int) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS ok;
            GO
            CREATE FUNCTION apiary.counted () RETURNS int AS BEGIN RETURN 1; END;
            GO
            {module} {statement};
            """;

        Assert.Contains(expected, GraphText.From(GraphText.Of(Script("CREATE PROCEDURE apiary.change AS")), "apiary.hive"));
        Assert.Contains(expected, GraphText.From(GraphText.Of(Script("CREATE TRIGGER apiary.changed ON apiary.frame AFTER INSERT AS")), "apiary.hive"));
        Assert.Contains(expected, GraphText.From(GraphText.Of(Script("CREATE TRIGGER changed ON DATABASE FOR DROP_VIEW AS")), "apiary.hive"));
    }

    // Without a schema, a body's name is its own schema's or dbo's, by who calls it.
    [Theory]
    [InlineData("DROP INDEX ix_hives ON hives")]
    [InlineData("DROP INDEX ix_hives ON apiary.hives")]
    public void An_index_that_a_body_may_drop_is_possible(string drop) =>
        Assert.Contains("apiary.hive writes (delete, insert, update) apiary.hives? in indexed-view on delete, insert, truncate, update firing nothing", GraphText.From(GraphText.Of($"""
            CREATE TABLE apiary.hive (id int NOT NULL PRIMARY KEY);
            GO
            CREATE VIEW apiary.hives WITH SCHEMABINDING AS SELECT h.id FROM apiary.hive AS h;
            GO
            CREATE UNIQUE CLUSTERED INDEX ix_hives ON apiary.hives (id);
            GO
            CREATE PROCEDURE apiary.change AS {drop};
            """), "apiary.hive"));

    [Fact]
    public void A_read_over_time_reads_the_history_that_a_body_gives_the_table() =>
        Assert.Contains("apiary.look reads apiary.past? through apiary.hive", GraphText.From(GraphText.Of("""
            CREATE TABLE apiary.hive (id int NOT NULL PRIMARY KEY);
            GO
            CREATE TABLE apiary.past (id int NOT NULL);
            GO
            CREATE PROCEDURE apiary.change AS ALTER TABLE apiary.hive SET (SYSTEM_VERSIONING = ON (HISTORY_TABLE = apiary.past));
            GO
            CREATE PROCEDURE apiary.look AS SELECT h.id FROM apiary.hive FOR SYSTEM_TIME ALL AS h;
            """), "apiary.look"));

    // An object that only a body makes stays one that a statement makes, spelt in one way wherever it is named.
    [Fact]
    public void A_table_that_bodies_make_and_change_is_one_node()
    {
        var graph = GraphText.Of("""
            CREATE TABLE apiary.hive (id int NOT NULL PRIMARY KEY);
            GO
            CREATE PROCEDURE apiary.make AS CREATE TABLE apiary.fresh (hive_id int NULL);
            GO
            CREATE PROCEDURE apiary.tie AS ALTER TABLE Apiary.Fresh ADD CONSTRAINT fk_hive FOREIGN KEY (hive_id) REFERENCES apiary.hive (id) ON DELETE CASCADE;
            """);

        var fresh = Assert.Single(graph.Nodes, n => n.Name.Equals("apiary.fresh", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("statement", fresh.Origin);
        Assert.Contains(graph.Edges, e => e.From == "object:apiary.hive" && e.Kind == GraphEdgeKind.Writes && e.To == fresh.Id);
        Assert.Contains(graph.Edges, e => e.From == fresh.Id && e.To == "object:apiary.hive");
        Assert.All(graph.Edges, e => Assert.Contains(graph.Nodes, n => n.Id == e.From));
        Assert.All(graph.Unresolved, u => Assert.Contains(graph.Nodes, n => n.Id == u.In));
    }

    // Nothing makes the table, so no definition says how it is spelt.
    [Fact]
    public void A_table_that_bodies_only_change_is_one_node_however_it_is_spelt()
    {
        var graph = GraphText.Of("""
            CREATE TABLE apiary.hive (id int NOT NULL PRIMARY KEY);
            GO
            CREATE PROCEDURE apiary.tie AS ALTER TABLE apiary.fresh ADD CONSTRAINT fk_hive FOREIGN KEY (hive_id) REFERENCES apiary.hive (id), CONSTRAINT ck_one CHECK (apiary.missing() > 0);
            GO
            CREATE PROCEDURE apiary.tie_again AS ALTER TABLE Apiary.Fresh ADD CONSTRAINT fk_again FOREIGN KEY (other_id) REFERENCES apiary.hive (id), CONSTRAINT ck_two CHECK (apiary.missing() > 1);
            """);

        var fresh = Assert.Single(graph.Nodes, n => n.Name.Equals("apiary.fresh", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, Assert.Single(graph.Edges, e => e.From == fresh.Id && e.To == "object:apiary.hive").Sites.Count);
        Assert.Contains(graph.Unresolved, u => u.In == fresh.Id);
        Assert.All(graph.Edges, e => Assert.Contains(graph.Nodes, n => n.Id == e.From));
        Assert.All(graph.Unresolved, u => Assert.Contains(graph.Nodes, n => n.Id == u.In));
    }

    [Fact]
    public void A_table_that_a_body_changes_says_that_it_is_defined_twice() =>
        Assert.Contains(GraphText.From(GraphText.Of("""
            CREATE TABLE apiary.hive (id int NOT NULL PRIMARY KEY);
            GO
            CREATE PROCEDURE apiary.change AS ALTER TABLE apiary.hive ADD note int NULL;
            """), "apiary.hive"), l => l.StartsWith("! apiary.hive defined-twice", StringComparison.Ordinal));

    // Which statement runs last isn't always told, so a key that another statement may take away is only possible.
    [Theory]
    [InlineData("ALTER TABLE apiary.frame DROP CONSTRAINT fk_hive;")]
    [InlineData("ALTER TABLE Apiary.FRAME DROP CONSTRAINT fk_hive;")]
    [InlineData("ALTER TABLE other.apiary.frame DROP CONSTRAINT fk_hive;")]
    [InlineData("IF 1 = 1 ALTER TABLE apiary.frame DROP CONSTRAINT fk_hive;")]
    [InlineData("DROP TABLE apiary.frame;")]
    public void A_key_that_a_statement_may_take_away_is_possible(string drop) =>
        Assert.Contains("apiary.hive writes (delete) apiary.frame? in foreign-key on delete", GraphText.From(GraphText.Of(
            $"""
            {Hives}
            CREATE TABLE apiary.frame (hive_id int NULL);
            ALTER TABLE apiary.frame ADD CONSTRAINT fk_hive FOREIGN KEY (hive_id) REFERENCES apiary.hive (id) ON DELETE CASCADE;
            GO
            {drop}
            """), "apiary.hive"));

    // The model holds a table's changes, but not a view's.
    [Fact]
    public void An_index_that_a_statement_may_take_from_a_view_is_possible() =>
        Assert.Contains("apiary.hive writes (delete, insert, update) apiary.ids? in indexed-view on delete, insert, truncate, update firing nothing", GraphText.From(GraphText.Of(
            Hives + """
            CREATE VIEW apiary.ids WITH SCHEMABINDING AS SELECT id FROM apiary.hive;
            GO
            CREATE UNIQUE CLUSTERED INDEX ux_id ON apiary.ids (id);
            GO
            DROP INDEX ux_id ON Apiary.IDS;
            """), "apiary.hive"));

    // The database may be this one or not, whether the source has a table of the name or none.
    [Theory]
    [InlineData("CREATE TABLE other.apiary.frame (hive_id int NULL REFERENCES apiary.hive (id) ON DELETE CASCADE);")]
    [InlineData("ALTER TABLE other.apiary.frame ADD CONSTRAINT fk_hive FOREIGN KEY (hive_id) REFERENCES apiary.hive (id) ON DELETE CASCADE;")]
    public void A_key_of_a_table_in_a_database_that_may_be_this_one_is_possible(string sql) =>
        Assert.Contains("apiary.hive writes (delete) apiary.frame? in foreign-key on delete", GraphText.From(GraphText.Of(Hives + sql), "apiary.hive"));

    private static IEnumerable<string> Edges(string sql, GraphEdgeKind kind) => Edges(GraphText.Of(sql), kind);

    private static IEnumerable<string> Edges(DependencyGraph graph, GraphEdgeKind kind) =>
        GraphText.Lines(graph).Where(l => l.Contains($" {kind.ToString().ToLowerInvariant()} ", StringComparison.Ordinal) && !l.StartsWith('!'));
}
