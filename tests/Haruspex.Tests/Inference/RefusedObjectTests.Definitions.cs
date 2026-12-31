using System.Globalization;
using System.Text.RegularExpressions;

namespace Haruspex.Tests.Inference;

// A table, type or sequence SQL Server refuses for what its definition says is warned of, with the error the server gives first (observed:
// RefusedTableObservationTests and RefusedTypeObservationTests, over the same forms and faults).
public partial class RefusedObjectTests
{
    /// <summary>
    /// The errors of a table, type or sequence haruspex names. One it doesn't name is left unsaid, and what reads the table counts it as one that may not be there.
    /// </summary>
    private static readonly int[] Said =
    [
        8150, 8110, 8112, 8139, 8147, 8168, 8148, 2705, 2744, 2749, 2750, 2738, 447, 1911, 1909, 1919, 8111, 1769, 1754, 1701, 1944, 1770, 1773, 1776, 1778, 1753, 1757,
        131, 2717, 2724, 222, 15226, 13657, 42212, 11702, 11708, 11700, 11703, 11705, 11701,
        1752, 1755, 2753, 529, 206, 257, 402, 403, 457, 468, 536, 8133,
    ];

    /// <summary>The forms with an error haruspex names elsewhere, and says nothing of here for want of being sure.</summary>
    private static readonly string[] Unsaid =
    [
        // A length past its range comes before everything else, and only an alias type's is named.
        "CREATE TABLE dbo.t (a varchar(9000))",
        "CREATE TABLE dbo.t (a nvarchar(4001))",
        "CREATE TABLE dbo.t (a vector(1999))",
        "CREATE TYPE dbo.t AS TABLE (k varchar(9000))",
        "CREATE TABLE dbo.t (a int, b AS CAST(a AS varchar(9000)))",

        // A clause that isn't read.
        "CREATE TABLE dbo.t (a int SPARSE PRIMARY KEY)",
        "CREATE TABLE dbo.t (a int SPARSE UNIQUE)",
        "CREATE TABLE dbo.t (a int, INDEX i NONCLUSTERED COLUMNSTORE (b))",
        "CREATE SEQUENCE dbo.t START WITH 1.0",

        // An alias type of another, which may be one the project doesn't have.
        "CREATE TYPE dbo.t FROM sysname",
        "CREATE TYPE dbo.t FROM dbo.u",

        "CREATE TYPE dbo.t FROM vector(1999)",
        "CREATE TYPE dbo.t FROM decimal(70000)",

        // Expressions the checks don't look at.
        "CREATE TABLE dbo.t (a int DEFAULT NEWSEQUENTIALID())",
        "CREATE TABLE dbo.t (a varchar(9), b AS SUBSTRING(a, 1, ~1))",
    ];

    // Of an error whose number is another on 2022, 2025's, which is what the forms hold.
    [GeneratedRegex(@"\(error (?:[^,()]+ on SQL Server 2022, )?(\d+)(?: on 2025)?\)")]
    private static partial Regex ErrorNamed { get; }

