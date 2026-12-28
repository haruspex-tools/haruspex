using System.Globalization;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.Tests.Sources;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A statement that takes a claim away counts where the name it writes may be the object's under the database's collation, and one
/// that gives a claim only where it surely is (docs/decisions/0248-a-name-is-claimed-only-where-each-catalog-collation-agrees.md).
/// Each lost claim was observed wrong: <c>NameClaimObservationTests</c>.
/// </summary>
public class OtherSpellingTests
{
    private const string Checked = "CREATE TABLE dbo.t (id int NOT NULL, k varchar(5) NOT NULL CONSTRAINT cafe CHECK (k IN ('a','b')));";
    private const string OnCafe = "CREATE TABLE dbo.cafe (id int NOT NULL, k varchar(5) NOT NULL CONSTRAINT ck CHECK (k IN ('a','b')));";
    private const string Unique = "CREATE TABLE dbo.t (id int NOT NULL CONSTRAINT uq UNIQUE, k int NOT NULL);";
    private const string ReadsT = "CREATE PROCEDURE dbo.p AS SELECT k FROM dbo.t;";
    private const string ReadsCafe = "CREATE PROCEDURE dbo.p AS SELECT k FROM dbo.cafe;";
    private const string SurelyOne = "surely one name";
    private const string ReadsOne = "CREATE PROCEDURE dbo.p AS SELECT k FROM dbo.t WHERE id = 1;";

    [Theory]
    [InlineData("Latin1_General_100_CI_AS", Checked, "ALTER TABLE dbo.t NOCHECK CONSTRAINT [cafe ];", ReadsT)]
    [InlineData("Latin1_General_100_CI_AI", Checked, "ALTER TABLE dbo.t NOCHECK CONSTRAINT [café];", ReadsT)]
    [InlineData(null, Checked, "ALTER TABLE dbo.t NOCHECK CONSTRAINT CAFE;", ReadsT)]
    [InlineData("Latin1_General_100_CI_AI", OnCafe, "ALTER TABLE dbo.[café] NOCHECK CONSTRAINT ck;", ReadsCafe)]
    [InlineData("Latin1_General_100_CI_AI", OnCafe, "CREATE PROCEDURE dbo.q AS ALTER TABLE [café] NOCHECK CONSTRAINT ck;", ReadsCafe)]
    [InlineData("Latin1_General_100_CS_AS", Checked, "ALTER TABLE dbo.t NOCHECK CONSTRAINT cafe; ALTER TABLE dbo.t WITH CHECK CHECK CONSTRAINT CAFE;", ReadsT)]
    // Either may be this database's table, so the check may be the one that no statement trusts again.
    [InlineData("Latin1_General_100_CI_AS", Checked, "ALTER TABLE one.dbo.t NOCHECK CONSTRAINT cafe;\nGO\nALTER TABLE two.dbo.t WITH CHECK CHECK CONSTRAINT cafe;", ReadsT)]
    public void A_check_a_statement_may_name_another_way_claims_no_values(string? collation, params string[] scripts) =>
        Assert.DoesNotContain("'a'", Said(collation, scripts), StringComparison.Ordinal);

    [Fact]
    public void A_check_of_a_table_defined_through_a_variable_is_the_one_a_statement_names() =>
        Assert.DoesNotContain("'a'", Said("Latin1_General_100_CI_AS", "CREATE TABLE dbo.[$(N)] (id int NOT NULL, k varchar(5) NOT NULL CONSTRAINT ck CHECK (k IN ('a','b')));",
            "ALTER TABLE dbo.stock NOCHECK CONSTRAINT ck;", "CREATE PROCEDURE dbo.p AS SELECT k FROM dbo.[$(N)];"), StringComparison.Ordinal);

    [Theory]
    [InlineData("Latin1_General_100_CS_AS", Checked, "ALTER TABLE dbo.t NOCHECK CONSTRAINT CAFE;", ReadsT)]
    [InlineData("Turkish_100_CI_AS", Checked, "ALTER TABLE dbo.t NOCHECK CONSTRAINT other;", ReadsT)]
    [InlineData("Latin1_General_100_CI_AI", OnCafe, "ALTER TABLE dbo.cave NOCHECK CONSTRAINT ck;", ReadsCafe)]
    [InlineData("Latin1_General_100_CS_AS", Checked, "ALTER TABLE dbo.t NOCHECK CONSTRAINT cafe; ALTER TABLE dbo.t WITH CHECK CHECK CONSTRAINT cafe;", ReadsT)]
    // Two tables, so the two names are two under the database's collation, whichever it is.
    [InlineData("Latin1_General_100_CI_AS", OnCafe, "CREATE TABLE dbo.[café] (k int NOT NULL);", "ALTER TABLE dbo.[café] NOCHECK CONSTRAINT ck;", ReadsCafe)]
    public void A_check_no_statement_names_keeps_its_values(string? collation, params string[] scripts) =>
        Assert.Equal("Many varchar(5) not null 'a','b'", Said(collation, scripts));

