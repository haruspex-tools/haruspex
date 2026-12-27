namespace Haruspex.DifferentialTests;

// A column SQL Server can't find in a trigger's body refuses the trigger as it does a procedure, by the same binding order.
// inserted and deleted have the columns of the trigger's own table or view, whichever statements fire it, and are missing tables in
// a DDL trigger. NotFoundColumns reads a trigger's body by these (decision 0230).
public partial class BindingObservationTests
{
    /// <summary>A view over a table of the project with a column of another name.</summary>
    private const string RenamingView = "CREATE VIEW obs_shop.v AS SELECT id AS code, qty FROM obs_shop.orders;";

    private static string TriggerOf(string on, string body) => $"CREATE TRIGGER {on} AS BEGIN SET NOCOUNT ON; {body} END;";

    private async Task<string> Fired(string on, string body, string fires)
    {
        Assert.Equal("", await NotFound("SELECT 1 AS created WHERE 1 = 0;", RenamingView, TriggerOf(on, body)));
        return await NotFound(fires, RenamingView, TriggerOf(on, body));
    }

    /// <summary>Each kind of trigger, and each place in a body a column is named.</summary>
    public static MatrixTheoryData<string, string> TriggersNamingAColumn { get; } = new(
        [
            "obs_shop.t ON obs_shop.lines AFTER INSERT, UPDATE, DELETE",
            "obs_shop.t ON obs_shop.lines INSTEAD OF UPDATE",
            "obs_shop.t ON obs_shop.v INSTEAD OF UPDATE",
            "made ON DATABASE FOR CREATE_TABLE",
        ],
        [
            "UPDATE obs_shop.orders SET qty = 1 WHERE missing = 1;",
            "UPDATE obs_shop.orders SET qty = missing;",
            "INSERT obs_shop.orders (id, qty) SELECT id, missing FROM obs_shop.lines;",
            "INSERT obs_shop.orders (id, qty) VALUES (1, (SELECT MAX(missing) FROM obs_shop.lines));",
            "DECLARE @a int = (SELECT MAX(missing) FROM obs_shop.lines);",
            "DECLARE @a int; SET @a = (SELECT MAX(missing) FROM obs_shop.lines);",
            "IF EXISTS (SELECT 1 FROM obs_shop.orders WHERE missing = 1) RETURN;",
            "DECLARE c CURSOR LOCAL FOR SELECT id FROM obs_shop.orders WHERE missing = 1;",
            "RETURN; DELETE obs_shop.orders WHERE missing = 1;",
            "EXEC obs_shop.nowhere; DELETE obs_shop.orders WHERE missing = 1;",
            "DELETE obs_shop.nowhere; DELETE obs_shop.orders WHERE missing = 1;",
            "DELETE obs_shop.orders WHERE missing = 1 AND EXISTS (SELECT 1 FROM obs_shop.nowhere);",
        ]);

    [Theory]
    [MemberData(nameof(TriggersNamingAColumn))]
    public async Task A_trigger_of_any_kind_naming_a_column_its_table_lacks_is_refused_at_create(string on, string body) =>
        Assert.Equal("! 207", await NotFound(TriggerOf(on, body), RenamingView));

    [Theory]
    [InlineData("obs_shop.lines AFTER INSERT", "order_id", null)]
    [InlineData("obs_shop.lines AFTER DELETE", "order_id", null)]
    [InlineData("obs_shop.lines INSTEAD OF UPDATE", "order_id", null)]
    [InlineData("obs_shop.lines AFTER INSERT", "code", "! 207")]
    [InlineData("obs_shop.lines AFTER DELETE", "code", "! 207")]
    // A view's, with the names the view gives them.
    [InlineData("obs_shop.v INSTEAD OF UPDATE", "code", null)]
    [InlineData("obs_shop.v INSTEAD OF UPDATE", "id", "! 207")]
    public async Task Inserted_and_deleted_have_the_columns_of_the_triggers_table(string on, string column, string? error)
    {
        foreach (var rows in new[] { "inserted", "deleted" })
        {
            var trigger = TriggerOf($"obs_shop.t ON {on}", $"DECLARE @a int = (SELECT MAX({column}) FROM {rows});");
            Assert.Equal(error ?? "", await NotFound(error is null ? "SELECT 1 AS created WHERE 1 = 0;" : trigger, error is null ? [RenamingView, trigger] : [RenamingView]));
        }
    }

    [Theory]
    [InlineData("missing", "")]
    [InlineData("order_id", "! 207")]
    public async Task A_cte_of_the_name_hides_a_triggers_rows(string column, string outcome)
    {
        var trigger = TriggerOf("obs_shop.t ON obs_shop.lines AFTER UPDATE", $"WITH inserted AS (SELECT 1 AS missing) DELETE obs_shop.orders WHERE EXISTS (SELECT 1 FROM inserted WHERE {column} = 1);");
        Assert.Equal(outcome, outcome.Length == 0 ? await NotFound("SELECT 1 AS created WHERE 1 = 0;", trigger) : await NotFound(trigger));
    }

