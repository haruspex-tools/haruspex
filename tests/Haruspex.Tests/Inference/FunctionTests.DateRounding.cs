namespace Haruspex.Tests.Inference;

public partial class FunctionTests
{
    [Fact]
    public void Datetrunc_and_date_bucket_keep_the_dates_type_and_are_null_as_the_date_or_the_width_is()
    {
        // Datetrunc_and_date_bucket_keep_the_dates_type_and_are_null_only_for_a_null_date_or_width. The origin's NULL doesn't count.
        var doc = Procedure("""
            SELECT DATETRUNC(month, da) AS a, DATETRUNC(minute, tm) AS b, DATETRUNC(day, dto) AS c, DATE_BUCKET(week, 1, d2) AS d,
                   DATE_BUCKET(day, v, sdt) AS e, DATE_BUCKET(hour, 2, dt, dt) AS f, DATETRUNC(month, s) AS h
            FROM dbo.t;
            """);
        Assert.Equal("date", Typed(doc, "a"));
        Assert.Equal("time(2) nullable-column", Typed(doc, "b"));
        Assert.Equal("datetimeoffset(4) nullable-column", Typed(doc, "c"));
        Assert.Equal("datetime2(3)", Typed(doc, "d"));
        Assert.Equal("smalldatetime nullable-column nullable-column", Typed(doc, "e"));
        Assert.Equal("datetime", Typed(doc, "f"));
        Refused("DATE_BUCKET(day, 2, da, d2)", "datetime2(3) as argument 4", 8116);
        Unknown(doc, "h");
    }

    [Fact]
    public void Switchoffset_and_todatetimeoffset_are_datetimeoffset_of_the_dates_fractional_digits()
    {
        // Switchoffset_and_todatetimeoffset_are_datetimeoffset_of_the_dates_fractional_digits.
        var doc = Procedure("""
            SELECT SWITCHOFFSET(da, '+01:00') AS a, SWITCHOFFSET(dt, n) AS b, SWITCHOFFSET(sdt, '+01:00') AS c, SWITCHOFFSET(dto, s) AS d,
                   TODATETIMEOFFSET(d2, '+01:00') AS e, TODATETIMEOFFSET(tm, ns) AS f, SWITCHOFFSET(s, '+01:00') AS g
            FROM dbo.t;
            """);
        Assert.Equal("datetimeoffset(7)", Typed(doc, "a"));
        Assert.Equal("datetimeoffset(3) arithmetic-overflow", Typed(doc, "b"));
        Assert.Equal("datetimeoffset(0) nullable-column", Typed(doc, "c"));
        Assert.Equal("datetimeoffset(4) nullable-column", Typed(doc, "d"));
        Assert.Equal("datetimeoffset(3)", Typed(doc, "e"));
        Assert.Equal("datetimeoffset(2) nullable-column nullable-column", Typed(doc, "f"));
        Unknown(doc, "g");

        // A number of minutes is converted to smallint, which an int may overflow, but a tinyint or a literal can't.
        var narrow = Procedure("SELECT SWITCHOFFSET(dto, ti) AS a, TODATETIMEOFFSET(d2, -300) AS b, DATE_BUCKET(day, m, da) AS c FROM dbo.t;");
        Assert.Equal("datetimeoffset(4) nullable-column", Typed(narrow, "a"));
        Assert.Equal("datetimeoffset(3)", Typed(narrow, "b"));
        Assert.Equal("date arithmetic-overflow", Typed(narrow, "c"));
    }

    [Theory]
    // Date_bucket_takes_a_width_that_always_fits_an_int_and_is_null_for_a_wider_one_under_the_callers_ansi_warnings_off.
    [InlineData("t.sm", false)]
    [InlineData("t.d90", false)]
    [InlineData("t.d112", false)]
    [InlineData("2147483647", false)]
    [InlineData("1.5", false)]
    [InlineData("1e0", false)]
    [InlineData("t.i", false)]
    [InlineData("t.d100", true)]
    [InlineData("t.m", true)]
    [InlineData("t.f", true)]
    [InlineData("t.bi", true)]
    [InlineData("2147483648", true)]
    public void Date_bucket_may_be_null_unless_its_width_always_fits_an_int(string width, bool mayBeNull)
    {
        var doc = Procedure($"""
            DECLARE @t TABLE (sm smallmoney NOT NULL, d90 decimal(9,0) NOT NULL, d112 decimal(11,2) NOT NULL, d100 decimal(10,0) NOT NULL, m money NOT NULL, f float NOT NULL,
                              i int NOT NULL, bi bigint NOT NULL, da date NOT NULL);
            SELECT DATE_BUCKET(day, {width}, t.da) AS a FROM @t AS t;
            """);

        Assert.Equal(mayBeNull ? "date arithmetic-overflow" : "date", Typed(doc, "a"));
    }

    [Fact]
    public void At_time_zone_is_datetimeoffset_of_the_dates_fractional_digits_null_only_as_the_date_or_zone_is()
    {
        // At_time_zone_is_datetimeoffset_of_the_dates_fractional_digits_and_null_only_for_a_null_date_or_zone. A date past the
        // range is held at its end, so nothing overflows; a date, time, string or number is refused.
        var doc = Procedure("""
            SELECT d2 AT TIME ZONE 'UTC' AS a, dt AT TIME ZONE ns AS b, sdt AT TIME ZONE 'UTC' AS c, dto AT TIME ZONE s AS d,
                   (d21 AT TIME ZONE 'UTC') AT TIME ZONE 'GMT Standard Time' AS e
            FROM dbo.t;
            """);
        Assert.Equal("datetimeoffset(3)", Typed(doc, "a"));
        Assert.Equal("datetimeoffset(3) nullable-column", Typed(doc, "b"));
        Assert.Equal("datetimeoffset(0) nullable-column", Typed(doc, "c"));
        Assert.Equal("datetimeoffset(4) nullable-column", Typed(doc, "d"));
        Assert.Equal("datetimeoffset(1) nullable-column", Typed(doc, "e"));
        Refused("da AT TIME ZONE 'UTC'", "date as argument 1", 8116);
        Refused("tm AT TIME ZONE 'UTC'", "time(2) as argument 1", 8116);
        Refused("s AT TIME ZONE 'UTC'", "varchar(10) as argument 1", 8116);
        Refused("d2 AT TIME ZONE n", "int as argument 2", 8116);
    }

    [Fact]
    public void Isdate_is_an_int_0_or_1_never_null_even_of_a_null()
    {
        // Isdate_is_an_int_never_null, Isdate_and_isjson_give_0_or_1_and_isjson_null_for_null.
        var doc = Procedure("SELECT ISDATE(ns) AS a, ISDATE(NULL) AS b, ISDATE(dt) AS c FROM dbo.t;");
        Assert.Equal("int", Typed(doc, "a"));
        Assert.Equal(("0", "1", "ISDATE"), Range(doc, "a"));
        Assert.Equal(("0", "1", "ISDATE"), Range(doc, "b"));
        Assert.Equal("int", Typed(doc, "b"));
        Assert.Equal("int", Typed(doc, "c"));
        Refused("ISDATE(da)", "date", 8116);
    }
}
