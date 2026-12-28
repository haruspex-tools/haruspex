using System.Globalization;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Dacpacs;
using Haruspex.Tests.Sources;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// Two names of one namespace that aren't one ignoring case, but that some change of case makes one, as <c>Cafe</c> is <c>Café</c> and not <c>cafe</c> where case counts and accents
/// don't. A name written as neither leaves both unknown, and one written as it was created keeps its type (docs/decisions/0265-a-name-that-may-be-another-s-in-another-case-is-unknown.md).
/// Observed: <c>NameClaimObservationTests</c>.
/// </summary>
public class MeetingNamesTests
{
    private const string Heeds = "Latin1_General_100_CS_AI";
    private const string Exactly = "Write each name exactly as it was created.";

    /// <summary>What makes two objects, one with an <c>int</c> and one with a <c>varchar</c>, and reads the one written W.</summary>
    public static TheoryData<string, string> Uses { get; } = new()
    {
        { "CREATE TABLE dbo.[A] (x int NOT NULL); CREATE TABLE dbo.[B] (x varchar(5) NOT NULL);", "SELECT x FROM dbo.[W]" },
        { "CREATE TABLE dbo.[A] (x int NOT NULL); CREATE TABLE dbo.[B] (x varchar(5) NOT NULL);", "INSERT dbo.[W] (x) OUTPUT inserted.x VALUES (1)" },
        { "CREATE VIEW dbo.[A] AS SELECT CAST(1 AS int) AS x;\nGO\nCREATE VIEW dbo.[B] AS SELECT CAST('a' AS varchar(5)) AS x;", "SELECT x FROM dbo.[W]" },
        { "CREATE PROCEDURE dbo.[A] AS SELECT CAST(1 AS int) AS x;\nGO\nCREATE PROCEDURE dbo.[B] AS SELECT CAST('a' AS varchar(5)) AS x;", "EXEC dbo.[W]" },
        { "CREATE FUNCTION dbo.[A]() RETURNS int AS BEGIN RETURN 1 END;\nGO\nCREATE FUNCTION dbo.[B]() RETURNS varchar(5) AS BEGIN RETURN 'a' END;", "SELECT dbo.[W]() AS x" },
        { "CREATE FUNCTION dbo.[A]() RETURNS TABLE AS RETURN SELECT CAST(1 AS int) AS x;\nGO\nCREATE FUNCTION dbo.[B]() RETURNS TABLE AS RETURN SELECT CAST('a' AS varchar(5)) AS x;", "SELECT x FROM dbo.[W]()" },
        { "CREATE TYPE dbo.[A] FROM int NOT NULL;\nGO\nCREATE TYPE dbo.[B] FROM varchar(5) NOT NULL;\nGO\nCREATE TABLE dbo.t (x dbo.[W] NOT NULL);", "SELECT x FROM dbo.t" },
        { "CREATE TYPE dbo.[A] AS TABLE (x int NOT NULL);\nGO\nCREATE TYPE dbo.[B] AS TABLE (x varchar(5) NOT NULL);", "DECLARE @t dbo.[W]; SELECT x FROM @t" },
        { "CREATE SCHEMA [A];\nGO\nCREATE SCHEMA [B];\nGO\nCREATE TABLE [A].t (x int NOT NULL); CREATE TABLE [B].t (x varchar(5) NOT NULL);", "SELECT x FROM [W].t" },
        { "CREATE TABLE dbo.i (x int NOT NULL); CREATE TABLE dbo.s (x varchar(5) NOT NULL); CREATE SYNONYM dbo.[A] FOR dbo.i; CREATE SYNONYM dbo.[B] FOR dbo.s;", "SELECT x FROM dbo.[W]" },
        { "CREATE SEQUENCE dbo.[A] AS int; CREATE SEQUENCE dbo.[B] AS bigint;", "SELECT NEXT VALUE FOR dbo.[W] AS x" },
        { "", "DECLARE @A int = 1, @B varchar(5) = 'a'; SELECT @W AS x" },
        { "", "CREATE TABLE [#A] (x int NOT NULL); CREATE TABLE [#B] (x varchar(5) NOT NULL); SELECT x FROM [#W]" },
        { "", "DECLARE @A TABLE (x int NOT NULL); DECLARE @B TABLE (x varchar(5) NOT NULL); SELECT x FROM @W" },
    };

