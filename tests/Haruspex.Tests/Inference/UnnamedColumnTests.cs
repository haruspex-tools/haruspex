using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A result column without a name is typed in its place, as SQL Server sends it, and named by none (decision 0159): the rest of
/// the row is typed as ever, a warning names each such column by its place and expression, and <c>INSERT … EXEC</c> takes it by
/// position. Where SQL Server refuses one (FOR JSON, a derived table, a CTE), the result stays unknown. Each rule is observed in
/// <c>UnnamedColumnObservationTests</c>.
/// </summary>
public class UnnamedColumnTests
{
    private const string Tables = """
        CREATE TABLE shop.orders (id int NOT NULL PRIMARY KEY, customer_id int NOT NULL, total decimal(12, 2) NOT NULL, note nvarchar(40) NULL);
        GO
        CREATE TABLE shop.tags (id int NOT NULL PRIMARY KEY, guid uniqueidentifier ROWGUIDCOL NOT NULL);
        GO
        """;

    private static Outcome<IrDocument> Run(params string[] procedures) =>
        InferProcedure.Inferred("*.*", [("tables.sql", Tables), .. procedures.Select((p, i) => ($"p{i}.sql", p))]);

    private static IrDocument Infer(params string[] procedures) => Run(procedures).Expected();

    /// <summary>The fields of <paramref name="procedure"/>'s first result's row.</summary>
    private static EquatableArray<IrField> Row(IrDocument document, string procedure = "shop.order_totals")
    {
        var result = Assert.Single(document.Objects.Single(o => o.Id == procedure).Results!);
        return document.Types[Assert.IsType<IrRef>(Assert.IsType<IrArray>(result.Type).Items).Name].Fields;
    }

    private static IReadOnlyList<Diagnostic> Warnings(Outcome<IrDocument> run) =>
        [.. run.Diagnostics.Where(d => d.Code.ToString() == "HAR2106")];

    [Fact]
    public void An_unnamed_column_is_typed_in_its_place_as_the_same_column_aliased_is()
    {
        var unnamed = Row(Infer("CREATE PROCEDURE shop.order_totals AS SELECT o.customer_id, COUNT(*), SUM(o.total) FROM shop.orders AS o GROUP BY o.customer_id;"));
        var aliased = Row(Infer("CREATE PROCEDURE shop.order_totals AS SELECT o.customer_id, COUNT(*) AS orders, SUM(o.total) AS total FROM shop.orders AS o GROUP BY o.customer_id;"));

        Assert.Equal(["customer_id", null, null], unnamed.Select(f => f.Name));
        Assert.Equal("int", Assert.IsType<IrScalar>(unnamed[1].Type).Sql);
        Assert.Equal(aliased.Select(f => f with { Name = null }), unnamed.Select(f => f with { Name = null }));
    }

    [Fact]
    public void An_unnamed_columns_null_is_claimed_as_any_columns_is()
    {
        var row = Row(Infer("CREATE PROCEDURE shop.order_totals AS SELECT o.id, ISNULL(o.note, N'') + N'', o.note + N'' FROM shop.orders AS o;"));

        Assert.False(row[1].Nullable);
        Assert.True(row[2].Nullable);
    }

