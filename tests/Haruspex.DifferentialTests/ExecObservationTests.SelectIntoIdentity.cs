using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

// Which columns SELECT … INTO copies IDENTITY to, over AutoPlacement's forms and shapes, and what an insert without a column
// list then does: it skips an identity column, so one value fills the other column. ExecTests.SelectIntoIdentity.cs holds
// haruspex to the same lists. Observed on SQL Server 2025 RTM-CU10.
public partial class ExecObservationTests
{
    private static readonly string[] IdentitySetup =
    [
        $"CREATE TABLE dbo.t ({AutoPlacement.IdentityColumns}); INSERT INTO dbo.t (n, k) VALUES (3, 30), (NULL, 40);",
        "CREATE TABLE dbo.p (t_id int NULL, m int NULL); INSERT INTO dbo.p (t_id, m) VALUES (1, 7);",
        "CREATE VIEW dbo.v AS SELECT t.id, t.n, t.k FROM dbo.t AS t;",
        "CREATE PROCEDURE dbo.nine AS SELECT 9 AS k;",
    ];

    /// <summary>
    /// For each select list and FROM, made into <c>#x</c> in a database of its own: the columns <c>SELECT … INTO</c> made
    /// identity columns, comma-separated, then how many rows with <c>k</c> 9 an <c>INSERT … SELECT</c> and an
    /// <c>INSERT … EXEC</c> of the one value 9, without a column list, put in: 2 when both skip an identity column, 0 when both
    /// are refused (213) for a value too few. Each runs in dynamic SQL of its own, so <c>#x</c> is dropped after it, and each
    /// insert in another, so that the refusal is caught. Without <paramref name="inserts"/>, only the identity columns, for a
    /// select list without <c>k</c>.
    /// </summary>
    private async Task<IReadOnlyList<string>> Made(IEnumerable<(string With, string List, string From)> queries, bool inserts = true)
    {
        await server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var database = await server.ScratchAsync();
        foreach (var batch in IdentitySetup)
            await database.ExecuteAsync(batch, token);

        var made = new List<string>();
        await using var connection = await database.OpenAsync(token);
        foreach (var (with, list, from) in queries)
        {
            var identities = "(SELECT STRING_AGG(c.name, N',') WITHIN GROUP (ORDER BY c.column_id) FROM tempdb.sys.columns AS c "
                + "WHERE c.object_id = OBJECT_ID(N'tempdb..#x') AND c.is_identity = 1)";
            var inner = inserts
                ? $"""
                    DECLARE @p int = 1, @ps nvarchar(20) = N'a';
                    {with}SELECT {list} INTO #x {from};
                    BEGIN TRY EXEC (N'INSERT INTO #x SELECT 9;'); END TRY BEGIN CATCH END CATCH;
                    BEGIN TRY EXEC (N'INSERT INTO #x EXEC dbo.nine;'); END TRY BEGIN CATCH END CATCH;
                    SELECT CONCAT({identities}, N' ', (SELECT COUNT(*) FROM #x WHERE k = 9)) AS made;
                    """
                : $"{with}SELECT {list} INTO #x {from}; SELECT CONCAT({identities}, N'') AS made;";
#pragma warning disable CA2100 // The test's own batch.
            await using var command = new SqlCommand($"EXEC (N'{inner.Replace("'", "''", StringComparison.Ordinal)}');", connection);
#pragma warning restore CA2100
            made.Add(Convert.ToString(await command.ExecuteScalarAsync(token), CultureInfo.InvariantCulture) ?? "");
        }

        return made;
    }

    private async Task<IReadOnlyList<string>> MadeOverOneTable(IEnumerable<(string List, string Form)> forms) =>
        await Made(forms.Select(f => ("", $"{f.Form} AS a, t.k", "FROM dbo.t AS t" + (f.List == nameof(AutoPlacement.FlatGrouped) ? AutoPlacement.IdentityGroupBy : ""))));

    [Fact]
    public async Task Select_into_copies_identity_through_a_form_that_becomes_the_column_and_an_insert_without_a_column_list_skips_it()
    {
        // The forms AUTO places as the column, written over an identity column: each copies IDENTITY, so one value goes into k,
        // but a conversion to the column's own type, which for AUTO becomes the column only when it is nullable.
        var forms = AutoPlacement.FormsOverIdentity().Where(f => f.List == nameof(AutoPlacement.BecomesTheColumn)).ToList();
        var noCopy = AutoPlacement.BecomesTheColumnButCopiesNoIdentity.Select(AutoPlacement.OverIdentity).ToHashSet();
        Assert.NotEmpty(forms);
        Assert.All(noCopy, f => Assert.Contains(forms, g => g.Form == f));

        var made = await MadeOverOneTable(forms);

        Assert.Equal(forms.Select(f => $"{f.Form}: {(noCopy.Contains(f.Form) ? " 0" : "a 2")}"), forms.Select((f, i) => $"{f.Form}: {made[i]}"));
    }

