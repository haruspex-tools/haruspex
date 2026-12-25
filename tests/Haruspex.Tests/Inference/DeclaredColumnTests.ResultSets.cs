using Haruspex.SqlServer.Inference;

namespace Haruspex.Tests.Inference;

// JSON through a call's WITH RESULT SETS, which converts it from the SQL type it is sent as. Observed by ResultSetGridTests.
public partial class DeclaredColumnTests
{
    /// <summary>What is said of a column declared over the one <paramref name="query"/> returns; null for nothing.</summary>
    private static string? SaidOf(string declared, string query)
    {
        var run = Run(
            $"""
            CREATE TABLE shop.places (place_id int NOT NULL, spot vector(3) NOT NULL, loose sql_variant NOT NULL, code varchar(100) NOT NULL);
            GO
            CREATE TABLE shop.extras (n sql_variant NOT NULL);
            GO
            CREATE TABLE shop.hidden (code varchar(100) MASKED WITH (FUNCTION = 'default()') NOT NULL);
            GO
            CREATE PROCEDURE shop.inner_call AS {query};
            GO
            CREATE PROCEDURE shop.outer_call AS EXEC shop.inner_call WITH RESULT SETS ((n {declared}));
            """);
        var said = run.Diagnostics.Where(d => d.Code == InferenceCodes.NarrowerDeclaredColumn).Select(d => d.Message).ToList();
        return said.Count == 0 ? null : Assert.Single(said).Split("'s n: ")[1].Split(". Declare")[0];
    }

    [Theory]
    [InlineData("SELECT o.extras AS n FROM shop.orders AS o", "varchar(2000)", "varchar(1999)", "varchar(2000)")]
    [InlineData("SELECT o.extras AS n FROM shop.orders AS o", "nvarchar(2000)", "nvarchar(1999)", "varchar(2000)")]
    [InlineData("SELECT o.code AS n FROM shop.orders AS o", "nvarchar(100)", "nvarchar(99)", "nvarchar(100)")]
    [InlineData("SELECT ISNULL(o.extras, '{}') AS n FROM shop.orders AS o", "varchar(2000)", "varchar(1999)", "varchar(2000)")]
    [InlineData("SELECT IIF(o.total = 1, o.extras, '{}') AS n FROM shop.orders AS o", "varchar(2000)", "varchar(1999)", "varchar(2000)")]
    [InlineData("SELECT o.settings AS n FROM shop.orders AS o", "nvarchar(max)", "nvarchar(4000)", "nvarchar(max)")]
    [InlineData("SELECT json_query(o.extras) AS n FROM shop.orders AS o", "nvarchar(4000)", "nvarchar(3999)", "nvarchar(4000) or longer")]
    [InlineData("SELECT json_query(o.settings) AS n FROM shop.orders AS o", "varchar(max)", "varchar(8000)", "nvarchar(max)")]
    [InlineData("SELECT json_object('k': o.total) AS n FROM shop.orders AS o", "nvarchar(max)", "nvarchar(4000)", "nvarchar(max)")]
    [InlineData("SELECT (SELECT o.total AS k FOR JSON PATH) AS n FROM shop.orders AS o", "nvarchar(max)", "nvarchar(4000)", "nvarchar(max)")]
    [InlineData("SELECT (SELECT o.total AS k FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS n FROM shop.orders AS o", "nvarchar(max)", "nvarchar(4000)", "nvarchar(max)")]
    [InlineData("WITH c AS (SELECT o.extras FROM shop.orders AS o) SELECT c.extras AS n FROM c", "varchar(2000)", "varchar(1999)", "varchar(2000)")]
    // A mask changes what a caller without UNMASK is sent, and not its type, though of a masked value only the least length is known.
    [InlineData("SELECT json_object('k': h.code) AS n FROM shop.hidden AS h", "nvarchar(max)", "nvarchar(3999)", "nvarchar(4000) or longer")]
    [InlineData("WITH c AS (SELECT CAST(json_object('k': o.total) AS nvarchar(max)) AS n FROM shop.orders AS o) SELECT c.* FROM c", "nvarchar(max)", "nvarchar(4000)", "nvarchar(max)")]
    public void Json_text_is_cut_only_by_a_declared_type_shorter_than_its_own(string query, string whole, string shorter, string own)
    {
        Assert.Null(SaidOf(whole, query));
        Assert.Equal($"a value of {own} is cut short", SaidOf(shorter, query));
    }

