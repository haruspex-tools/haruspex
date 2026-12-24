using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

// What OUTPUT … INTO puts in its table where an INSTEAD OF trigger runs in place of the write: inserted holds the row the statement
// proposed, which the table never checked. Observed in DmlObservationTests.Proposed.cs; decision 0246.
public partial class DmlTests
{
    private const string Crate = """
        CREATE TABLE dbo.crate (
            id int IDENTITY(1, 1) NOT NULL PRIMARY KEY,
            code varchar(3) COLLATE Latin1_General_BIN2 NOT NULL CHECK (code IN ('A', 'B')),
            qty int NOT NULL CHECK (qty BETWEEN 1 AND 10),
            size decimal(4, 1) NULL,
            label nvarchar(20) NOT NULL CHECK (label <> N''),
            twice AS (qty * 2) PERSISTED NOT NULL,
            kind AS (code),
            sure AS (ISNULL(qty, 0)),
            rv rowversion NOT NULL,
            stamp char(2) NOT NULL DEFAULT 'ab');
        """;

    private static string Instead(string events) => $"CREATE TRIGGER dbo.crate_held ON dbo.crate INSTEAD OF {events} AS SET NOCOUNT ON;";

    private const string Insert = "INSERT dbo.crate (code, qty, label) OUTPUT {0} INTO #seen VALUES ('Z', 99, N'');";

    /// <summary>The column <c>v</c> of a temporary table that takes <paramref name="column"/> of a write's OUTPUT, under <paramref name="trigger"/> if there is one.</summary>
    private static IrField Seen(string column, string type, string write, string? trigger)
    {
        var doc = Doc([
            ("crate", Crate),
            .. trigger is null ? Array.Empty<(string, string)>() : [("trigger", trigger)],
            ("p", $"CREATE PROCEDURE dbo.p AS\nCREATE TABLE #seen (v {type} NULL);\n{write.Replace("{0}", column, StringComparison.Ordinal)}\nSELECT v FROM #seen;")]);
        Assert.Empty(doc.Unknowns);
        return Field(doc, "v");
    }

    private static bool Proposed(IrField field) => field.NullableBecause.Any(n => n.Rule == IrNullRule.ProposedRow);

    [Theory]
    [InlineData("inserted.id", "int")]
    [InlineData("inserted.code", "varchar(3) COLLATE Latin1_General_BIN2")]
    [InlineData("inserted.qty", "int")]
    [InlineData("inserted.label", "nvarchar(20)")]
    [InlineData("inserted.twice", "int")]
    [InlineData("inserted.kind", "varchar(3) COLLATE Latin1_General_BIN2")]
    [InlineData("inserted.sure", "int")]
    [InlineData("inserted.rv", "binary(8)")]
    [InlineData("inserted.stamp", "char(2)")]
    public void Under_an_instead_of_insert_trigger_every_inserted_column_may_be_null_and_no_check_holds(string column, string type)
    {
        var field = Seen(column, type, Insert, Instead("INSERT"));

        Assert.True(Proposed(field));
        var facets = Assert.IsType<IrScalar>(field.Type).Facets;
        Assert.Null(facets?.Values);
        Assert.Null(facets?.MinLength);
        Assert.NotEqual("1", facets?.Min?.Value);
        Assert.False(Proposed(Seen(column, type, Insert, null)));
        Assert.False(Proposed(Seen(column, type, Insert, Instead("UPDATE, DELETE"))));
        Assert.False(Proposed(Seen(column, type, Insert, "CREATE TRIGGER dbo.crate_after ON dbo.crate AFTER INSERT AS SET NOCOUNT ON;")));
    }

    [Fact]
    public void Without_the_trigger_the_tables_facts_are_kept()
    {
        Assert.Equal(["A", "B"], Assert.IsType<IrScalar>(Seen("inserted.code", "varchar(3) COLLATE Latin1_General_BIN2", Insert, null).Type).Facets?.Values?.Items.Select(i => i.Text));
        Assert.Equal("10", Assert.IsType<IrScalar>(Seen("inserted.qty", "int", Insert, null).Type).Facets?.Max?.Value);
    }

    [Theory]
    [InlineData("UPDATE dbo.crate SET qty = 99 OUTPUT {0} INTO #seen;", "qty,twice")]
    [InlineData("UPDATE dbo.crate SET qty += 99 OUTPUT {0} INTO #seen;", "qty,twice")]
    [InlineData("DECLARE @q int; UPDATE dbo.crate SET @q = qty = 99 OUTPUT {0} INTO #seen;", "qty,twice")]
    [InlineData("DECLARE @q int; UPDATE dbo.crate SET @q = 1, label = N'' OUTPUT {0} INTO #seen;", "twice,label")]
    [InlineData("UPDATE c SET c.qty = 99 OUTPUT {0} INTO #seen FROM dbo.crate AS c;", "qty,twice")]
    [InlineData("WITH w AS (SELECT c.qty, c.label, c.twice, c.id FROM dbo.crate AS c) UPDATE w SET qty = 99 OUTPUT {0} INTO #seen;", "qty,twice")]
    [InlineData("UPDATE w SET qty = 99 OUTPUT {0} INTO #seen FROM (SELECT c.label AS qty, c.qty AS label, c.twice, c.id FROM dbo.crate AS c) AS w;", "twice,qty")]
    [InlineData("MERGE dbo.crate AS t USING (SELECT 1 AS n) AS s ON t.id = s.n WHEN MATCHED THEN UPDATE SET label = N'' OUTPUT {0} INTO #seen;", "twice,label")]
    public void Under_an_instead_of_update_trigger_the_columns_set_and_those_computed_may_be_null(string write, string proposed)
    {
        var found = new[] { ("qty", "int"), ("twice", "int"), ("label", "nvarchar(20)"), ("id", "int") }
            .Where(c => Proposed(Seen($"inserted.{c.Item1}", c.Item1 is "qty" or "label" && write.Contains("AS label", StringComparison.Ordinal) ? "nvarchar(20)" : c.Item2, write, Instead("UPDATE"))))
            .Select(c => c.Item1);

        Assert.Equal(proposed.Split(',').Order(), found.Order());
    }

