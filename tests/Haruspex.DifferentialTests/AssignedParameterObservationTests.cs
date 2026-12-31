using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What a parameter holds once its body has changed it, by each way of assigning a variable, in a multi-statement function, a scalar function, a
/// procedure and an <c>OUTPUT</c> parameter's caller: the value last given, or the argument until then. Each test creates what it needs in a write session, rolled back. Observed on
/// SQL Server 2025 RTM-CU10.
/// </summary>
public class AssignedParameterObservationTests(SqlServerFixture server)
{
    private const string Table = "CREATE TABLE dbo.obs_one (id int NOT NULL PRIMARY KEY, n int NOT NULL CHECK (n BETWEEN 5 AND 9)); INSERT dbo.obs_one VALUES (1, 6);";

    private const string Read = "(SELECT @p AS a FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)";

    /// <summary>What each kind of module gives for its <c>@p</c>, called with <paramref name="argument"/>, after <paramref name="change"/>.</summary>
    private async Task<string[]> Given(string type, string change, string argument)
    {
        string[] setup =
        [
            Table,
            $"CREATE FUNCTION dbo.obs_rows (@p {type}) RETURNS @r TABLE (v nvarchar(max) NULL) AS BEGIN {change} INSERT @r VALUES ({Read}); RETURN; END;",
            $"CREATE FUNCTION dbo.obs_value (@p {type}) RETURNS nvarchar(max) AS BEGIN {change} RETURN {Read}; END;",
            $"CREATE PROCEDURE dbo.obs_call @p {type} AS SET NOCOUNT ON; {change} SELECT {Read} AS v;",
            $"CREATE PROCEDURE dbo.obs_out @p {type} OUTPUT AS SET NOCOUNT ON; {change}",
        ];
        string[] calls =
        [
            $"DECLARE @a {type} = {argument}; SELECT m.v FROM dbo.obs_rows(@a) AS m;",
            $"DECLARE @a {type} = {argument}; SELECT dbo.obs_value(@a) AS v;",
            $"DECLARE @a {type} = {argument}; EXEC dbo.obs_call @a;",
            $"DECLARE @p {type} = {argument}; EXEC dbo.obs_out @p OUTPUT; SELECT {Read} AS v;",
        ];
        var given = new List<string>();
        foreach (var call in calls)
            given.Add((await ObservedCall.Run(server, setup, call, errorsAsMessages: false)).ToString());
        return [.. given.Distinct()];
    }

    /// <summary>Each way of assigning a variable, with the value it gives in place of <c>{0}</c> and the type in place of <c>{1}</c>.</summary>
    private static readonly string[] Ways =
    [
        "SET @p = {0};",
        "SELECT @p = {0};",
        "SELECT @p = {0} FROM dbo.obs_one;",
        "IF (SELECT COUNT(*) FROM dbo.obs_one) = 1 SET @p = {0};",
        "DECLARE @i int = 0; WHILE @i < 2 BEGIN SET @p = {0}; SET @i += 1; END;",
        "DECLARE @s TABLE (c {1} NULL); INSERT @s VALUES ({0}); DECLARE c CURSOR LOCAL FOR SELECT s.c FROM @s AS s; OPEN c; FETCH NEXT FROM c INTO @p;",
        "DECLARE @s TABLE (c {1} NULL); INSERT @s VALUES (NULL); UPDATE @s SET @p = {0};",
        "DECLARE @s TABLE (c {1} NULL); INSERT @s VALUES (NULL); UPDATE @s SET @p = c = {0};",
    ];

