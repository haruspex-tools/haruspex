using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// The one spelling of the date and time types that the IR's readers and both emitters read a scalar's <c>sql</c> by
/// (decision 0041).
/// </summary>
public class IrDateTimesTests
{
    [Theory]
    [InlineData("date", "date", null)]
    [InlineData("time(7)", "time", 7)]
    [InlineData("datetime2(0)", "datetime2", 0)]
    [InlineData("datetimeoffset(3)", "datetimeoffset", 3)]
    [InlineData("datetime", "datetime", null)]
    [InlineData("smalldatetime", "smalldatetime", null)]
    [InlineData("datetime2", "datetime2", null)]
    public void A_date_and_time_type_gives_its_name_and_the_scale_written_after_it(string sql, string name, int? scale) =>
        Assert.Equal((name, scale), IrDateTimes.Spelt(sql));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("time(8)")]
    [InlineData("DATETIME2(3)")]
    [InlineData("datetime2(3) ")]
    [InlineData("timestamp")]
    public void A_type_not_spelt_as_decision_0041_writes_it_gives_no_name(string? sql) =>
        Assert.Null(IrDateTimes.Spelt(sql).Name);
}
