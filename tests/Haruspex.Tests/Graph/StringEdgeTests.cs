namespace Haruspex.Tests.Graph;

/// <summary>What SQL in a string does, what the server's own procedures and functions name in one, and what a string that a script runs declares.</summary>
public sealed class StringEdgeTests
{
    private const string Hives = """
        CREATE TABLE apiary.hive (id int NOT NULL PRIMARY KEY);
        GO
        CREATE TABLE apiary.frame (id int NOT NULL, hive_id int NULL);
        GO

        """;

    private const string Key = "ALTER TABLE apiary.frame ADD CONSTRAINT fk FOREIGN KEY (hive_id) REFERENCES apiary.hive (id) ON DELETE CASCADE";

    // ---- SQL that is run ----
    [Theory]
    [InlineData("EXEC (N'DELETE apiary.hive;')", "writes (delete) apiary.hive dynamic")]
    [InlineData("EXEC (N'DELETE ' + N'apiary.hive;')", "writes (delete) apiary.hive dynamic")]
    [InlineData("EXEC sp_executesql N'DELETE apiary.hive WHERE id = @id', N'@id int', @id = 1", "writes (delete) apiary.hive dynamic")]
    [InlineData("EXEC sp_executesql @stmt = N'DELETE apiary.hive'", "writes (delete) apiary.hive dynamic")]
    [InlineData("EXEC (N'EXEC (N''DELETE apiary.hive;'');')", "writes (delete) apiary.hive dynamic")]
    public void A_body_does_what_the_text_it_runs_does(string sql, string expected) =>
        Assert.Equal([$"apiary.tidy {expected}"], Tidy(sql));

    // What is run isn't in the source, so nothing is said of it but that it may do anything.
    [Theory]
    [InlineData("DECLARE @sql nvarchar(99) = N'x'; EXEC (@sql)")]
    [InlineData("DECLARE @sql nvarchar(99) = N'x'; EXEC (N'DELETE ' + @sql)")]
    [InlineData("DECLARE @sql nvarchar(99) = N'x'; EXEC sp_executesql @sql")]
    [InlineData("EXEC (N'DELETE FROM WHERE')")]
    [InlineData("EXEC (N'EXEC (@sql)')")]
    public void A_text_that_is_not_known_may_do_anything(string sql) => Assert.Contains("! apiary.tidy dynamic-sql any", Tidy(sql));

    [Fact]
    public void A_text_that_changes_the_database_acts_in_the_other() => Assert.Equal(
        [
            "apiary.tidy writes (delete) apiary.frame? dynamic",
            "apiary.tidy writes (delete) apiary.hive dynamic",
            "apiary.tidy writes (delete) far.apiary.frame? dynamic",
            "! apiary.tidy dynamic-sql any",
            "! apiary.tidy other-database outside",
        ],
        Tidy("EXEC (N'DELETE apiary.hive; USE far; DELETE apiary.frame;')").Where(l => !l.Contains("maybe-this", StringComparison.Ordinal)));

    [Fact]
    public void A_text_that_another_database_runs_acts_there()
    {
        var lines = Tidy("EXEC far.sys.sp_executesql N'DELETE apiary.hive'");

        // The source doesn't say what its own database is called, so it may be this one.
        Assert.Contains("apiary.tidy writes (delete) far.apiary.hive? dynamic", lines);
        Assert.Contains("apiary.tidy writes (delete) apiary.hive? dynamic", lines);
        Assert.Contains("! apiary.tidy dynamic-sql any", lines);
    }

    // ---- The server's procedures and functions ----
    [Theory]
    [InlineData("EXEC sp_recompile N'apiary.hive'", "references apiary.hive")]
    [InlineData("SELECT OBJECT_ID(N'apiary.hive')", "references apiary.hive")]
    [InlineData("SELECT OBJECT_ID(N'[apiary].[hive]', N'U')", "references apiary.hive")]
    [InlineData("SELECT TYPE_ID(N'int')", "")]
    [InlineData("EXEC sp_addextendedproperty N'note', N'x', N'SCHEMA', N'apiary', N'TABLE', N'hive'", "references apiary.hive")]
    public void A_name_that_is_an_argument_is_named(string sql, string expected) =>
        Assert.Equal(expected.Length == 0 ? [] : [$"apiary.tidy {expected}"], Tidy(sql));

    [Fact]
    public void Another_string_that_is_an_objects_name_may_name_it() =>
        Assert.Contains("apiary.tidy references apiary.hive? in string", Tidy("DECLARE @name sysname = N'apiary.hive'"));

    [Fact]
    public void A_rename_changes_the_object_it_names()
    {
        var lines = Tidy("EXEC sp_rename N'apiary.hive', N'home'");

        Assert.Contains("apiary.tidy writes (define) apiary.hive", lines);
    }

