using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A project with a type of its own called <c>json</c>, which SQL Server 2022 creates and then means by the name (seen on 2022 CU28; 2025 refuses it, observed: No_type_called_json_or_vector_can_be_created): what is
/// written <c>json</c> is unknown, and says why.
/// </summary>
public class OwnJsonTypeTests
{
    private const string Own = "CREATE TYPE dbo.json FROM nvarchar(40) NULL;\nGO\n";

    private const string Stored = "CREATE TABLE dbo.crates (id int NOT NULL PRIMARY KEY, label json NOT NULL);\nGO\n";

    public static TheoryData<string> Written { get; } =
    [
        "SELECT c.label AS v FROM dbo.crates AS c;",
        "DECLARE @j json = N'x'; SELECT @j AS v;",
        "SELECT CAST(N'x' AS json) AS v;",
        "SELECT TRY_CONVERT(json, N'x') AS v;",
        "DECLARE @t TABLE (label json NOT NULL); INSERT INTO @t VALUES (N'x'); SELECT t.label AS v FROM @t AS t;",
        "CREATE TABLE #t (label json NOT NULL); INSERT INTO #t VALUES (N'x'); SELECT t.label AS v FROM #t AS t;",
        "SELECT w.label AS v FROM OPENJSON(N'{}') WITH (label json) AS w;",
        "SELECT w.label AS v FROM OPENJSON(N'{}') WITH (label [json] '$.label') AS w;",
        "SELECT JSON_OBJECT('k': 1 RETURNING json) AS v;",
        "SELECT dbo.labelled() AS v;",
        "SELECT f.label AS v FROM dbo.shelf() AS f;",
        "SELECT v.label AS v FROM dbo.labels AS v;",
        "EXECUTE (N'SELECT 1 AS v') WITH RESULT SETS ((v json NULL));",
    ];

    [Theory]
    [MemberData(nameof(Written))]
    public void What_is_written_json_is_unknown_where_the_project_has_a_type_of_that_name(string body)
    {
        var doc = Read(Own, body);

        Assert.IsType<IrUnknownType>(Field(doc, "v").Type);
        Assert.Contains(doc.Unknowns, u => u.Detail.Contains("a type of its own called dbo.json", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Written))]
    public void Without_such_a_type_the_name_is_sql_servers(string body)
    {
        var doc = Read("CREATE TYPE dbo.document FROM nvarchar(40) NULL;\nGO\n", body);

        Assert.DoesNotContain(doc.Unknowns, u => u.Detail.Contains("a type of its own", StringComparison.Ordinal));
    }

    [Theory]
    // The name is looked for in the schema of whoever creates the table, which the source doesn't say, so any schema's counts.
    [InlineData("CREATE TYPE sales.json FROM nvarchar(40) NULL;", "sales.json")]
    [InlineData("CREATE TYPE dbo.JSON FROM nvarchar(40) NULL;", "dbo.JSON")]
    [InlineData("CREATE TYPE dbo.[json] FROM varchar(10) NOT NULL;", "dbo.json")]
    [InlineData("CREATE TYPE dbo.json AS TABLE (n int NULL);", "dbo.json")]
    // A body may make it.
    [InlineData("CREATE PROCEDURE dbo.makes AS CREATE TYPE dbo.json FROM nvarchar(40);", "dbo.json")]
    // The old procedure makes one too, always in dbo.
    [InlineData("EXEC sp_addtype 'json', 'nvarchar(40)';", "dbo.json")]
    [InlineData("EXEC sys.sp_addtype @phystype = 'nvarchar(40)', @typename = N'json';", "dbo.json")]
    [InlineData("CREATE PROCEDURE dbo.makes AS EXEC sp_addtype json, 'nvarchar(40)';", "dbo.json")]
    public void Any_type_the_name_may_reach_counts(string type, string named)
    {
        var doc = Read(type + "\nGO\n", "SELECT c.label AS v FROM dbo.crates AS c;");

        Assert.Contains(doc.Unknowns, u => u.Detail.Contains($"a type of its own called {named},", StringComparison.Ordinal));
    }

    [Fact]
    public void A_parameter_written_json_claims_nothing_of_what_a_caller_sends()
    {
        var parameter = Assert.Single(Read(Own, "SELECT JSON_VALUE(@label, 'strict $.k') AS v;", "@label json").Objects.Single(o => o.Id == "dbo.p").Parameters);

        Assert.IsType<IrUnknownType>(parameter.Type);
        Assert.Null(parameter.InferredContent);
    }

    [Theory]
    // It takes the name whole, so this type is called [dbo.json], and null makes none.
    [InlineData("EXEC sp_addtype 'dbo.json', 'nvarchar(40)';")]
    [InlineData("EXEC sp_addtype NULL, 'nvarchar(40)';")]
    [InlineData("EXEC sp_addtype 'document', 'nvarchar(40)';")]
    public void A_type_sp_addtype_makes_of_another_name_changes_nothing(string type)
    {
        var doc = Read(type + "\nGO\n", "SELECT c.label AS v FROM dbo.crates AS c;");

        Assert.DoesNotContain(doc.Unknowns, u => u.Detail.Contains("a type of its own", StringComparison.Ordinal));
    }