    [Theory]
    [InlineData("SELECT o.doc AS n FROM shop.orders AS o", "json")]
    [InlineData("SELECT json_query(o.doc) AS n FROM shop.orders AS o", "json")]
    [InlineData("SELECT json_object('k': o.doc) AS n FROM shop.orders AS o", "json")]
    [InlineData("SELECT IIF(o.total = 1, o.doc, '{}') AS n FROM shop.orders AS o", "json")]
    [InlineData("SELECT CASE WHEN o.total = 1 THEN o.doc ELSE o.extras END AS n FROM shop.orders AS o", "json")]
    [InlineData("DECLARE @j json = '{}'; SELECT @j AS n", "json")]
    [InlineData("DECLARE @j json; SET @j = '{}'; SELECT @j AS n", "json")]
    [InlineData("DECLARE @j json; SELECT @j = '{}'; SELECT @j AS n", "json")]
    [InlineData("DECLARE @j json = '{}'; SELECT ISNULL(@j, '{}') AS n", "json")]
    [InlineData("CREATE TABLE #held (doc json NOT NULL); SELECT h.doc AS n FROM #held AS h", "json")]
    [InlineData("SELECT p.loose AS n FROM shop.places AS p", "sql_variant")]
    [InlineData("SELECT e.* FROM shop.extras AS e", "sql_variant")]
    public void A_json_or_a_sql_variant_value_converts_to_no_string_so_every_call_that_returns_it_fails(string query, string own)
    {
        foreach (var declared in new[] { "varchar(100)", "nvarchar(4000)", "varchar(max)", "nvarchar(max)" })
            Assert.Equal($"{own} doesn't convert to it without a CAST, so a call that returns it as {own} fails, even with no rows (11538)", SaidOf(declared, query));
    }

    [Fact]
    public void A_vector_is_text_of_a_length_that_isn_t_known_and_converts_to_no_number()
    {
        const string query = "SELECT p.spot AS n FROM shop.places AS p";

        Assert.Null(SaidOf("varchar(100)", query));
        Assert.Null(SaidOf("nvarchar(max)", query));
        // The bytes it is stored in, which the server takes for its own type.
        Assert.Null(SaidOf("varbinary(20)", query));
        Assert.StartsWith("vector(3) doesn't convert", SaidOf("varbinary(21)", query), StringComparison.Ordinal);
        Assert.StartsWith("vector(3) doesn't convert", SaidOf("int", query), StringComparison.Ordinal);
    }

    [Theory]
    // The function gives either nvarchar(4000) or nvarchar(max), or json, by an argument whose type nothing here says.
    [InlineData("SELECT json_query(ISNULL(p.code, dbo.elsewhere(1))) AS n FROM shop.places AS p")]
    [InlineData("SELECT dbo.elsewhere(1) AS n")]
    public void Nothing_is_said_of_a_column_whose_type_isn_t_known(string query)
    {
        Assert.Null(SaidOf("varchar(10)", query));
        Assert.Null(SaidOf("int", query));
    }

    [Theory]
    [InlineData("json_query(o.extras)", "json_query(o.settings)", "nvarchar(4000)", "a value of nvarchar(max) is cut short")]
    [InlineData("o.doc", "o.settings", "nvarchar(max)", "json doesn't convert to it without a CAST, so a call that returns it as json fails, even with no rows (11538)")]
    [InlineData("o.total", "GETDATE()", "int", "datetime doesn't convert to it without a CAST, so a call that returns it as datetime fails, even with no rows (11538)")]
    public void Each_path_is_judged_by_the_type_it_returns_whichever_comes_first(string one, string other, string declared, string said)
    {
        static string Paths(string a, string b) => $"IF RAND() > 0.5 SELECT {a} AS n FROM shop.orders AS o; ELSE SELECT {b} AS n FROM shop.orders AS o";

        Assert.Equal(said, SaidOf(declared, Paths(one, other)));
        Assert.Equal(said, SaidOf(declared, Paths(other, one)));
    }
}
