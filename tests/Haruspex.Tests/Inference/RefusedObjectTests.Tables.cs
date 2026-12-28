namespace Haruspex.Tests.Inference;

// A module's own error is given only where the tables it reads are there. Over a table the server refuses, a procedure is created and
// fails when it runs, so HAR2109 says nothing of it (observed: RefusedTableObservationTests, over the same forms).
public partial class RefusedObjectTests
{
    public static TheoryData<string> Forms() => [.. TableForms.All.Where(f => !f.IsUnread).Select(f => f.ToString())];

    [Theory]
    [MemberData(nameof(Forms))]
    public void A_procedure_is_warned_of_only_where_the_server_surely_creates_its_table(string form) =>
        AssertWarnedOnlyOverACreatedTable(TableForms.All.Single(f => f.ToString() == form));

    [Theory]
    // A key an ALTER or CREATE INDEX adds may not be there when the foreign key is.
    [InlineData("CREATE TABLE dbo.q (k int NOT NULL);\nGO\nALTER TABLE dbo.q ADD CONSTRAINT pk_q PRIMARY KEY (k);\nGO\nCREATE TABLE dbo.t (id int REFERENCES dbo.q (k));", false)]
    [InlineData("CREATE TABLE dbo.q (k int NOT NULL, CONSTRAINT pk_q PRIMARY KEY (k));\nGO\nCREATE TABLE dbo.t (id int REFERENCES dbo.q (k));", true)]
    // The other way round, the table is there whatever the ALTER does.
    [InlineData("CREATE TABLE dbo.t (id int NOT NULL);\nGO\nALTER TABLE dbo.t ADD CONSTRAINT fk_t FOREIGN KEY (id) REFERENCES dbo.gone (k);", true)]
    // Two tables that reference each other are both refused (1767).
    [InlineData("CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, q int REFERENCES dbo.q (k));\nGO\nCREATE TABLE dbo.q (k int NOT NULL PRIMARY KEY, t int REFERENCES dbo.t (id));", false)]
    // A table that references a refused one, or one that is changed later.
    [InlineData("CREATE TABLE dbo.q (k int NOT NULL PRIMARY KEY, x varchar(9000));\nGO\nCREATE TABLE dbo.t (id int REFERENCES dbo.q (k));", false)]
    [InlineData("CREATE TABLE dbo.q (k int NOT NULL PRIMARY KEY);\nGO\nALTER TABLE dbo.q ADD x int;\nGO\nCREATE TABLE dbo.t (id int REFERENCES dbo.q (k));", false)]
    [InlineData("CREATE TABLE dbo.s (k int NOT NULL PRIMARY KEY);\nGO\nCREATE TABLE dbo.q (k int NOT NULL PRIMARY KEY, r int REFERENCES dbo.s (k));\nGO\nCREATE TABLE dbo.t (id int REFERENCES dbo.q (k));", true)]
    // Without its schema, the referenced table is the creator's, or dbo's: sure only where no other schema has one of the name.
    [InlineData("CREATE SCHEMA s2;\nGO\nCREATE TABLE s2.q (k int NOT NULL PRIMARY KEY);\nGO\nCREATE TABLE dbo.q (k int NOT NULL PRIMARY KEY);\nGO\nCREATE TABLE dbo.t (id int REFERENCES q (k));", false)]
    [InlineData("CREATE TABLE dbo.q (k int NOT NULL PRIMARY KEY);\nGO\nCREATE TABLE dbo.t (id int REFERENCES q (k));", true)]
    // A constraint's name may be taken by an ALTER of another table, a procedure or a trigger; an index's by neither table's index.
    [InlineData("CREATE TABLE dbo.t (id int CONSTRAINT ck_t CHECK (id > 0));\nGO\nCREATE TABLE dbo.q (k int NOT NULL);\nGO\nALTER TABLE dbo.q ADD CONSTRAINT ck_t CHECK (k > 0);", false)]
    [InlineData("CREATE TABLE dbo.t (id int CONSTRAINT p2 UNIQUE);\nGO\nCREATE PROCEDURE dbo.p2 AS SELECT 1 AS one;", false)]
    [InlineData("CREATE TABLE dbo.t (id int, INDEX ix (id));\nGO\nCREATE TABLE dbo.q (k int, INDEX ix (k));", true)]
    [InlineData("CREATE TABLE dbo.t (id varchar(5) COLLATE database_default);", true)]
    public void A_procedure_is_warned_of_only_where_what_its_table_rests_on_is_there(string tables, bool warned) =>
        Assert.Equal(warned, IsWarned(tables, "dbo.t"));