    [Theory]
    [InlineData("int", "5", "NULL", "v: {}")]
    [InlineData("bit", "1", "NULL", "v: {}")]
    [InlineData("int", "5", "77", """v: {"a":77}""")]
    [InlineData("varchar(10)", "'x'", "'yy'", """v: {"a":"yy"}""")]
    [InlineData("json", """'{"a":1}'""", """'{"b":"x"}'""", """v: {"a":{"b":"x"}}""")]
    [InlineData("nvarchar(max)", """N'{"a":1}'""", """N'{"b":"x"}'""", """v: {"a":"{\"b\":\"x\"}"}""")]
    [InlineData("vector(2)", "'[1,2]'", "CAST('[3,4]' AS vector(2))", """v: {"a":[3.0000000e+000,4.0000000e+000]}""")]
    public async Task A_parameter_holds_what_the_body_last_gave_it_however_it_was_assigned(string type, string argument, string value, string expected)
    {
        await server.NeedsAnyInAsync(type);
        // A scalar function that assigns a vector from a query of a table is created, and every call of it fails (8117), so it gives nothing to compare.
        foreach (var way in Ways.Where(w => !type.StartsWith("vector", StringComparison.Ordinal) || !w.Contains("{0} FROM", StringComparison.Ordinal)))
        {
            var change = way.Replace("{0}", value, StringComparison.Ordinal).Replace("{1}", type, StringComparison.Ordinal);
            Assert.Equal((change, expected), (change, Assert.Single(await Given(type, change, argument))));
        }
    }

    [Theory]
    [InlineData("", "5", """v: {"a":5}""")]
    [InlineData("SELECT @p = NULL FROM dbo.obs_one WHERE id = 2;", "5", """v: {"a":5}""")]
    [InlineData("SET @p += NULL;", "5", "v: {}")]
    [InlineData("DECLARE @q int; SELECT @p = @q, @q = @p;", "5", "v: {}")]
    [InlineData("DECLARE @k int = @p; SET @p = NULL; SET @p = @k;", "5", """v: {"a":5}""")]
    [InlineData("IF @p IS NULL SET @p = 7;", "NULL", """v: {"a":7}""")]
    [InlineData("IF @p IS NULL SET @p = 7;", "5", """v: {"a":5}""")]
    [InlineData("DECLARE c CURSOR LOCAL FOR SELECT @p; SET @p = NULL; OPEN c; FETCH NEXT FROM c INTO @p;", "5", """v: {"a":5}""")]
    [InlineData("SET @p = NULL; DECLARE c CURSOR LOCAL FOR SELECT @p; SET @p = 5; OPEN c; FETCH NEXT FROM c INTO @p;", "5", "v: {}")]
    public async Task A_parameter_holds_its_argument_until_the_body_assigns_it(string change, string argument, string expected) =>
        Assert.Equal(expected, Assert.Single(await Given("int", change, argument)));

    /// <summary>A reader without <c>UNMASK</c> is given a masked column's default, outside the CHECK of the argument's column.</summary>
    [Fact]
    public async Task A_parameter_given_a_masked_column_holds_its_mask_whatever_its_argument_was()
    {
        string[] setup =
        [
            "CREATE TABLE dbo.obs_sheet (id int NOT NULL PRIMARY KEY, n int NOT NULL CHECK (n BETWEEN 5 AND 9), hidden int MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.obs_sheet VALUES (1, 5, 6);",
            $"CREATE FUNCTION dbo.obs_masked (@p int) RETURNS @r TABLE (v nvarchar(max) NULL) AS BEGIN SELECT @p = t.hidden FROM dbo.obs_sheet AS t; INSERT @r VALUES ({Read}); RETURN; END;",
            "CREATE USER obs_changed_reader WITHOUT LOGIN; GRANT SELECT TO obs_changed_reader;",
        ];
        const string call = "SELECT m.v FROM dbo.obs_sheet AS s CROSS APPLY dbo.obs_masked(s.n) AS m;";

        Assert.Equal("""v: {"a":6}""", (await ObservedCall.Run(server, setup, call, errorsAsMessages: false)).ToString());
        Assert.Equal("""v: {"a":0}""", (await ObservedCall.Run(server, setup, $"EXECUTE AS USER = 'obs_changed_reader'; {call} REVERT;", errorsAsMessages: false)).ToString());
    }
}
