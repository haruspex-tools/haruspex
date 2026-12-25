using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// Rows that a table's constraints haven't judged: those of its history, read <c>FOR SYSTEM_TIME</c>. Each keeps the type, length and
/// <c>NOT NULL</c> of its columns, and nothing a <c>CHECK</c>, a key, a foreign key or a computed column's expression says.
/// docs/decisions/0251-a-row-no-constraint-judged-keeps-its-columns-types.md.
/// </summary>
public class RowsNotJudgedTests
{
    private const string Tables = """
        CREATE TABLE dbo.shelf (id int NOT NULL PRIMARY KEY);
        GO
        CREATE TABLE dbo.crate (
            id int NOT NULL CONSTRAINT pk_crate PRIMARY KEY, code varchar(9) NOT NULL UNIQUE, state varchar(10) NOT NULL CHECK (state IN ('open', 'shut')),
            qty int NOT NULL CHECK (qty BETWEEN 1 AND 5), note varchar(20) NULL, shelf_id int NOT NULL REFERENCES dbo.shelf (id),
            size AS (CASE WHEN qty > 3 THEN 'big' ELSE 'small' END), twice AS (qty * 2) PERSISTED NOT NULL,
            since datetime2 GENERATED ALWAYS AS ROW START HIDDEN NOT NULL, until datetime2 GENERATED ALWAYS AS ROW END HIDDEN NOT NULL,
            PERIOD FOR SYSTEM_TIME (since, until)) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.crate_was));
        GO
        CREATE VIEW dbo.crates_then AS SELECT id, qty FROM dbo.crate FOR SYSTEM_TIME AS OF '2020-01-01';
        GO
        CREATE VIEW dbo.crates_ever AS SELECT id, qty FROM dbo.crate FOR SYSTEM_TIME ALL;
        GO
        CREATE VIEW dbo.crates_dirty AS SELECT id, qty FROM dbo.crate WITH (NOLOCK);
        GO
        CREATE FUNCTION dbo.crates_dirtily () RETURNS TABLE AS RETURN SELECT id, qty FROM dbo.crate WITH (NOLOCK);
        GO
        CREATE VIEW dbo.crate_one AS SELECT id, qty FROM dbo.crate WHERE id = 1;
        GO
        CREATE VIEW dbo.crates AS SELECT id, state, qty, size FROM dbo.crate;
        GO
        CREATE VIEW dbo.crates_again AS SELECT id, state, qty, size FROM dbo.crates;
        GO
        CREATE FUNCTION dbo.crates_of (@id int) RETURNS TABLE AS RETURN SELECT id, state, qty, size FROM dbo.crate WHERE id = @id;
        GO
        CREATE VIEW dbo.crates_by_call AS SELECT f.id, f.state, f.qty, f.size FROM dbo.shelf AS s CROSS APPLY dbo.crates_of(s.id) AS f;
        GO
        CREATE FUNCTION dbo.crate_json (@id int) RETURNS nvarchar(max) AS BEGIN RETURN (SELECT TOP (1) c.qty FROM dbo.crate AS c WHERE c.id = @id FOR JSON PATH); END
        GO
        CREATE VIEW dbo.crates_as_json AS SELECT c.id, dbo.crate_json(c.id) AS held FROM dbo.crate AS c;
        GO
        """;

    private static IrDocument Infer(string body) => InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p @id int, @at datetime2 AS\n{body}"));

    private static IrObjectType Row(IrDocument doc) => doc.Types.Values.Single(t => t.Identity is { Path: "results[0][]" });

    private static IrField Field(IrDocument doc, string name) => Row(doc).Fields.Single(f => f.Name == name);

    private static IrFacets? Facets(IrDocument doc, string name) => ((IrScalar)Field(doc, name).Type).Facets;

    /// <summary>Whether a <c>CHECK</c> gives the field a bound or a set of values.</summary>
    private static bool IsChecked(IrDocument doc, string name) =>
        Facets(doc, name) is { } facets && (facets.Values is not null || facets.Max?.From.Kind == IrFactSourceKind.Check);

    public static TheoryData<string> Forms =>
        ["AS OF @at", "ALL", "BETWEEN '2020-01-01' AND @at", "FROM '2020-01-01' TO @at", "CONTAINED IN ('2020-01-01', @at)"];

    [Theory]
    [MemberData(nameof(Forms))]
    public void A_history_row_keeps_types_lengths_and_not_null_and_no_check(string form)
    {
        var now = Infer("SELECT state, qty, note, size, twice FROM dbo.crate;");
        var then = Infer($"SELECT state, qty, note, size, twice FROM dbo.crate FOR SYSTEM_TIME {form};");

        Assert.True(IsChecked(now, "state") && IsChecked(now, "qty"));
        Assert.False(IsChecked(then, "state") || IsChecked(then, "qty"));
        Assert.Equal(10, Facets(then, "state")!.Length!.Value);
        Assert.False(Field(then, "state").Nullable || Field(then, "qty").Nullable);
        Assert.Equal(Field(now, "note"), Field(then, "note"));

        // What was stored by the definition of the time: any text of the length, or NULL unless the column is declared NOT NULL.
        Assert.NotNull(Facets(now, "size")!.Values);
        Assert.Null(Facets(then, "size")?.Values);
        Assert.Equal((false, true), (Field(now, "size").Nullable, Field(then, "size").Nullable));
        Assert.False(Field(then, "twice").Nullable);
    }