    [Fact]
    public async Task A_name_the_rows_changed_and_a_table_both_have_is_ambiguous() =>
        Assert.Equal("! 209", await NotFound(TriggerOf("obs_shop.t ON obs_shop.lines AFTER UPDATE", "DELETE o FROM obs_shop.orders AS o JOIN inserted AS i ON i.order_id = o.id WHERE qty = 1;")));

    [Theory]
    // A name it can't find comes first: the statement waits, and fails when the trigger fires.
    [InlineData("obs_shop.t ON obs_shop.lines AFTER UPDATE", "DELETE obs_shop.orders WHERE EXISTS (SELECT 1 FROM obs_shop.nowhere) AND missing = 1;", "UPDATE obs_shop.lines SET qty = 1;", "! 208")]
    [InlineData("obs_shop.t ON obs_shop.lines AFTER UPDATE", "IF EXISTS (SELECT 1 FROM obs_shop.nowhere) AND UPDATE(missing) RETURN;", "UPDATE obs_shop.lines SET qty = 1;", "! 208")]
    // inserted with a schema is a table of the name.
    [InlineData("obs_shop.t ON obs_shop.lines AFTER UPDATE", "DECLARE @a int = (SELECT MAX(missing) FROM obs_shop.inserted);", "UPDATE obs_shop.lines SET qty = 1;", "! 208")]
    [InlineData("obs_shop.t ON obs_shop.lines AFTER UPDATE", "CREATE TABLE #t (id int); DELETE #t WHERE missing = 1;", "UPDATE obs_shop.lines SET qty = 1;", "! 207")]
    // A DDL trigger has no rows changed.
    [InlineData("made ON DATABASE FOR CREATE_TABLE", "DECLARE @a int = (SELECT MAX(missing) FROM inserted);", "CREATE TABLE obs_shop.fresh (id int);", "! 208")]
    [InlineData("made ON DATABASE FOR CREATE_TABLE", "DELETE obs_shop.orders WHERE EXISTS (SELECT 1 FROM inserted) AND missing = 1;", "CREATE TABLE obs_shop.fresh (id int);", "! 208")]
    public async Task A_trigger_whose_statement_first_names_a_table_not_there_is_created_and_fails_when_it_fires(string on, string body, string fires, string outcome) =>
        Assert.Equal(outcome, await Fired(on, body, fires));

    [Theory]
    [InlineData("obs_shop.lines AFTER UPDATE", "missing", "! 207")]
    [InlineData("obs_shop.v INSTEAD OF UPDATE", "id", "! 207")]
    [InlineData("obs_shop.v INSTEAD OF UPDATE", "code", "")]
    public async Task Update_of_a_column_the_triggers_table_lacks_refuses_it_at_create(string on, string column, string outcome)
    {
        var trigger = TriggerOf($"obs_shop.t ON {on}", $"IF UPDATE({column}) RETURN;");
        Assert.Equal(outcome, outcome.Length == 0
            ? await NotFound("SELECT 1 AS created WHERE 1 = 0;", RenamingView, trigger)
            : await NotFound(trigger, RenamingView));
    }

    [Theory]
    [InlineData("obs_shop.nowhere AFTER UPDATE")]
    [InlineData("obs_shop.v AFTER UPDATE")]
    [InlineData("obs_shop.twice AFTER UPDATE")]
    // The trigger is refused for what it is on before its body is bound.
    public async Task A_trigger_on_a_table_not_there_or_after_a_write_to_a_view_is_refused_for_that(string on) =>
        Assert.Equal("! 8197", await NotFound(TriggerOf($"obs_shop.t ON {on}", "DELETE obs_shop.orders WHERE missing = 1;"), [RenamingView, .. NotCreatedBeside]));

    [Theory]
    [InlineData("CREATE PROCEDURE obs_shop.p AS IF UPDATE(n) DELETE obs_shop.orders WHERE missing = 1;", "! 140")]
    [InlineData("CREATE PROCEDURE obs_shop.p AS BEGIN DELETE obs_shop.orders WHERE missing = 1; IF UPDATE(n) RETURN; END;", "! 140")]
    [InlineData("CREATE FUNCTION obs_shop.f() RETURNS int AS BEGIN IF UPDATE(n) RETURN (SELECT MAX(missing) FROM obs_shop.orders); RETURN 1; END;", "! 140")]
    [InlineData("IF UPDATE(n) DELETE obs_shop.orders WHERE missing = 1;", "! 140")]
    [InlineData("CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS IF NOT UPDATE(n) OR UPDATE(missing) DELETE obs_shop.orders WHERE missing = 1;", "! 1097")]
    [InlineData("CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS BEGIN DELETE obs_shop.orders WHERE missing = 1; IF UPDATE(n) RETURN; END;", "! 1097")]
    [InlineData("CREATE TRIGGER obs_shop.t ON obs_shop.orders AFTER DELETE AS IF UPDATE(qty) DELETE obs_shop.orders WHERE missing = 1;", "! 207")]
    public async Task Update_of_a_column_outside_a_triggers_table_refuses_the_module_for_itself(string module, string error) =>
        Assert.Equal(error, await NotFound(module));
}
