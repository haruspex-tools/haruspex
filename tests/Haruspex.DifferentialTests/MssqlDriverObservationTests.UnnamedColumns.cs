using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

// What the mssql driver makes of result columns without a name, through request.execute as a generated function calls it. The
// driver keys a row by column name, and SQL Server sends an unnamed column with the name "" (UnnamedColumnObservationTests), so
// every unnamed column lands on the key "". Its rule is in lib/tedious/request.js, the row handler of execute (and of every call
// of its other back end; query and batch in this one keep a null before the first value, which no test here shows): a column whose key already holds a value that is not null nor undefined joins it in an
// array; otherwise it takes the key, overwriting a null. So a NULL before the first value is lost. IrKeyedRow follows this rule
// (decision 0159).
public partial class MssqlDriverObservationTests
{
    /// <summary>The rows of the one result set of a procedure with <paramref name="body"/>, and the keys its columns are described by.</summary>
    private async Task<string> Unnamed(string body)
    {
        var calls = await MssqlDriver.RunAsync(
            server,
            null,
            [$"CREATE PROCEDURE dbo.obs_driver_unnamed AS {body}"],
            [new("call", ParseJson: false, Procedure: "dbo.obs_driver_unnamed", Parameters: new Dictionary<string, object?>())],
            TestContext.Current.CancellationToken);
        var call = Assert.Single(calls);
        Assert.Null(call.Error);
        var set = Assert.Single(call.Recordsets);
        return $"{string.Join(",", set.Columns.Select(c => $"'{c}'"))}: {string.Join(" ", set.Rows.Select(Compact))}";
    }

    [Theory]
    [InlineData("SELECT COUNT(*) FROM sys.objects WHERE 1 = 0;", """'': {"":0}""")]
    [InlineData("SELECT CAST(NULL AS int);", """'': {"":null}""")]
    [InlineData("SELECT 1 AS a, CAST(NULL AS int);", """'a','': {"a":1,"":null}""")]
    public async Task One_unnamed_column_is_the_value_of_the_key_empty_null_included(string body, string expected) =>
        Assert.Equal(expected, await Unnamed(body));

    [Theory]
    [InlineData("SELECT 1 + 0, 2 + 0;", """'': {"":[1,2]}""")]
    [InlineData("SELECT 1 + 0, 2 + 0, 3 + 0;", """'': {"":[1,2,3]}""")]
    [InlineData("SELECT 1 AS a, 2 + 0, 'x' AS b, 3 + 0;", """'a','','b': {"a":1,"":[2,3],"b":"x"}""")]
    [InlineData("SELECT 1 + 0, CAST(NULL AS int);", """'': {"":[1,null]}""")]
    [InlineData("SELECT 1 + 0, CAST(NULL AS int), 3 + 0;", """'': {"":[1,null,3]}""")]
    public async Task Several_unnamed_columns_after_a_value_are_an_array_in_order_nulls_kept(string body, string expected) =>
        Assert.Equal(expected, await Unnamed(body));

    [Theory]
    [InlineData("SELECT CAST(NULL AS int), 2 + 0;", """'': {"":2}""")]
    [InlineData("SELECT CAST(NULL AS int), CAST(NULL AS int);", """'': {"":null}""")]
    [InlineData("SELECT CAST(NULL AS int), 2 + 0, 3 + 0;", """'': {"":[2,3]}""")]
    public async Task A_null_before_the_first_value_of_several_unnamed_columns_is_lost(string body, string expected) =>
        Assert.Equal(expected, await Unnamed(body));

    [Fact]
    public async Task So_the_shape_of_several_unnamed_columns_may_change_from_row_to_row()
    {
        Assert.Equal(
            """'': {"":11} {"":[2,12]}""",
            await Unnamed("SELECT CASE WHEN v.x = 1 THEN NULL ELSE v.x END, v.x + 10 FROM (VALUES (1), (2)) AS v(x) ORDER BY v.x;"));
    }
}
