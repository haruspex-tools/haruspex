using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// The tables and views that a <c>CREATE SCHEMA</c> makes in its own statement are in that schema, and are definitions as any other of the script's. Observed:
/// <c>NameClaimObservationTests</c>.
/// </summary>
public class SchemaElementTests
{
    private const string Accents = "Latin1_General_100_CS_AI";

    [Theory]
    [InlineData("CREATE SCHEMA x CREATE TABLE t (v varchar(5) NOT NULL)", "SELECT v FROM x.t", "varchar(5)")]
    [InlineData("CREATE SCHEMA x CREATE TABLE x.t (v varchar(5) NOT NULL)", "SELECT v FROM x.t", "varchar(5)")]
    [InlineData("CREATE SCHEMA x CREATE TABLE dbo.t (v varchar(5) NOT NULL)", "SELECT v FROM dbo.t", "varchar(5)")]
    [InlineData("CREATE SCHEMA AUTHORIZATION u CREATE TABLE t (v varchar(5) NOT NULL)", "SELECT v FROM dbo.t", "varchar(5)")]
    [InlineData("CREATE SCHEMA x CREATE TABLE s (v int NOT NULL) CREATE TABLE t (v varchar(5) NOT NULL) GRANT SELECT ON t TO u", "SELECT v FROM x.t", "varchar(5)")]
    [InlineData("CREATE SCHEMA x CREATE VIEW w AS SELECT CAST('a' AS varchar(5)) AS v", "SELECT v FROM x.w", "varchar(5)")]
    [InlineData("CREATE SCHEMA x CREATE VIEW w AS SELECT v FROM t CREATE TABLE t (v varchar(5) NOT NULL)", "SELECT v FROM x.w", "varchar(5)")]
    public void What_a_schema_s_statement_makes_is_in_the_schema_it_names(string made, string body, string type) =>
        Assert.Equal(type, Said(made, "CREATE PROCEDURE dbo.p AS " + body));

    /// <summary>A name without a schema in a module of that schema means its own object, before one of <c>dbo</c>.</summary>
    [Theory]
    [InlineData("CREATE TABLE dbo.t (v int NOT NULL)", "CREATE SCHEMA x CREATE TABLE t (v varchar(5) NOT NULL)")]
    [InlineData("CREATE VIEW dbo.t AS SELECT 1 AS v", "CREATE SCHEMA x CREATE VIEW t AS SELECT CAST('a' AS varchar(5)) AS v")]
    public void A_module_of_the_schema_reads_the_schema_s_own(string other, string made) =>
        Assert.Equal("varchar(5)", Said(other, made, "CREATE PROCEDURE x.q AS SELECT v FROM t", "CREATE PROCEDURE dbo.p AS EXEC x.q"));