    // ---- What a string declares ----
    [Theory]
    [InlineData(Key + ";", "")]
    [InlineData("IF 1 = 1 " + Key + ";", "?")]
    [InlineData("EXEC (N'" + Key + "');", "? dynamic")]
    public void A_key_in_a_script_is_the_tables_whatever_runs_it(string script, string mark)
    {
        var graph = GraphText.Of(Hives + script);

        var (sure, dynamic) = (mark.StartsWith('?') ? "?" : "", mark.EndsWith("dynamic", StringComparison.Ordinal) ? " dynamic" : "");
        Assert.Contains($"apiary.hive writes (delete) apiary.frame{sure} in foreign-key on delete{dynamic}", GraphText.From(graph, "apiary.hive"));
        Assert.Contains($"apiary.frame references apiary.hive{sure}{dynamic}", GraphText.From(graph, "apiary.frame"));
    }

    [Fact]
    public void A_trigger_that_a_string_makes_is_fired()
    {
        var graph = GraphText.Of(Hives + """
            CREATE PROCEDURE apiary.watch AS
            EXEC (N'CREATE TRIGGER apiary.counted ON apiary.hive AFTER INSERT AS DELETE apiary.frame;');
            EXEC (N'CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS DELETE apiary.frame;');
            GO
            CREATE PROCEDURE apiary.build AS CREATE TABLE apiary.comb (id int NOT NULL);
            """);

        Assert.Contains(GraphText.From(graph, "apiary.hive"), l => l.StartsWith("apiary.hive fires apiary.counted? in trigger on insert", StringComparison.Ordinal));
        Assert.Contains(GraphText.From(graph, "apiary.build"), l => l.StartsWith("apiary.build fires ddl-trigger:made? in ddl-trigger", StringComparison.Ordinal));
        Assert.Contains("apiary.counted writes (delete) apiary.frame", GraphText.From(graph, "apiary.counted"));
        Assert.Contains("ddl-trigger:made writes (delete) apiary.frame", GraphText.From(graph, "ddl-trigger:made"));
    }

    // A module that only a string defines again has both definitions, unless some other string may define it too.
    [Theory]
    [InlineData("", false)]
    [InlineData("GO\nCREATE PROCEDURE apiary.last @p sysname AS EXEC @p;", true)]
    [InlineData("GO\nCREATE PROCEDURE apiary.last AS EXEC (N'SELECT 1') AT far;", true)]
    [InlineData("GO\nCREATE PROCEDURE apiary.last @s nvarchar(max) AS EXEC (@s);", true)]
    [InlineData("GO\nCREATE PROCEDURE apiary.last AS EXEC sp_MSforeachtable N'SELECT 1';", true)]
    [InlineData("GO\nCREATE PROCEDURE apiary.last AS EXEC (N'CREATE PROCEDURE move AS RETURN;');", true)]
    [InlineData("GO\nCREATE PROCEDURE apiary.last AS EXEC (N'CREATE PROCEDURE apiary.$(name) AS RETURN;');", true)]
    [InlineData("GO\nCREATE PROCEDURE apiary.last AS EXEC sp_recompile N'apiary.hive';", false)]
    public void A_module_defined_again_is_known_where_every_string_is(string more, bool isUnknown)
    {
        var graph = GraphText.Of(Hives + "CREATE PROCEDURE apiary.move AS DELETE apiary.hive;\nGO\nEXEC (N'ALTER PROCEDURE apiary.move AS DELETE apiary.frame;');\n" + more);

        var lines = GraphText.From(graph, "apiary.move");
        Assert.Contains("apiary.move writes (delete) apiary.frame?", lines);
        Assert.Contains("apiary.move writes (delete) apiary.hive?", lines);
        Assert.Equal(isUnknown, lines.Contains("! apiary.move defined-twice any"));
    }

    [Theory]
    [InlineData("EXEC sp_bindefault N'apiary.none', N'apiary.hive.n';", "apiary.hive references apiary.none")]
    [InlineData("EXEC (N'EXEC sp_bindefault N''apiary.none'', N''apiary.hive.n'';');", "apiary.hive references apiary.none? dynamic")]
    [InlineData("CREATE PROCEDURE apiary.bind AS EXEC sp_bindefault N'apiary.none', N'apiary.hive.n';", "apiary.hive references apiary.none?")]
    public void A_default_that_is_bound_is_the_tables(string sql, string expected) => Assert.Contains(
        expected,
        GraphText.From(GraphText.Of("CREATE TABLE apiary.hive (id int NOT NULL, n int NULL);\nGO\nCREATE DEFAULT apiary.none AS 0;\nGO\n" + sql), "apiary.hive"));

    // ---- Calls that raise an event, and who is told of one ----
    [Theory]
    [InlineData("EXEC sp_rename N'apiary.hive', N'home'", true)]
    [InlineData("EXEC sp_recompile N'apiary.hive'", false)]
    public void A_call_that_raises_an_event_may_fire_any_trigger_on_the_database(string sql, bool mayFire) => Assert.Equal(
        mayFire,
        GraphText.From(GraphText.Of(Hives + $"CREATE TRIGGER gone ON DATABASE FOR RENAME AS PRINT 'gone';\nGO\nCREATE PROCEDURE apiary.tidy AS {sql};"), "apiary.tidy")
            .Any(l => l.StartsWith("apiary.tidy fires ddl-trigger:gone?", StringComparison.Ordinal)));