    [Theory]
    [InlineData("dbo.crates")]
    [InlineData("dbo.crates_again")]
    [InlineData("dbo.crates_by_call")]
    public void For_system_time_reaches_the_tables_under_a_view_and_an_inline_function(string view)
    {
        var now = Infer($"SELECT state, qty, size FROM {view};");
        var then = Infer($"SELECT state, qty, size FROM {view} FOR SYSTEM_TIME AS OF @at;");

        Assert.True(IsChecked(now, "state") && IsChecked(now, "qty"));
        Assert.False(IsChecked(then, "state") || IsChecked(then, "qty"));
        Assert.True(Field(then, "size").Nullable);

        // Read both ways in one body, each keeps its own.
        var both = Infer($"SELECT n.qty AS now, t.qty AS past FROM {view} AS n JOIN {view} FOR SYSTEM_TIME AS OF @at AS t ON t.id = n.id;");
        Assert.Equal((true, false), (IsChecked(both, "now"), IsChecked(both, "past")));
    }

    [Fact]
    public void For_system_time_does_not_reach_a_scalar_function()
    {
        static IrBound? Most(IrDocument doc) => doc.Types.Values.SelectMany(t => t.Fields).Where(f => f.Name == "qty").Select(f => ((IrScalar)f.Type).Facets?.Max).Single();

        Assert.Equal(IrFactSourceKind.Check, Most(Infer("SELECT held FROM dbo.crates_as_json;"))!.From.Kind);
        Assert.Equal(IrFactSourceKind.Check, Most(Infer("SELECT held FROM dbo.crates_as_json FOR SYSTEM_TIME AS OF @at;"))!.From.Kind);
    }

    [Fact]
    public void What_a_filter_proves_of_a_history_row_stays()
    {
        var doc = Infer("SELECT state, note FROM dbo.crate FOR SYSTEM_TIME AS OF @at WHERE state IN ('open', 'lost') AND note IS NOT NULL;");

        Assert.Equal(2, Facets(doc, "state")!.Values!.Items.Count);
        Assert.False(Field(doc, "note").Nullable);
    }

    [Theory]
    [InlineData("SELECT c.qty FROM dbo.crate FOR SYSTEM_TIME AS OF @at AS c WHERE c.id = @id;", IrCardinality.Many)]
    [InlineData("SELECT c.qty FROM dbo.crate FOR SYSTEM_TIME AS OF @at AS c WHERE c.code = 'a';", IrCardinality.Many)]
    [InlineData("SELECT TOP (1) c.qty FROM dbo.crate FOR SYSTEM_TIME AS OF @at AS c WHERE c.id = @id;", IrCardinality.AtMostOne)]
    [InlineData("SELECT MAX(c.qty) AS qty FROM dbo.crate FOR SYSTEM_TIME AS OF @at AS c WHERE c.id = @id;", IrCardinality.One)]
    public void No_key_bounds_a_read_of_history(string query, IrCardinality rows) =>
        Assert.Equal(rows, Assert.Single(Infer(query).Objects[0].Results!).Cardinality);

    [Theory]
    [InlineData("", false)]
    [InlineData("FOR SYSTEM_TIME AS OF @at", false)]
    public void A_foreign_key_claims_no_parent(string form, bool never)
    {
        // Nothing is read from a foreign key, so there is nothing to drop: the parent may be null after an outer join in both.
        var doc = Infer($"SELECT s.id AS shelf, c.shelf_id FROM dbo.crate {form} AS c LEFT JOIN dbo.shelf AS s ON s.id = c.shelf_id;");

        Assert.Equal((!never, false), (Field(doc, "shelf").Nullable, Field(doc, "shelf_id").Nullable));
    }

    [Theory]
    [InlineData("dbo.crate FOR SYSTEM_TIME AS OF @at AS c WHERE c.id = @id", false)]
    [InlineData("dbo.crate FOR SYSTEM_TIME AS OF @at AS c WHERE c.code = 'a'", false)]
    [InlineData("dbo.crates FOR SYSTEM_TIME AS OF @at AS c WHERE c.id = @id", false)]
    [InlineData("dbo.crate_one FOR SYSTEM_TIME AS OF @at AS c", false)]
    [InlineData("dbo.crates_then AS c WHERE c.id = @id", false)]
    [InlineData("dbo.crates_dirty AS c WHERE c.id = @id", false)]
    [InlineData("dbo.crates_dirtily() AS c WHERE c.id = @id", false)]
    [InlineData("dbo.crates_dirty AS c WHERE c.qty = @id", true)]
    [InlineData("dbo.crates_ever AS c WHERE c.id = @id", true)]
    [InlineData("dbo.crate FOR SYSTEM_TIME AS OF @at AS c WHERE c.qty = @id", true)]
    [InlineData("dbo.crate FOR SYSTEM_TIME ALL AS c WHERE c.id = @id", true)]
    [InlineData("dbo.crate FOR SYSTEM_TIME CONTAINED IN ('2020-01-01', @at) AS c WHERE c.id = @id", true)]
    [InlineData("dbo.crates FOR SYSTEM_TIME ALL AS c WHERE c.id = @id", true)]
    [InlineData("dbo.crate_one FOR SYSTEM_TIME ALL AS c", true)]
    public void A_lookup_as_of_a_time_by_a_whole_key_gets_no_advice_to_compare_one(string from, bool warned)
    {
        // Its rows are claimed as many all the same, as those of a lookup under NOLOCK are, which gets none either; nor does one through a view that has either in its own query.
        var run = InferProcedure.Inferred("dbo.p", [("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p @id int, @at datetime2 AS SELECT c.qty FROM {from} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]);
        _ = run.Expected();

        Assert.Equal(warned, run.Diagnostics.Any(d => d.Code.ToString() == "HAR2111"));
        Assert.DoesNotContain(run.Diagnostics, d => d.Code.ToString() == "HAR2112");
    }
}