    [Theory]
    [MemberData(nameof(Uses))]
    public void A_name_written_as_neither_of_two_that_may_meet_is_unknown_and_one_written_exactly_is_not(string made, string body)
    {
        foreach (var third in new[] { "Cafe", "café" })
        {
            var said = Said(Heeds, Of(made, third), Of("CREATE PROCEDURE dbo.p AS " + body + ";", third));
            Assert.Contains("unknown", said, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var exact in new[] { "cafe", "Café" })
            Assert.DoesNotContain("unknown", Said(Heeds, Of(made, exact), Of("CREATE PROCEDURE dbo.p AS " + body + ";", exact)), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A statement that changes one of the two by a name that is neither's leaves both unknown; one that writes the name exactly, only its own.</summary>
    [Theory]
    [InlineData("CREATE TABLE dbo.cafe (x int NOT NULL); CREATE TABLE dbo.[Café] (x int NOT NULL);", "ALTER TABLE dbo.[W] ALTER COLUMN x date NOT NULL;")]
    [InlineData("CREATE TABLE dbo.cafe (x int NOT NULL); CREATE TABLE dbo.[Café] (x int NOT NULL);", "ALTER TABLE dbo.cafe ALTER COLUMN x bigint NOT NULL; ALTER TABLE dbo.[W] ALTER COLUMN x date NOT NULL;")]
    [InlineData("CREATE VIEW dbo.cafe AS SELECT 1 AS x;\nGO\nCREATE VIEW dbo.[Café] AS SELECT 1 AS x;", "ALTER VIEW dbo.[W] AS SELECT GETDATE() AS x;")]
    [InlineData("CREATE VIEW dbo.cafe AS SELECT 1 AS x;\nGO\nCREATE VIEW dbo.[Café] AS SELECT 1 AS x;", "EXEC ('ALTER VIEW dbo.[W] AS SELECT GETDATE() AS x');")]
    public void A_statement_that_names_neither_exactly_leaves_both_unknown(string made, string change)
    {
        string[] Read(string written) => [made, change.Replace("W]", written + "]", StringComparison.Ordinal), "CREATE PROCEDURE dbo.p AS SELECT x FROM dbo.[Café];"];

        Assert.Contains("unknown", Said(Heeds, Read("Cafe")), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unknown", Said(Heeds, Read("cafe")), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What makes the second of two objects where the source doesn't declare it: in a string, by <c>SELECT … INTO</c>, under a condition or in a body.</summary>
    public static TheoryData<string, string, string> MadeElsewhere { get; } = new()
    {
        { "CREATE TABLE dbo.cafe (x int NOT NULL);", "EXEC('CREATE TABLE dbo.[Café] (x varchar(5) NOT NULL)')", "SELECT x FROM dbo.[W]" },
        { "CREATE TABLE dbo.cafe (x int NOT NULL);", "SELECT CAST('a' AS varchar(5)) AS x INTO dbo.[Café]", "SELECT x FROM dbo.[W]" },
        { "CREATE TABLE dbo.cafe (x int NOT NULL);", "IF OBJECT_ID('dbo.[Café]') IS NULL CREATE TABLE dbo.[Café] (x varchar(5) NOT NULL)", "SELECT x FROM dbo.[W]" },
        { "CREATE TABLE dbo.cafe (x int NOT NULL);", "CREATE PROCEDURE dbo.q AS CREATE TABLE [Café] (x varchar(5) NOT NULL)", "SELECT x FROM dbo.[W]" },
        { "CREATE VIEW dbo.cafe AS SELECT 1 AS x;", "EXEC('CREATE VIEW dbo.[Café] AS SELECT ''a'' AS x')", "SELECT x FROM dbo.[W]" },
        { "CREATE FUNCTION dbo.cafe() RETURNS int AS BEGIN RETURN 1 END;", "EXEC('CREATE FUNCTION dbo.[Café]() RETURNS varchar(5) AS BEGIN RETURN ''a'' END')", "SELECT dbo.[W]() AS x" },
        { "CREATE PROCEDURE dbo.cafe AS SELECT 1 AS x;", "EXEC('CREATE PROCEDURE dbo.[Café] AS SELECT ''a'' AS x')", "EXEC dbo.[W]" },
        { "CREATE SEQUENCE dbo.cafe AS int;", "EXEC('CREATE SEQUENCE dbo.[Café] AS bigint')", "SELECT NEXT VALUE FOR dbo.[W] AS x" },
        { "CREATE TYPE dbo.cafe FROM int NOT NULL;", "EXEC('CREATE TYPE dbo.[Café] FROM varchar(5) NOT NULL')", "DECLARE @v dbo.[W]; SELECT @v AS x" },
        { "CREATE SCHEMA cafe;\nGO\nCREATE TABLE cafe.t (x int NOT NULL);", "EXEC('CREATE SCHEMA [Café]'); EXEC('CREATE TABLE [Café].t (x varchar(5) NOT NULL)')", "SELECT x FROM [W].t" },
        { "CREATE TABLE dbo.t (cafe int NOT NULL);", "EXEC('ALTER TABLE dbo.t ADD [Café] varchar(5) NULL')", "SELECT [W] FROM dbo.t" },
    };

    [Theory]
    [MemberData(nameof(MadeElsewhere))]
    public void A_name_that_may_be_an_object_made_elsewhere_is_unknown(string declared, string made, string body)
    {
        foreach (var collation in new[] { Heeds, null })
            Assert.Contains("unknown", Said(collation, declared, made, Of("CREATE PROCEDURE dbo.p AS " + body + ";", "Cafe")), StringComparison.OrdinalIgnoreCase);

        // A change of the table leaves it unknown however its column is written.
        if (!made.Contains("ALTER TABLE", StringComparison.Ordinal))
            Assert.DoesNotContain("unknown", Said(Heeds, declared, made, Of("CREATE PROCEDURE dbo.p AS " + body + ";", "cafe")), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A check or a key of a column by a name that is neither's may be of either (observed: the server takes <c>Strasse</c> for <c>Straße</c> under every such collation).</summary>
    [Theory]
    [InlineData("Latin1_General_100_CS_AS", "strasse", "Straße", "Strasse")]
    [InlineData("Latin1_General_100_CS_AS", "cafe", "Ｃafe", "Cafe")]
    [InlineData(Heeds, "cafe", "Café", "Cafe")]
    public void A_check_of_a_column_named_as_neither_claims_no_values(string collation, string one, string other, string third)
    {
        string Read(string written) => Said(collation, $"CREATE TABLE dbo.t ([{one}] varchar(1) NOT NULL, [{other}] varchar(1) NOT NULL, CHECK ([{written}] IN ('p','q')));", $"CREATE PROCEDURE dbo.p AS SELECT [{one}] FROM dbo.t;");

        Assert.DoesNotContain("'p'", Read(third), StringComparison.Ordinal);
        Assert.DoesNotContain("'p'", Read(other), StringComparison.Ordinal);
        Assert.Contains("'p'", Read(one), StringComparison.Ordinal);
    }

    [Fact]
    public void An_argument_by_a_parameter_name_that_is_neither_leaves_the_call_unknown()
    {
        static string Call(string written) => Said(Heeds, "CREATE PROCEDURE dbo.q @cafe int = 0, @Café int = 0 AS SELECT @cafe AS x;", $"CREATE PROCEDURE dbo.p AS EXEC dbo.q @{written} = 1;");

        Assert.Contains("unknown", Call("Cafe"), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unknown", Call("cafe"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_trigger_on_a_table_named_as_neither_may_be_on_either()
    {
        static string[] On(string written) =>
        [
            "CREATE TABLE dbo.cafe (x int NOT NULL); CREATE TABLE dbo.[Café] (x int NOT NULL);", $"CREATE TRIGGER dbo.tr ON dbo.[{written}] AFTER INSERT AS SELECT 1 AS r;",
            "CREATE PROCEDURE dbo.p AS INSERT dbo.[Café] (x) VALUES (1); SELECT 1 AS x;",
        ];

        Assert.Contains("unknown", Said(Heeds, On("Cafe")), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unknown", Said(Heeds, On("cafe")), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A column of a table the body makes, by the server's collation, which no source records: a column list that names neither may write either.</summary>
    [Theory]
    [InlineData("CREATE TABLE #t ([A] int NULL, [B] int NULL); INSERT #t ([W]) VALUES (1); SELECT [A] AS x FROM #t")]
    [InlineData("DECLARE @t TABLE ([A] int NULL, [B] int NULL); INSERT @t ([W]) VALUES (1); SELECT [A] AS x FROM @t")]
    public void A_column_of_a_body_s_own_table_named_as_neither_leaves_the_body_unknown(string body)
    {
        Assert.Contains("unknown", Said(Heeds, Of("CREATE PROCEDURE dbo.p AS " + body + ";", "Cafe")), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unknown", Said(Heeds, Of("CREATE PROCEDURE dbo.p AS " + body + ";", "cafe")), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The reason names both, says what compares them, and says what to do.</summary>
    [Fact]
    public void The_reason_names_both_and_says_to_write_each_exactly()
    {
        var said = Said(Heeds, "CREATE TABLE dbo.cafe (x int NOT NULL); CREATE TABLE dbo.[Café] (x varchar(5) NOT NULL);", "CREATE PROCEDURE dbo.p AS SELECT x FROM dbo.[Cafe];");

        Assert.Contains("dbo.cafe", said, StringComparison.Ordinal);
        Assert.Contains("dbo.Café", said, StringComparison.Ordinal);
        Assert.Contains("Cafe, written at 1.sql:1:46,", said, StringComparison.Ordinal);
        Assert.Contains(Exactly, said, StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether two such names cost the first its type when it is written in capitals: never under a collation that ignores case, whose catalog's does too, and always where none is stated,
    /// since some collation would take the capitals for the other.
    /// </summary>
    [Theory]
    [InlineData("Latin1_General_100_CI_AS", "cafe", "Café", "CAFE", true)]
    [InlineData("SQL_Latin1_General_CP1_CI_AS", "strasse", "Straße2", "Strasse", true)]
    [InlineData(Heeds, "cafe", "Café", "Cafe", false)]
    [InlineData(null, "cafe", "Café", "Cafe", false)]
    [InlineData("Turkish_100_CI_AS", "id", "ıd", "ID", false)]
    [InlineData("Turkish_100_CI_AS", "id", "ıd", "id", true)]
    [InlineData(null, "cafe", "Table2", "Cafe", true)]
    public void Two_names_are_in_doubt_only_where_a_collation_may_make_them_meet(string? collation, string one, string other, string written, bool isKnown) =>
        Assert.Equal(isKnown, !Said(collation, $"CREATE TABLE dbo.[{one}] (x int NOT NULL); CREATE TABLE dbo.[{other}] (x varchar(5) NOT NULL);", $"CREATE PROCEDURE dbo.p AS SELECT x FROM dbo.[{written}];")
            .Contains("unknown", StringComparison.OrdinalIgnoreCase));

    /// <summary>A name without its schema, written exactly, is the one object of its schema, whichever collation compares it.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(Heeds)]
    public void A_name_without_a_schema_written_exactly_is_known(string? collation) =>
        Assert.DoesNotContain("unknown", Said(collation, "CREATE PROCEDURE dbo.cafe AS SELECT 1 AS x;", "CREATE PROCEDURE dbo.[Café] AS SELECT 'a' AS x;", "CREATE PROCEDURE dbo.p AS EXEC cafe;"), StringComparison.OrdinalIgnoreCase);

    /// <summary>A package's modules, and a query file beside a folder of scripts, are searched too.</summary>
    [Theory]
    [InlineData("Cafe", true)]
    [InlineData("cafe", false)]
    public void A_package_s_module_and_a_query_file_may_write_the_name(string written, bool isDoubted)
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "store.dacpac");
        TestPackage.Write(path, TestPackage.Table("dbo", "cafe", "x int") + TestPackage.Table("dbo", "Café", "x int") + TestPackage.Procedure("dbo", "p", $"SELECT x FROM dbo.[{written}]"), Heeds);
        dir.File("db/t.sql", "CREATE TABLE dbo.cafe (x int NOT NULL); CREATE TABLE dbo.[Café] (x int NOT NULL);");
        var query = QueryFileReader.Read(dir.File("q.sql", $"SELECT x FROM dbo.[{written}];"), "q.sql").Expected();

        foreach (var model in new[] { DacpacReader.Read(path).Model, SqlScriptFolder.Read(Path.Combine(dir.Path, "db"), collation: Heeds, catalogCollation: CatalogCollations.DatabaseDefault, queries: [query]).Model })
        {
            Assert.Equal(isDoubted, model.FindTableRedefinition(new ObjectName("dbo", "Café"))?.Respelling is not null);
            Assert.Equal(isDoubted, model.FindTableRedefinition(new ObjectName("dbo", "cafe"))?.Respelling is not null);
        }
    }

    /// <summary>The pairs found of a list are those that each two names give, whichever collation compares them; the search leaves most pairs out before it asks.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(Heeds)]
    [InlineData("Latin1_General_100_CS_AS")]
    [InlineData("Latin1_General_100_CI_AI")]
    [InlineData("Turkish_100_CI_AS")]
    [InlineData("Hungarian_100_CS_AS")]
    public void The_pairs_of_a_list_are_those_of_each_two_names(string? collation)
    {
        var names = NameComparison.Of(collation, CatalogCollations.DatabaseDefault);
        string[] all = ["cafe", "Café", "CAFÉ", "cave", "id", "ıd", "İD", "ID", "Straße", "strasse", "straßen", "Ｃafe", "ccs", "cscs", "Cscs", "café ", "épée", "epee", "noté", "note1", "ß", "ss", ""];

        List<string> expected = [.. from i in Enumerable.Range(0, all.Length) from j in Enumerable.Range(0, i) where names.MayMeet(all[i], all[j]) select Pair(all[i], all[j])];

        Assert.Equal(expected.Order(StringComparer.Ordinal), names.Meeting(all, n => [n]).Select(p => Pair(p.One, p.Other)).Order(StringComparer.Ordinal));

        static string Pair(string one, string other) => string.CompareOrdinal(one, other) < 0 ? $"{one}|{other}" : $"{other}|{one}";
    }

    /// <summary>Another database's own source may never write the name; the text that reads it does.</summary>
    [Fact]
    public void A_name_of_another_model_is_in_doubt_where_it_is_asked()
    {
        var model = Model(Heeds, "CREATE TABLE dbo.cafe (x int NOT NULL); CREATE TABLE dbo.[Café] (x varchar(5) NOT NULL);");

        Assert.NotNull(model.Replaced(NameSet.Objects, new ObjectName("dbo", "Cafe"))?.Respelling);
        Assert.Null(model.Replaced(NameSet.Objects, new ObjectName("dbo", "cafe")));
        Assert.Null(model.Replaced(NameSet.Objects, new ObjectName("dbo", "Café ")));
    }

    /// <summary>The other database's second table may be one that only a string makes.</summary>
    [Fact]
    public void A_name_of_another_model_whose_second_object_is_made_in_a_string_is_in_doubt()
    {
        var model = Model(Heeds, "CREATE TABLE dbo.cafe (x int NOT NULL);", "EXEC('CREATE TABLE dbo.[Café] (x varchar(5) NOT NULL)');");

        Assert.NotNull(model.Replaced(NameSet.Objects, new ObjectName("dbo", "Cafe"))?.Respelling);
        Assert.NotNull(model.WithDeclaredLevel(160).Replaced(NameSet.Objects, new ObjectName("dbo", "Cafe"))?.Respelling);
        Assert.Null(model.Replaced(NameSet.Objects, new ObjectName("dbo", "cafe")));
    }

    private static DatabaseModel Model(string collation, params string[] scripts)
    {
        using var dir = new TempDirectory();
        for (var i = 0; i < scripts.Length; i++)
            dir.File($"{i.ToString(CultureInfo.InvariantCulture)}.sql", scripts[i]);
        return SqlScriptFolder.Read(dir.Path, collation: collation, catalogCollation: CatalogCollations.DatabaseDefault).Model;
    }

    /// <summary>What is said of <c>dbo.p</c>'s first result: its first column's type and values, or that it is unknown; then why, for each unknown.</summary>
    private static string Said(string? collation, params string[] scripts)
    {
        var document = InferProcedure.InferUnder(collation, "dbo.p", [.. scripts.Where(s => s.Length > 0).Select((s, i) => ($"{i.ToString(CultureInfo.InvariantCulture)}.sql", s))]);
        var why = string.Concat(document.Unknowns.Select(u => $"\n{u.Detail}"));
        if (Assert.Single(document.Objects).Results is not [_, ..])
            return "unknown results" + why;
        return (Fields(document)[0].Type is IrScalar scalar ? $"{scalar.Sql} {string.Join(",", scalar.Facets?.Values?.Items.Select(i => $"'{i.Text}'") ?? [])}" : "unknown field") + why;
    }

    private static string Of(string sql, string written) =>
        sql.Replace("[W]", $"[{written}]", StringComparison.Ordinal).Replace("[#W]", $"[#{written}]", StringComparison.Ordinal).Replace("@W", "@" + written, StringComparison.Ordinal)
            .Replace("[A]", "[cafe]", StringComparison.Ordinal).Replace("[#A]", "[#cafe]", StringComparison.Ordinal).Replace("@A", "@cafe", StringComparison.Ordinal)
            .Replace("[B]", "[Café]", StringComparison.Ordinal).Replace("[#B]", "[#Café]", StringComparison.Ordinal).Replace("@B", "@Café", StringComparison.Ordinal);
}
