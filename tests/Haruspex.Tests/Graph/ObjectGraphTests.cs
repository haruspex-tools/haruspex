using Haruspex.GraphDocument;
using Haruspex.SqlServer.Graph;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Graph;

/// <summary>What each rule of <see cref="ObjectGraph"/> gives, on a small invented project: a line for each edge and each thing that can't be told (<see cref="GraphText"/>).</summary>
public class ObjectGraphTests
{
    [Fact]
    public void What_a_body_does_to_each_object_is_an_edge() => Assert.Equal(
        [
            "apiary.move executes apiary.price",
            "apiary.move executes apiary.tidy",
            "apiary.move reads apiary.hive",
            "apiary.move reads apiary.swarm",
            "apiary.move references apiary.tag",
            "apiary.move writes (insert) apiary.swarm *",
            "apiary.move writes (update) apiary.hive",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE TABLE apiary.hive (id int NOT NULL, n int NULL);
            GO
            CREATE TABLE apiary.swarm (id int NOT NULL);
            GO
            CREATE FUNCTION apiary.price (@n int) RETURNS int AS BEGIN RETURN @n; END;
            GO
            CREATE SEQUENCE apiary.tag AS int;
            GO
            CREATE PROCEDURE apiary.tidy AS RETURN;
            GO
            CREATE PROCEDURE apiary.move AS
            BEGIN
                UPDATE h SET n = apiary.price(h.n) FROM apiary.hive AS h JOIN apiary.swarm AS s ON s.id = h.id;
                INSERT INTO apiary.swarm VALUES (NEXT VALUE FOR apiary.tag);
                EXEC apiary.tidy;
            END;
            """), "apiary.move"));

    [Fact]
    public void A_trigger_names_its_table_and_reads_no_object_for_its_changed_rows() => Assert.Equal(
        [
            "apiary.audit references apiary.hive",
            "apiary.audit writes (insert) apiary.log",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE TABLE apiary.hive (id int NOT NULL, n int NULL);
            GO
            CREATE TABLE apiary.log (id int NOT NULL);
            GO
            CREATE TRIGGER apiary.audit ON apiary.hive AFTER UPDATE AS INSERT INTO apiary.log (id) SELECT i.id FROM inserted AS i;
            """), "apiary.audit"));

    [Theory]
    [InlineData(150, "apiary.move executes dbo.generate_series")]
    [InlineData(null, "apiary.move executes dbo.generate_series?")]
    [InlineData(160, null)]
    public void A_call_by_a_built_in_rowset_function_s_name_runs_the_project_s_where_the_level_lacks_the_built_in(int? level, string? edge) => Assert.Equal(
        edge is null ? [] : [edge],
        GraphText.From(ObjectGraph.Of(GraphText.Model(
            """
            CREATE FUNCTION dbo.generate_series (@a int, @b int) RETURNS TABLE AS RETURN SELECT 1 AS n;
            GO
            CREATE PROCEDURE apiary.move AS SELECT s.n FROM generate_series(1, 2) AS s;
            """).WithDeclaredLevel(level)), "apiary.move"));

    [Theory]
    [InlineData(150)]
    [InlineData(170)]
    [InlineData(null)]
    public void A_write_to_a_built_in_rowset_function_s_name_writes_the_project_s_at_every_level(int? level)
    {
        IReadOnlyList<string> Of(string name) => GraphText.From(ObjectGraph.Of(GraphText.Model(
            $"""
            CREATE FUNCTION dbo.generate_series (@a int, @b int) RETURNS TABLE AS RETURN SELECT h.id FROM apiary.hive AS h;
            GO
            CREATE PROCEDURE apiary.move AS DELETE FROM {name}(1, 2);
            """).WithDeclaredLevel(level)), "apiary.move");

        Assert.Contains("apiary.move writes (delete) dbo.generate_series", Of("generate_series"));
        Assert.Equal(Of("dbo.generate_series"), Of("generate_series"));
    }

    [Fact]
    public void A_missing_name_that_is_run_may_concern_any_object() => Assert.Equal(
        [
            "! apiary.move missing-object any: any.tidy",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE PROCEDURE apiary.move AS EXEC tidy;
            """), "apiary.move"));

    [Fact]
    public void A_missing_type_of_a_value_may_be_a_CLR_one_whose_code_does_anything() => Assert.Equal(
        [
            "! apiary.move missing-object any: type:apiary.weight",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE PROCEDURE apiary.move AS DECLARE @w apiary.weight;
            """), "apiary.move"));

    [Fact]
    public void A_missing_type_that_a_permission_is_on_concerns_that_name_alone() => Assert.Equal(
        ["! apiary.move missing-object names: type:apiary.weight"],
        GraphText.From(GraphText.Of("CREATE PROCEDURE apiary.move AS GRANT EXECUTE ON TYPE::apiary.weight TO keeper;"), "apiary.move"));

    [Fact]
    public void What_a_CLR_type_does_is_not_known()
    {
        var graph = GraphText.Of(
            """
            CREATE ASSEMBLY bees FROM 0x4D5A;
            GO
            CREATE TYPE apiary.spot EXTERNAL NAME bees.[Hive.Spot];
            GO
            CREATE PROCEDURE apiary.last AS SELECT CAST('1' AS apiary.spot), apiary.spot::Parse('1');
            """);
        Assert.Equal(["type:apiary.spot references assembly:bees", "! type:apiary.spot clr-body any"], GraphText.From(graph, "type:apiary.spot"));
        Assert.Equal(["apiary.last references type:apiary.spot"], GraphText.From(graph, "apiary.last"));
    }

    // A method may read any table, and what its value's type is isn't followed. One that only a type of the system's can have does nothing to an object.
    [Theory]
    [InlineData("SELECT @s.Near(5)", true, true)]
    [InlineData("SELECT @s.Wide", true, true)]
    [InlineData("UPDATE apiary.hive SET s.Move(1)", true, true)]
    [InlineData("SET @s.Move(1)", true, true)]
    [InlineData("SET @s.X = 1", true, true)]
    [InlineData("SET @s.modify('delete /a')", true, false)]
    [InlineData("SET @s.STSrid = 4326", true, false)]
    [InlineData("SET @s = NULL", false, false)]
    [InlineData("SELECT @s.value('/a', 'int')", true, false)]
    [InlineData("SELECT @s.STDistance(@s)", true, false)]
    [InlineData("SELECT @s.Lat", true, false)]
    [InlineData("UPDATE apiary.hive SET s.modify('delete /a')", true, false)]
    [InlineData("UPDATE apiary.hive SET s.WRITE('a', 0, 1)", true, false)]
    public void A_method_of_a_value_that_may_be_a_CLR_types_is_not_followed(string sql, bool withType, bool withoutType)
    {
        const string Type = "CREATE TYPE apiary.spot EXTERNAL NAME bees.[Hive.Spot];\nGO\n";
        bool Says(string before) => GraphText.From(GraphText.Of($"{before}CREATE TABLE apiary.hive (s xml NULL);\nGO\nCREATE PROCEDURE apiary.last @s apiary.spot AS {sql};"), "apiary.last")
            .Contains("! apiary.last type-method any");
        Assert.Equal((withType, withoutType), (Says(Type), Says("")));
    }

    // The table it checks is the constraint's, which it doesn't write.
    [Fact]
    public void A_missing_name_of_CHECKCONSTRAINTS_may_be_a_constraint_of_any_table() => Assert.Equal(
        [
            "! apiary.move kind-not-held any: apiary.ck_hive",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE TABLE apiary.hive (id int NOT NULL, n int NULL);
            GO
            CREATE PROCEDURE apiary.move AS DBCC CHECKCONSTRAINTS ('apiary.ck_hive');
            """), "apiary.move"));

    [Fact]
    public void A_missing_name_that_a_permission_is_on_concerns_that_name_alone() => Assert.Equal(
        [
            "! apiary.move kind-not-held names: apiary.lost",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE PROCEDURE apiary.move AS GRANT EXECUTE ON apiary.lost TO keeper;
            """), "apiary.move"));

    [Fact]
    public void A_permission_on_a_schema_is_on_each_of_its_objects_and_any_other() => Assert.Equal(
        [
            "dbo.move references apiary.hive?",
            "! dbo.move whole-schema names: apiary.any",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE TABLE apiary.hive (id int NOT NULL, n int NULL);
            GO
            CREATE PROCEDURE dbo.move AS GRANT SELECT ON SCHEMA::apiary TO keeper;
            """), "dbo.move"));

    [Fact]
    public void A_database_the_project_does_not_declare_may_be_this_one() => Assert.Equal(
        [
            "apiary.move reads apiary.hive?",
            "apiary.move reads apiary_db.apiary.hive?",
            "! apiary.move other-database outside",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE TABLE apiary.hive (id int NOT NULL, n int NULL);
            GO
            CREATE PROCEDURE apiary.move AS SELECT h.id FROM apiary_db.apiary.hive AS h;
            """), "apiary.move"));

    [Fact]
    public void A_name_in_a_database_that_may_be_this_one_and_is_not_here_says_its_name() => Assert.Equal(
        [
            "apiary.move reads apiary_db.apiary.lost?",
            "! apiary.move maybe-this-database names: apiary.lost",
            "! apiary.move other-database outside",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE TABLE apiary.hive (id int NOT NULL, n int NULL);
            GO
            CREATE PROCEDURE apiary.move AS SELECT h.id FROM apiary_db.apiary.lost AS h;
            """), "apiary.move"));

    [Fact]
    public void A_linked_server_may_lead_back_here() => Assert.Equal(
        [
            "apiary.move reads apiary.hive?",
            "apiary.move reads far.apiary_db.apiary.hive?",
            "! apiary.move other-database outside",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE TABLE apiary.hive (id int NOT NULL, n int NULL);
            GO
            CREATE PROCEDURE apiary.move AS SELECT h.id FROM far.apiary_db.apiary.hive AS h;
            """), "apiary.move"));

    [Fact]
    public void A_system_database_is_never_this_one() => Assert.Equal(
        [
            "apiary.move reads master.sys.databases",
            "! apiary.move other-database outside",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE PROCEDURE apiary.move AS SELECT d.name FROM master.sys.databases AS d;
            """), "apiary.move"));

    [Fact]
    public void A_call_of_another_databases_procedure_may_concern_any_object() => Assert.Equal(
        [
            "apiary.move executes ledger.dbo.post?",
            "! apiary.move maybe-this-database names: dbo.post",
            "! apiary.move other-database outside",
            "! apiary.move runs-elsewhere any",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE PROCEDURE apiary.move AS EXEC ledger.dbo.post;
            """), "apiary.move"));

    [Fact]
    public void A_callers_temporary_table_is_shared_with_each_body_that_makes_one_of_the_name() => Assert.Equal(
        [
            "apiary.last references apiary.first? in temporary-table",
            "apiary.last references apiary.second? in temporary-table",
            "! apiary.last caller-table any",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE TABLE apiary.hive (id int NOT NULL, n int NULL);
            GO
            CREATE PROCEDURE apiary.first AS BEGIN CREATE TABLE #work (id int); EXEC apiary.last; END;
            GO
            CREATE PROCEDURE apiary.second AS SELECT h.id INTO #work FROM apiary.hive AS h;
            GO
            CREATE PROCEDURE apiary.other AS CREATE TABLE #rest (id int);
            GO
            CREATE PROCEDURE apiary.last AS SELECT w.id FROM #work AS w;
            """), "apiary.last"));

    [Fact]
    public void A_temporary_table_of_the_body_itself_is_shared_with_none() => Assert.Equal(
        [
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE TABLE apiary.hive (id int NOT NULL, n int NULL);
            GO
            CREATE PROCEDURE apiary.first AS BEGIN CREATE TABLE #work (id int); EXEC apiary.last; END;
            GO
            CREATE PROCEDURE apiary.second AS SELECT h.id INTO #work FROM apiary.hive AS h;
            GO
            CREATE PROCEDURE apiary.other AS CREATE TABLE #rest (id int);
            GO
            CREATE PROCEDURE apiary.last AS BEGIN CREATE TABLE #work (id int); SELECT w.id FROM #work AS w; END;
            """), "apiary.last"));

    [Fact]
    public void A_callers_cursor_is_shared_with_each_body_that_declares_one_that_is_not_local() => Assert.Equal(
        [
            "apiary.last references apiary.first? in cursor",
            "apiary.last references apiary.second? in cursor",
            "! apiary.last caller-cursor any",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE TABLE apiary.hive (id int NOT NULL, n int NULL);
            GO
            CREATE PROCEDURE apiary.first AS DECLARE c CURSOR GLOBAL FOR SELECT h.id FROM apiary.hive AS h;
            GO
            CREATE PROCEDURE apiary.second AS DECLARE c CURSOR FOR SELECT h.id FROM apiary.hive AS h;
            GO
            CREATE PROCEDURE apiary.other AS DECLARE c CURSOR LOCAL FOR SELECT h.id FROM apiary.hive AS h;
            GO
            CREATE PROCEDURE apiary.last AS FETCH NEXT FROM c;
            """), "apiary.last"));

    [Fact]
    public void A_callers_temporary_procedure_may_do_anything() => Assert.Equal(
        [
            "! apiary.last caller-procedure any",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE PROCEDURE apiary.last AS EXEC #tidy;
            """), "apiary.last"));

    [Fact]
    public void An_object_only_a_body_makes_is_a_node_its_readers_find() => Assert.Equal(
        [
            "apiary.last reads apiary.scratch?",
            "! apiary.last missing-object any: apiary.scratch",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE PROCEDURE apiary.make AS CREATE TABLE apiary.scratch (id int);
            GO
            CREATE PROCEDURE apiary.last AS SELECT s.id FROM apiary.scratch AS s;
            """), "apiary.last"));

    [Fact]
    public void An_object_a_body_makes_without_a_schema_may_be_in_any() => Assert.Equal(
        [
            "apiary.last reads [].scratch?",
            "! apiary.last missing-object any: apiary.scratch",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE PROCEDURE apiary.make AS CREATE TABLE scratch (id int);
            GO
            CREATE PROCEDURE apiary.last AS SELECT s.id FROM apiary.scratch AS s;
            """), "apiary.last"));

    [Fact]
    public void A_renamed_object_may_be_what_the_new_name_means() => Assert.Equal(
        [
            "apiary.last reads apiary.hive?",
            "! apiary.last name-may-change any: apiary.home",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE TABLE apiary.hive (id int NOT NULL, n int NULL);
            GO
            CREATE PROCEDURE apiary.swap AS EXEC sp_rename 'apiary.hive', 'home';
            GO
            CREATE PROCEDURE apiary.last AS SELECT h.id FROM apiary.home AS h;
            """), "apiary.last"));

    [Fact]
    public void A_projects_own_procedure_with_a_system_name_is_possible_beside_the_servers() => Assert.Equal(
        [
            "apiary.last executes dbo.sp_tidy?",
            "! apiary.last system-procedure any",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE PROCEDURE dbo.sp_tidy AS RETURN;
            GO
            CREATE PROCEDURE apiary.last AS EXEC dbo.sp_tidy;
            """), "apiary.last"));

    [Fact]
    public void Another_number_of_a_procedure_is_not_read() => Assert.Equal(
        [
            "apiary.last executes dbo.tidy?",
            "! apiary.last procedure-number any",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE PROCEDURE dbo.tidy;1 AS RETURN;
            GO
            CREATE PROCEDURE apiary.last AS EXEC dbo.tidy;2;
            """), "apiary.last"));

    [Fact]
    public void A_system_view_is_a_node() => Assert.Equal(
        [
            "apiary.names reads sys.objects",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE VIEW apiary.names AS SELECT o.name FROM sys.objects AS o;
            """), "apiary.names"));

    [Fact]
    public void A_statement_that_uses_an_object_twice_gives_one_site() => Assert.Equal(
        [
            "apiary.pairs reads apiary.hive *",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE TABLE apiary.hive (id int NOT NULL, n int NULL);
            GO
            CREATE VIEW apiary.pairs AS SELECT a.id, b.* FROM apiary.hive AS a JOIN apiary.hive AS b ON b.id = a.n;
            """), "apiary.pairs"));

    [Fact]
    public void A_statement_that_surely_does_one_thing_and_may_do_another_gives_both() => Assert.Equal(
        [
            "apiary.tidy reads apiary.hive",
            "apiary.tidy writes (insert) apiary.hive",
            "apiary.tidy writes (update) apiary.hive?",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE TABLE apiary.hive (id int NULL, n int NULL);
            GO
            CREATE PROCEDURE apiary.tidy AS
            DECLARE @t TABLE (id int);
            WITH q AS (SELECT h.n FROM apiary.hive AS h JOIN @t AS t ON t.id = h.id) UPDATE q SET n = 1 OUTPUT inserted.n INTO apiary.hive (n);
            """), "apiary.tidy"));

    [Fact]
    public void What_an_encrypted_or_a_CLR_module_does_is_not_known() => Assert.Equal(
        [
            "apiary.last references assembly:bees",
            "! apiary.last clr-body any",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE ASSEMBLY bees FROM 0x4D5A;
            GO
            CREATE PROCEDURE apiary.last AS EXTERNAL NAME bees.[Hive.Work].Run;
            """), "apiary.last"));

    [Fact]
    public void SQL_run_from_a_string_may_concern_any_object() => Assert.Equal(
        [
            "! apiary.last dynamic-sql any",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE PROCEDURE apiary.last @sql nvarchar(max) AS EXEC (@sql);
            """), "apiary.last"));

    [Fact]
    public void A_trigger_on_the_database_looks_in_every_schema() => Assert.Equal(
        [
            "ddl-trigger:guard reads apiary.hive?",
            "ddl-trigger:guard reads dbo.hive?",
        ],
        GraphText.From(GraphText.Of(
            """
            CREATE TABLE apiary.hive (id int NOT NULL, n int NULL);
            GO
            CREATE TABLE dbo.hive (id int NOT NULL);
            GO
            CREATE TRIGGER guard ON DATABASE FOR DROP_TABLE AS SELECT h.id FROM hive AS h;
            """), "ddl-trigger:guard"));

    // Without a collation, two names that differ in case may be one or two: each trigger that a name may mean is an edge, and neither is sure.
    [Fact]
    public void Each_trigger_on_the_database_that_a_name_may_mean_is_an_edge() =>
        Assert.Equal(["apiary.open writes (define) ddl-trigger:Guard?", "apiary.open writes (define) ddl-trigger:guard?"], GraphText.From(GraphText.Of(
            """
            CREATE TRIGGER guard ON DATABASE FOR DROP_TABLE AS RETURN;
            GO
            CREATE TRIGGER Guard ON DATABASE FOR DROP_VIEW AS RETURN;
            GO
            CREATE PROCEDURE apiary.[open] AS DISABLE TRIGGER GUARD ON DATABASE;
            """), "apiary.open"));

    // A folder doesn't say which of the two scripts runs last. Two that both create it are refused when they are read, so no graph is made of them.
    [Fact]
    public void An_object_that_another_script_changes_is_sure_of_nothing()
    {
        var graph = ObjectGraph.Of(GraphText.Model(
            ("a.sql", "CREATE TABLE apiary.hive (id int NOT NULL);\nGO\nCREATE PROCEDURE apiary.move AS DELETE apiary.hive;"),
            ("b.sql", "ALTER PROCEDURE apiary.move AS RETURN;")));

        Assert.Equal(["apiary.move writes (delete) apiary.hive?", "! apiary.move defined-twice any"], GraphText.From(graph, "apiary.move"));
    }

    [Fact]
    public void A_node_says_its_kind_and_where_it_is_defined()
    {
        var graph = GraphText.Of("""
            CREATE TABLE apiary.hive (id int NOT NULL);
            GO
            CREATE TYPE apiary.hive FROM int;
            GO
            CREATE PROCEDURE apiary.move AS SELECT o.name FROM sys.objects AS o CROSS JOIN ledger.dbo.[a.b] AS b;
            """);

        Assert.Equal(
            [
                "object:apiary.hive|table|schema.sql:1:1",
                "object:apiary.move|procedure|schema.sql:5:1",
                "object:ledger.dbo.[a.b]||",
                "object:sys.objects||",
                "type:apiary.hive|type|schema.sql:3:1",
            ],
            graph.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal).Select(n => $"{n.Id}|{n.Kind}|{string.Join(", ", n.Definitions)}"));
    }

    /// <summary>
    /// The model doesn't say which objects came from a reference, so none says where it comes from. A graph that said <c>source</c> of one that a reference gives would be wrong.
    /// </summary>
    [Fact]
    public void Where_an_object_comes_from_is_said_only_where_it_is_told()
    {
        var graph = GraphText.Of("""
            CREATE TABLE apiary.hive (id int NOT NULL);
            GO
            CREATE PROCEDURE apiary.move AS SELECT o.name INTO apiary.scratch FROM sys.objects AS o JOIN apiary.hive AS h ON h.id = o.object_id;
            """);

        Assert.Equal(
            [("object:apiary.hive", null), ("object:apiary.move", null), ("object:apiary.scratch", "statement"), ("object:sys.objects", "system")],
            graph.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal).Select(n => (n.Id, n.Origin)));
    }

    // A part that holds a dot is bracketed, and one that is left out is written, so a name can't be taken for another's.
    [Theory]
    [InlineData("x.[a.b].c", "x.a.[b.c]")]
    [InlineData("a.b.c.d", "[a.b].c.d")]
    [InlineData("a..c.d", "a.c.d")]
    [InlineData("a..c", "a.c.c")]
    [InlineData("[a:b].c.d", "a.[b:c].d")]
    [InlineData("[a]]b].c.d", "[a[b].c.d")]
    public void Names_that_differ_have_ids_that_differ(string one, string other) =>
        Assert.Equal(2, GraphText.Of($"CREATE PROCEDURE dbo.last AS SELECT x.n FROM {one} AS x CROSS JOIN {other} AS y;").Edges.Select(e => e.To).Distinct(StringComparer.Ordinal).Count());

    [Fact]
    public void The_order_the_files_are_read_in_changes_nothing()
    {
        (string, string)[] files =
        [
            ("a.sql", "CREATE PROCEDURE dbo.one AS SELECT o.name FROM SYS.objects AS o CROSS JOIN Ledger.dbo.entry AS e;"),
            ("b.sql", "CREATE PROCEDURE dbo.two AS SELECT o.name FROM sys.objects AS o CROSS JOIN ledger.dbo.entry AS e;"),
        ];
        var model = GraphText.Model(files);
        var turned = new DatabaseModel(model.Tables, model.UserTypes, [.. model.Procedures.Reverse()], model.Functions, model.Views, model.Synonyms, model.Triggers, model.CascadingKeys, model.TableRedefinitions);

        var written = GraphJsonWriter.Write(ObjectGraph.Of(model));

        Assert.Equal(written, GraphJsonWriter.Write(ObjectGraph.Of(turned)));
        Assert.Contains("\"object:Ledger.dbo.entry\"", written, StringComparison.Ordinal);
        Assert.DoesNotContain("ledger.dbo.entry", written, StringComparison.Ordinal);
    }

    [Fact]
    public void What_was_not_read_is_listed()
    {
        var model = GraphText.Model("CREATE TABLE apiary.hive (id int NOT NULL);");
        var some = new DatabaseModel(model.Tables, [], [], [], [], [], [], [], [])
        {
            Unread = [new UnreadPart("quay.dacpac", "harbour.dacpac")],
            UnreadScripts = [new UnreadScript(["hive"], new("post.sql", 3, 1)), new UnreadScript(null, new("post.sql", 9, 1)) { IsString = true }],
        };

        Assert.Equal(
            [
                new GraphUnread("package", GraphScope.Any) { Name = "quay.dacpac" },
                new GraphUnread("script", GraphScope.Names) { At = new GraphPlace("post.sql", 3, 1), Names = [new GraphName(null, null, "hive")] },
                new GraphUnread("string", GraphScope.Any) { At = new GraphPlace("post.sql", 9, 1) },
            ],
            ObjectGraph.Of(some).Unread);
    }
}