    [Fact]
    public async Task Select_into_copies_identity_through_a_conversion_of_an_identity_column_that_may_be_null()
    {
        // Under an outer join or OUTER APPLY, t.id may be null, and a conversion to its own type becomes it, as AUTO nests it.
        var forms = AutoPlacement.BecomesTheColumnButCopiesNoIdentity.Select(AutoPlacement.OverIdentity).ToList();
        var queries = AutoPlacement.NullableIdentityShapes.SelectMany(from => forms.Select(f => (From: from, Form: f))).ToList();

        var made = await Made(queries.Select(q => ("", $"{q.Form} AS a, v.q AS k", q.From)));

        Assert.Equal(queries.Select(q => $"{q.Form} {q.From}: a 2"), queries.Select((q, i) => $"{q.Form} {q.From}: {made[i]}"));
    }

    [Fact]
    public async Task Select_into_copies_no_identity_through_a_form_auto_keeps_as_an_expression()
    {
        await server.RequireAsync();
        // Every kept form, every form AUTO places flat but haruspex does not keep, and forms that may become a column other
        // than the identity column: no IDENTITY, so an insert of one value is refused.
        var forms = AutoPlacement.FormsOverIdentity().Where(f => f.List != nameof(AutoPlacement.BecomesTheColumn))
            .Concat(AutoPlacement.OverOtherColumns.Select(f => (List: "other columns", Form: f))).Where(f => server.HasAllIn(f.Form)).ToList();
        Assert.Contains(forms, f => f.List == nameof(AutoPlacement.FlatGrouped));

        var made = await MadeOverOneTable(forms);

        Assert.Equal(forms.Select(f => $"{f.Form}:  0"), forms.Select((f, i) => $"{f.Form}: {made[i]}"));
    }

    [Fact]
    public async Task Select_into_copies_identity_through_a_unary_plus_parentheses_and_identity_and_makes_one_of_the_identity_function()
    {
        string[] lists = ["t.id AS a, t.k", "(t.id) AS a, t.k", "+t.id AS a, t.k", "+(t.id) AS a, t.k", "(+t.id) AS a, t.k", "$IDENTITY AS a, t.k",
            "(t.$IDENTITY) AS a, t.k", "+$IDENTITY AS a, t.k", "IDENTITY(int, 1, 1) AS a, t.k"];

        var made = await Made(lists.Select(l => ("", l, "FROM dbo.t AS t")));

        Assert.All(made, m => Assert.Equal("a 2", m));
        // Over a join too, IDENTITY() makes an identity column.
        Assert.Equal(["a 2"], await Made([("", "IDENTITY(int, 1, 1) AS a, t.k", "FROM dbo.t AS t JOIN dbo.p AS p ON p.t_id = t.id")]));
    }

    [Fact]
    public async Task Select_into_copies_identity_from_one_table_and_not_through_a_join()
    {
        // A derived table, a CTE, a view, CROSS APPLY and a cross join of one row copy it too, which haruspex doesn't claim.
        var shapes = AutoPlacement.IdentityShapes;

        var made = await Made(shapes.Select(s => (s.Name == "cte" ? AutoPlacement.IdentityCte : "", "t.id AS a, t.k", s.From)));

        Assert.Equal(shapes.Select(s => $"{s.Name}: {(s.Copies ? "a 2" : " 0")}"), shapes.Select((s, i) => $"{s.Name}: {made[i]}"));
    }

    [Fact]
    public async Task Select_into_copies_identity_listed_twice_to_neither_unless_the_second_stays_an_expression()
    {
        var lists = AutoPlacement.ListedTwice;

        var made = await Made(lists.Select(l => ("", l.List, "FROM dbo.t AS t")), inserts: false);

        Assert.Equal(lists.Select(l => $"{l.List}: {l.Identities}"), lists.Select((l, i) => $"{l.List}: {made[i]}"));
    }

    [Fact]
    public async Task The_identity_function_beside_another_identity_column_is_refused()
    {
        // Refused when the procedure is created, where the table exists, and when it runs: no table is made.
        await server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var database = await server.ScratchAsync();
        foreach (var batch in IdentitySetup)
            await database.ExecuteAsync(batch, token);
        await using var connection = await database.OpenAsync(token);

        var refused = new List<string>();
        foreach (var (list, _) in AutoPlacement.IdentityBeside)
        {
#pragma warning disable CA2100 // The test's own batch.
            await using var command = new SqlCommand($"EXEC (N'SELECT {list.Replace("'", "''", StringComparison.Ordinal)} INTO #x FROM dbo.t AS t;');", connection);
#pragma warning restore CA2100
            try
            {
                await command.ExecuteNonQueryAsync(token);
                refused.Add($"{list}: 0");
            }
            catch (SqlException error)
            {
                refused.Add($"{list}: {error.Number.ToString(CultureInfo.InvariantCulture)}");
            }
        }

        Assert.Equal(AutoPlacement.IdentityBeside.Select(b => $"{b.List}: {b.Refused.ToString(CultureInfo.InvariantCulture)}"), refused);
    }

