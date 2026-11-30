using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server does with <c>PIVOT</c> and <c>UNPIVOT</c>, observed and kept as tests: the rules haruspex's reading of them
/// rests on (Haruspex.SqlServer.Inference, README "PIVOT and UNPIVOT"). Which columns each gives and how they are named, what a
/// pivoted aggregate holds where no row matches, how many rows each returns, what an unpivot's name column holds, and what each
/// refuses. Each test creates what it needs in a write session, rolled back. Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public class PivotObservationTests(SqlServerFixture server)
{
    private Task<CallOutcome> Run(string call) => ObservedCall.Run(server, [Rows], call);

    /// <summary>
    /// Six orders: north in 2025 and 2026, south in 2025, a NULL region in 2026, east in 2024 and in a NULL year. Two part rows:
    /// one with every column set but saddles, one with only frames.
    /// </summary>
    private const string Rows = """
        CREATE TABLE dbo.obs_order (order_id int NOT NULL PRIMARY KEY, region varchar(10) NULL, yr int NULL, total decimal(9,2) NOT NULL, qty int NOT NULL, label varchar(20) NOT NULL);
        INSERT INTO dbo.obs_order VALUES (1, 'north', 2025, 10.50, 1, 'a'), (2, 'north', 2026, 20.00, 2, 'b'), (3, 'south', 2025, 5.00, 3, 'c'),
            (4, NULL, 2026, 7.00, 4, 'd'), (5, 'east', 2024, 1.00, 5, 'e'), (6, 'east', NULL, 2.00, 6, 'f');
        CREATE TABLE dbo.obs_parts (order_id int NOT NULL PRIMARY KEY, wheels int NULL, frames int NOT NULL, saddles int NULL, wide bigint NULL,
            v10 varchar(10) NULL, v20 varchar(20) NULL, c10 varchar(10) COLLATE Latin1_General_BIN NULL, d1 decimal(9,2) NULL, n1 numeric(9,2) NULL);
        INSERT INTO dbo.obs_parts VALUES (1, 2, 1, NULL, 5, 'x', 'y', 'q', 1.5, 2.5), (2, NULL, 3, NULL, NULL, NULL, NULL, NULL, NULL, NULL);
        """;

    private const string Orders = "FROM (SELECT region, yr, total, qty FROM dbo.obs_order) AS s";

    private async Task<string> Select(string query) => (await Run(query)).ToString();

    /// <summary>What SQL Server describes a query's columns as: each name and type, in order.</summary>
    private async Task<string> Described(string query) =>
        (await Run($"SELECT STRING_AGG(CONCAT(name, ' ', system_type_name), '; ') WITHIN GROUP (ORDER BY column_ordinal) AS described FROM sys.dm_exec_describe_first_result_set(N'{query.Replace("'", "''", StringComparison.Ordinal)}', NULL, 0);")).ToString();

    private async Task<int?> Error(string query) => (await Run(query)).Error;

    // ---- PIVOT -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_pivot_gives_its_grouping_columns_then_one_for_each_in_name()
    {
        // Every input column the aggregate and FOR don't read is grouped by, in order; then the IN columns, typed by the aggregate.
        Assert.Equal(
            "described: region varchar(10); qty int; 2025 decimal(38,2); 2026 decimal(38,2)",
            await Described($"SELECT * {Orders} PIVOT (SUM(total) FOR yr IN ([2025], [2026])) AS p"));
        Assert.Equal("described: region varchar(10); 2025 int", await Described("SELECT * FROM (SELECT region, yr, qty FROM dbo.obs_order) AS s PIVOT (COUNT(qty) FOR yr IN ([2025])) AS p"));
        Assert.Equal("described: region varchar(10); 2025 bigint", await Described("SELECT * FROM (SELECT region, yr, qty FROM dbo.obs_order) AS s PIVOT (COUNT_BIG(qty) FOR yr IN ([2025])) AS p"));
        Assert.Equal(
            "described: 2025 int; 2026 decimal(38,6); 2027 decimal(9,2); 2028 float",
            await Described("SELECT a.[2025], b.[2026], c.[2027], d.[2028] FROM (SELECT yr, qty FROM dbo.obs_order) AS s PIVOT (AVG(qty) FOR yr IN ([2025])) AS a, (SELECT yr, total FROM dbo.obs_order) AS t PIVOT (AVG(total) FOR yr IN ([2026])) AS b, (SELECT yr, total FROM dbo.obs_order) AS u PIVOT (MAX(total) FOR yr IN ([2027])) AS c, (SELECT yr, qty FROM dbo.obs_order) AS v PIVOT (STDEV(qty) FOR yr IN ([2028])) AS d"));
    }

    [Fact]
    public async Task A_pivot_groups_by_every_column_it_does_not_name_and_returns_no_row_over_no_rows()
    {
        // One row per region over every input row: the NULL region is a group, and east, whose years are 2024 and NULL, matches
        // no IN name but is still a group.
        Assert.Equal(
            "region,2025,2026: null,null,7.00;east,null,null;north,10.50,20.00;south,5.00,null",
            await Select($"SELECT p.region, p.[2025], p.[2026] FROM (SELECT region, yr, total FROM dbo.obs_order) AS s PIVOT (SUM(total) FOR yr IN ([2025], [2026])) AS p ORDER BY p.region;"));

        // With nothing to group by, one row over any rows and none over none, unlike an aggregate without GROUP BY.
        Assert.Equal("2025: 15.50", await Select("SELECT * FROM (SELECT yr, total FROM dbo.obs_order) AS s PIVOT (SUM(total) FOR yr IN ([2025])) AS p;"));
        Assert.Equal("2025,2026: ", await Select("SELECT * FROM (SELECT yr, qty FROM dbo.obs_order WHERE 1 = 0) AS s PIVOT (COUNT(qty) FOR yr IN ([2025], [2026])) AS p;"));
    }

    [Fact]
    public async Task A_pivot_column_with_no_matching_row_is_null_but_a_count_is_zero()
    {
        Assert.Equal(
            "region,c,b,s,a,m,d,v: null,0,0,null,null,null,null,null;east,0,0,null,null,null,null,null;north,1,1,1,1,1,null,0;south,1,1,3,3,3,null,0",
            await Select("""
                SELECT c.region, c.[2025] AS c, b.[2025] AS b, s.[2025] AS s, a.[2025] AS a, m.[2025] AS m, d.[2025] AS d, v.[2025] AS v
                FROM (SELECT region, yr, qty FROM dbo.obs_order) AS i PIVOT (COUNT(qty) FOR yr IN ([2025])) AS c
                JOIN (SELECT region, yr, qty FROM dbo.obs_order) AS j PIVOT (COUNT_BIG(qty) FOR yr IN ([2025])) AS b ON EXISTS (SELECT b.region INTERSECT SELECT c.region)
                JOIN (SELECT region, yr, qty FROM dbo.obs_order) AS k PIVOT (SUM(qty) FOR yr IN ([2025])) AS s ON EXISTS (SELECT s.region INTERSECT SELECT c.region)
                JOIN (SELECT region, yr, qty FROM dbo.obs_order) AS l PIVOT (AVG(qty) FOR yr IN ([2025])) AS a ON EXISTS (SELECT a.region INTERSECT SELECT c.region)
                JOIN (SELECT region, yr, qty FROM dbo.obs_order) AS n PIVOT (MAX(qty) FOR yr IN ([2025])) AS m ON EXISTS (SELECT m.region INTERSECT SELECT c.region)
                JOIN (SELECT region, yr, qty FROM dbo.obs_order) AS o PIVOT (STDEV(qty) FOR yr IN ([2025])) AS d ON EXISTS (SELECT d.region INTERSECT SELECT c.region)
                JOIN (SELECT region, yr, qty FROM dbo.obs_order) AS q PIVOT (VARP(qty) FOR yr IN ([2025])) AS v ON EXISTS (SELECT v.region INTERSECT SELECT c.region)
                ORDER BY c.region;
                """));
    }

    [Fact]
    public async Task A_pivot_column_is_named_as_its_in_item_is_written()
    {
        // The name is the text between the brackets; each value converts to the FOR column's type, so each is 2025.
        Assert.Equal(
            "described: region varchar(10); 02025 int;  2025 int; +2025 int",
            await Described("SELECT * FROM (SELECT region, yr, qty FROM dbo.obs_order) AS s PIVOT (SUM(qty) FOR yr IN ([02025], [ 2025], [+2025])) AS p"));
        Assert.Equal(
            "region,02025, 2025,+2025: north,1,1,1",
            await Select("SELECT * FROM (SELECT region, yr, qty FROM dbo.obs_order) AS s PIVOT (SUM(qty) FOR yr IN ([02025], [ 2025], [+2025])) AS p WHERE p.region = 'north';"));

        // Two names of one value are two columns over the same rows, not refused.
        Assert.Equal("region,2025,02025: north,10.50,10.50", await Select("SELECT * FROM (SELECT region, yr, total FROM dbo.obs_order) AS s PIVOT (SUM(total) FOR yr IN ([2025], [02025])) AS p WHERE p.region = 'north';"));
    }

    [Fact]
    public async Task A_pivot_matches_its_for_column_under_the_columns_collation()
    {
        // Under a case-insensitive collation [a] collects 'A' rows too; under a binary one only 'a'. Which rows a cell
        // aggregates changes, its type doesn't.
        Assert.Equal("a,B: 3,4", await Select("SELECT * FROM (SELECT label COLLATE Latin1_General_CI_AS AS label, qty FROM (VALUES ('A', 1), ('a', 2), ('b', 4)) AS v (label, qty)) AS s PIVOT (SUM(qty) FOR label IN ([a], [B])) AS p;"));
        Assert.Equal("a: 2", await Select("SELECT * FROM (SELECT label COLLATE Latin1_General_BIN AS label, qty FROM (VALUES ('A', 1), ('a', 2)) AS v (label, qty)) AS s PIVOT (SUM(qty) FOR label IN ([a])) AS p;"));
    }

    [Fact]
    public async Task The_input_of_pivot_and_unpivot_is_seen_by_the_operator_alone()
    {
        Assert.Equal(4104, await Error($"SELECT s.region {Orders} PIVOT (SUM(total) FOR yr IN ([2025])) AS p;"));
        Assert.Equal(4104, await Error("SELECT s.order_id FROM (SELECT order_id, wheels, saddles FROM dbo.obs_parts) AS s UNPIVOT (n FOR c IN (wheels, saddles)) AS u;"));
    }

    [Fact]
    public async Task A_pivot_or_unpivot_after_a_join_reads_the_whole_join()
    {
        // Both sides' columns are the input, so two of one name are refused.
        Assert.Equal(8156, await Error("SELECT * FROM dbo.obs_order AS o JOIN dbo.obs_parts AS op ON op.order_id = o.order_id PIVOT (SUM(total) FOR yr IN ([2025])) AS p;"));
        Assert.Equal(8156, await Error("SELECT * FROM dbo.obs_parts AS op JOIN dbo.obs_order AS o ON o.order_id = op.order_id UNPIVOT (n FOR c IN (wheels, saddles)) AS u;"));
        Assert.Equal(
            "described: order_id int; region varchar(10); qty int; label varchar(20); pid int; frames int; 2025 decimal(38,2)",
            await Described("SELECT * FROM dbo.obs_order AS o JOIN (SELECT order_id AS pid, frames FROM dbo.obs_parts) AS op ON op.pid = o.order_id PIVOT (SUM(total) FOR yr IN ([2025])) AS p"));
    }

    [Fact]
    public async Task Pivot_refuses_a_name_given_twice()
    {
        Assert.Equal(8156, await Error($"SELECT * {Orders} PIVOT (SUM(total) FOR yr IN ([2025], [2025])) AS p;"));
        Assert.Equal(8156, await Error("SELECT * FROM (SELECT region, label, qty FROM dbo.obs_order) AS s PIVOT (SUM(qty) FOR label IN ([a], [A])) AS p;"));
        Assert.Equal(8156, await Error("SELECT * FROM (SELECT region, label, qty FROM dbo.obs_order) AS s PIVOT (SUM(qty) FOR label IN ([a], [a ])) AS p;"));

        // A leading space makes another name, and another value: ' b' matches no label.
        Assert.Equal("region,a, b: north,1,null", await Select("SELECT * FROM (SELECT region, label, qty FROM dbo.obs_order) AS s PIVOT (SUM(qty) FOR label IN ([a], [ b])) AS p WHERE p.region = 'north';"));

        // An IN name equal to any input column's, in any case: a grouping column, the aggregated one, the FOR column, even
        // where its conversion would fail too.
        Assert.Equal(265, await Error($"SELECT * {Orders} PIVOT (SUM(total) FOR yr IN ([REGION])) AS p;"));
        Assert.Equal(265, await Error("SELECT * FROM (SELECT region, label, qty FROM dbo.obs_order) AS s PIVOT (SUM(qty) FOR label IN ([label])) AS p;"));
        Assert.Equal(265, await Error("SELECT * FROM (SELECT region, label, qty FROM dbo.obs_order) AS s PIVOT (SUM(qty) FOR label IN ([QTY])) AS p;"));
        Assert.Equal(265, await Error($"SELECT * {Orders} PIVOT (SUM(total) FOR yr IN ([yr])) AS p;"));
    }

    [Fact]
    public async Task Pivot_refuses_an_aggregate_that_is_not_invariant_to_nulls()
    {
        Assert.Equal(406, await Error($"SELECT * {Orders} PIVOT (CHECKSUM_AGG(qty) FOR yr IN ([2025])) AS p;"));

        // COUNT(*), DISTINCT and an expression are not in the grammar.
        Assert.Equal(102, await Error($"SELECT * {Orders} PIVOT (COUNT(*) FOR yr IN ([2025])) AS p;"));
        Assert.Equal(156, await Error($"SELECT * {Orders} PIVOT (SUM(DISTINCT qty) FOR yr IN ([2025])) AS p;"));
        Assert.Equal(102, await Error($"SELECT * {Orders} PIVOT (SUM(qty + 1) FOR yr IN ([2025])) AS p;"));
        Assert.Equal(102, await Error($"SELECT * {Orders} PIVOT (SUM(qty) FOR yr + 1 IN ([2025])) AS p;"));
    }

    [Fact]
    public async Task Pivot_refuses_an_in_name_that_does_not_convert_to_the_for_columns_type()
    {
        foreach (var name in new[] { "[x]", "[2025.0]", "[0x10]", "[null]" })
            Assert.Equal(8114, await Error($"SELECT * {Orders} PIVOT (SUM(total) FOR yr IN ({name})) AS p;"));

        // Against a string FOR column, [NULL] is the string 'NULL', which matches nothing.
        Assert.Equal("yr,north,NULL: 2025,10.50,null", await Select("SELECT * FROM (SELECT region, yr, total FROM dbo.obs_order) AS s PIVOT (SUM(total) FOR region IN ([north], [NULL])) AS p WHERE p.yr = 2025;"));
    }

    // ---- UNPIVOT ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Unpivot_gives_the_other_columns_then_the_value_then_the_name()
    {
        Assert.Equal(
            "described: order_id int; v10 varchar(10); qty int; part nvarchar(128)",
            await Described("SELECT * FROM (SELECT order_id, wheels, frames, v10 FROM dbo.obs_parts) AS s UNPIVOT (qty FOR part IN (wheels, frames)) AS u"));
    }

    [Fact]
    public async Task Unpivot_drops_a_null_and_gives_a_row_for_each_other_value()
    {
        // Row 2's wheels and saddles are NULL, so it gives one row; saddles alone gives none at all.
        Assert.Equal(
            "order_id,qty,part: 1,2,wheels;1,1,frames;2,3,frames",
            await Select("SELECT * FROM (SELECT order_id, wheels, frames, saddles FROM dbo.obs_parts) AS s UNPIVOT (qty FOR part IN (wheels, frames, saddles)) AS u;"));
        Assert.Equal("order_id,qty,part: ", await Select("SELECT * FROM (SELECT order_id, saddles FROM dbo.obs_parts) AS s UNPIVOT (qty FOR part IN (saddles)) AS u;"));
    }

    [Fact]
    public async Task Unpivot_names_each_value_by_its_column_as_the_input_declares_it()
    {
        // As the table declares them, whatever their case in the IN list.
        Assert.Equal(
            "order_id,part: 1,wheels;1,frames;2,frames",
            await Select("SELECT u.order_id, u.part FROM dbo.obs_parts AS o UNPIVOT (qty FOR part IN (WHEELS, [Frames], saddles)) AS u;"));

        // As a derived table's select list writes them, and as a CTE's column list does.
        Assert.Equal(
            "order_id,part: 1,WHEELS;1,Frames;2,Frames",
            await Select("SELECT u.order_id, u.part FROM (SELECT order_id, WHEELS, Frames FROM dbo.obs_parts) AS s UNPIVOT (qty FOR part IN (wheels, frames)) AS u;"));
        Assert.Equal(
            "Id,part: 1,W;1,F;2,F",
            await Select("WITH c (Id, W, F) AS (SELECT order_id, wheels, frames FROM dbo.obs_parts) SELECT u.Id, u.part FROM c UNPIVOT (n FOR part IN (w, f)) AS u;"));
    }

    [Fact]
    public async Task Unpivot_refuses_columns_of_different_types_even_of_one_family()
    {
        foreach (var columns in new[] { "wheels, wide", "v10, v20", "d1, n1", "v10, c10" })
            Assert.Equal(8167, await Error($"SELECT * FROM dbo.obs_parts UNPIVOT (v FOR c IN ({columns})) AS u;"));

        // Of one type, length and collation, it is that type.
        Assert.Equal(
            "described: order_id int; v varchar(10); c nvarchar(128)",
            await Described("SELECT * FROM (SELECT order_id, v10, CAST(v20 AS varchar(10)) AS v20 FROM dbo.obs_parts) AS s UNPIVOT (v FOR c IN (v10, v20)) AS u"));
    }

    [Fact]
    public async Task Unpivot_refuses_a_column_it_cannot_find_or_a_name_given_twice()
    {
        Assert.Equal(277, await Error("SELECT * FROM dbo.obs_parts UNPIVOT (v FOR c IN (wheels, wheels)) AS u;"));
        Assert.Equal(265, await Error("SELECT * FROM dbo.obs_parts UNPIVOT (order_id FOR c IN (wheels, saddles)) AS u;"));
        Assert.Equal(265, await Error("SELECT * FROM dbo.obs_parts UNPIVOT (v FOR order_id IN (wheels, saddles)) AS u;"));
        Assert.Equal(8156, await Error("SELECT * FROM dbo.obs_parts UNPIVOT (v FOR v IN (wheels, saddles)) AS u;"));
        Assert.Equal(207, await Error("SELECT * FROM dbo.obs_parts UNPIVOT (v FOR c IN (absent)) AS u;"));
        Assert.Equal(107, await Error("SELECT * FROM dbo.obs_parts UNPIVOT (v FOR c IN (u.wheels)) AS u;"));
    }
}
