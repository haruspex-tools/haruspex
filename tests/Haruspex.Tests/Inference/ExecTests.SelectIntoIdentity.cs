using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

// Which columns of a table SELECT … INTO made haruspex takes for identity columns, which INSERT … EXEC without a column list
// skips: the lists ExecObservationTests.SelectIntoIdentity.cs observes on the server (AutoPlacement's, in tests/Shared).
public partial class ExecTests
{
    private const string IdentityTables = $"""
        CREATE TABLE dbo.t ({AutoPlacement.IdentityColumns});
        GO
        CREATE TABLE dbo.p (t_id int NULL, m int NULL);
        GO
        CREATE VIEW dbo.v AS SELECT t.id, t.n, t.k FROM dbo.t AS t;
        GO
        CREATE PROCEDURE dbo.q AS SELECT CAST(NULL AS int) AS k;
        GO
        CREATE PROCEDURE dbo.two AS SELECT CAST(NULL AS int) AS j, CAST(NULL AS int) AS k;
        """;

    /// <summary>
    /// <c>dbo.p</c>: <paramref name="list"/> made into <c>#x</c>, then the callee's one null inserted without a column list, and
    /// <c>#x</c> read. <c>k</c> is made from <c>@p</c>, so the column may be null though its values aren't. When <c>a</c> is an
    /// identity column the null goes into <c>k</c>; when it isn't, the insert is refused (213), so <c>k</c> stays never null.
    /// </summary>
    private static IrDocument MadeAndInserted(string list, string from = "FROM dbo.t AS t", string with = "", string callee = "dbo.q", string read = "x.k") =>
        InferProcedure.Infer("*.*", ("tables.sql", IdentityTables), ("p.sql", $"""
            CREATE PROCEDURE dbo.p AS
            {AutoPlacement.Parameters}
            {with}SELECT {list} INTO #x {from};
            INSERT INTO #x EXEC {callee};
            SELECT {read} FROM #x AS x;
            """));

    /// <summary>Whether the insert skipped no column: <c>k</c> is typed and never null, and <c>dbo.p</c> has no unknown.</summary>
    private static void AssertNoIdentity(IrDocument doc)
    {
        Assert.DoesNotContain(doc.Unknowns, u => u.Object == "dbo.p");
        Assert.False(Field(doc, "k").Nullable);
    }

    /// <summary>Whether the insert skipped <c>a</c>: <c>k</c> may be null, and <c>dbo.p</c> has no unknown.</summary>
    private static void AssertIdentity(IrDocument doc)
    {
        Assert.DoesNotContain(doc.Unknowns, u => u.Object == "dbo.p");
        Assert.True(Field(doc, "k").Nullable);
    }

    /// <summary>Whether haruspex says the column may be an identity column, so the insert's table is unknown.</summary>
    private static void AssertMayBeIdentity(IrDocument doc)
    {
        Assert.Contains(doc.Unknowns, u => u.Object == "dbo.p" && u.Reason == IrUnknownReason.UnsupportedStatement
            && u.Detail.Contains("may be an identity column", StringComparison.Ordinal));
        Assert.True(ClaimsNothingNonNull(Field(doc, "k")));
    }

    public static TheoryData<string, string> KeptOverIdentity =>
        [.. AutoPlacement.FormsOverIdentity().Where(f => f.List is nameof(AutoPlacement.Flat) or nameof(AutoPlacement.FlatGrouped))];

    public static TheoryData<string> NotKeptOverIdentity =>
        [.. AutoPlacement.FormsOverIdentity().Where(f => f.List is nameof(AutoPlacement.BecomesTheColumn) or nameof(AutoPlacement.FlatButNotKept)).Select(f => f.Form)];

    [Theory]
    [MemberData(nameof(KeptOverIdentity))]
    public void A_form_auto_keeps_as_an_expression_is_no_identity_column_after_select_into(string list, string form) =>
        // Observed: Select_into_copies_no_identity_through_a_form_auto_keeps_as_an_expression. Typer.NeverBecomesAColumn.
        AssertNoIdentity(MadeAndInserted($"{form} AS a, @p AS k", "FROM dbo.t AS t" + (list == nameof(AutoPlacement.FlatGrouped) ? AutoPlacement.IdentityGroupBy : "")));

    [Theory]
    [MemberData(nameof(NotKeptOverIdentity))]
    public void A_form_that_may_become_an_identity_column_may_be_one_after_select_into(string form) =>
        // Observed: Select_into_copies_identity_through_a_form_that_becomes_the_column_and_an_insert_without_a_column_list_skips_it.
        // A conversion to the column's own type copies none from this NOT NULL column, but haruspex doesn't keep it, so claims less.
        AssertMayBeIdentity(MadeAndInserted($"{form} AS a, @p AS k"));

