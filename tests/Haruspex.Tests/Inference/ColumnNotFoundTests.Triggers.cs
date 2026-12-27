namespace Haruspex.Tests.Inference;

// A missing column in the body of a trigger a write fires: refused as a procedure's is, with inserted and deleted holding the
// columns of the trigger's own table or view, and missing tables in a DDL trigger (observed:
// BindingObservationTests.ColumnsNotFoundInTriggers).
public partial class ColumnNotFoundTests
{
    private const string Fires = "CREATE PROCEDURE shop.p AS UPDATE shop.lines SET qty = 1;";

    private static string Trigger(string body, string on = "shop.lines AFTER UPDATE") => $"CREATE TRIGGER shop.t ON {on} AS BEGIN {body} END;";

    private static string AtCreate(string detail, string name = "shop.t") => $"SQL Server refuses to create the trigger {name}: {detail} (error 207).";

    [Theory]
    [InlineData("UPDATE shop.orders SET qty = 1 WHERE missing = 1;")]
    [InlineData("UPDATE shop.orders SET qty = missing;")]
    [InlineData("DELETE shop.orders WHERE missing = 1;")]
    [InlineData("DELETE o FROM shop.orders AS o JOIN inserted AS i ON i.order_id = o.id WHERE missing = 1;")]
    [InlineData("INSERT shop.lines (id, order_id, qty) SELECT id, 1, missing FROM shop.orders;")]
    [InlineData("INSERT shop.lines (id, order_id, qty) VALUES (1, 1, (SELECT MAX(missing) FROM shop.orders));")]
    [InlineData("DECLARE @a int; SELECT @a = missing FROM shop.orders;")]
    [InlineData("DECLARE @a int; SET @a = (SELECT MAX(missing) FROM shop.orders);")]
    [InlineData("DECLARE @a int = (SELECT MAX(missing) FROM shop.orders);")]
    [InlineData("IF EXISTS (SELECT 1 FROM shop.orders WHERE missing = 1) RETURN;")]
    [InlineData("WHILE EXISTS (SELECT 1 FROM shop.orders WHERE missing = 1) RETURN;")]
    [InlineData("WITH c AS (SELECT id FROM shop.orders WHERE missing = 1) DELETE shop.orders WHERE id IN (SELECT id FROM c);")]
    [InlineData("WITH c AS (SELECT id FROM shop.orders) DELETE shop.orders WHERE id IN (SELECT id FROM c WHERE missing = 1);")]
    [InlineData("DECLARE c CURSOR LOCAL FOR SELECT id FROM shop.orders WHERE missing = 1;")]
    // The server binds the whole text, reached or not.
    [InlineData("RETURN; DELETE shop.orders WHERE missing = 1;")]
    [InlineData("IF 1 = 0 BEGIN DELETE shop.orders WHERE missing = 1; END;")]
    [InlineData("EXEC shop.nowhere; DELETE shop.orders WHERE missing = 1;")]
    [InlineData("DELETE shop.nowhere; DELETE shop.orders WHERE missing = 1;")]
    [InlineData("SELECT id INTO #t FROM inserted; DELETE shop.orders WHERE missing = 1;")]
    // inserted and deleted have the columns of the trigger's table.
    [InlineData("DECLARE @a int = (SELECT MAX(missing) FROM inserted);")]
    [InlineData("DECLARE @a int = (SELECT MAX(missing) FROM [DELETED]);")]
    [InlineData("UPDATE o SET qty = 1 FROM shop.orders AS o JOIN inserted AS i ON i.order_id = o.id JOIN deleted AS d ON d.id = i.id WHERE missing = 1;")]
    public void A_column_missing_in_a_triggers_body_refuses_the_trigger_at_create(string body)
    {
        var trigger = Trigger(body);
        Assert.Equal($"{At(trigger, "missing")}: {AtCreate("no table in scope has the column missing")}", Single(Run(trigger, Fires)));
    }

    [Theory]
    [InlineData("inserted")]
    [InlineData("deleted")]
    public void One_that_the_rows_changed_lack_names_them(string rows) =>
        Assert.Equal(AtCreate($"{rows} has no column missing"), Said(Trigger($"DECLARE @a int = (SELECT MAX(i.missing) FROM {rows} AS i);"), Fires));

    [Fact]
    public void One_that_the_rows_changed_and_a_table_both_have_is_ambiguous() =>
        Assert.Equal(
            "SQL Server refuses to create the trigger shop.t: the column qty is ambiguous: more than one table in scope has it (error 209).",
            Said(Trigger("DELETE o FROM shop.orders AS o JOIN inserted AS i ON i.order_id = o.id WHERE qty = 1;"), Fires));

