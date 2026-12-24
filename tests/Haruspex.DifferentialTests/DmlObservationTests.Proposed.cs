using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

// OUTPUT … INTO where an INSTEAD OF trigger runs in place of the write: inserted holds the row the statement proposed, before the
// table checked or completed it (docs/decisions/0246-inserted-under-an-instead-of-trigger-is-the-row-proposed.md).
public partial class DmlObservationTests
{
    private const string Crate = """
        CREATE TABLE dbo.obs_crate (
            id int IDENTITY(1, 1) NOT NULL PRIMARY KEY CHECK (id > 0),
            code varchar(3) COLLATE Latin1_General_BIN2 NOT NULL CHECK (code IN ('A', 'B')),
            qty int NOT NULL CHECK (qty BETWEEN 1 AND 10),
            label nvarchar(20) NOT NULL CHECK (label <> N''),
            twice AS (qty * 2) PERSISTED NOT NULL,
            kind AS (code),
            rv rowversion NOT NULL,
            stamp char(3) NOT NULL DEFAULT 'ab');
        """;

    private const string Crates = "INSERT dbo.obs_crate (code, qty, label) VALUES ('A', 1, N'one'), ('B', 2, N'two');";

    private static string Held(string events) => $"CREATE TRIGGER dbo.obs_crate_held ON dbo.obs_crate INSTEAD OF {events} AS SET NOCOUNT ON;";

    private const string Taken = "DECLARE @t table (id int, code varchar(3), qty int, label nvarchar(20), twice int, kind varchar(3), rv varchar(4), stamp varchar(3));";

    private const string Inserted = "inserted.id, inserted.code, inserted.qty, inserted.label, inserted.twice, inserted.kind, IIF(inserted.rv IS NULL, NULL, 'some'), inserted.stamp";

    private const string Read = "SELECT id, code, qty, label, twice, kind, rv, stamp FROM @t ORDER BY id, qty;";

    [Theory]
    // An INSERT's row: an identity of 0, no rowversion, the default given, and NULL or a value the CHECKs refuse as the statement gave it.
    [InlineData("INSERT", $"INSERT dbo.obs_crate (code, qty, label) OUTPUT {Inserted} INTO @t VALUES ('Z', 99, N''), (NULL, NULL, NULL);", "0,null,null,null,null,null,null,ab ;0,Z,99,,198,Z,null,ab ")]
    [InlineData("INSERT", $"WITH c AS (SELECT * FROM dbo.obs_crate) INSERT c (code, qty, label) OUTPUT {Inserted} INTO @t VALUES (NULL, 99, NULL);", "0,null,99,null,198,null,null,ab ")]
    // An UPDATE's: what it sets, what is computed from that, and the rest as stored.
    [InlineData("UPDATE", $"UPDATE dbo.obs_crate SET qty = 99, code = NULL OUTPUT {Inserted} INTO @t WHERE id = 1;", "1,null,99,one,198,null,some,ab ")]
    [InlineData("UPDATE", $"UPDATE dbo.obs_crate SET qty += NULL OUTPUT {Inserted} INTO @t WHERE id = 2;", "2,B,null,two,null,B,some,ab ")]
    // A MERGE's: each action's as its statement's.
    [InlineData("INSERT, UPDATE", $"MERGE dbo.obs_crate AS t USING (VALUES (1), (9)) AS s (id) ON t.id = s.id WHEN MATCHED THEN UPDATE SET label = N'' WHEN NOT MATCHED THEN INSERT (code) VALUES (NULL) OUTPUT {Inserted} INTO @t;", "0,null,null,null,null,null,null,ab ;1,A,1,,2,A,some,ab ")]
    public async Task Output_into_gives_the_row_proposed_under_an_instead_of_trigger(string events, string write, string rows) =>
        Assert.Equal($"id,code,qty,label,twice,kind,rv,stamp: {rows}", (await Run([Crate, Crates, Held(events)], $"{Taken} {write} {Read}")).ToString());

    [Fact]
    public async Task A_computed_isnull_of_a_column_never_null_is_null_in_the_row_proposed_where_that_column_is() =>
        // ISNULL's first argument is a column declared NOT NULL, so its second is never taken, though the row proposed holds NULL there.
        Assert.Equal(
            "a,sure: null,null;7,7",
            (await Run(
                ["CREATE TABLE dbo.obs_sure (a int NOT NULL, sure AS (ISNULL(a, 0)));", "CREATE TRIGGER dbo.obs_sure_held ON dbo.obs_sure INSTEAD OF INSERT AS SET NOCOUNT ON;"],
                "DECLARE @t table (a int, sure int); INSERT dbo.obs_sure (a) OUTPUT inserted.a, inserted.sure INTO @t VALUES (NULL), (7); SELECT a, sure FROM @t ORDER BY a;")).ToString());