    [Fact]
    public void A_warning_names_each_unnamed_column_by_its_place_and_expression()
    {
        var run = Run("CREATE PROCEDURE shop.order_totals AS SELECT o.customer_id, COUNT(*), SUM(o.total) FROM shop.orders AS o GROUP BY o.customer_id;");

        var warning = Assert.Single(Warnings(run));
        Assert.Equal(DiagnosticSeverity.Warning, warning.Code.Severity);
        Assert.Contains("column 2, COUNT(*), and column 3, SUM(o.total), have no name", warning.Message, StringComparison.Ordinal);
        Assert.Contains("give each an alias", warning.Message, StringComparison.Ordinal);

        // COUNT(*) may be NULL where the callers' session isn't declared (count-overflow), so these arrive row by row as the
        // driver drops a NULL before the first value, which the warning says, since the IR holds no unknown for it.
        Assert.Contains("the first may be NULL", warning.Message, StringComparison.Ordinal);
        Assert.Contains("changes from row to row and the generated schemas leave it untyped", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_warning_of_several_whose_first_is_never_null_says_they_arrive_as_an_array_in_order()
    {
        var run = Run("CREATE PROCEDURE shop.order_totals AS SELECT o.customer_id, CONCAT(N'C', o.customer_id), SUM(o.total) FROM shop.orders AS o GROUP BY o.customer_id;");

        var warning = Assert.Single(Warnings(run));
        Assert.Contains("as an array of them in order", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("NULL", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_row_unknown_for_a_repeated_name_is_not_warned_of_for_its_unnamed_column_too()
    {
        var run = Run("CREATE PROCEDURE shop.order_totals AS SELECT o.id, o.id, 1 + 1 FROM shop.orders AS o;");

        Assert.Empty(Warnings(run));
        Assert.Contains(run.Expected().Unknowns, u => u.Reason == IrUnknownReason.DuplicateColumn);
    }

    [Fact]
    public void Insert_exec_names_an_unnamed_column_it_receives_by_its_place()
    {
        var document = Infer(
            "CREATE PROCEDURE shop.notes AS SELECT o.id, o.note + N'' FROM shop.orders AS o;",
            """
            CREATE PROCEDURE shop.order_totals AS
            DECLARE @r TABLE (id int NOT NULL, j nvarchar(max) NULL);
            INSERT INTO @r EXEC shop.notes;
            SELECT JSON_QUERY(r.j, '$.b') AS b FROM @r AS r;
            """);

        var unknown = Assert.Single(document.Unknowns, u => u.Object == "shop.order_totals");
        Assert.Contains("@r receives column 2 of the result set at", unknown.Detail, StringComparison.Ordinal);
        Assert.Contains(", which has no name, by INSERT … EXEC", unknown.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_union_takes_its_first_query_s_names()
    {
        var row = Row(Infer("CREATE PROCEDURE shop.order_totals AS SELECT o.id + 0, o.customer_id AS b FROM shop.orders AS o UNION ALL SELECT o.id AS a, o.customer_id + 0 FROM shop.orders AS o;"));

        Assert.Equal([null, "b"], row.Select(f => f.Name));
    }

    // $ROWGUID is named after the table's ROWGUIDCOL column, which the model doesn't record: it has a name, not one haruspex knows,
    // so it is never typed as a column without one, alone or as a union's first query's (BindingObservationTests.PseudoColumns.cs).
    [Theory]
    [InlineData("SELECT t.id, $ROWGUID FROM shop.tags AS t;")]
    [InlineData("SELECT t.id, $ROWGUID FROM shop.tags AS t UNION ALL SELECT t.id, t.guid FROM shop.tags AS t;")]
    public void A_column_named_after_one_the_model_does_not_record_is_unknown_not_unnamed(string body)
    {
        var document = Infer($"CREATE PROCEDURE shop.order_totals AS {body}");

        var unknown = Assert.Single(document.Unknowns, u => u.Object == "shop.order_totals");
        Assert.Equal(IrUnknownReason.UnnamedColumn, unknown.Reason);
        Assert.Contains("doesn't record", unknown.Detail, StringComparison.Ordinal);
    }

    // A graph table's pseudo-columns are named by the server after a column it names when it creates the table ($node_id_ and 32 hex
    // digits), which neither a folder nor a DACPAC holds; so the driver never keys them "" (observed:
    // A_graph_pseudo_column_without_an_alias_is_named_after_a_column_the_server_names_when_it_creates_the_table).
    [Theory]
    [InlineData("SELECT $node_id FROM shop.depots;")]
    [InlineData("SELECT d.id, d.$node_id FROM shop.depots AS d;")]
    [InlineData("SELECT r.$edge_id FROM shop.roads AS r;")]
    [InlineData("SELECT r.$from_id FROM shop.roads AS r;")]
    [InlineData("SELECT r.$to_id FROM shop.roads AS r;")]
    [InlineData("SELECT d.$node_id FROM shop.depots AS d UNION ALL SELECT N'x';")]
    public void A_graph_pseudo_column_without_an_alias_is_unknown_not_unnamed(string body)
    {
        var run = InferProcedure.Inferred(
            "*.*",
            [
                ("tables.sql", "CREATE TABLE shop.depots (id int NOT NULL) AS NODE;\nGO\nCREATE TABLE shop.roads (km int NULL) AS EDGE;\nGO\n"),
                ("p.sql", $"CREATE PROCEDURE shop.order_totals AS {body}"),
            ]);
        var document = run.Expected();

        var unknown = Assert.Single(document.Unknowns, u => u.Object == "shop.order_totals" && u.Reason == IrUnknownReason.UnnamedColumn);
        Assert.Equal(IrUnknownReason.UnnamedColumn, unknown.Reason);
        Assert.Contains("named after a column of what it reads that the model of the project doesn't record", unknown.Detail, StringComparison.Ordinal);
        Assert.Empty(Warnings(run));
    }

    [Fact]
    public void An_output_clauses_unnamed_column_is_typed_in_its_place()
    {
        var row = Row(Infer("CREATE PROCEDURE shop.order_totals AS UPDATE shop.orders SET total = 0 OUTPUT inserted.id, inserted.total + 1;"));

        Assert.Equal(["id", null], row.Select(f => f.Name));
        Assert.IsType<IrScalar>(row[1].Type);
    }

    [Fact]
    public void For_json_refuses_an_unnamed_column_so_its_result_stays_unknown()
    {
        var document = Infer("CREATE PROCEDURE shop.order_totals AS SELECT o.id + 0 FROM shop.orders AS o FOR JSON PATH;");

        Assert.Contains(document.Unknowns, u => u.Object == "shop.order_totals" && u.Reason == IrUnknownReason.UnnamedColumn);
    }

    [Theory]
    [InlineData("SELECT d.x FROM (SELECT o.id AS x, o.id + 0 FROM shop.orders AS o) AS d;")]
    [InlineData("WITH c AS (SELECT o.id AS x, o.id + 0 FROM shop.orders AS o) SELECT c.x FROM c;")]
    public void A_derived_table_or_cte_with_an_unnamed_column_refuses_its_procedure(string body)
    {
        // SQL Server refuses the procedure at CREATE (8155), so it returns nothing (decision 0232).
        var document = Infer($"CREATE PROCEDURE shop.order_totals AS {body}");

        Assert.Null(document.Objects.Single(o => o.Id == "shop.order_totals").Results);
        Assert.Contains(document.Unknowns, u => u.Object == "shop.order_totals" && u.Detail.Contains("has no name for column 2, which SQL Server refuses (error 8155)", StringComparison.Ordinal));
    }

    [Fact]
    public void Insert_exec_takes_unnamed_columns_by_position()
    {
        var document = Infer(
            "CREATE PROCEDURE shop.counts AS SELECT o.customer_id, COUNT(*) FROM shop.orders AS o GROUP BY o.customer_id;",
            """
            CREATE PROCEDURE shop.order_totals AS
            DECLARE @r TABLE (customer_id int NOT NULL, orders int NOT NULL);
            INSERT INTO @r EXEC shop.counts;
            SELECT r.customer_id, r.orders FROM @r AS r;
            """);

        var row = Row(document);
        Assert.Equal(["customer_id", "orders"], row.Select(f => f.Name));
        Assert.All(row, f => Assert.IsType<IrScalar>(f.Type));
    }

    [Theory]
    [InlineData("DECLARE @r TABLE (customer_id int NOT NULL, orders int NOT NULL);", "@r")]
    [InlineData("CREATE TABLE #r (customer_id int NULL, orders int NULL);", "#r")]
    public void Insert_exec_takes_what_an_unnamed_column_holds_as_it_takes_a_named_ones(string declare, string table)
    {
        string Caller() => $"""
            CREATE PROCEDURE shop.order_totals AS
            {declare}
            INSERT INTO {table} EXEC shop.counts;
            SELECT r.customer_id, r.orders FROM {table} AS r;
            """;
        var unnamed = Row(Infer("CREATE PROCEDURE shop.counts AS SELECT o.customer_id, COUNT(*) FROM shop.orders AS o GROUP BY o.customer_id;", Caller()));
        var aliased = Row(Infer("CREATE PROCEDURE shop.counts AS SELECT o.customer_id, COUNT(*) AS n FROM shop.orders AS o GROUP BY o.customer_id;", Caller()));

        Assert.IsType<IrScalar>(unnamed[1].Type);
        Assert.Equal(aliased, unnamed);
    }

    [Fact]
    public void A_callees_unnamed_column_under_insert_exec_reaches_no_client_so_is_not_warned_of_there()
    {
        var run = Run(
            "CREATE PROCEDURE shop.counts AS SELECT o.customer_id, COUNT(*) FROM shop.orders AS o GROUP BY o.customer_id;",
            """
            CREATE PROCEDURE shop.order_totals AS
            DECLARE @r TABLE (customer_id int NOT NULL, orders int NOT NULL);
            INSERT INTO @r EXEC shop.counts;
            SELECT r.customer_id, r.orders FROM @r AS r;
            """);

        // shop.counts's own result is warned of once, at its own SELECT.
        var warning = Assert.Single(Warnings(run));
        Assert.Contains("p0.sql", warning.At?.ToString(), StringComparison.Ordinal);
    }
}