    [Fact]
    public void In_a_trigger_on_a_view_the_rows_changed_have_the_views_columns()
    {
        const string onView = "shop.open_orders INSTEAD OF UPDATE";
        const string fires = "CREATE PROCEDURE shop.p AS UPDATE shop.open_orders SET qty = 1;";
        Assert.Equal(AtCreate("inserted has no column note"), Said(Trigger("DECLARE @a int = (SELECT COUNT(i.note) FROM inserted AS i);", onView), fires));
        Assert.Empty(Warnings(Run(Trigger("DECLARE @a int = (SELECT MAX(i.qty) FROM inserted AS i);", onView), fires)));
    }

    [Theory]
    [InlineData("shop.lines AFTER UPDATE", "note", "the table shop.lines")]
    [InlineData("shop.open_orders INSTEAD OF UPDATE", "note", "the view shop.open_orders")]
    public void Update_of_a_column_the_triggers_table_lacks_refuses_it_too(string on, string column, string lacks) =>
        Assert.Equal(
            AtCreate($"{lacks} has no column {column}"),
            Said(Trigger($"IF UPDATE({column}) RETURN;", on), $"CREATE PROCEDURE shop.p AS UPDATE {on.Split(' ')[0]} SET qty = 1;"));

    [Theory]
    [InlineData("IF UPDATE(QTY) RETURN;")]
    [InlineData("DECLARE @a int = (SELECT COUNT(*) FROM inserted AS i JOIN deleted AS d ON d.id = i.id WHERE i.qty <> d.qty);")]
    // A CTE of the name hides the rows changed.
    [InlineData("WITH inserted AS (SELECT 1 AS missing) DELETE shop.orders WHERE EXISTS (SELECT 1 FROM inserted WHERE missing = 1);")]
    // With a schema it is a table the project lacks.
    [InlineData("DECLARE @a int = (SELECT MAX(missing) FROM shop.inserted);")]
    // A temporary table's columns aren't followed in a trigger.
    [InlineData("CREATE TABLE #t (id int); DELETE #t WHERE missing = 1;")]
    [InlineData("EXEC (N'SELECT missing FROM inserted');")]
    [InlineData("DECLARE @a shop.nowhere; DELETE shop.orders WHERE missing = 1;")]
    [InlineData("MERGE shop.orders AS o USING inserted AS i ON i.missing = o.id WHEN MATCHED THEN DELETE;")]
    public void A_triggers_body_the_server_takes_or_that_cant_be_told_gives_no_warning(string body) =>
        Assert.Empty(Warnings(Run(Trigger(body), Fires)));

    [Fact]
    public void A_statement_of_a_trigger_that_also_names_a_table_that_may_not_be_there_is_worded_for_both() =>
        Assert.Equal(
            "SQL Server refuses the trigger shop.t: no table in scope has the column missing (error 207). It does so at CREATE, or, if it meets shop.nowhere, which the project doesn't define, first in the statement and can't find it, only when the statement runs.",
            Said(Trigger("DELETE shop.orders WHERE EXISTS (SELECT 1 FROM shop.nowhere) AND missing = 1;"), Fires));

    [Fact]
    public void A_view_only_a_trigger_names_that_lacks_a_column_is_warned_of_and_may_not_be_there()
    {
        const string view = "CREATE VIEW shop.v AS SELECT id FROM shop.orders WHERE missing = 1;";
        var said = Warnings(Run(view, Trigger("DELETE shop.orders WHERE EXISTS (SELECT 1 FROM shop.v) AND missing = 1;"), Fires)).Select(w => w.Message);
        Assert.Equal(
            [
                "SQL Server refuses to create the view shop.v: no table in scope has the column missing (error 207).",
                "SQL Server refuses the trigger shop.t: no table in scope has the column missing (error 207). It does so at CREATE, or, if it meets shop.v, which SQL Server may not have created, first in the statement and can't find it, only when the statement runs.",
            ],
            said);
    }

    [Fact]
    public void A_trigger_on_a_table_the_server_refuses_is_refused_for_one_or_the_other() =>
        Assert.Equal(
            $"SQL Server refuses to create the trigger shop.t: no table in scope has the column missing (error 207), or, if it meets {Twice} first and can't find it, for that.",
            Said($"{TwoKeys}\nGO\n{Trigger("DELETE shop.orders WHERE missing = 1;", "shop.twice AFTER UPDATE")}", "CREATE PROCEDURE shop.p AS UPDATE shop.twice SET n = 1;"));