    [Theory]
    // The length in bytes of an nvarchar(max) is a bigint, which arrives as a string, and of SQL Server's own json an int.
    [InlineData("SELECT DATALENGTH(c.label) AS v FROM dbo.crates AS c;")]
    [InlineData("SELECT CHECKSUM(c.label) AS v FROM dbo.crates AS c;")]
    [InlineData("DECLARE @j json = N'x'; SELECT DATALENGTH(@j) AS v;")]
    public void A_function_typed_by_its_arguments_type_is_unknown_over_it(string body)
    {
        var doc = Read("CREATE TYPE dbo.json FROM nvarchar(max) NULL;\nGO\n", body);

        Assert.IsType<IrUnknownType>(Field(doc, "v").Type);
        Assert.DoesNotContain(doc.Unknowns, u => u.Detail.Contains("refuses", StringComparison.Ordinal));
    }

    /// <summary>2022 refuses an alias of an alias, and so either reading of this one (222).</summary>
    [Fact]
    public void An_alias_of_what_is_written_json_is_unknown_and_not_advised_to_be_json()
    {
        const string Alias = "CREATE TYPE dbo.document FROM json;\nGO\nCREATE TABLE dbo.boxes (label dbo.document NOT NULL);\nGO\nCREATE PROCEDURE dbo.p AS SELECT b.label AS v FROM dbo.boxes AS b;";

        Assert.Contains(Warnings(Alias), d => d.Message.Contains("use json itself", StringComparison.Ordinal));
        Assert.DoesNotContain(Warnings(Own + Alias), d => d.Message.Contains("use json itself", StringComparison.Ordinal));
        Assert.IsType<IrUnknownType>(Field(InferProcedure.Infer("dbo.p", ("p.sql", Own + Alias)), "v").Type);
    }

    [Fact]
    public void Written_with_its_schema_it_is_the_projects_type()
    {
        var doc = Read(Own + "CREATE TABLE dbo.boxes (label dbo.json NOT NULL);\nGO\n", "SELECT b.label AS v FROM dbo.boxes AS b;");

        Assert.Equal("nvarchar(40)", Assert.IsType<IrScalar>(Field(doc, "v").Type).Sql);
    }

    [Fact]
    public void A_key_over_a_column_written_json_is_not_warned_of()
    {
        // SQL Server refuses a key over its own json (1919), and takes one over an nvarchar(40).
        const string Keyed = "CREATE TABLE dbo.keyed (label json NOT NULL PRIMARY KEY);\nGO\nCREATE PROCEDURE dbo.p AS SELECT k.label AS v FROM dbo.keyed AS k;";

        Assert.Contains(Warnings(Keyed), d => d.Message.Contains("1919", StringComparison.Ordinal));
        Assert.DoesNotContain(Warnings(Own + Keyed), d => d.Message.Contains("1919", StringComparison.Ordinal));
    }

    /// <summary>What a <c>vector</c> without a length is follows from the project's type of that name, which may be of <c>nvarchar(max)</c>, whose length in bytes is a <c>bigint</c>.</summary>
    [Theory]
    [InlineData("SELECT DATALENGTH(p.raw) AS v FROM dbo.places AS p;")]
    [InlineData("SELECT CHECKSUM(p.raw) AS v FROM dbo.places AS p;")]
    [InlineData("SELECT p.raw AS v FROM dbo.places AS p;")]
    [InlineData("DECLARE @r vector; SELECT @r AS v;")]
    [InlineData("SELECT CAST(N'x' AS vector) AS v;")]
    public void A_vector_without_a_length_is_unknown_where_the_project_has_a_type_of_that_name(string body)
    {
        const string Places = "CREATE TABLE dbo.places (raw vector NOT NULL);\nGO\n";
        var doc = Read("CREATE TYPE dbo.vector FROM nvarchar(max) NULL;\nGO\n" + Places, body);

        Assert.IsType<IrUnknownType>(Field(doc, "v").Type);
        Assert.DoesNotContain(doc.Unknowns, u => u.Detail.Contains("refuses", StringComparison.Ordinal));
        Assert.DoesNotContain(Read(Places, body).Unknowns, u => u.Detail.Contains("a type of its own", StringComparison.Ordinal));
    }

    /// <summary>A vector with a length is never a project's type (2716), so a type of that name changes nothing; one without is unknown.</summary>
    [Fact]
    public void A_type_called_vector_changes_nothing_of_a_vector_with_a_length()
    {
        var doc = Read(
            "CREATE TYPE dbo.vector FROM varbinary(40) NULL;\nGO\nCREATE TABLE dbo.places (at vector(3) NOT NULL, raw vector NOT NULL);\nGO\n",
            "SELECT p.at AS v, p.raw FROM dbo.places AS p;");

        Assert.IsType<IrJsonText>(Field(doc, "v").Type);
        Assert.IsType<IrUnknownType>(Field(doc, "raw").Type);
        Assert.Contains(doc.Unknowns, u => u.Detail.Contains("a type of its own called dbo.vector, so vector may mean", StringComparison.Ordinal));
    }

    private static EquatableArray<Diagnostic> Warnings(string sql) => InferProcedure.Inferred("dbo.p", ("p.sql", sql)).Diagnostics;

    private static IrDocument Read(string type, string body, string parameters = "") =>
        InferProcedure.Infer("dbo.p", ("p.sql", type + Stored + """
                CREATE FUNCTION dbo.labelled() RETURNS json AS BEGIN RETURN N'x'; END
                GO
                CREATE FUNCTION dbo.shelf() RETURNS @t TABLE (label json NOT NULL) AS BEGIN INSERT INTO @t VALUES (N'x'); RETURN; END
                GO
                CREATE VIEW dbo.labels AS SELECT c.label FROM dbo.crates AS c;
                GO

                """ + $"CREATE PROCEDURE dbo.p {parameters} AS {body}"));
}