    /// <summary>
    /// Where case counts and accents don't, a foreign key to <c>[Cafe]</c> references <c>dbo.[Café]</c> and not <c>dbo.cafe</c>, so nothing is said of it by either
    /// (observed: <c>NameClaimObservationTests</c>). With <c>dbo.cafe</c> alone, or a second table whose name can't meet its own, the key is judged.
    /// </summary>
    [Theory]
    [InlineData("v varchar(5) NOT NULL PRIMARY KEY", "[Café] (v int NOT NULL PRIMARY KEY)", "Cafe", false)]
    [InlineData("v int NOT NULL PRIMARY KEY", "[Café] (v varchar(5) NOT NULL PRIMARY KEY)", "Cafe", false)]
    [InlineData("v int NOT NULL", "[Café] (v int NOT NULL PRIMARY KEY)", "Cafe", false)]
    [InlineData("w int NOT NULL PRIMARY KEY", "[Café] (v int NOT NULL PRIMARY KEY)", "Cafe", false)]
    [InlineData("v int NOT NULL PRIMARY KEY", "[Café] (v varchar(5) NOT NULL PRIMARY KEY)", "café", false)]
    [InlineData("v varchar(5) NOT NULL PRIMARY KEY", "tea (v int NOT NULL PRIMARY KEY)", "cafe", true)]
    public void A_foreign_key_to_a_table_named_as_neither_of_two_is_not_judged_by_either(string cafe, string second, string written, bool warned)
    {
        var outcome = Inferred("Latin1_General_100_CS_AI", $"CREATE TABLE dbo.cafe ({cafe});\nGO\nCREATE TABLE dbo.{second};\nGO\nCREATE TABLE dbo.t (id int NOT NULL REFERENCES dbo.[{written}] (v));", "SELECT id FROM dbo.t;");

        Assert.Equal(warned, Refusals(outcome).Any(w => w.Message.StartsWith("dbo.t: ", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("CREATE SCHEMA sales;\nGO\n", true)]
    [InlineData("CREATE SCHEMA sales AUTHORIZATION dbo;\nGO\n", true)]
    [InlineData("CREATE SCHEMA sales AUTHORIZATION clerk;\nGO\n", false)]
    [InlineData("EXEC (N'CREATE SCHEMA sales');\nGO\n", true)]
    [InlineData("IF SCHEMA_ID(N'sales') IS NULL EXEC (N'CREATE SCHEMA sales');\nGO\n", true)]
    [InlineData("IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'sales')\nBEGIN\n    EXEC sys.sp_executesql N'CREATE SCHEMA sales';\nEND;\nGO\n", true)]
    // In full-width letters, which only some server collations take for the procedure's name.
    [InlineData("EXEC \uFF53\uFF50_\uFF45\uFF58\uFF45\uFF43\uFF55\uFF54\uFF45\uFF53\uFF51\uFF4C N'CREATE SCHEMA sales';\nGO\n", false)]
    [InlineData("IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'other') EXEC (N'CREATE SCHEMA sales');\nGO\n", false)]
    [InlineData("IF 1 = 0 EXEC (N'CREATE SCHEMA sales');\nGO\n", false)]
    [InlineData("CREATE SCHEMA sales;\nGO\nDROP SCHEMA sales;\nGO\n", false)]
    public void A_procedure_is_warned_of_only_where_the_project_creates_its_table_s_schema(string schema, bool warned) =>
        Assert.Equal(warned, IsWarned($"{schema}CREATE TABLE sales.t (id int NOT NULL);", "sales.t"));

    [Fact]
    public void A_module_in_its_table_s_schema_is_warned_of_though_the_project_does_not_create_it()
    {
        // Without the schema, the server refuses the view itself (2760).
        var (outcome, _) = InKind("procedure", "", "SELECT 1 AS one", "Latin1_General_100_CI_AS", 170, "CREATE TABLE sales.t (id int NOT NULL);\nGO\nCREATE VIEW sales.v AS SELECT id, id FROM sales.t;");

        Assert.Contains(Refusals(outcome), w => w.Message.StartsWith("sales.v: ", StringComparison.Ordinal));
    }

    // Observed: each procedure is created without its table, and refused with it (529, 8117, 8116, 421, 305, 306).
    [Theory]
    [InlineData("SELECT CAST(1 AS date) AS z FROM dbo.t")]
    [InlineData("SELECT SUM(CAST(1 AS bit)) AS z FROM dbo.t")]
    [InlineData("SELECT ISJSON(1) AS z FROM dbo.t")]
    [InlineData("SELECT DISTINCT CAST('<a/>' AS xml) AS z FROM dbo.t")]
    [InlineData("SELECT 1 AS z FROM dbo.t ORDER BY CAST('<a/>' AS xml)")]
    [InlineData("SELECT COUNT(*) AS z FROM dbo.t GROUP BY x")]
    public void A_procedure_with_an_expression_refused_for_its_type_is_warned_of_only_over_a_table_that_is_created(string body)
    {
        foreach (var (table, warned) in new[] { ("CREATE TABLE dbo.t (id int NOT NULL, x text);", true), ("CREATE TABLE dbo.t (id int PRIMARY KEY, k int PRIMARY KEY, x text);", false) })
        {
            var (outcome, reader) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, table);
            Assert.Equal(warned, Refusals(outcome).Any(w => w.Message.StartsWith(reader + ": ", StringComparison.Ordinal)));
        }
    }

    private static bool IsWarned(string definitions, string table)
    {
        var (outcome, reader) = InKind("procedure", "", $"SELECT 5 AS z FROM {table} AS q CROSS JOIN (SELECT 1) AS d", "Latin1_General_100_CI_AS", 170, definitions);
        return Refusals(outcome).Any(w => w.Message.StartsWith(reader + ": ", StringComparison.Ordinal));
    }

    private static void AssertWarnedOnlyOverACreatedTable(TableForm form) =>
        Assert.Equal(form is { Refused: null, IsDoubted: false }, IsWarned(string.Join("\nGO\n", [.. form.Before, form.Sql]), form.Table));
}