    [Fact]
    public async Task An_insert_without_a_column_list_skips_an_identity_and_a_computed_column()
    {
        // INSERT's VALUES, SELECT and DEFAULT VALUES and MERGE's INSERT, into a declared identity column and one SELECT … INTO
        // copied. Under IDENTITY_INSERT ON an insert without a column list fails, one value short (545) or not (8101).
        await server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var database = await server.ScratchAsync();
        foreach (var batch in IdentitySetup)
            await database.ExecuteAsync(batch, token);
        const string Merged = "MERGE #x AS x USING (SELECT 7 AS n) AS s ON x.n = s.n WHEN NOT MATCHED THEN INSERT VALUES (s.n);";
        string[] calls =
        [
            $"CREATE TABLE #x (id int IDENTITY(1, 1) NOT NULL, n int NULL, c AS n + 1); INSERT INTO #x SELECT 5; INSERT INTO #x VALUES (6); INSERT INTO #x DEFAULT VALUES; {Merged} SELECT x.id, x.n, x.c FROM #x AS x ORDER BY x.id;",
            $"DECLARE @v int = 1; SELECT +t.id AS id, @v AS n INTO #x FROM dbo.t AS t; INSERT INTO #x SELECT NULL; INSERT INTO #x VALUES (6); {Merged} SELECT x.id, x.n FROM #x AS x ORDER BY x.id;",
            "CREATE TABLE #x (id int IDENTITY(1, 1) NOT NULL, n int NULL); SET IDENTITY_INSERT #x ON; INSERT INTO #x SELECT 6;",
            "CREATE TABLE #x (id int IDENTITY(1, 1) NOT NULL, n int NULL); SET IDENTITY_INSERT #x ON; INSERT INTO #x VALUES (10, 6);",
            "CREATE TABLE #x (id int IDENTITY(1, 1) NOT NULL, n int NULL); SET IDENTITY_INSERT #x ON; INSERT INTO #x (id, n) VALUES (10, 6); SET IDENTITY_INSERT #x OFF; INSERT INTO #x VALUES (7); SELECT x.id, x.n FROM #x AS x ORDER BY x.id;",
        ];

        var outcomes = new List<string>();
        foreach (var call in calls)
        {
            await using var connection = await database.OpenAsync(token);
#pragma warning disable CA2100 // The test's own batch.
            await using var command = new SqlCommand(call, connection);
#pragma warning restore CA2100
            outcomes.Add((await ObservedCall.Read(command, errorsAsMessages: false, token)).ToString());
        }

        Assert.Equal(
            ["id,n,c: 1,5,6;2,6,7;3,null,null;4,7,8", "id,n: 1,1;2,1;3,null;4,6;5,7", " ! 545", " ! 8101", "id,n: 10,6;11,7"],
            outcomes);
    }

    [Fact]
    public async Task An_insert_without_a_column_list_fills_the_columns_after_a_copied_identity_by_position()
    {
        // Two values for a table of three int columns: the server skips id, made through a unary plus, so the NULLs go into
        // j and k, which an insert taking id for a column would refuse (213). A column made from a variable may be null.
        await server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var database = await server.ScratchAsync();
        foreach (var batch in IdentitySetup.Append("CREATE PROCEDURE dbo.two AS SELECT CAST(NULL AS int) AS j, CAST(NULL AS int) AS k;"))
            await database.ExecuteAsync(batch, token);
        await using var connection = await database.OpenAsync(token);
#pragma warning disable CA2100 // The test's own batch.
        await using var command = new SqlCommand("""
            DECLARE @v int = 1;
            SELECT +t.id AS id, @v AS j, @v AS k INTO #x FROM dbo.t AS t;
            INSERT INTO #x EXEC dbo.two;
            INSERT INTO #x SELECT NULL, NULL;
            SELECT x.id, x.j, x.k FROM #x AS x ORDER BY x.id;
            """, connection);
#pragma warning restore CA2100

        Assert.Equal("id,j,k: 1,1,1;2,1,1;3,null,null;4,null,null", (await ObservedCall.Read(command, errorsAsMessages: false, token)).ToString());
    }
}