    private const string Broker = """
        CREATE PROCEDURE apiary.heed AS DELETE apiary.frame;
        GO
        CREATE QUEUE apiary.post WITH ACTIVATION (STATUS = ON, PROCEDURE_NAME = apiary.heed, MAX_QUEUE_READERS = 1, EXECUTE AS OWNER);
        GO
        CREATE SERVICE watcher ON QUEUE apiary.post ([http://schemas.microsoft.com/SQL/Notifications/PostEventNotification]);
        GO
        CREATE EVENT NOTIFICATION told ON DATABASE FOR CREATE_TABLE TO SERVICE 'watcher', 'current database';
        GO
        CREATE PROCEDURE apiary.build AS CREATE TABLE apiary.comb (id int NOT NULL);
        GO
        CREATE PROCEDURE apiary.raze AS DROP TABLE apiary.frame;

        """;

    [Fact]
    public void A_statement_whose_event_is_notified_leads_to_the_queues_procedure()
    {
        var graph = GraphText.Of(Hives + Broker);

        Assert.Contains("apiary.build writes (insert) apiary.post? in event-notification firing nothing", GraphText.From(graph, "apiary.build"));
        Assert.DoesNotContain("! apiary.build service-broker any", GraphText.From(graph, "apiary.build"));
        Assert.DoesNotContain(GraphText.From(graph, "apiary.raze"), l => l.Contains("apiary.post", StringComparison.Ordinal));
        Assert.Contains(GraphReach.Id("apiary", "heed"), new GraphReach(graph).All(GraphReach.Id("apiary", "build")));
        Assert.Contains(GraphReach.Id("apiary", "frame"), new GraphReach(graph).All(GraphReach.Id("apiary", "build")));
    }

    // Where the queue or the service may be another's, or may be changed, more may run than the source says.
    [Theory]
    [InlineData("GO\nALTER QUEUE apiary.post WITH ACTIVATION (STATUS = ON, PROCEDURE_NAME = apiary.raze, MAX_QUEUE_READERS = 1, EXECUTE AS OWNER);")]
    [InlineData("GO\nALTER SERVICE watcher ON QUEUE apiary.post;")]
    [InlineData("GO\nCREATE PROCEDURE apiary.last AS DROP SERVICE watcher;")]
    [InlineData("GO\nCREATE PROCEDURE apiary.last AS EXEC (N'DROP QUEUE apiary.post;');")]
    [InlineData("GO\nCREATE PROCEDURE apiary.last @s nvarchar(max) AS EXEC (@s);")]
    public void A_queue_that_may_be_changed_may_run_anything(string more)
    {
        var graph = GraphText.Of(Hives + Broker + more);

        Assert.Contains("apiary.build writes (insert) apiary.post? in event-notification firing nothing", GraphText.From(graph, "apiary.build"));
        Assert.Contains("! apiary.build service-broker any", GraphText.From(graph, "apiary.build"));
    }

    [Theory]
    [InlineData("'watcher', 'B1E2D3C4-0000-0000-0000-000000000000'")]
    [InlineData("'elsewhere', 'current database'")]
    public void A_service_that_the_source_does_not_have_may_run_anything(string service)
    {
        var graph = GraphText.Of(Hives + Broker.Replace("'watcher', 'current database'", service, StringComparison.Ordinal));

        Assert.Contains("! apiary.build service-broker any", GraphText.From(graph, "apiary.build"));
    }

    // It parses, and may define any module, so what the string holds isn't known however well it reads.
    [Theory]
    [InlineData("EXEC (N'ALTER PROCEDURE apiary.$(Name) AS SELECT 1 AS x');")]
    [InlineData("CREATE PROCEDURE apiary.build AS EXEC (N'ALTER PROCEDURE apiary.$(Name) AS SELECT 1 AS x');")]
    public void A_string_that_defines_a_module_named_by_a_variable_keeps_the_doubt_about_every_other(string runs)
    {
        const string Twice = "CREATE TABLE apiary.hive (id int);\nGO\nCREATE PROCEDURE apiary.tidy AS DELETE apiary.hive;\nGO\nALTER PROCEDURE apiary.tidy AS TRUNCATE TABLE apiary.hive;\nGO\n";

        Assert.DoesNotContain(GraphText.Of(Twice + "SELECT 1 AS x;").Unresolved, u => u.Reason == "defined-twice");
        Assert.Contains(GraphText.Of(Twice + runs).Unresolved, u => u is { In: "object:apiary.tidy", Reason: "defined-twice" });
    }

    private static IReadOnlyList<string> Tidy(string sql) => GraphText.From(GraphText.Of(Hives + $"CREATE PROCEDURE apiary.tidy AS {sql};"), "apiary.tidy");
}