    [Theory]
    [InlineData("Latin1_General_100_CI_AS", "ALTER INDEX [uq ] ON dbo.t DISABLE;", false)]
    [InlineData(null, "ALTER INDEX UQ ON dbo.t DISABLE;", false)]
    [InlineData("Latin1_General_100_CS_AS", "ALTER INDEX UQ ON dbo.t DISABLE;", true)]
    [InlineData("Latin1_General_100_CS_AS", "ALTER TABLE dbo.t DROP CONSTRAINT uq;", false)]
    public void A_key_a_statement_may_name_another_way_gives_no_single_row(string? collation, string disable, bool atMostOne) =>
        Assert.Equal(atMostOne, Said(collation, Unique, disable, ReadsOne).StartsWith("AtMostOne", StringComparison.Ordinal));

    /// <summary>The text around a variable in a name is compared as the collation compares names, as a whole name is.</summary>
    [Theory]
    [InlineData("Latin1_General_100_CI_AI", "ALTER TABLE dbo.[$(P)fé] NOCHECK CONSTRAINT ck;", false)]
    [InlineData("Latin1_General_100_CI_AI", "ALTER TABLE dbo.[$(P)á$(Q)É] NOCHECK CONSTRAINT ck;", false)]
    [InlineData("Latin1_General_100_CI_AI", "ALTER TABLE dbo.[cá$(P)] NOCHECK CONSTRAINT ck;", false)]
    [InlineData("Latin1_General_100_CI_AI", "ALTER TABLE dbo.[$(P)vé] NOCHECK CONSTRAINT ck;", true)]
    [InlineData("Latin1_General_100_CS_AS", "ALTER TABLE dbo.cafe NOCHECK CONSTRAINT [$(P)k];", false)]
    [InlineData("Latin1_General_100_CS_AS", "ALTER TABLE dbo.cafe NOCHECK CONSTRAINT [$(P)K];", true)]
    [InlineData("Latin1_General_100_CS_AS", "ALTER TABLE dbo.cafe NOCHECK CONSTRAINT [C$(P)];", true)]
    [InlineData("Latin1_General_100_CS_AS", "ALTER TABLE dbo.[c$(P)A$(Q)e] NOCHECK CONSTRAINT ck;", true)]
    [InlineData("Latin1_General_100_CS_AS", "ALTER TABLE dbo.[c$(P)f$(Q)a$(R)e] NOCHECK CONSTRAINT ck;", true)]
    [InlineData(null, "ALTER TABLE dbo.[$(P)FE] NOCHECK CONSTRAINT ck;", false)]
    public void A_name_that_holds_a_variable_is_compared_as_the_collation_compares_the_rest_of_it(string? collation, string disable, bool keeps) =>
        Assert.Equal(keeps, Said(collation, OnCafe, disable, ReadsCafe).Contains("'a'", StringComparison.Ordinal));