    [Theory]
    [InlineData("t.id AS a, @p AS k")]
    [InlineData("(t.id) AS a, @p AS k")]
    [InlineData("+t.id AS a, @p AS k")]
    [InlineData("+(t.id) AS a, @p AS k")]
    [InlineData("(+t.id) AS a, @p AS k")]
    [InlineData("IDENTITY(int, 1, 1) AS a, @p AS k")]
    public void An_identity_column_read_through_a_unary_plus_or_parentheses_or_made_by_identity_is_one(string list) =>
        // Observed: Select_into_copies_identity_through_a_unary_plus_parentheses_and_identity_and_makes_one_of_the_identity_function.
        AssertIdentity(MadeAndInserted(list));

    [Theory]
    [InlineData("$IDENTITY AS a, @p AS k")]
    [InlineData("(t.$IDENTITY) AS a, @p AS k")]
    [InlineData("+$IDENTITY AS a, @p AS k")]
    public void Identity_read_by_its_pseudo_column_may_be_an_identity_column(string list) =>
        // The server copies it (the same observation), but binding doesn't resolve $IDENTITY to its column, so it is not claimed.
        AssertMayBeIdentity(MadeAndInserted(list));

    [Fact]
    public void The_identity_function_makes_an_identity_column_over_a_join() =>
        AssertIdentity(MadeAndInserted("IDENTITY(int, 1, 1) AS a, @p AS k", "FROM dbo.t AS t JOIN dbo.p AS p ON p.t_id = t.id"));

    public static TheoryData<string> IdentityBeside => [.. AutoPlacement.IdentityBeside.Where(b => b.Refused != 0 || b.List.Contains("CAST", StringComparison.Ordinal)).Select(b => b.List)];