    [Fact]
    public void A_table_of_dbo_is_not_changed_by_one_of_its_name_in_a_schema_s_statement() =>
        Assert.Equal("int", Said("CREATE TABLE dbo.t (v int NOT NULL)", "CREATE SCHEMA x CREATE TABLE t (v date NOT NULL)", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.t"));

    /// <summary>In a string the statement may run or not, so what it makes counts as what any other string makes does.</summary>
    [Theory]
    [InlineData("CREATE SCHEMA x CREATE TABLE t (v varchar(5) NOT NULL)", "CREATE TABLE x.t (v varchar(5) NOT NULL)")]
    [InlineData("CREATE SCHEMA x CREATE VIEW t AS SELECT ''a'' AS v", "CREATE VIEW x.t AS SELECT ''a'' AS v")]
    public void What_a_string_makes_with_its_schema_counts_as_what_it_makes_alone(string together, string alone)
    {
        foreach (var body in new[] { "SELECT v FROM x.t", "EXEC x.q" })
            Assert.Equal(Read(alone, body), Read(together, body));

        static string Read(string made, string body) =>
            Said("CREATE TABLE dbo.t (v int NOT NULL)", $"EXEC('{made}')", "CREATE PROCEDURE x.q AS SELECT v FROM t", "CREATE PROCEDURE dbo.p AS " + body);
    }

    /// <summary>A foreign key to a bare name is to the statement's own table, which may come after it, and otherwise to one of <c>dbo</c>.</summary>
    [Theory]
    [InlineData("CREATE SCHEMA x CREATE TABLE t (i int NOT NULL REFERENCES k ON DELETE CASCADE) CREATE TABLE k (i int NOT NULL PRIMARY KEY)", true)]
    [InlineData("CREATE SCHEMA x CREATE TABLE k (i int NOT NULL PRIMARY KEY) CREATE TABLE t (i int NOT NULL, FOREIGN KEY (i) REFERENCES k ON DELETE CASCADE)", true)]
    [InlineData("CREATE SCHEMA x CREATE TABLE t (i int NOT NULL REFERENCES k ON DELETE CASCADE)", false)]
    public void A_foreign_key_of_a_schema_s_statement_is_to_its_own_table_first(string made, bool isOwn)
    {
        string Deleting(string table) => Said("CREATE TABLE dbo.k (i int NOT NULL PRIMARY KEY)", made, "CREATE TRIGGER x.tr ON x.t AFTER DELETE AS SELECT 'z' AS z", $"CREATE PROCEDURE dbo.p AS DELETE {table}.k WHERE i = 1; SELECT 1 AS v");

        Assert.Equal(isOwn, Deleting("x") != "int");
        Assert.Equal(isOwn, Deleting("dbo") == "int");
    }

    /// <summary>
    /// Which table such a key is to where the collation settles it, and that it may be to either where it doesn't, or where the project states no collation.
    /// </summary>
    [Theory]
    [InlineData(Accents, "x.k", "k", "x.k", "dbo.k")]
    [InlineData(null, "x.k", "k", "x.k", "dbo.k")]
    [InlineData(Accents, "z.k", "k", "dbo.k", "z.k")]
    [InlineData(Accents, "k", "[k ]", "x.k", "dbo.k")]
    [InlineData(Accents, "k", "K", "dbo.K", "x.k")]
    [InlineData("Latin1_General_100_CI_AS", "k", "K", "x.k", "dbo.K")]
    [InlineData(null, "k", "K", "x.k dbo.K", null)]
    [InlineData(Accents, "[é]", "[e]", "x.[é]", "dbo.[e]")]
    [InlineData("Latin1_General_100_CI_AS", "[é]", "[e]", "x.[é] dbo.[e]", null)]
    [InlineData(Accents, "[É]", "[é]", "dbo.[é]", "x.[É]")]
    [InlineData("Latin1_General_100_CI_AS", "[ß]", "[ss]", "x.[ß]", null)]
    public void A_foreign_key_of_a_schema_s_statement_is_to_the_table_the_collation_takes_its_name_for(string? collation, string own, string referenced, string to, string? notTo)
    {
        string Deleting(string table) => SaidUnder(
            collation,
            "CREATE SCHEMA z",
            $"CREATE TABLE dbo.{referenced} (i int NOT NULL PRIMARY KEY)",
            $"CREATE SCHEMA x CREATE TABLE {own} (i int NOT NULL PRIMARY KEY) CREATE TABLE t (i int NOT NULL REFERENCES {referenced} ON DELETE CASCADE)",
            "CREATE TRIGGER x.tr ON x.t AFTER DELETE AS SELECT 'z' AS z",
            $"CREATE PROCEDURE dbo.p AS DELETE {table} WHERE i = 1; SELECT 1 AS v");

        Assert.All(to.Split(' '), table => Assert.Equal("unknown", Deleting(table)));
        if (notTo is not null)
            Assert.Equal("int", Deleting(notTo));
    }

    /// <summary>A schema that some change of case makes one with another (docs/decisions/0265-a-name-that-may-be-another-s-in-another-case-is-unknown.md).</summary>
    [Theory]
    [InlineData("CREATE TABLE cafe.t (v int NOT NULL)", "CREATE SCHEMA [Café] CREATE TABLE t (v varchar(5) NOT NULL)")]
    [InlineData("CREATE VIEW cafe.t AS SELECT 1 AS v", "CREATE SCHEMA [Café] CREATE VIEW t AS SELECT 'a' AS v")]
    [InlineData("CREATE TABLE cafe.t (v int NOT NULL)", "EXEC('CREATE SCHEMA [Café] CREATE TABLE t (v varchar(5) NOT NULL)')")]
    [InlineData("CREATE VIEW cafe.t AS SELECT 1 AS v", "EXEC('CREATE SCHEMA [Café] CREATE VIEW t AS SELECT ''a'' AS v')")]
    public void A_schema_named_as_neither_of_two_leaves_what_its_statement_makes_unknown(string one, string other)
    {
        string Read(string schema) => Said("CREATE SCHEMA cafe", one, other, $"CREATE PROCEDURE dbo.p AS SELECT v FROM [{schema}].t");

        Assert.Equal("unknown", Read("Cafe"));
        Assert.Equal("int", Read("cafe"));
    }

    /// <summary>The type of the first column of <c>dbo.p</c>'s first result, or that it is unknown.</summary>
    private static string Said(params string[] batches) => SaidUnder(Accents, batches);

    private static string SaidUnder(string? collation, params string[] batches)
    {
        var document = InferProcedure.InferUnder(collation, "dbo.p", ("a.sql", string.Join("\nGO\n", batches)));
        return Assert.Single(document.Objects).Results is [_, ..] && Fields(document) is [{ Type: IrScalar { Sql: { } sql } }, ..] ? sql : "unknown";
    }
}