    [Theory]
    [InlineData("ALTER TABLE dbo.[café] ALTER COLUMN k varchar(5) NULL;", OnCafe, ReadsCafe)]
    [InlineData("ALTER PROCEDURE dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.cafe AS SELECT 1 AS v;", "CREATE PROCEDURE dbo.p AS EXEC dbo.cafe;")]
    [InlineData("CREATE OR ALTER PROCEDURE dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.cafe AS SELECT 1 AS v;", "CREATE PROCEDURE dbo.p AS EXEC dbo.cafe;")]
    [InlineData("CREATE OR ALTER FUNCTION dbo.[café]() RETURNS TABLE AS RETURN SELECT CAST(NULL AS int) AS v;", "CREATE FUNCTION dbo.cafe() RETURNS TABLE AS RETURN SELECT 1 AS v;", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.cafe();")]
    [InlineData("ALTER VIEW dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "CREATE VIEW dbo.cafe AS SELECT 1 AS v;", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.cafe;")]
    [InlineData("ALTER PROCEDURE dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "ALTER PROCEDURE dbo.cafe AS SELECT 1 AS v;", "CREATE PROCEDURE dbo.p AS EXEC dbo.cafe;")]
    public void An_object_changed_by_a_name_that_may_be_its_own_is_unknown(string change, params string[] scripts)
    {
        Assert.Contains("unknown", Said("Latin1_General_100_CI_AI", [change, .. scripts]), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unknown", Said("Latin1_General_100_CI_AI", [change.Replace("café", "cave", StringComparison.Ordinal), .. scripts]), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Latin1_General_100_CS_AS", "W", "Many int null ")]
    [InlineData("Latin1_General_100_CS_AS", "w", "Many int not null ")]
    [InlineData(null, "W", "Many int null ")]
    [InlineData(null, "w", "Many int not null ")]
    public void A_window_is_the_one_its_name_surely_is(string? collation, string named, string said) =>
        Assert.Equal(said, Said(collation, Unique, $"CREATE PROCEDURE dbo.p AS SELECT MAX(k) OVER {named} AS v FROM dbo.t WINDOW w AS (ORDER BY id), W AS (ORDER BY id ROWS BETWEEN 1 PRECEDING AND 1 PRECEDING);"));

    [Theory]
    [InlineData("Latin1_General_100_CS_AS", "(5362)")]
    [InlineData("Latin1_General_100_CI_AS", null)]
    [InlineData(null, null)]
    public void A_window_whose_name_only_may_be_the_one_defined_is_that_one(string? collation, string? why) =>
        Explained(collation, why, "SELECT MAX(k) OVER W AS v FROM dbo.t WINDOW w AS (ORDER BY id)");

    [Fact]
    public void A_window_whose_name_may_be_either_of_two_defined_is_unknown() =>
        Explained(null, "The window 'WIN' may be 'win' or 'Win'", "SELECT MAX(k) OVER WIN AS v FROM dbo.t WINDOW win AS (ORDER BY id), Win AS (ORDER BY k)");

    [Theory]
    [InlineData("Latin1_General_100_CS_AS", "FOR k IN (q, Q)", null)]
    [InlineData("Latin1_General_100_CS_AS", "FOR k IN (K, Q)", null)]
    [InlineData("Latin1_General_100_CS_AS", "FOR k IN (k, Q)", "a column of its input (265)")]
    [InlineData("Latin1_General_100_CI_AS", "FOR k IN (q, Q)", "SQL Server refuses the PIVOT p: its IN list names Q twice (8156)")]
    [InlineData("Latin1_General_100_CI_AI", "FOR k IN ([café], cafe, Q)", "names cafe twice (8156)")]
    [InlineData(null, "FOR k IN (q, Q)", "The PIVOT p gives two names of its IN list the names q and Q, which SQL Server refuses if it takes them for one")]
    [InlineData(null, "FOR k IN (q, Q, [Q ])", "names Q  twice (8156)")]
    public void A_pivot_is_refused_only_where_two_of_its_names_surely_are_one(string? collation, string list, string? why) =>
        Explained(collation, why, $"SELECT p.Q AS v FROM (SELECT 'q' AS k, 5 AS n) AS x PIVOT (MAX(n) {list}) AS p");

    [Theory]
    [InlineData("Latin1_General_100_CS_AS", "V FOR v", null)]
    [InlineData("Latin1_General_100_CS_AS", "V FOR B", null)]
    [InlineData("Latin1_General_100_CI_AS", "V FOR v", "(8156)")]
    [InlineData(null, "V FOR v", "The UNPIVOT u gives its value and name columns the names V and v")]
    [InlineData(null, "V FOR B", "a column it keeps and its value or name column the names b and B")]
    public void An_unpivot_is_refused_only_where_two_of_its_names_surely_are_one(string? collation, string columns, string? why) =>
        Explained(collation, why, $"SELECT u.V FROM (SELECT 1 AS a, 2 AS b) AS x UNPIVOT ({columns} IN (a)) AS u");

    /// <summary>Observed: NameCollationObservationTests, two VALUES columns and two OPENXML columns.</summary>
    [Theory]
    [InlineData("Latin1_General_100_CS_AS", CatalogCollations.DatabaseDefault, "[a]", "[A]", null)]
    [InlineData("Latin1_General_100_BIN2", CatalogCollations.DatabaseDefault, "[a]", "[A]", null)]
    [InlineData("Latin1_General_100_CI_AS", CatalogCollations.DatabaseDefault, "[a]", "[b]", null)]
    [InlineData("Latin1_General_100_CI_AS", CatalogCollations.DatabaseDefault, "[a]", "[A]", SurelyOne)]
    [InlineData("Latin1_General_100_CS_AS", CatalogCollations.DatabaseDefault, "[a]", "[a ]", SurelyOne)]
    [InlineData("Latin1_General_100_CI_AI", CatalogCollations.DatabaseDefault, "[cafe]", "[café]", SurelyOne)]
    [InlineData("Latin1_General_100_CS_AS", CatalogCollations.Latin1, "[a]", "[A]", SurelyOne)]
    [InlineData(null, CatalogCollations.DatabaseDefault, "[a]", "[A]", "has columns named a and A, which SQL Server refuses if it takes the names for one: which depends on how ")]
    [InlineData(null, CatalogCollations.DatabaseDefault, "[a]", "[a]", SurelyOne)]
    [InlineData("Latin1_General_100_CS_AS", null, "[a]", "[A]", "has columns named a and A, which SQL Server refuses if it takes the names for one: which depends on how ")]
    [InlineData("Latin1_General_100_CS_AS", CatalogCollations.DatabaseDefault, "[a]", "[a]", SurelyOne)]
    public void Columns_are_refused_only_where_two_of_their_names_surely_are_one(string? collation, string? catalog, string first, string second, string? why)
    {
        string[] relations =
        [
            $"(VALUES (1, CAST(NULL AS date))) AS r ({first}, {second})",
            $"OPENXML(@h, N'/r') WITH ({first} int '@x', {second} date '@y') AS r",
        ];
        foreach (var relation in relations)
        {
            var document = InferProcedure.InferUnder(collation, catalog, "dbo.p", ("p.sql", $"CREATE PROCEDURE dbo.p @h int AS SELECT r.{first} AS one, r.{second} AS two FROM {relation};"));
            if (why is null)
            {
                Assert.Empty(document.Unknowns);
                Assert.Equal(["int", "date"], Fields(document).Select(f => Assert.IsType<IrScalar>(f.Type).Sql));
                if (relation.StartsWith("(VALUES", StringComparison.Ordinal))
                    Assert.Equal([false, true], Fields(document).Select(f => f.Nullable));
            }
            else
            {
                Assert.NotEmpty(document.Unknowns);
                Assert.All(document.Unknowns, u => Assert.Equal(IrUnknownReason.Refused, u.Reason));

                // Under a collation that surely takes the names for one, the error that says so; else why it isn't known.
                var said = why != SurelyOne ? $"r {why}" : relation.StartsWith("OPENXML", StringComparison.Ordinal) ? "(492)" : "(error 8156)";
                Assert.All(document.Unknowns, u => Assert.Contains(said, u.Detail, StringComparison.Ordinal));
            }
        }
    }

    /// <summary>Observed: Openjson_gives_two_columns_of_one_name_and_a_name_reads_the_first.</summary>
    [Theory]
    [InlineData("Latin1_General_100_CS_AS", CatalogCollations.DatabaseDefault, "[a]", "[A]", "int", "date")]
    [InlineData("Latin1_General_100_BIN2", CatalogCollations.DatabaseDefault, "[a]", "[A]", "int", "date")]
    [InlineData("Latin1_General_100_CI_AS", CatalogCollations.DatabaseDefault, "[a]", "[A]", "int", "int")]
    // The server reads the second here; which one it is under a collation that heeds accents isn't modelled.
    [InlineData("Latin1_General_100_CI_AS", CatalogCollations.DatabaseDefault, "[cafe]", "[café]", "int", null)]
    [InlineData("Latin1_General_100_CI_AI", CatalogCollations.DatabaseDefault, "[cafe]", "[café]", "int", "int")]
    [InlineData("Latin1_General_100_CS_AS", CatalogCollations.Latin1, "[a]", "[A]", "int", "int")]
    [InlineData("Latin1_General_100_CS_AS", CatalogCollations.DatabaseDefault, "[a]", "[a ]", "int", "int")]
    [InlineData("Latin1_General_100_CS_AS", null, "[a]", "[A]", "int", null)]
    [InlineData("Latin1_General_100_CI_AI", null, "[cafe]", "[café]", "int", null)]
    [InlineData("Latin1_General_100_CS_AS", CatalogCollations.DatabaseDefault, "[A]", "[a]", "int", "date")]
    [InlineData(null, CatalogCollations.DatabaseDefault, "[a]", "[A]", "int", null)]
    [InlineData(null, CatalogCollations.DatabaseDefault, "[a]", "[b]", "int", "date")]
    public void Openjson_gives_every_column_and_a_name_reads_the_first_it_surely_is(string? collation, string? catalog, string first, string second, string one, string? two)
    {
        string[] relations =
        [
            $"OPENJSON(@doc) WITH ({first} int '$.x', {second} date '$.y') AS r",
            $"(SELECT (SELECT 1 AS x, '2020-01-01' AS y FOR JSON PATH) AS doc) AS d CROSS APPLY OPENJSON(d.doc) WITH ({first} int '$.x', {second} date '$.y') AS r",
        ];
        foreach (var relation in relations)
        {
            Assert.Equal([one, two], Read($"r.{first} AS one, r.{second} AS two", relation));
            if (first != "[a]" || second != "[a ]")
                Assert.Equal(["int", "date"], Read("r.*", relation));
        }

        List<string?> Read(string columns, string relation) => [.. Fields(InferProcedure.InferUnder(collation, catalog, "dbo.p", ("p.sql", $"CREATE PROCEDURE dbo.p @doc nvarchar(max) AS SELECT {columns} FROM {relation};"))).Select(f => (f.Type as IrScalar)?.Sql)];
    }

    [Fact]
    public void A_derived_table_over_two_openjson_columns_of_one_name_is_unknown() =>
        Explained("Latin1_General_100_CI_AS", "SQL Server refuses", "SELECT 1 AS v FROM (SELECT * FROM OPENJSON(N'{}') WITH (a int, A date)) AS d");

    [Theory]
    [InlineData(null, "[A]", true)]
    [InlineData("Latin1_General_100_CS_AS", "[A]", true)]
    [InlineData(null, "[á]", false)]
    public void Names_only_a_declared_collation_would_settle_say_so(string? collation, string second, bool settles) =>
        Assert.Equal(settles, Assert.Single(InferProcedure.InferUnder(collation, null, "dbo.p", ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT r.a AS one FROM (VALUES (1, 2)) AS r (a, {second});")).Unknowns)
            .Detail.EndsWith("The config file's collation and catalogCollation can settle it.", StringComparison.Ordinal));

    /// <summary>A temporary table's columns are compared by the server's collation (observed: NameCollationObservationTests), which no source records.</summary>
    [Theory]
    [InlineData("Latin1_General_100_CS_AS", "[A]", "has columns named a and A, which SQL Server refuses if it takes the names for one")]
    [InlineData("Latin1_General_100_CI_AS", "[A]", "has columns named a and A, which SQL Server refuses if it takes the names for one")]
    [InlineData("Latin1_General_100_CS_AS", "[á]", "has columns named a and á, which SQL Server refuses if it takes the names for one")]
    public void Select_into_a_temporary_table_is_unknown_where_two_names_may_be_one(string collation, string second, string why)
    {
        var document = InferProcedure.InferUnder(collation, "dbo.p", ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT 1 AS a, 2 AS {second} INTO #t; SELECT a FROM #t;"));

        var unknown = Assert.Single(document.Unknowns);
        Assert.Equal(IrUnknownReason.Refused, unknown.Reason);
        Assert.Contains(why, unknown.Detail, StringComparison.Ordinal);
    }

    /// <summary>Every call fails before it sends anything (observed: A_temporary_table_made_with_a_column_twice_fails_every_call_before_it_sends_anything_reached_or_not).</summary>
    [Theory]
    [InlineData("SELECT 1 AS a, 2 AS [a] INTO #t; SELECT a FROM #t;")]
    [InlineData("CREATE TABLE #q (a int, a int); SELECT 5 AS z;")]
    [InlineData("SELECT 4 AS y; CREATE TABLE #q (a int, a int); SELECT 5 AS z;")]
    public void No_result_is_listed_where_a_temporary_table_is_made_with_two_names_that_surely_are_one(string body)
    {
        var document = InferProcedure.InferUnder("Latin1_General_100_CS_AS", "dbo.p", ("p.sql", $"CREATE PROCEDURE dbo.p AS {body}"));

        Assert.Empty(document.Unknowns);
        Assert.Equal(0, Assert.Single(document.Objects).Results?.Count);
    }

    [Fact]
    public void A_caller_that_catches_a_temporary_table_made_with_a_column_twice_has_its_catch_s_result()
    {
        var document = InferProcedure.InferUnder("Latin1_General_100_CS_AS", "dbo.p", ("q.sql", "CREATE PROCEDURE dbo.q AS CREATE TABLE #q (a int, a int); SELECT 5 AS z;"), ("p.sql", "CREATE PROCEDURE dbo.p AS BEGIN TRY EXEC dbo.q; END TRY BEGIN CATCH SELECT 7 AS caught; END CATCH;"));

        Assert.Equal("caught", Assert.Single(Fields(document)).Name);
    }

    /// <summary>The columns' own names differ, though both are written $node_id.</summary>
    [Fact]
    public void A_result_after_two_node_tables_ids_are_put_in_one_temporary_table_is_listed()
    {
        var document = InferProcedure.InferUnder("Latin1_General_100_CS_AS", "dbo.p", ("t.sql", "CREATE TABLE dbo.x (id int NOT NULL) AS NODE; CREATE TABLE dbo.y (id int NOT NULL) AS NODE;"), ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT x.$node_id, y.$node_id INTO #q FROM dbo.x AS x CROSS JOIN dbo.y AS y; SELECT 5 AS z;"));

        Assert.Equal("z", Assert.Single(Fields(document)).Name);
    }

    [Theory]
    [InlineData("DECLARE @strasse int = 1; SET @straße = NULL; SELECT @strasse AS v;", "names @strasse and @straße")]
    [InlineData("DECLARE @card int = 1; SET @ｃard = NULL; SELECT @card AS v;", "names @card and @ｃard")]
    [InlineData("DECLARE @strasse TABLE (v int); INSERT @strasse VALUES (1); DELETE @straße; SELECT v FROM @strasse;", "names @strasse and @straße")]
    [InlineData("CREATE TABLE #strasse (v int); INSERT #strasse VALUES (1); UPDATE [#straße] SET v = NULL; SELECT v FROM #strasse;", "names #strasse and #straße")]
    public void A_body_that_names_a_local_two_ways_that_may_be_one_is_unknown(string body, string why)
    {
        var unknown = Assert.Single(InferProcedure.InferUnder("Latin1_General_100_CS_AS", "dbo.p", [("p.sql", $"CREATE PROCEDURE dbo.p AS {body}")]).Unknowns);

        Assert.StartsWith($"The body {why}, which a server collation that no project records may take for one", unknown.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ALTER INDEX strasse ON #t DISABLE;", false)]
    [InlineData("ALTER INDEX [straße] ON #t DISABLE;", false)]
    [InlineData("DROP INDEX [straße] ON #t;", false)]
    [InlineData("ALTER INDEX strasse ON #t DISABLE; ALTER INDEX STRASSE ON #t REBUILD;", false)]
    [InlineData("ALTER INDEX strasse ON #t DISABLE; ALTER INDEX strasse ON #t REBUILD;", true)]
    [InlineData("ALTER INDEX other ON #t DISABLE;", true)]
    public void A_temporary_table_s_key_holds_until_a_statement_may_name_it(string change, bool atMostOne) =>
        Assert.Equal(atMostOne, Said("Latin1_General_100_CI_AS", $"CREATE PROCEDURE dbo.p AS CREATE TABLE #t (id int NOT NULL, v int NOT NULL); INSERT #t (id, v) VALUES (1, 1), (2, 2); CREATE UNIQUE INDEX strasse ON #t (id); {change} SELECT v FROM #t WHERE id = 1;")
            .StartsWith("AtMostOne", StringComparison.Ordinal));

    [Theory]
    [InlineData("DECLARE @cote int = 1, @côté int = NULL; SELECT @cote AS v;")]
    [InlineData("CREATE TABLE #cote (v int NOT NULL); CREATE TABLE #côté (v int NULL); INSERT #cote VALUES (1); SELECT v FROM #cote;")]
    [InlineData("DECLARE @a int = 1; EXEC dbo.q @á = 2; SELECT @a AS v;")]
    public void A_body_that_declares_both_or_names_another_s_parameter_is_read(string body) =>
        Assert.StartsWith("int not null", Said("Latin1_General_100_CS_AS", "CREATE PROCEDURE dbo.q @á int AS RETURN;", $"CREATE PROCEDURE dbo.p AS {body}").Split(' ', 2)[1], StringComparison.Ordinal);

    [Theory]
    [InlineData("Latin1_General_100_CI_AI", "DROP TYPE dbo.[café];", false)]
    [InlineData("Latin1_General_100_CI_AI", "DROP TYPE dbo.cave;", true)]
    // Two drops that differ in case alone are two names here: only the second may be the type's.
    [InlineData("Latin1_General_100_CS_AI", "DROP TYPE dbo.[CAFÉ];\nGO\nDROP TYPE dbo.[café];", false)]
    [InlineData("Latin1_General_100_CS_AI", "DROP TYPE dbo.[CAFÉ];", true)]
    public void A_type_a_script_may_drop_by_another_spelling_may_not_stand(string collation, string drop, bool stands)
    {
        using var dir = new TempDirectory();
        dir.File("types.sql", "CREATE TYPE dbo.cafe FROM int;");
        dir.File("drop.sql", drop);
        var model = SqlScriptFolder.Read(dir.Path, collation: collation, catalogCollation: CatalogCollations.DatabaseDefault).Model;

        Assert.Equal(stands, Assert.Single(model.UserTypes).MayNotStand is null);
    }

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.cafe AS SELECT 1 AS v;", "DROP PROCEDURE dbo.[café];", "CREATE PROCEDURE dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "EXEC dbo.cafe")]
    [InlineData("CREATE FUNCTION dbo.cafe() RETURNS TABLE AS RETURN SELECT 1 AS v;", "DROP FUNCTION dbo.[café];", "CREATE FUNCTION dbo.[café]() RETURNS TABLE AS RETURN SELECT CAST(NULL AS int) AS v;", "SELECT v FROM dbo.cafe()")]
    [InlineData("CREATE VIEW dbo.cafe AS SELECT 1 AS v;", "DROP VIEW dbo.[café];", "CREATE VIEW dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "SELECT v FROM dbo.cafe")]
    [InlineData("CREATE VIEW dbo.cafe AS SELECT 1 AS v;", "DROP VIEW dbo.[café];", "EXEC ('CREATE VIEW dbo.[café] AS SELECT CAST(NULL AS int) AS v');", "SELECT v FROM dbo.cafe")]
    [InlineData("CREATE VIEW dbo.cafe AS SELECT 1 AS v;", "DROP VIEW dbo.[café];", "EXEC ('CREATE VIEW dbo.cafe AS SELECT CAST(NULL AS int) AS v');", "SELECT v FROM dbo.cafe")]
    [InlineData("CREATE VIEW dbo.cafe AS SELECT 1 AS v;", "EXEC ('DROP VIEW dbo.[café]');", "CREATE VIEW dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "SELECT v FROM dbo.cafe")]
    [InlineData("CREATE VIEW dbo.cafe AS SELECT 1 AS v;", "EXEC ('DROP VIEW [café]');", "CREATE VIEW dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "SELECT v FROM dbo.cafe")]
    [InlineData("CREATE VIEW dbo.cafe AS SELECT 1 AS v;", "DROP VIEW dbo.[café];", "EXEC ('CREATE VIEW [café] AS SELECT CAST(NULL AS int) AS v');", "SELECT v FROM dbo.cafe")]
    [InlineData("CREATE VIEW dbo.cafe AS SELECT 1 AS v;", "DROP VIEW dbo.[café];", "CREATE TABLE dbo.[café] (v int NULL);", "SELECT v FROM dbo.cafe")]
    [InlineData("CREATE TABLE dbo.cafe (v int NOT NULL);", "DROP TABLE dbo.[café];", "CREATE TABLE dbo.[café] (v int NULL);", "SELECT v FROM dbo.cafe")]
    [InlineData("CREATE TABLE dbo.cafe (v int NOT NULL);", "DROP TABLE dbo.[café];", "CREATE TABLE dbo.[café] (v int NULL);", "INSERT dbo.cafe OUTPUT inserted.v DEFAULT VALUES")]
    [InlineData("CREATE TABLE dbo.cafe (v int NOT NULL);", "DECLARE @o sysname = 'cafe'; EXEC sp_rename @o, 'old';", "CREATE TABLE dbo.[café] (v int NULL);", "SELECT v FROM dbo.cafe")]
    [InlineData("CREATE TABLE dbo.cafe (v int NOT NULL);", "CREATE SCHEMA old;\nGO\nALTER SCHEMA old TRANSFER dbo.cafe;", "CREATE TABLE dbo.[café] (v int NULL);", "SELECT v FROM dbo.cafe")]
    [InlineData("CREATE SYNONYM dbo.cafe FOR dbo.a;", "DROP SYNONYM dbo.[café];", "CREATE SYNONYM dbo.[café] FOR dbo.b;", "SELECT v FROM dbo.cafe")]
    [InlineData("CREATE TYPE dbo.cafe AS TABLE (v int NOT NULL);", "DROP TYPE dbo.[café];", "CREATE TYPE dbo.[café] AS TABLE (v int NULL);", "DECLARE @t dbo.cafe; SELECT v FROM @t")]
    [InlineData("CREATE SEQUENCE dbo.cafe AS int;", "DROP SEQUENCE dbo.[café];", "CREATE SEQUENCE dbo.[café] AS bigint;", "SELECT NEXT VALUE FOR dbo.cafe AS v")]
    public void An_object_made_again_by_another_spelling_is_neither_definition(string first, string drop, string second, string read)
    {
        const string Tables = "CREATE TABLE dbo.a (v int NOT NULL);\nGO\nCREATE TABLE dbo.b (v int NULL);";
        var body = $"CREATE PROCEDURE dbo.p AS {read};";
        string[] otherKnown = ["int not null", "int null"];

        // In a script each, in one, and with the second definition made first by the files' order.
        foreach (var scripts in new string[][] { [Tables, first, drop, second, body], [Tables, $"{first}\nGO\n{drop}\nGO\n{second}", body], [Tables, second, drop, first, body] })
            Assert.DoesNotContain(otherKnown, known => Said("Latin1_General_100_CI_AI", scripts).Contains(known, StringComparison.Ordinal));

        // Two objects, where nothing takes the first away or the names surely differ.
        var claim = Said("Latin1_General_100_CI_AI", Tables, first, second, body);
        Assert.Contains(otherKnown, known => claim.Contains(known, StringComparison.Ordinal));
        Assert.Equal(claim, Said("Latin1_General_100_CI_AI", Tables, first, "DROP TABLE dbo.cave;", second, body));
        if (!second.StartsWith("CREATE TYPE", StringComparison.Ordinal))
            Assert.Equal(claim, Said("Latin1_General_100_CI_AI", Tables, first, "DROP TYPE dbo.[café];", second, body));
        if (drop.Contains("[café]", StringComparison.Ordinal))
            Assert.Equal(claim, Said("Latin1_General_100_CI_AI", Tables, first, drop.Replace("[café]", "cave", StringComparison.Ordinal), second.Replace("[café]", "cave", StringComparison.Ordinal), body));
    }

    [Theory]
    [InlineData("DROP XML SCHEMA COLLECTION dbo.[café];", true)]
    [InlineData("DROP XML SCHEMA COLLECTION dbo.cave;", false)]
    [InlineData("DROP TYPE dbo.[café];", false)]
    public void An_xml_schema_collection_made_again_by_another_spelling_is_neither(string drop, bool isReplaced)
    {
        var model = Model("CREATE XML SCHEMA COLLECTION dbo.cafe AS N'<a/>';", drop, "CREATE XML SCHEMA COLLECTION dbo.[café] AS N'<b/>';");

        Assert.All(model.XmlSchemaCollections, c => Assert.Equal(isReplaced, model.Replaced(NameSet.XmlSchemaCollections, c.Name) is not null));
    }

    [Theory]
    [InlineData("DROP ASSEMBLY [café];", false)]
    [InlineData("DROP ASSEMBLY cave;", true)]
    [InlineData("DROP PROCEDURE dbo.[café];", true)]
    public void An_assembly_made_again_by_another_spelling_is_neither(string drop, bool isKnown)
    {
        var model = Model(Created("cafe"), drop, Created("café"));
        static string Created(string name) => $"CREATE ASSEMBLY [{name}] FROM {TestClrAssembly.Literal(TestClrAssembly.Bytes(name))};";

        Assert.Equal(2, model.Assemblies.Count);
        Assert.All(model.Assemblies, a => Assert.Equal(isKnown, a.Definition is not null));
    }

    [Fact]
    public void The_reason_says_where_the_other_definition_is()
    {
        var document = InferProcedure.InferUnder(
            "Latin1_General_100_CI_AI", "dbo.*",
            [("1.sql", "CREATE PROCEDURE dbo.cafe AS SELECT 1 AS v;"), ("2.sql", "DROP PROCEDURE dbo.[café];\nGO\nCREATE PROCEDURE dbo.[café] AS SELECT 2 AS v;"), ("3.sql", "CREATE VIEW dbo.w AS SELECT 1 AS v;\nGO\nDROP VIEW dbo.[ẃ];\nGO\nCREATE VIEW dbo.[ẃ] AS SELECT 2 AS v;"), ("4.sql", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.w;")]);

        Assert.Contains(document.Unknowns, u => u.Detail == "dbo.cafe is changed by a statement that may make it again by another spelling of its name at 2.sql:3:1, and which definition applies depends on the order the scripts run.");
        Assert.Contains(document.Unknowns, u => u.Detail.Contains("dbo.w may mean another object: the CREATE VIEW at 3.sql:5:1 may make dbo.ẃ", StringComparison.Ordinal));
    }

    /// <summary>
    /// When the other definition is made says why neither is known: in the same script, whose order isn't followed for another spelling; in
    /// a body, which may run at any time; or in another script.
    /// </summary>
    [Theory]
    [InlineData("CREATE PROCEDURE dbo.cafe AS SELECT 1 AS v;\nGO\nDROP PROCEDURE dbo.[café];\nGO\nCREATE PROCEDURE dbo.[café] AS SELECT 2 AS v;", "SELECT 1;", "by another spelling of its name at 1.sql:5:1, in the script that defines it, and haruspex doesn't apply that change.")]
    [InlineData("CREATE PROCEDURE dbo.cafe AS SELECT 1 AS v;\nGO\nCREATE PROCEDURE dbo.swap AS EXEC sp_rename 'dbo.[café]', 'old'; EXEC sp_rename 'dbo.fresh', 'café';", "SELECT 1;", "by another spelling of its name at 1.sql:3:66, which may run at any time, so which definition applies isn't known.")]
    [InlineData("CREATE PROCEDURE dbo.cafe AS SELECT 1 AS v;", "ALTER PROCEDURE dbo.[café] AS SELECT 2 AS v;", "dbo.café is changed by ALTER PROCEDURE at 2.sql:1:1, and which definition applies depends on the order the scripts run.")]
    [InlineData("CREATE PROCEDURE dbo.cafe AS SELECT 1 AS v;", "ALTER PROCEDURE dbo.[café] AS SELECT 2 AS v;", "dbo.cafe is changed by CREATE PROCEDURE at 1.sql:1:1, and which definition applies depends on the order the scripts run.")]
    public void The_reason_says_when_the_other_definition_is_made(string first, string second, string reason)
    {
        var document = InferProcedure.InferUnder("Latin1_General_100_CI_AI", "dbo.*", [("1.sql", first), ("2.sql", second)]);

        Assert.Contains(document.Unknowns, u => u.Detail?.EndsWith(reason, StringComparison.Ordinal) == true);
    }

    private static DatabaseModel Model(params string[] scripts)
    {
        using var dir = new TempDirectory();
        for (var i = 0; i < scripts.Length; i++)
            dir.File($"{i.ToString(CultureInfo.InvariantCulture)}.sql", scripts[i]);
        return SqlScriptFolder.Read(dir.Path, collation: "Latin1_General_100_CI_AI", catalogCollation: CatalogCollations.DatabaseDefault).Model;
    }

    /// <summary>That a query's one column is unknown for a reason, or known where <paramref name="why"/> is null.</summary>
    private static void Explained(string? collation, string? why, string query)
    {
        var document = InferProcedure.InferUnder(collation, "dbo.p", [("t.sql", Unique), ("p.sql", $"CREATE PROCEDURE dbo.p AS {query};")]);
        if (why is null)
            Assert.Empty(document.Unknowns);
        else
            Assert.Contains(why, Assert.Single(document.Unknowns).Detail, StringComparison.Ordinal);
    }

    /// <summary>What is said of <c>dbo.p</c>'s first result: its rows, its first column's type, nullability and values, or that it is unknown.</summary>
    private static string Said(string? collation, params string[] scripts)
    {
        var document = InferProcedure.InferUnder(collation, "dbo.p", [.. scripts.Select((s, i) => ($"{i.ToString(CultureInfo.InvariantCulture)}.sql", s))]);
        if (Assert.Single(document.Objects).Results is not [var result, ..])
            return "unknown results";
        var field = Fields(document)[0];
        return field.Type is IrScalar scalar
            ? $"{result.Cardinality} {scalar.Sql} {(field.Nullable ? "null" : "not null")} {(scalar.Facets?.Values is { } set ? string.Join(",", set.Items.Select(i => $"'{i.Text}'")) : "")}"
            : "unknown field";
    }
}
