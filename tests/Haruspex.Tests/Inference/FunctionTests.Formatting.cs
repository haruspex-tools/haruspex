using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

public partial class FunctionTests
{
    [Fact]
    public void Format_is_nvarchar_4000_out_of_range_and_null_with_its_value()
    {
        // Format_is_nvarchar_4000_of_a_number_or_a_date_and_null_for_a_null_value_or_a_format_it_cannot_apply: a NULL format is the
        // default one, and a culture it doesn't know is an error, so only the value's reasons are its arguments'.
        var doc = Procedure("""
            SELECT FORMAT(n, 'N') AS a, FORMAT(v, 'N') AS b, FORMAT(da, ns, nm) AS c, FORMAT(f, vm) AS d, FORMAT(dto, N'o', 'en-US') AS e,
                   FORMAT(m, s) AS g, FORMAT(tm, 'hh') AS h
            FROM dbo.t;
            """);
        Assert.Equal("nvarchar(4000) out-of-range", Typed(doc, "a"));
        Assert.Equal("nvarchar(4000) nullable-column out-of-range", Typed(doc, "b"));
        Assert.Equal("nvarchar(4000) out-of-range", Typed(doc, "c"));
        Assert.Equal("nvarchar(4000) out-of-range", Typed(doc, "d"));
        Assert.Equal("nvarchar(4000) nullable-column out-of-range", Typed(doc, "e"));
        Assert.Equal("nvarchar(4000) out-of-range", Typed(doc, "g"));
        Assert.Equal("nvarchar(4000) nullable-column out-of-range", Typed(doc, "h"));

        // Its text depends on the session's language when no culture is given, so no value or range is claimed.
        var facets = Assert.IsType<IrScalar>(Field(doc, "a").Type).Facets;
        Assert.Null(facets?.Values);
        Assert.Null(facets?.Min);
    }

    [Fact]
    public void A_format_call_the_server_refuses_when_it_is_created_is_not_modelled()
    {
        // Format_refuses_a_value_that_is_not_a_number_or_a_date_and_a_format_or_culture_that_is_not_a_string.
        Refused("FORMAT(s, 'x')", "varchar(10) as argument 1", 8116);
        Refused("FORMAT(CAST(1 AS bit), 'x')", "bit as argument 1", 8116);
        Refused("FORMAT(NEWID(), 'x')", "uniqueidentifier as argument 1", 8116);
        Refused("FORMAT(NULL, 'x')", "NULL as argument 1", 8116);
        Refused("FORMAT(n, NULL)", "NULL as argument 2", 8116);
        Refused("FORMAT(n, n)", "int as argument 2", 8116);
        Refused("FORMAT(n, 'N', n)", "int as argument 3", 8116);
        Refused("FORMAT(CAST(0x01 AS varbinary(4)), 'x')", "varbinary(4) as argument 1", 8116);
        Unknown(Procedure("SELECT FORMAT(n, 'N', NULL) AS k FROM dbo.t;"), "k");
    }

    [Fact]
    public void Rand_is_a_float_null_only_with_its_seed_or_when_the_seed_may_overflow_int()
    {
        // Rand_is_a_float_null_only_for_a_null_seed_or_one_that_overflows_int.
        var doc = Procedure("""
            SELECT RAND() AS a, RAND(n) AS b, RAND(v) AS c, RAND(NULL) AS d, RAND(bi) AS e, RAND(d) AS f, RAND(s) AS g, RAND(ti) AS h,
                   RAND(2147483647) AS k, RAND(2147483648) AS l
            FROM dbo.t;
            """);
        Assert.Equal("float", Typed(doc, "a"));
        Assert.Equal("float", Typed(doc, "b"));
        Assert.Equal("float nullable-column", Typed(doc, "c"));
        Assert.Equal("float null-literal", Typed(doc, "d"));
        Assert.Equal("float nullable-column arithmetic-overflow", Typed(doc, "e"));
        Assert.Equal("float arithmetic-overflow", Typed(doc, "f"));
        Assert.Equal("float arithmetic-overflow", Typed(doc, "g"));
        Assert.Equal("float", Typed(doc, "h"));
        Assert.Equal("float", Typed(doc, "k"));
        Assert.Equal("float arithmetic-overflow", Typed(doc, "l"));
        Refused("RAND(da)", "date", 206);

        // From 0 and below 1, which a float's bounds can't hold exactly once the value is written with fewer digits.
        Assert.Equal((null, null, null), Range(doc, "a"));
    }