    [Theory]
    [MemberData(nameof(IdentityBeside))]
    public void The_identity_function_beside_a_column_that_may_be_an_identity_column_makes_no_table(string list)
    {
        // Observed: The_identity_function_beside_another_identity_column_is_refused. CAST(t.id AS int) is accepted there, but it
        // may be an identity column here, so claims less.
        var doc = InferProcedure.Infer("*.*", ("tables.sql", IdentityTables), ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT {list}, t.k INTO #x FROM dbo.t AS t; SELECT x.k FROM #x AS x;"));

        Assert.Contains(doc.Unknowns, u => u.Object == "dbo.p" && u.Detail.Contains("8108", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("t.id", IrUnknownReason.Refused)]
    [InlineData("+t.id AS b", IrUnknownReason.Refused)]
    [InlineData("CAST(t.id AS int) AS b", IrUnknownReason.UnsupportedStatement)]
    public void The_identity_function_is_said_to_be_refused_only_beside_a_column_that_surely_is_one(string beside, IrUnknownReason reason)
    {
        // The server takes the cast, so the way out there is to declare the results, not to change the SQL.
        var doc = InferProcedure.Infer("*.*", ("tables.sql", IdentityTables), ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT IDENTITY(int, 1, 1) AS a, {beside}, t.k INTO #x FROM dbo.t AS t; SELECT x.k FROM #x AS x;"));

        Assert.Equal(reason, Assert.Single(doc.Unknowns, u => u.Object == "dbo.p" && u.Detail.Contains("8108", StringComparison.Ordinal)).Reason);
    }

    [Fact]
    public void The_identity_function_beside_an_expression_that_stays_one_makes_a_table() =>
        // Observed: The_identity_function_beside_another_identity_column_is_refused (t.id + 0 is accepted).
        AssertIdentity(MadeAndInserted("IDENTITY(int, 1, 1) AS a, t.id + 0 AS b, @p AS k", callee: "dbo.two"));

    public static TheoryData<string> OverOtherColumns => [.. AutoPlacement.OverOtherColumns];

    [Theory]
    [MemberData(nameof(OverOtherColumns))]
    public void A_form_that_reads_no_identity_column_is_none(string form) =>
        // Observed: Select_into_copies_no_identity_through_a_form_auto_keeps_as_an_expression. It can become only a column it reads.
        AssertNoIdentity(MadeAndInserted($"{form} AS a, @p AS k"));

    public static TheoryData<string> OneTableShapes => [.. AutoPlacement.IdentityShapes.Where(s => s.OneTable).Select(s => s.Name)];

    public static TheoryData<string> OtherShapes => [.. AutoPlacement.IdentityShapes.Where(s => !s.OneTable).Select(s => s.Name)];

    private static IrDocument OverShape(string name)
    {
        var (_, from, _, _) = Assert.Single(AutoPlacement.IdentityShapes, s => s.Name == name);
        return MadeAndInserted("t.id AS a, @p AS k", from, name == "cte" ? AutoPlacement.IdentityCte : "");
    }

    [Theory]
    [MemberData(nameof(OneTableShapes))]
    public void An_identity_column_of_the_one_table_in_from_is_one_after_select_into(string shape) =>
        // Observed: Select_into_copies_identity_from_one_table_and_not_through_a_join.
        AssertIdentity(OverShape(shape));

    [Theory]
    [MemberData(nameof(OtherShapes))]
    public void An_identity_column_read_through_a_join_or_any_other_source_may_be_one(string shape) =>
        // Through a join to another table the server copies none, through a derived table, a CTE or a view it copies it: neither
        // is claimed.
        AssertMayBeIdentity(OverShape(shape));

    public static TheoryData<string, bool> ListedTwice => [.. AutoPlacement.ListedTwice.Select(l => (l.List, l.Claimed))];

    [Theory]
    [MemberData(nameof(ListedTwice))]
    public void An_identity_column_listed_twice_is_claimed_only_where_no_other_column_may_become_it(string list, bool claimed)
    {
        // Observed: Select_into_copies_identity_listed_twice_to_neither_unless_the_second_stays_an_expression.
        var doc = MadeAndInserted(list + ", @p AS kk", read: "x.kk");

        Assert.Equal(claimed, !doc.Unknowns.Any(u => u.Object == "dbo.p"));
    }

    [Fact]
    public void An_insert_without_a_column_list_fills_the_columns_after_an_identity_made_through_a_unary_plus()
    {
        // Observed: An_insert_without_a_column_list_fills_the_columns_after_a_copied_identity_by_position. Two NULLs for three
        // columns go into j and k. Taking id for a column, haruspex would drop the callee's two as refused and leave j and k never null.
        var doc = MadeAndInserted("+t.id AS id, @p AS j, @p AS k", callee: "dbo.two", read: "x.id, x.j, x.k");

        Assert.DoesNotContain(doc.Unknowns, u => u.Object == "dbo.p");
        Assert.False(Field(doc, "id").Nullable);
        Assert.True(Field(doc, "j").Nullable);
        Assert.True(Field(doc, "k").Nullable);
    }

    // ---- INSERT and MERGE without a column list ----------------------------------------------------------------------

    private static IrDocument Inserted(string list, string insert) => InferProcedure.Infer("*.*", ("tables.sql", IdentityTables), ("p.sql", $"""
        CREATE PROCEDURE dbo.p AS
        {AutoPlacement.Parameters}
        SELECT {list} INTO #x FROM dbo.t AS t;
        {insert}
        SELECT x.k FROM #x AS x;
        """));

    public static TheoryData<string> InsertsOfOneNull =>
    [
        "INSERT INTO #x SELECT t.n FROM dbo.t AS t;",
        "INSERT INTO #x VALUES (NULL);",
        "MERGE #x AS x USING (SELECT CAST(NULL AS int) AS n) AS s ON x.k = s.n WHEN NOT MATCHED THEN INSERT VALUES (s.n);",
    ];

    [Theory]
    [MemberData(nameof(InsertsOfOneNull))]
    public void An_insert_without_a_column_list_skips_an_identity_column(string insert)
    {
        // Observed: An_insert_without_a_column_list_skips_an_identity_and_a_computed_column. The one null goes into k.
        var doc = Inserted("+t.id AS a, @p AS k", insert);

        Assert.DoesNotContain(doc.Unknowns, u => u.Object == "dbo.p");
        Assert.True(Field(doc, "k").Nullable);
    }

    [Theory]
    [MemberData(nameof(InsertsOfOneNull))]
    public void An_insert_without_a_column_list_into_a_table_whose_column_may_be_an_identity_column_is_unknown(string insert) =>
        AssertMayBeIdentity(Inserted("IIF(1=1, t.id, 0) AS a, @p AS k", insert));

    [Fact]
    public void An_insert_without_a_column_list_skips_a_declared_identity_and_a_computed_column()
    {
        var doc = InferProcedure.Infer("*.*", ("tables.sql", IdentityTables), ("p.sql", """
            CREATE PROCEDURE dbo.p AS
            CREATE TABLE #x (id int IDENTITY(1, 1) NOT NULL, k int NULL, c AS k + 1);
            INSERT INTO #x SELECT t.k FROM dbo.t AS t;
            SELECT x.id, x.k FROM #x AS x;
            """));

        Assert.DoesNotContain(doc.Unknowns, u => u.Object == "dbo.p");
        Assert.False(Field(doc, "id").Nullable);
    }

    [Fact]
    public void An_insert_one_column_short_of_a_table_made_with_a_copied_identity_column_is_typed()
    {
        // An insert one column short of a table SELECT … INTO made with an identity column through a unary plus.
        var doc = Inserted("+t.id AS id, @p AS k", "INSERT INTO #x SELECT t.k FROM dbo.t AS t;");

        Assert.DoesNotContain(doc.Unknowns, u => u.Object == "dbo.p");
        Assert.False(Field(doc, "k").Nullable);
    }
}