    [Fact]
    public void A_table_or_type_the_server_refuses_is_warned_of_with_the_error_it_gives()
    {
        var wrong = new List<string>();
        foreach (var form in TableForms.All.Concat(TypeForms.All).Where(f => !f.IsUnread))
        {
            var named = Errors(string.Join("\nGO\n", [.. form.Before, form.Sql]), form.Table.TrimEnd('('));
            var refused = form.Refused?.ToString(CultureInfo.InvariantCulture);
            if (named.Any(n => n != refused) || named.Count == 0 == IsSaid(form))
                wrong.Add($"{form}: {(named.Count == 0 ? "nothing" : string.Join(", ", named))}, and the server {refused ?? "creates it"}");
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void Of_two_faults_of_a_table_the_one_the_server_reports_is_named()
    {
        var cases = TableFaults.All.Select(f => (Faults: new[] { f }, Reported: f)).Concat(TableFaults.Pairs.Select(p => (Faults: new[] { p.First, p.Second }, Reported: TableFaults.Reported(p.First, p.Second)))).ToList();
        var tables = cases.Select((c, i) => TableFaults.Table($"dbo.t{i}", i, c.Faults)).ToList();
        var warned = Refusals(InKind("procedure", "", "SELECT 1 AS one", "Latin1_General_100_CI_AS", 170, string.Join("\nGO\n", [.. TableFaults.Before, .. tables])).Outcome)
            .ToLookup(w => w.Message.Split(':')[0], w => ErrorNamed.Match(w.Message).Groups[1].Value);
        var wrong = new List<string>();
        for (var i = 0; i < cases.Count; i++)
        {
            var expected = cases[i].Reported is { IsUnsaid: false, Error: var error } ? error.ToString(CultureInfo.InvariantCulture) : "";
            var given = string.Join(", ", warned[string.Create(CultureInfo.InvariantCulture, $"dbo.t{i}")]);

            // Beside a fault that is left unsaid none is named, unless it is an expression's own.
            if (given != expected && !(cases[i].Faults.Any(f => f.IsUnsaid) && (given.Length == 0 || cases[i].Faults.Any(f => f.IsOfAnExpression && f.Error.ToString(CultureInfo.InvariantCulture) == given))))
                wrong.Add($"{tables[i]}: {(given.Length == 0 ? "nothing" : given)}, not {expected}");
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} of {cases.Count}\n{string.Join("\n", wrong)}");
    }

    [Fact]
    public void A_fault_of_a_table_variable_or_type_refuses_what_holds_it()
    {
        var wrong = new List<string>();
        foreach (var (error, sql) in TableFaults.All.Where(f => f is { IsOfAnyTable: true, IsUnsaid: false }).SelectMany(f => TableFaults.Held(f, "dbo.h")))
        {
            var named = string.Join(", ", Errors(sql, "dbo.h"));
            if (named != (error?.ToString(CultureInfo.InvariantCulture) ?? ""))
                wrong.Add($"{sql}: {named}, not {error}");
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Theory]
    // The other table may be given a key by the time the foreign key is made, whichever script or module does it.
    [InlineData("CREATE TABLE dbo.t (a int REFERENCES dbo.q (k));\nGO\nCREATE TABLE dbo.q (k int NOT NULL);\nGO\nALTER TABLE dbo.q ADD CONSTRAINT pk_q PRIMARY KEY (k);", null)]
    [InlineData("CREATE TABLE dbo.q (k int NOT NULL);\nGO\nCREATE TABLE dbo.t (a int REFERENCES dbo.q (k));\nGO\nCREATE UNIQUE INDEX uq ON q (k);", null)]
    [InlineData("CREATE TABLE dbo.q (k int NOT NULL);\nGO\nCREATE TABLE dbo.t (a int REFERENCES dbo.q (k));\nGO\nCREATE PROCEDURE dbo.o AS ALTER TABLE dbo.q ADD PRIMARY KEY (k);", null)]
    [InlineData("CREATE TABLE dbo.q (k int NOT NULL);\nGO\nCREATE TABLE dbo.t (a int REFERENCES dbo.q (k));\nGO\nCREATE INDEX ix ON dbo.q (k);", "1776")]
    [InlineData("CREATE TABLE dbo.q (k int NOT NULL);\nGO\nCREATE TABLE dbo.t (a int REFERENCES dbo.q);\nGO\nALTER TABLE dbo.q ADD CONSTRAINT pk_q PRIMARY KEY (k);", null)]
    // Its type is wrong whether or not the key is there.
    [InlineData("CREATE TABLE dbo.q (k int NOT NULL);\nGO\nCREATE TABLE dbo.t (a bigint REFERENCES dbo.q (k));\nGO\nALTER TABLE dbo.q ADD CONSTRAINT pk_q PRIMARY KEY (k);", "1778")]
    // Its own key can't be there: the table is made in one statement.
    [InlineData("CREATE TABLE dbo.t (k int NOT NULL, a int REFERENCES dbo.t (k));\nGO\nALTER TABLE dbo.t ADD CONSTRAINT pk_t PRIMARY KEY (k);", "1776")]
    // A key another statement disables may be the reason instead (1776).
    [InlineData("CREATE TABLE dbo.q (k int NOT NULL CONSTRAINT pk_q PRIMARY KEY);\nGO\nCREATE TABLE dbo.t (a bigint REFERENCES dbo.q (k));\nGO\nALTER INDEX pk_q ON dbo.q DISABLE;", null)]
    // A table that may not be there, or not as written.
    [InlineData("CREATE TABLE dbo.t (a bigint REFERENCES dbo.q (k));\nGO\nCREATE TABLE dbo.q (k int NOT NULL PRIMARY KEY);", null)]
    [InlineData("CREATE TABLE dbo.q (k int NOT NULL PRIMARY KEY);\nGO\nALTER TABLE dbo.q ALTER COLUMN k bigint NOT NULL;\nGO\nCREATE TABLE dbo.t (a bigint REFERENCES dbo.q (k));", null)]
    [InlineData("CREATE TABLE dbo.t (a int PRIMARY KEY, b int PRIMARY KEY);\nGO\nALTER TABLE dbo.t ADD c int;", null)]
    [InlineData("SET NOEXEC ON;\nGO\nCREATE TABLE dbo.t (a int PRIMARY KEY, b int PRIMARY KEY);\nGO\nSET NOEXEC OFF;", null)]
    [InlineData("CREATE TABLE dbo.t (a int, b dbo.gone, PRIMARY KEY (zz));", null)]
    [InlineData("CREATE TABLE dbo.t (a int, b int UNIQUE UNIQUE, c dbo.gone);", "8148")]
    // Names that differ in case are one or two by the collation, which isn't this one's.
    [InlineData("CREATE TABLE dbo.t (a int, UNIQUE (A, a));", "1909")]
    // Refused before that, for a name or a call that isn't read as it is written.
    [InlineData("CREATE TABLE dbo.t (a\U0001D49C int PRIMARY KEY, b int PRIMARY KEY);", null)]
    [InlineData("CREATE TABLE dbo.t (a int PRIMARY KEY, b int PRIMARY KEY, c AS [LEN](a));", null)]
    [InlineData("CREATE TABLE dbo.t (a int PRIMARY KEY, b int PRIMARY KEY, c varchar(9) COLLATE Nowhere_CI_AS);", null)]
    [InlineData("CREATE TABLE dbo.t (a int PRIMARY KEY, b int PRIMARY KEY DEFAULT (a));", null)]
    // The collation may take the two names for one, and then the server refuses the table for them.
    [InlineData("CREATE TABLE dbo.t (a int CONSTRAINT æ CHECK (a > 1), b int CONSTRAINT ae CHECK (b > 1), UNIQUE (zz));", null)]
    [InlineData("CREATE TABLE dbo.t (æ int, ae int, b xml UNIQUE);", null)]
    [InlineData("CREATE TABLE dbo.t (æ xml, UNIQUE (æ, ae));", null)]
    // A constraint's name something else has is refused first (2714), which isn't named.
    [InlineData("CREATE TABLE dbo.q (k int NOT NULL PRIMARY KEY);\nGO\nCREATE TABLE dbo.nm (a int);\nGO\nCREATE TABLE dbo.t (a bigint CONSTRAINT nm REFERENCES dbo.q (k));", null)]
    [InlineData("CREATE TABLE dbo.nm (a int);\nGO\nCREATE TABLE dbo.t (a char(1800) CONSTRAINT nm UNIQUE);", null)]
    // A sequence's number with a point is refused first (11708), which isn't named.
    [InlineData("CREATE SEQUENCE dbo.t INCREMENT BY 1.0 MINVALUE 5 MAXVALUE 5;", null)]
    // A foreign key that names a column twice is refused for that (8136), which isn't named.
    [InlineData("CREATE TABLE dbo.q (k int NOT NULL PRIMARY KEY);\nGO\nCREATE TABLE dbo.t (a int, FOREIGN KEY (a, a) REFERENCES dbo.q (k));", null)]
    // What the server says of a key over a computed column isn't known, nor then of the next key.
    [InlineData("CREATE TABLE dbo.t (a int, x xml UNIQUE, c AS (a + 1), UNIQUE (c));", null)]
    // An expression that isn't surely accepted may be refused first, for what isn't named, and one that is accepted may not.
    [InlineData("CREATE TABLE dbo.t (a int PRIMARY KEY, b int PRIMARY KEY, c AS LEN(a, a));", null)]
    [InlineData("CREATE TABLE dbo.t (a int IDENTITY DEFAULT dbo.no_such());", null)]
    [InlineData("CREATE TABLE dbo.t (a rowversion DEFAULT SUM(1));", null)]
    [InlineData("CREATE TABLE dbo.t (a int PRIMARY KEY, b int PRIMARY KEY, c AS (a + 1), d int DEFAULT 1 CHECK (d > 0));", "8110")]
    [InlineData("CREATE TYPE dbo.t AS TABLE (a int PRIMARY KEY, b int PRIMARY KEY, c AS LEN(a, a));", null)]
    [InlineData("CREATE PROCEDURE dbo.t AS DECLARE @r TABLE (a int PRIMARY KEY, b int PRIMARY KEY, c AS LEN(a, a));", null)]
    [InlineData("CREATE PROCEDURE dbo.t AS DECLARE @r TABLE (a int PRIMARY KEY, b int PRIMARY KEY, c AS (a + 1), CHECK (a > 1));", "8110")]
    [InlineData("CREATE FUNCTION dbo.t() RETURNS @r TABLE (a int PRIMARY KEY, b int PRIMARY KEY, CHECK (zz > 1)) AS BEGIN RETURN END;", null)]
    [InlineData("CREATE FUNCTION dbo.t() RETURNS @r TABLE (a int PRIMARY KEY, b int PRIMARY KEY, CHECK (a > 1)) AS BEGIN RETURN END;", "8110")]
    public void A_table_is_warned_of_only_where_what_it_rests_on_is_as_written(string definitions, string? error) =>
        Assert.Equal(error is null ? [] : [error], Errors(definitions, "dbo.t"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_is_in_a_schema_that_may_not_be_there_is_warned_of_only_for_what_is_found_before_it(bool isThere)
    {
        var wrong = new List<string>();
        foreach (var (sql, own, isBefore) in SchemaFaults.All)
        {
            var named = string.Join(", ", Errors(isThere ? $"CREATE SCHEMA gone;\nGO\n{sql}" : sql, "gone.x"));
            if (named != (isThere || isBefore ? own.ToString(CultureInfo.InvariantCulture) : ""))
                wrong.Add($"{sql}: {named}");
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void A_type_named_as_one_of_the_systems_is_refused_for_what_it_is_of() =>
        Assert.Equal(["2724"], Errors("CREATE TYPE dbo.[int] FROM varchar;", "dbo.int"));

    [Theory]
    [InlineData("INCREMENT BY 300 MINVALUE -5")]
    [InlineData("MINVALUE -5 INCREMENT BY 300")]
    public void Of_a_sequences_numbers_past_its_type_its_increment_is_named_first(string clauses)
    {
        var (outcome, _) = InKind("procedure", "", "SELECT 1 AS z", "Latin1_General_100_CI_AS", 170, $"CREATE SEQUENCE dbo.s AS tinyint {clauses};");

        Assert.StartsWith("dbo.s: its INCREMENT BY is 300, which tinyint doesn't hold", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_view_or_procedure_over_a_refused_table_is_not_warned_of()
    {
        var (outcome, _) = InKind(
            "procedure", "", "SELECT q.a AS z FROM dbo.t AS q", "Latin1_General_100_CI_AS", 170,
            "CREATE TABLE dbo.t (a int NOT NULL PRIMARY KEY, b int NOT NULL PRIMARY KEY);\nGO\nCREATE VIEW dbo.v AS SELECT a, b FROM dbo.t;\nGO\nCREATE TABLE dbo.u (a int REFERENCES dbo.t (a));");

        Assert.StartsWith("dbo.t: it has two primary keys, which SQL Server refuses (error 8110), so the table cannot be created; ", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
        Assert.NotNull(outcome.Expected().Objects[0].Results);
    }

    [Fact]
    public void A_module_that_names_a_refused_type_is_unknown_for_it_and_only_the_type_is_warned_of()
    {
        var wrong = new List<string>();
        foreach (var use in RefusedTypeUses.All)
        {
            var outcome = Inferred("Latin1_General_100_CI_AS", $"{string.Join("\nGO\n", RefusedTypeUses.Before)}\nGO\n{use.Sql}", use.Read is { } read ? [read] : []);
            var why = $"names the type dbo.{(use.Sql.Contains("dbo.rows_of", StringComparison.Ordinal) ? "rows_of" : "bad")}, which SQL Server refuses to create, so it refuses this too (error {(use.IsSaid ? $"{use.Error})" : "")}";
            if (outcome.Expected().Unknowns.Any(u => u.Detail.Contains(why, StringComparison.Ordinal)) != use.IsSaid)
                wrong.Add($"{use.Sql}: {string.Join(" | ", outcome.Expected().Unknowns.Select(u => u.Detail))}");
            Assert.Equal(["dbo.bad", "dbo.rows_of", "dbo.twice"], Refusals(outcome).Select(w => w.Message.Split(':')[0]).Order());
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Theory]
    [InlineData("DECLARE @x dbo.bad; SELECT 1 AS a", 2715)]
    [InlineData("DECLARE @x dbo.bad; SELECT g.a FROM dbo.gone AS g", 2715)]
    [InlineData("SELECT CAST(t.a AS dbo.bad) AS a FROM dbo.t AS t", 243)]
    public void A_query_file_that_names_a_refused_type_is_unknown_for_it(string query, int error)
    {
        var outcome = InferQuery.Inferred(string.Join("\nGO\n", RefusedTypeUses.Before), query);

        Assert.Contains(outcome.Expected().Unknowns, u => u.Detail.Contains($"names the type dbo.bad, which SQL Server refuses to create, so it refuses this too (error {error})", StringComparison.Ordinal));
    }

    [Fact]
    public void A_module_over_a_type_the_server_may_create_is_not_unknown_for_it()
    {
        // It may be refused for a name another type has, which is another file's fault, or never made by its script.
        var skipped = "SET NOEXEC ON;\nGO\nCREATE TYPE dbo.kind FROM varchar(9000);\nGO\nSET NOEXEC OFF";
        foreach (var type in new[] { skipped, "CREATE TYPE dbo.kind FROM varchar(20)", "IF 1 = 0 EXEC('x');\nGO\nCREATE TYPE dbo.kind FROM int NOT NULL" })
        {
            var outcome = Inferred("Latin1_General_100_CI_AS", $"{type};", "DECLARE @x dbo.kind; SELECT 1 AS a");
            Assert.DoesNotContain(outcome.Expected().Unknowns, u => u.Detail.Contains("names the type", StringComparison.Ordinal));
        }
    }

    private static bool IsSaid(TableForm form) => form.Refused is { } error && Said.Contains(error) && !Unsaid.Contains(form.Sql);

    private static List<string> Errors(string definitions, string name) =>
        [.. Refusals(InKind("procedure", "", "SELECT 1 AS one", "Latin1_General_100_CI_AS", 170, definitions).Outcome)
            .Where(w => w.Message.StartsWith(name + ": ", StringComparison.Ordinal)).Select(w => ErrorNamed.Match(w.Message).Groups[1].Value)];
}