    [Fact]
    public void Rand_filtered_in_a_derived_table_is_proved_as_any_value_is_not_computed_again()
    {
        // Rand_is_computed_once_for_each_call_in_a_query_not_for_each_row: a filter on it proves what it says.
        var doc = Procedure("SELECT x.r FROM (SELECT RAND(bi) AS r FROM dbo.t) AS x WHERE x.r IS NOT NULL;");
        Assert.Equal("float", Typed(doc, "r"));
    }

    [Fact]
    public void Checksum_and_binary_checksum_are_int_never_null_whatever_their_arguments_hold()
    {
        // Checksum_and_binary_checksum_are_int_never_null_even_over_only_nulls.
        var doc = Procedure("""
            SELECT CHECKSUM(n) AS a, CHECKSUM(v, ns, nm) AS b, BINARY_CHECKSUM(v) AS c, BINARY_CHECKSUM(*) AS d, CHECKSUM(*) AS e,
                   CHECKSUM(CAST(NULL AS int)) AS f, BINARY_CHECKSUM(v, NULL) AS g, CHECKSUM(da, d, f, tm) AS h
            FROM dbo.t;
            """);
        foreach (var name in new[] { "a", "b", "c", "d", "e", "f", "g", "h" })
            Assert.Equal("int", Typed(doc, name));
    }

    [Fact]
    public void A_checksum_the_server_refuses_when_it_is_created_is_not_modelled()
    {
        // Checksum_and_binary_checksum_are_int_never_null_even_over_only_nulls: CHECKSUM refuses xml and the NULL literal, and
        // BINARY_CHECKSUM skips them, refusing only a call of nothing else.
        Refused("CHECKSUM(NULL)", "NULL", 8116);
        Refused("CHECKSUM(n, NULL)", "NULL as argument 2", 8116);
        Refused("CHECKSUM(CAST(s AS xml))", "xml", 8116);
        Refused("BINARY_CHECKSUM(NULL)", "NULL", 8184);

        var doc = Procedure("""
            SELECT BINARY_CHECKSUM(CAST(s AS xml), NULL) AS e, BINARY_CHECKSUM(CAST(s AS xml), n) AS f
            FROM dbo.t;
            """);
        Unknown(doc, "e");
        Assert.Equal("int", Typed(doc, "f"));
    }

    [Fact]
    public void Isnumeric_is_an_int_of_0_or_1_never_null()
    {
        // Isnumeric_is_an_int_of_0_or_1_never_null_even_for_null.
        var doc = Procedure("""
            SELECT ISNUMERIC(s) AS a, ISNUMERIC(nm) AS b, ISNUMERIC(NULL) AS c, ISNUMERIC(v) AS d, ISNUMERIC(m) AS e, ISNUMERIC(dt) AS f,
                   ISNUMERIC(CAST(1 AS bit)) AS g, ISNUMERIC(NEWID()) AS h
            FROM dbo.t;
            """);
        foreach (var name in new[] { "a", "b", "c", "d", "e", "f", "g", "h" })
        {
            Assert.Equal("int", Typed(doc, name));
            Assert.Equal(("0", "1", "ISNUMERIC"), Range(doc, name));
        }

        Refused("ISNUMERIC(da)", "date", 8116);
        Refused("ISNUMERIC(d2)", "datetime2(3)", 8116);
        Refused("ISNUMERIC(dto)", "datetimeoffset(4)", 8116);
        Refused("ISNUMERIC(tm)", "time(2)", 8116);
    }
}
