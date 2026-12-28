using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// Rows that a table's constraints haven't judged: those of its history, read <c>FOR SYSTEM_TIME</c>, and those read uncommitted. Each keeps
/// the type, length and <c>NOT NULL</c> of its columns, and nothing a <c>CHECK</c>, a key or a foreign key says; nor, of the history, a computed column's expression.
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
        CREATE FUNCTION dbo.held_in (@id int) RETURNS nvarchar(max) AS BEGIN RETURN (SELECT c.qty FROM dbo.crate AS c WHERE c.id = 1 FOR JSON PATH); END
        GO
        CREATE TABLE dbo.tin (id int NOT NULL PRIMARY KEY, qty int NOT NULL CHECK (qty BETWEEN 1 AND 5), many AS (qty), held AS (dbo.held_in(id)));
        GO
        CREATE VIEW dbo.tins AS SELECT id, many, held FROM dbo.tin;
        GO
        CREATE VIEW dbo.tins_again AS SELECT id, many, held FROM dbo.tins;
        GO
        CREATE FUNCTION dbo.tins_of (@id int) RETURNS TABLE AS RETURN SELECT id, many, held FROM dbo.tin WHERE id = @id;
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
        CREATE VIEW dbo.crate_top AS SELECT TOP (1) id, qty FROM dbo.crate ORDER BY code;
        GO
        CREATE FUNCTION dbo.note_of (@id int) RETURNS varchar(20) AS BEGIN RETURN (SELECT note FROM dbo.crate WHERE id = @id); END
        GO
        CREATE VIEW dbo.first_note AS SELECT dbo.note_of(1) AS note;
        GO
        CREATE VIEW dbo.crate_first AS SELECT s.id, (SELECT c.qty FROM dbo.crate AS c WHERE c.id = 1 FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS held FROM dbo.crate AS s;
        GO
        CREATE VIEW dbo.crate_first_again AS SELECT id, held FROM dbo.crate_first;
        GO
        CREATE FUNCTION dbo.crate_object (@id int) RETURNS nvarchar(max) AS BEGIN RETURN (SELECT c.qty FROM dbo.crate AS c WHERE c.id = @id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER); END
        GO
        CREATE VIEW dbo.crate_called AS SELECT s.id, dbo.crate_object(1) AS held FROM dbo.crate AS s;
        GO
        CREATE VIEW dbo.crates AS SELECT id, state, qty, size FROM dbo.crate;
        GO
        CREATE VIEW dbo.crates_again AS SELECT id, state, qty, size FROM dbo.crates;
        GO
        CREATE FUNCTION dbo.crates_of (@id int) RETURNS TABLE AS RETURN SELECT id, state, qty, size FROM dbo.crate WHERE id = @id;
        GO
        CREATE VIEW dbo.crates_by_call AS SELECT f.id, f.state, f.qty, f.size FROM dbo.shelf AS s CROSS APPLY dbo.crates_of(s.id) AS f;
        GO
        CREATE FUNCTION dbo.crates_kept () RETURNS @kept TABLE (id int NOT NULL, state varchar(10) NOT NULL, qty int NOT NULL CHECK (qty < 9)) AS
            BEGIN INSERT @kept SELECT id, state, qty FROM dbo.crate; RETURN; END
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
    [InlineData("", "", IrCardinality.AtMostOne)]
    [InlineData("", "WITH (NOLOCK)", IrCardinality.Many)]
    [InlineData("", "WITH (FORCESCAN)", IrCardinality.Many)]
    [InlineData(Dirty, "", IrCardinality.Many)]
    public void A_view_of_one_row_at_most_is_claimed_no_better_for_reading_history(string before, string hint, IrCardinality rows)
    {
        // Read uncommitted or by a scan, a view of one row at most counts as many, though a TOP (1) still bounds it; so FOR SYSTEM_TIME with either claims no more than either alone.
        Assert.Equal(rows, Assert.Single(Infer($"{before} SELECT t.qty FROM dbo.crate_top AS t {hint};").Objects[0].Results!).Cardinality);
        Assert.Equal(rows, Assert.Single(Infer($"{before} SELECT t.qty FROM dbo.crate_top FOR SYSTEM_TIME AS OF @at AS t {hint};").Objects[0].Results!).Cardinality);
    }

    [Theory]
    [InlineData("", "", IrCardinality.One)]
    [InlineData("", "WITH (NOLOCK)", IrCardinality.Many)]
    [InlineData("", "WITH (FORCESCAN)", IrCardinality.Many)]
    [InlineData(Dirty, "", IrCardinality.Many)]
    public void A_function_a_view_calls_is_taken_to_look_its_row_up_by_a_scan_where_the_view_is_read_by_one(string before, string hint, IrCardinality rows) =>
        Assert.Equal(rows, Assert.Single(Infer($"{before} SELECT v.note FROM dbo.first_note AS v {hint};").Objects[0].Results!).Cardinality);

    [Theory]
    [InlineData("AS c")]
    [InlineData("FOR SYSTEM_TIME AS OF @at AS c")]
    [InlineData("AS c WITH (NOLOCK)")]
    public void A_foreign_key_claims_no_parent(string read)
    {
        // Nothing is read from a foreign key, so there is nothing to drop: the parent may be null after an outer join, committed or not.
        var doc = Infer($"SELECT s.id AS shelf, c.shelf_id FROM dbo.crate {read} LEFT JOIN dbo.shelf AS s ON s.id = c.shelf_id;");

        Assert.Equal((true, false), (Field(doc, "shelf").Nullable, Field(doc, "shelf_id").Nullable));
    }

    private const string Dirty = "SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;";

    [Theory]
    [InlineData("", "dbo.crate WITH (NOLOCK)")]
    [InlineData("", "dbo.crate WITH (READUNCOMMITTED)")]
    [InlineData("", "dbo.crates WITH (NOLOCK)")]
    [InlineData("", "dbo.crates_again WITH (NOLOCK)")]
    [InlineData("", "dbo.crates_by_call WITH (NOLOCK)")]
    [InlineData(Dirty, "dbo.crate")]
    [InlineData(Dirty, "dbo.crate WITH (ROWLOCK)")]
    [InlineData(Dirty, "dbo.crates_by_call")]
    [InlineData(Dirty, "dbo.crates_of(@id)")]
    [InlineData("IF @id = 1 " + Dirty, "dbo.crate")]
    public void A_row_read_uncommitted_keeps_types_lengths_and_not_null_and_no_check(string before, string read)
    {
        var doc = Infer($"{before} SELECT state, qty, size, MAX(qty) OVER () AS most FROM {read};");

        Assert.False(IsChecked(doc, "state") || IsChecked(doc, "qty") || IsChecked(doc, "most"));
        Assert.Equal(10, Facets(doc, "state")!.Length!.Value);
        Assert.False(Field(doc, "state").Nullable || Field(doc, "qty").Nullable);

        // A computed column is computed from the row as it is read.
        Assert.False(Field(doc, "size").Nullable);
        Assert.Equal(2, Facets(doc, "size")!.Values!.Items.Count);
    }

    [Theory]
    [InlineData("", "dbo.crate WITH (READCOMMITTED)")]
    [InlineData("", "dbo.crate WITH (READPAST)")]
    [InlineData(Dirty + " SET TRANSACTION ISOLATION LEVEL READ COMMITTED;", "dbo.crate")]

    // A scan by a hint may meet a row twice; each is judged all the same.
    [InlineData("", "dbo.crate WITH (INDEX (0))")]
    [InlineData("", "dbo.crates WITH (FORCESCAN)")]
    [InlineData("", "dbo.crates_by_call WITH (FORCESCAN)")]
    public void A_committed_read_keeps_its_checks(string before, string read)
    {
        var doc = Infer($"{before} SELECT state, qty FROM {read};");

        Assert.True(IsChecked(doc, "state") && IsChecked(doc, "qty"));
    }

    [Theory]
    [InlineData("", "dbo.tin", true, true)]
    [InlineData("", "dbo.tins", true, true)]
    [InlineData("", "dbo.tins_of(@id)", true, true)]
    [InlineData("", "dbo.tins WITH (FORCESCAN)", true, true)]
    [InlineData("", "dbo.tin WITH (NOLOCK)", false, true)]
    [InlineData("", "dbo.tins WITH (NOLOCK)", false, false)]
    [InlineData("", "dbo.tins_again WITH (NOLOCK)", false, false)]
    [InlineData(Dirty, "dbo.tin", false, false)]
    [InlineData(Dirty, "dbo.tins", false, false)]
    [InlineData(Dirty, "dbo.tins_of(@id)", false, false)]
    public void A_computed_column_is_read_as_its_table_is(string before, string read, bool isChecked, bool isHeld)
    {
        // Computed from the row as it is read, so its bound is the column's it is computed from. A function it calls reads at the
        // statement's level, which no hint changes (observed: A_read_of_uncommitted_data_sees_a_row_its_check_is_about_to_refuse); one on a view drops its claims all the same, as any function's there.
        var doc = Infer($"{before} SELECT many, held FROM {read};");

        Assert.Equal(isChecked, IsChecked(doc, "many"));
        var held = doc.Types.Values.SelectMany(t => t.Fields).Single(f => f.Name == "qty");
        Assert.Equal(isHeld, ((IrScalar)held.Type).Facets?.Max?.From.Kind == IrFactSourceKind.Check);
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

    [Theory]
    [InlineData("dbo.crate_first", "", false)]
    [InlineData("dbo.crate_first", "FOR SYSTEM_TIME AS OF @at", false)]
    [InlineData("dbo.crate_first", "FOR SYSTEM_TIME ALL", true)]
    [InlineData("dbo.crate_first_again", "FOR SYSTEM_TIME AS OF @at", false)]
    [InlineData("dbo.crate_first_again", "FOR SYSTEM_TIME ALL", true)]

    // It doesn't reach a function, whose lookup reads the rows of now.
    [InlineData("dbo.crate_called", "FOR SYSTEM_TIME ALL", false)]
    [InlineData("dbo.crate_called", "FOR SYSTEM_TIME ALL AS c WITH (NOLOCK)", false)]
    public void A_lookup_in_a_views_own_query_is_warned_of_where_the_view_is_read_with_every_version(string view, string how, bool warned)
    {
        var run = InferProcedure.Inferred("dbo.p", [("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p @at datetime2 AS SELECT held FROM {view} {how};")]);
        _ = run.Expected();

        Assert.Equal(warned, run.Diagnostics.Any(d => d.Code.ToString() == "HAR2111"));
    }

    /// <summary>A hint on a CTE's name reaches each table under it (observed: Nolock_on_a_cte_s_name_reads_what_is_not_committed_in_its_columns).</summary>
    [Theory]
    [InlineData("dbo.crate", "", true)]
    [InlineData("dbo.crate", "WITH (FORCESCAN)", true)]
    [InlineData("dbo.crate", "WITH (NOLOCK)", false)]
    [InlineData("dbo.crates", "WITH (NOLOCK)", false)]
    [InlineData("dbo.crates_by_call", "WITH (NOLOCK)", false)]
    [InlineData("dbo.crate FOR SYSTEM_TIME AS OF @at", "", false)]
    public void A_cte_is_read_as_its_name_is(string from, string hint, bool isChecked)
    {
        var direct = Infer($"WITH c AS (SELECT qty FROM {from}) SELECT qty FROM c {hint};");
        var nested = Infer($"WITH c AS (SELECT qty FROM {from}), d AS (SELECT qty FROM c) SELECT qty FROM d {hint};");

        Assert.Equal((isChecked, isChecked), (IsChecked(direct, "qty"), IsChecked(nested, "qty")));
    }

    [Fact]
    public void Only_the_source_read_uncommitted_loses_its_checks()
    {
        var doc = Infer("SELECT a.qty AS dirty, b.qty AS clean FROM dbo.crate AS a WITH (NOLOCK) JOIN dbo.crate AS b ON b.id = a.id;");

        Assert.Equal((false, true), (IsChecked(doc, "dirty"), IsChecked(doc, "clean")));
    }

    [Fact]
    public void An_uncommitted_read_reaches_a_scalar_function_and_a_scan_by_a_hint_does_not_take_its_checks()
    {
        static IrFactSourceKind Most(IrDocument doc) => doc.Types.Values.SelectMany(t => t.Fields).Where(f => f.Name == "qty").Select(f => ((IrScalar)f.Type).Facets!.Max!.From.Kind).Single();

        Assert.NotEqual(IrFactSourceKind.Check, Most(Infer($"{Dirty} SELECT held FROM dbo.crates_as_json;")));
        Assert.NotEqual(IrFactSourceKind.Check, Most(Infer("SELECT held FROM dbo.crates_as_json WITH (NOLOCK);")));
        Assert.Equal(IrFactSourceKind.Check, Most(Infer("SELECT held FROM dbo.crates_as_json WITH (FORCESCAN);")));
    }

    [Fact]
    public void A_callee_reads_at_its_callers_level()
    {
        static IrDocument Called(string before) => InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.look AS SELECT qty FROM dbo.crate;\nGO\nCREATE PROCEDURE dbo.p AS {before} EXEC dbo.look;"));

        Assert.True(IsChecked(Called(""), "qty"));
        Assert.False(IsChecked(Called(Dirty), "qty"));
    }

    [Theory]
    [InlineData("DECLARE @t TABLE (qty int NOT NULL CHECK (qty BETWEEN 1 AND 5)); INSERT @t VALUES (@id);", "@t", true)]
    [InlineData("CREATE TABLE #t (qty int NOT NULL CHECK (qty BETWEEN 1 AND 5)); INSERT #t VALUES (@id);", "#t", true)]
    [InlineData("CREATE TABLE #t (qty int NOT NULL CHECK (qty BETWEEN 1 AND 5)); INSERT #t VALUES (@id);", "#t WITH (NOLOCK)", true)]

    // What a dirty read stored is no more judged than what it read; the table variable's own check judged it since.
    [InlineData("SELECT qty INTO #t FROM dbo.crate;", "#t", false)]
    [InlineData("DECLARE @t TABLE (qty int NOT NULL); INSERT @t SELECT qty FROM dbo.crate;", "@t", false)]
    [InlineData("", "dbo.crates_kept()", true)]
    public void A_table_only_the_session_writes_keeps_its_own_checks(string before, string read, bool isChecked) =>
        Assert.Equal(isChecked, IsChecked(Infer($"{Dirty} {before} SELECT qty FROM {read};"), "qty"));

    [Fact]
    public void A_global_temporary_table_claims_nothing_since_any_session_may_write_it()
    {
        var doc = Infer("CREATE TABLE ##t (qty int NOT NULL CHECK (qty BETWEEN 1 AND 5)); INSERT ##t VALUES (@id); SELECT qty FROM ##t WITH (NOLOCK);");

        Assert.IsType<IrUnknownType>(Field(doc, "qty").Type);
    }

    [Fact]
    public void What_a_write_gives_back_follows_the_level_as_a_read_does()
    {
        var doc = Infer($"{Dirty} UPDATE c SET qty = @id OUTPUT inserted.qty, deleted.state, o.qty AS other FROM dbo.crate AS c JOIN dbo.crate AS o ON o.id = c.id;");

        // The server judges the rows a write changes whatever its level, so their checks would hold. No rule keeps them, which only claims less.
        Assert.Equal((false, false, false), (IsChecked(doc, "qty"), IsChecked(doc, "state"), IsChecked(doc, "other")));
    }
}