    [Theory]
    // The server goes by the declaration, a NOT NULL, and drops the ISNULL, through another ISNULL and a CASE it decides too.
    [InlineData("ISNULL(inserted.a, -1)", null)]
    [InlineData("ISNULL(ISNULL(inserted.a, NULL), -1)", null)]
    [InlineData("ISNULL(NULL, ISNULL(inserted.a, -1))", null)]
    [InlineData("ISNULL(CASE WHEN 1 = 1 THEN inserted.a END, -1)", null)]
    [InlineData("LEN(ISNULL(inserted.b, 'zz'))", null)]
    // From level 160, as this database's is, a COALESCE takes such an ISNULL as never NULL in its test, and then gives NULL.
    [InlineData("COALESCE(ISNULL(inserted.a, -1), -2)", null)]
    [InlineData("COALESCE(ISNULL(inserted.a, -1) + 0, -2)", null)]
    [InlineData("COALESCE(LEN(ISNULL(inserted.b, 'zz')), -2)", null)]
    // An ISNULL over an expression is kept, and COALESCE and CASE of the column itself are read as written.
    [InlineData("ISNULL(inserted.a + 1, -1)", "-1")]
    [InlineData("COALESCE(inserted.a, -1)", "-1")]
    [InlineData("CASE WHEN inserted.a IS NULL THEN -1 ELSE 0 END", "-1")]
    public async Task Isnull_over_a_column_never_null_is_null_in_the_row_proposed_where_that_column_is(string expression, string? value)
    {
        string[] setup =
        [
            "CREATE TABLE dbo.obs_sure (a int NOT NULL, b varchar(3) NOT NULL);",
            "INSERT dbo.obs_sure VALUES (1, 'x');",
            "CREATE TRIGGER dbo.obs_sure_held ON dbo.obs_sure INSTEAD OF INSERT, UPDATE AS SET NOCOUNT ON;",
        ];
        foreach (var write in (string[])["INSERT dbo.obs_sure (a, b) OUTPUT {0} INTO @t VALUES (NULL, NULL);", "UPDATE dbo.obs_sure SET a = NULL, b = NULL OUTPUT {0} INTO @t;"])
        {
            Assert.Equal(
                $"v: {value ?? "null"}",
                (await Run(setup, $"DECLARE @t table (v int); {write.Replace("{0}", expression, StringComparison.Ordinal)} SELECT v FROM @t;")).ToString());
        }
    }

    [Fact]
    public async Task An_update_that_sets_the_rowguid_column_by_its_pseudo_name_proposes_what_it_sets() =>
        Assert.Equal(
            "v: null",
            (await Run(
                [
                    "CREATE TABLE dbo.obs_badge (tag uniqueidentifier ROWGUIDCOL NOT NULL);",
                    "INSERT dbo.obs_badge VALUES (NEWID());",
                    "CREATE TRIGGER dbo.obs_badge_held ON dbo.obs_badge INSTEAD OF UPDATE AS SET NOCOUNT ON;",
                ],
                "DECLARE @t table (v uniqueidentifier); UPDATE dbo.obs_badge SET $ROWGUID = NULL OUTPUT inserted.tag INTO @t; SELECT v FROM @t;")).ToString());

