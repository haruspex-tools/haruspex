using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>What SQL Server gives of a binary and a <c>datetime</c>, and that it stores in no binary (257), is what haruspex warns of (docs/decisions/0296).</summary>
public class BinaryAndDateTimeObservationTests(SqlServerFixture server)
{
    private static readonly string[] Binaries = ["varbinary(9)", "binary(9)", "varbinary(max)"];

    private static readonly string[] Dates = ["datetime", "smalldatetime"];

    private static readonly string[] Signs = ["+", "-"];

    private static readonly string[] Forms =
    [
        "DECLARE @l {0}, @r {1}; SET @l {2}= @r", "DECLARE @l {0}, @r {1}; SET @l = @l {2} @r", "DECLARE @l {0}, @r {1}; SET @l = @r {2} @l", "DECLARE @l {0}, @r {1}; SELECT @l {2}= @r",
        "DECLARE @l {0}, @r {1}; SET @r {2}= @l", "DECLARE @l {0}, @r {1}; SET @r = @l {2} @r", "DECLARE @l {0}, @r {1}; UPDATE dbo.k SET @l {2}= @r", "DECLARE @t TABLE (c {0}, e {1}); UPDATE @t SET c {2}= e",
        "DECLARE @t TABLE (c {0}); DECLARE @r {1}; UPDATE @t SET c {2}= @r", "DECLARE @t TABLE (c {0}); DECLARE @r {1}; UPDATE @t SET c {2}= @r, c = 0x01",
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_binary_that_stores_what_it_and_a_datetime_give_is_refused(int level) =>
        await RefusedModules.Compared(server, "CREATE TABLE dbo.k (id int NOT NULL PRIMARY KEY, v int NULL);", [.. from form in Forms
            from binary in Binaries
            from date in Dates
            from op in Signs
            select form.Replace("{0}", binary, StringComparison.Ordinal).Replace("{1}", date, StringComparison.Ordinal).Replace("{2}", op, StringComparison.Ordinal)], level, least: 12);

    [Fact]
    public async Task A_binary_and_a_datetime_give_the_datetime_s_own_type()
    {
        foreach (var binary in Binaries)
        {
            foreach (var date in Dates)
            {
                var (b, d) = ($"CAST(NULL AS {binary})", $"CAST(NULL AS {date})");
                Assert.Equal($"a {date}, b {date}, c {date}, d {date}", await FirstResultSet.Describe(server, $"SELECT {b} + {d} AS a, {b} - {d} AS b, {d} + {b} AS c, {d} - {b} AS d"));
            }
        }
    }
}