    [Fact]
    public void An_after_trigger_on_a_view_is_refused_for_that() =>
        Assert.Empty(Warnings(Run(Trigger("DELETE shop.orders WHERE missing = 1;", "shop.open_orders AFTER UPDATE"), "CREATE PROCEDURE shop.p AS UPDATE shop.open_orders SET qty = 1;")));

    [Fact]
    public void A_trigger_another_fires_is_read_and_one_nothing_fires_is_not()
    {
        const string onOrders = "CREATE TRIGGER shop.u ON shop.orders AFTER DELETE AS DELETE shop.sites WHERE missing = 1;";
        Assert.Equal(AtCreate("no table in scope has the column missing", "shop.u"), Said($"{Trigger("DELETE shop.orders;")}\nGO\n{onOrders}", Fires));
        Assert.Empty(Warnings(Run(onOrders, Fires)));
    }

    [Theory]
    [InlineData("DELETE shop.orders WHERE missing = 1;", "SQL Server refuses to create the trigger made: no table in scope has the column missing (error 207).")]
    // It has no rows changed: the server looks for a table of the name.
    [InlineData("DELETE shop.orders WHERE EXISTS (SELECT 1 FROM inserted) AND missing = 1;", "SQL Server refuses the trigger made: no table in scope has the column missing (error 207). It does so at CREATE, or, if it meets inserted, which the project doesn't define, first in the statement and can't find it, only when the statement runs.")]
    public void A_ddl_trigger_a_statement_fires_is_read_too(string body, string message) =>
        Assert.Equal(message, Said($"CREATE SCHEMA shop;\nGO\nCREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS BEGIN {body} END;", "CREATE PROCEDURE shop.p AS CREATE TABLE shop.fresh (id int);"));

    [Fact]
    public void A_column_of_inserted_alone_in_a_ddl_trigger_gives_no_warning() =>
        Assert.Empty(Warnings(Run("CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS DECLARE @a int = (SELECT MAX(missing) FROM inserted);", "CREATE PROCEDURE shop.p AS CREATE TABLE shop.fresh (id int);")));

    [Fact]
    public void A_ddl_trigger_its_script_creates_before_the_table_may_wait_for_it() =>
        Assert.Contains(
            "if it meets shop.later, which SQL Server may not have created, first in the statement",
            Said("CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS DELETE shop.later WHERE missing = 1;\nGO\nCREATE TABLE shop.later (id int NOT NULL);", "CREATE PROCEDURE shop.p AS CREATE TABLE shop.fresh (id int);"),
            StringComparison.Ordinal);

    [Theory]
    // UPDATE(column) outside a trigger on a table or view refuses the module for itself, wherever the column stands.
    [InlineData("CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS IF NOT UPDATE(n) OR UPDATE(missing) DELETE shop.orders WHERE missing = 1;")]
    [InlineData("CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS BEGIN DELETE shop.orders WHERE missing = 1; IF UPDATE(n) RETURN; END;")]
    [InlineData("CREATE PROCEDURE shop.p2 AS IF UPDATE(n) DELETE shop.orders WHERE missing = 1;")]
    [InlineData("CREATE PROCEDURE shop.p2 AS BEGIN DELETE shop.orders WHERE missing = 1; IF UPDATE(n) RETURN; END;")]
    public void A_module_that_asks_what_changed_outside_a_tables_trigger_gives_no_warning(string module) =>
        Assert.Empty(Warnings(Run("CREATE SCHEMA shop;", module, "CREATE PROCEDURE shop.p AS CREATE TABLE shop.fresh (id int);")));

    [Fact]
    public void One_that_asks_it_in_a_tables_trigger_is_still_warned_of() =>
        Assert.Equal(AtCreate("no table in scope has the column missing"), Said(Trigger("IF UPDATE(qty) DELETE shop.orders WHERE missing = 1;"), Fires));

    [Fact]
    public void A_function_that_asks_it_may_not_be_there() =>
        Assert.Contains(
            "if it meets shop.asks, which SQL Server may not have created",
            Said("CREATE FUNCTION shop.asks() RETURNS int AS BEGIN IF UPDATE(n) RETURN 1; RETURN 0; END;", "CREATE PROCEDURE shop.p AS DELETE shop.orders WHERE shop.asks() = 1 AND missing = 1;"),
            StringComparison.Ordinal);