    [Theory]
    // deleted is the stored row; and with the trigger disabled the table checks the row (515) and inserted is the row stored.
    [InlineData("UPDATE dbo.obs_crate SET qty = 99 OUTPUT deleted.qty INTO @v WHERE id = 1;", "", "v: 1", 0)]
    [InlineData("DELETE dbo.obs_crate OUTPUT deleted.qty INTO @v WHERE id = 2;", "", "v: 2", 0)]
    [InlineData("INSERT dbo.obs_crate (code, qty, label) OUTPUT inserted.id INTO @v VALUES ('A', 1, N'x');", "DISABLE TRIGGER dbo.obs_crate_held ON dbo.obs_crate;", "v: 3", 0)]
    [InlineData("INSERT dbo.obs_crate (code, qty, label) OUTPUT inserted.id INTO @v VALUES (NULL, 1, N'x');", "DISABLE TRIGGER dbo.obs_crate_held ON dbo.obs_crate;", null, 515)]
    [InlineData("INSERT dbo.obs_crate (code, qty, label) OUTPUT inserted.id VALUES ('A', 1, N'x');", "", null, 334)]
    public async Task An_instead_of_trigger_leaves_deleted_as_stored_and_changes_nothing_when_disabled(string write, string then, string? rows, int error)
    {
        var outcome = await Run([Crate, Crates, Held("INSERT, UPDATE, DELETE"), then.Length == 0 ? "SELECT 1 AS n;" : then], $"DECLARE @v table (v int); {write} SELECT v FROM @v;");

        if (rows is null)
            Assert.Equal(error, outcome.Error);
        else
            Assert.Equal(rows, outcome.ToString());
    }

    /// <summary>Procedures that return what OUTPUT … INTO took, each checked against what haruspex says of it.</summary>
    private static readonly (string Name, string Body)[] Takes =
    [
        ("obs_insert", "INSERT dbo.obs_crate (code, qty, label) OUTPUT inserted.* INTO #seen VALUES ('Z', 99, N''), (NULL, NULL, NULL);"),
        ("obs_update", "UPDATE dbo.obs_crate SET qty = 99, code = NULL OUTPUT inserted.* INTO #seen WHERE id = 1;"),
        ("obs_unset", "UPDATE dbo.obs_crate SET label = N'' OUTPUT inserted.* INTO #seen;"),
        ("obs_through", "WITH c AS (SELECT * FROM dbo.obs_crate) UPDATE c SET qty += 98 OUTPUT inserted.* INTO #seen;"),
        ("obs_merge", "MERGE dbo.obs_crate AS t USING (VALUES (1), (9)) AS s (id) ON t.id = s.id WHEN MATCHED THEN UPDATE SET label = N'' WHEN NOT MATCHED THEN INSERT (code) VALUES (NULL) OUTPUT inserted.* INTO #seen;"),
    ];

    [Fact]
    public async Task What_haruspex_infers_of_a_row_an_instead_of_trigger_took_holds_for_what_it_returns()
    {
        const string seen = "CREATE TABLE #seen (id int NULL, code varchar(3) COLLATE Latin1_General_BIN2 NULL, qty int NULL, label nvarchar(20) NULL, twice int NULL, kind varchar(3) COLLATE Latin1_General_BIN2 NULL, rv binary(8) NULL, stamp char(3) NULL);";
        var cancel = TestContext.Current.CancellationToken;
        await server.RequireAsync();
        await using var session = await server.WriteAsync(cancel);
        var procedures = Takes.Select(t => (Name: $"dbo.{t.Name}", Sql: $"CREATE PROCEDURE dbo.{t.Name} AS {seen} {t.Body} SELECT s.id, s.code, s.qty, s.label, s.twice, s.kind, s.rv, s.stamp FROM #seen AS s;")).ToList();
        foreach (var batch in (string[])[Crate, Crates, Held("INSERT, UPDATE"), .. procedures.Select(p => p.Sql)])
        {
            await using var command = session.Command(batch);
            await command.ExecuteNonQueryAsync(cancel);
        }

        foreach (var (name, sql) in procedures)
        {
            var observed = await ProcedureRunner.RunAsync(session, new ProcedureRun(name, "none", name, new Dictionary<string, RunArgument>()));
            var ir = InferProcedure.Infer(name, ("crate.sql", Crate), ("trigger.sql", Held("INSERT, UPDATE")), ("p.sql", sql));

            Assert.Empty(ir.Unknowns);
            Assert.True(observed.Sum(r => r.Rows.Count) > 0, $"{name} returned no row, so checks nothing.");
            Assert.Empty(IrValidator.Validate(ir, name, observed).Violations);
        }

        // What an UPDATE doesn't set is still the stored row's, so its set is claimed and was checked above.
        var kept = InferProcedure.Infer("dbo.obs_unset", ("crate.sql", Crate), ("trigger.sql", Held("INSERT, UPDATE")), ("p.sql", procedures[2].Sql));
        var code = Assert.Single(Assert.Single(kept.Types.Values).Fields, f => f.Name == "code");
        Assert.NotNull(Assert.IsType<IrScalar>(code.Type).Facets?.Values);
    }
}