    [Theory]
    [InlineData("ISNULL(inserted.qty, -1)", true)]
    [InlineData("ISNULL(ISNULL(inserted.qty, NULL), -1)", true)]
    [InlineData("ISNULL(NULL, ISNULL(inserted.qty, -1))", true)]
    [InlineData("ISNULL(CASE WHEN 1 = 1 THEN inserted.qty END, -1)", true)]
    [InlineData("LEN(ISNULL(inserted.label, N'zz'))", true)]
    [InlineData("COALESCE(ISNULL(inserted.qty, -1), -2)", true)]
    [InlineData("COALESCE(inserted.size, ISNULL(inserted.qty, -1), -2)", true)]
    [InlineData("COALESCE(LEN(isnull(inserted.label, N'zz')), -2)", true)]
    [InlineData("ISNULL(deleted.size, COALESCE(ISNULL(inserted.qty, -1), -2))", true)]
    [InlineData("COALESCE(-3, ISNULL(inserted.qty, -1))", false)]
    [InlineData("COALESCE(CAST(inserted.qty AS int), -1)", false)]
    [InlineData("COALESCE(inserted.qty, -1)", false)]
    [InlineData("CASE WHEN inserted.qty IS NULL THEN -1 ELSE 0 END", false)]
    [InlineData("ISNULL(deleted.qty, -1)", false)]
    public void Isnull_of_a_column_the_statement_proposed_may_still_be_null(string expression, bool proposed)
    {
        // Isnull_over_a_column_never_null_is_null_in_the_row_proposed_where_that_column_is.
        const string update = "UPDATE dbo.crate SET qty = 99, label = N'' OUTPUT {0} INTO #seen;";

        Assert.Equal(proposed, Proposed(Seen(expression, "int", update, Instead("UPDATE"))));
        Assert.False(Proposed(Seen(expression, "int", update, null)));
    }

    [Fact]
    public void A_set_clause_whose_column_is_not_followed_may_set_any()
    {
        const string update = "UPDATE dbo.badge SET $ROWGUID = NULL OUTPUT inserted.tag INTO #seen;";
        var doc = Doc(
            ("badge", "CREATE TABLE dbo.badge (tag uniqueidentifier ROWGUIDCOL NOT NULL, n int NOT NULL);"),
            ("trigger", "CREATE TRIGGER dbo.badge_held ON dbo.badge INSTEAD OF UPDATE AS SET NOCOUNT ON;"),
            ("p", $"CREATE PROCEDURE dbo.p AS\nCREATE TABLE #seen (v uniqueidentifier NULL);\n{update}\nSELECT v FROM #seen;"));

        Assert.True(Proposed(Field(doc, "v")));
    }

    [Fact]
    public void Deleted_is_the_row_stored_whatever_the_trigger()
    {
        Assert.False(Proposed(Seen("deleted.qty", "int", "UPDATE dbo.crate SET qty = 99 OUTPUT {0} INTO #seen;", Instead("UPDATE"))));
        Assert.False(Proposed(Seen("deleted.qty", "int", "DELETE dbo.crate OUTPUT {0} INTO #seen;", Instead("DELETE"))));
    }

    [Fact]
    public void A_merge_that_inserts_makes_every_inserted_column_one_that_may_be_null()
    {
        const string merge = "MERGE dbo.crate AS t USING (SELECT 1 AS n) AS s ON t.id = s.n WHEN MATCHED THEN UPDATE SET label = N'' WHEN NOT MATCHED THEN INSERT (code, qty, label) VALUES ('Z', 99, N'') OUTPUT {0} INTO #seen;";

        Assert.True(Proposed(Seen("inserted.id", "int", merge, Instead("INSERT, UPDATE"))));
        Assert.True(Proposed(Seen("inserted.qty", "int", merge, Instead("INSERT, UPDATE"))));
    }

    [Fact]
    public void An_output_without_into_is_typed_as_stored_since_it_fails_under_the_trigger()
    {
        var doc = Doc(("crate", Crate), ("trigger", Instead("INSERT")), ("p", "CREATE PROCEDURE dbo.p AS INSERT dbo.crate (code, qty, label) OUTPUT inserted.id, inserted.code VALUES ('A', 1, N'x');"));

        Assert.Empty(Field(doc, "id").NullableBecause);
        Assert.NotNull(Assert.IsType<IrScalar>(Field(doc, "code").Type).Facets?.Values);
    }
}