    [Theory]
    // A DDL trigger's names without a schema are dbo's.
    [InlineData("CREATE TYPE dbo.wide FROM varchar(9000);\nGO\nCREATE TYPE shop.wide FROM varchar(20);", "DECLARE @a wide; DELETE shop.orders WHERE missing = 1;", "if it meets wide, which SQL Server may not have created,")]
    [InlineData("CREATE TYPE dbo.wide FROM varchar(20);\nGO\nCREATE TYPE shop.wide FROM varchar(9000);", "DECLARE @a wide; DELETE shop.orders WHERE missing = 1;", null)]
    [InlineData("CREATE TABLE dbo.twice (id int NOT NULL PRIMARY KEY, n int NOT NULL, PRIMARY KEY (n));\nGO\nCREATE TABLE shop.twice (id int NOT NULL);", "DELETE shop.orders WHERE EXISTS (SELECT 1 FROM twice) AND missing = 1;", "if it meets twice, which SQL Server may not have created,")]
    [InlineData("CREATE TABLE dbo.twice (id int NOT NULL);\nGO\nCREATE TABLE shop.twice (id int NOT NULL PRIMARY KEY, n int NOT NULL, PRIMARY KEY (n));", "DELETE shop.orders WHERE EXISTS (SELECT 1 FROM twice) AND missing = 1;", null)]
    public void A_name_without_a_schema_in_a_ddl_trigger_is_dbos(string objects, string body, string? doubt)
    {
        var said = Said($"CREATE SCHEMA shop;\nGO\n{objects}\nGO\nCREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS BEGIN {body} END;", "CREATE PROCEDURE shop.p AS CREATE TABLE shop.fresh (id int);");
        if (doubt is null)
            Assert.Equal(AtCreate("no table in scope has the column missing", "made"), said);
        else
            Assert.Contains(doubt, said, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("UPDATE", "UPDATE shop.v SET qty = 1;")]
    [InlineData("DELETE", "DELETE shop.v;")]
    [InlineData("INSERT", "INSERT shop.v (id, qty) VALUES (1, 1);")]
    public void A_trigger_on_a_view_that_lacks_a_column_is_refused_for_one_or_the_other_and_the_view_is_warned_of_too(string on, string fires)
    {
        const string view = "CREATE VIEW shop.v AS SELECT id, qty FROM shop.orders WHERE missing = 1;";
        var said = Warnings(Run(view, Trigger("DELETE shop.orders WHERE missing = 1;", $"shop.v INSTEAD OF {on}"), $"CREATE PROCEDURE shop.p AS {fires}")).Select(w => w.Message);
        Assert.Equal(
            [
                "SQL Server refuses to create the view shop.v: no table in scope has the column missing (error 207).",
                "SQL Server refuses to create the trigger shop.t: no table in scope has the column missing (error 207), or, if it meets shop.v, which SQL Server may not have created, first and can't find it, for that.",
            ],
            said);
    }

    [Fact]
    public void A_statement_of_a_trigger_that_names_a_cte_twice_gives_no_warning() =>
        Assert.Empty(Warnings(Run(Trigger("WITH a AS (SELECT 1 AS n), a AS (SELECT 2 AS n) DELETE shop.orders WHERE missing = 1;"), Fires)));

    [Theory]
    // The rows of an OUTPUT aren't followed, in a procedure or a trigger.
    [InlineData("DECLARE @t TABLE (n int); UPDATE shop.lines SET qty = 1 OUTPUT inserted.missing INTO @t;")]
    [InlineData("DECLARE @t TABLE (n int); DELETE shop.lines OUTPUT deleted.missing INTO @t;")]
    [InlineData("DECLARE @t TABLE (n int); INSERT shop.lines (id, order_id, qty) OUTPUT inserted.missing INTO @t VALUES (1, 1, 1);")]
    [InlineData("UPDATE shop.lines SET qty = 1 OUTPUT (SELECT COUNT(inserted.missing) FROM shop.orders) AS n;")]
    [InlineData("UPDATE shop.lines SET qty = 1 OUTPUT COUNT(inserted.missing) AS n;")]
    [InlineData("UPDATE shop.lines SET qty = 1 OUTPUT CASE WHEN inserted.missing = 1 THEN 1 ELSE 2 END AS n;")]
    public void A_column_of_an_outputs_rows_gives_no_warning(string body)
    {
        Assert.Empty(Warnings(Run($"CREATE PROCEDURE shop.p AS BEGIN {body} END;")));
        Assert.Empty(Warnings(Run(Trigger(body), Fires)));
    }
}
