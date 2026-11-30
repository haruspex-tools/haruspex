using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server does with a result column that has no name, observed and kept as tests: the rules decision 0159 rests on.
/// The server sends such a column with an empty name, describes it with none, and takes it by position wherever a position is
/// enough; where a name is needed it refuses the query. What a caller receives under that empty name is each driver's own
/// business: <c>MssqlDriverObservationTests.UnnamedColumns.cs</c> observes the mssql driver's. Observed on SQL Server 2025
/// RTM-CU10.
/// </summary>
public class UnnamedColumnObservationTests(SqlServerFixture server)
{
    private Task<CallOutcome> Run(string[] setup, string call) => ObservedCall.Run(server, setup, call, errorsAsMessages: false);

    /// <summary>A procedure whose result has two unnamed columns between two named ones, the second unnamed one NULL.</summary>
    private const string Mixed = "CREATE PROCEDURE dbo.obs_unnamed AS SELECT 1 AS a, 2 + 0, 'x' AS b, CAST(NULL AS int);";

    /// <summary>The names SQL Server describes a query's columns by, <c>(none)</c> for a column without one.</summary>
    private async Task<string> Names(string query) =>
        (await Run([], $"SELECT STRING_AGG(ISNULL(name, '(none)'), ';') WITHIN GROUP (ORDER BY column_ordinal) AS name FROM sys.dm_exec_describe_first_result_set(N'{query};', NULL, 0);")).ToString();

    [Fact]
    public async Task An_unnamed_column_is_described_without_a_name_in_its_place() =>
        Assert.Equal("name: a;(none);b;(none)", await Names("SELECT 1 AS a, 2 + 0, 3 AS b, COUNT(*) FROM sys.objects"));

    // SqlClient gives each the name "": what a reader by name makes of them is its own choice, which haruspex doesn't model.
    [Fact]
    public async Task An_unnamed_column_arrives_with_an_empty_name() =>
        Assert.Equal("a,,b,: 1,2,x,null", (await Run([Mixed], "EXEC dbo.obs_unnamed;")).ToString());

    [Fact]
    public async Task Union_takes_its_first_query_s_names_so_a_later_alias_names_nothing() =>
        Assert.Equal("name: (none);b", await Names("SELECT 1 + 0, 2 AS b UNION ALL SELECT 3 AS a, 4 + 0"));

    [Fact]
    public async Task Insert_exec_takes_unnamed_columns_by_position() =>
        Assert.Equal("x,y,z,w: 1,2,x,null", (await Run([Mixed], """
            DECLARE @t TABLE (x int, y int, z varchar(1), w int);
            INSERT INTO @t EXEC dbo.obs_unnamed;
            SELECT * FROM @t;
            """)).ToString());

    [Theory]
    [InlineData("SELECT 1 + 0 FOR JSON PATH;")]
    [InlineData("SELECT 1 + 0 FROM sys.objects FOR JSON AUTO;")]
    public async Task For_json_refuses_an_unnamed_column(string query) => Assert.Equal(13605, (await Run([], query)).Error);

    [Theory]
    [InlineData("SELECT * FROM (SELECT 1 + 0) AS d;")]
    [InlineData("SELECT COUNT(*) FROM (SELECT 1 + 0 AS x, 2 + 0) AS d;")]
    [InlineData("WITH c AS (SELECT 1 + 0 AS a, 2 + 0) SELECT c.a FROM c;")]
    public async Task A_derived_table_or_cte_refuses_an_unnamed_column(string query) => Assert.Equal(8155, (await Run([], query)).Error);

    [Theory]
    [InlineData("SELECT d.a, d.b FROM (SELECT 1 + 0, 2 + 0) AS d (a, b);", "a,b: 1,2")]
    [InlineData("WITH c (a, b) AS (SELECT 1 + 0, 2 + 0) SELECT c.a, c.b FROM c;", "a,b: 1,2")]
    public async Task A_column_list_names_what_the_query_leaves_unnamed(string query, string expected) =>
        Assert.Equal(expected, (await Run([], query)).ToString());

    [Fact]
    public async Task A_view_refuses_an_unnamed_column_unless_its_column_list_names_it()
    {
        Assert.Equal(4511, (await Run([], "EXEC (N'CREATE VIEW dbo.obs_unnamed_view AS SELECT 1 + 0 AS a, 2 + 0;');")).Error);
        Assert.Equal("a,b: 1,2", (await Run(["CREATE VIEW dbo.obs_unnamed_view (a, b) AS SELECT 1 + 0, 2 + 0;"], "SELECT * FROM dbo.obs_unnamed_view;")).ToString());
    }

    [Theory]
    [InlineData("SELECT 1 AS [];")]
    [InlineData("SELECT 1 AS '';")]
    [InlineData("SELECT '' = 1;")]
    [InlineData("SELECT 1 + 0 AS a, 2 + 0 INTO #made;")]
    public async Task No_column_may_be_named_empty_so_no_name_is_ever_the_empty_one(string query) =>
        Assert.Equal(1038, (await Run([], query)).Error);
}
