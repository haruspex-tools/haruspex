namespace Haruspex.DifferentialTests;

// PARSE and TRY_PARSE: their types, when each is NULL, what each refuses, and what a culture changes. Inference's README.md,
// "Conversions: `CAST`, `CONVERT`, assignments and arguments", gives the rules.
public partial class FunctionObservationTests
{
    [Theory]
    [InlineData("tinyint", "tinyint")]
    [InlineData("smallint", "smallint")]
    [InlineData("int", "int")]
    [InlineData("bigint", "bigint")]
    [InlineData("decimal", "numeric(18,0)")]
    [InlineData("decimal(9,2)", "numeric(9,2)")]
    [InlineData("numeric(38,10)", "numeric(38,10)")]
    [InlineData("float", "float")]
    [InlineData("float(24)", "real")]
    [InlineData("real", "real")]
    [InlineData("money", "money")]
    [InlineData("smallmoney", "smallmoney")]
    [InlineData("date", "date")]
    [InlineData("time", "time(7)")]
    [InlineData("time(3)", "time(3)")]
    [InlineData("datetime", "datetime")]
    [InlineData("smalldatetime", "smalldatetime")]
    [InlineData("datetime2", "datetime2(7)")]
    [InlineData("datetime2(0)", "datetime2(0)")]
    [InlineData("datetimeoffset(4)", "datetimeoffset(4)")]
    public async Task Parse_is_the_target_type_and_null_only_for_null_text_and_try_parse_also_for_text_it_cannot_read(string target, string described)
    {
        Assert.Equal($"a {described}, b {described}", await Describe($"SELECT PARSE('1' AS {target}) AS a, TRY_PARSE('1' AS {target}) AS b"));

        // Text that can't be read is an error (9819) under the caller's options too, and NULL from TRY_PARSE.
        var good = target is "time" or "time(3)" ? "10:00" : target.Contains("date", StringComparison.Ordinal) ? "2026-01-02" : "12";
        foreach (var options in new[] { "", OptionsOff })
        {
            Assert.Equal(9819, (await Run([], $"{options}SELECT PARSE('no such value' AS {target} USING 'en-US') AS v;")).Error);
            Assert.Equal(
                "a,b,c,d,e: 1,1,1,0,0",
                (await Run([], $"""
                    {options}SELECT IIF(PARSE(t AS {target}) IS NULL, 1, 0) AS a, IIF(TRY_PARSE(t AS {target}) IS NULL, 1, 0) AS b, IIF(TRY_PARSE('no such value' AS {target}) IS NULL, 1, 0) AS c,
                           IIF(PARSE('{good}' AS {target} USING 'en-US') IS NULL, 1, 0) AS d, IIF(TRY_PARSE(N'{good}' AS {target} USING 'en-US') IS NULL, 1, 0) AS e
                    FROM (VALUES (CAST(NULL AS varchar(20)))) AS x (t);
                    """)).ToString());
        }
    }

    [Fact]
    public async Task A_null_culture_is_an_error_for_parse_and_try_parse_never_null()
    {
        // Whatever the text, a NULL one included, and under the caller's options.
        foreach (var function in new[] { "PARSE('1' AS int USING {0})", "TRY_PARSE('1' AS int USING {0})", "PARSE(CAST(NULL AS varchar(9)) AS int USING {0})", "TRY_PARSE(CAST(NULL AS varchar(9)) AS int USING {0})" })
        {
            foreach (var culture in new[] { "NULL", "@none", "'no culture'" })
            {
                foreach (var options in new[] { "", OptionsOff })
                {
                    var batch = $"{options}DECLARE @none nvarchar(9); SELECT {function.Replace("{0}", culture, StringComparison.Ordinal)} AS v;";
                    Assert.Equal((batch, 9818), (batch, (await Run([], batch)).Error));
                }
            }
        }

        // The culture, or without one the session's language, says which value is read, and so whether TRY_PARSE gives NULL.
        Assert.Equal("a,b,c: 1.50,15.00,1", (await Run([], "SELECT PARSE('1,5' AS decimal(9,2) USING 'de-DE') AS a, PARSE('1,5' AS decimal(9,2) USING 'en-US') AS b, IIF(TRY_PARSE('13/02/2026' AS date USING 'en-US') IS NULL, 1, 0) AS c;")).ToString());
        Assert.Equal("a,b: 2,15.00", (await Run([], "SET LANGUAGE British; SELECT MONTH(PARSE('01/02/2026' AS date)) AS a, PARSE('1,5' AS decimal(9,2)) AS b;")).ToString());
        Assert.Equal("a,b: 1,1.50", (await Run([], "SET LANGUAGE us_english; DECLARE @m int = MONTH(PARSE('01/02/2026' AS date)); SET LANGUAGE German; SELECT @m AS a, PARSE('1,5' AS decimal(9,2)) AS b;")).ToString());

        // One statement reads it in one language throughout, so a COALESCE that reads it twice finds what it found.
        Assert.Equal(
            "n,nulls: 2000,0",
            (await Run([], "SELECT COUNT(*) AS n, SUM(IIF(COALESCE(TRY_PARSE(CASE WHEN value % 2 = 0 THEN 'x' ELSE CAST(value AS varchar(9)) END AS int), 0) IS NULL, 1, 0)) AS nulls FROM GENERATE_SERIES(1, 2000);")).ToString());
    }

    [Fact]
    public async Task Parse_and_try_parse_refuse_other_targets_and_anything_but_characters()
    {
        Assert.Equal("a,b: 1,1", (await Run([], "SELECT PARSE('1' AS int) AS a, TRY_PARSE('1' AS int) AS b;")).ToString());
        foreach (var function in new[] { "PARSE", "TRY_PARSE" })
        {
            foreach (var target in new[] { "bit", "varchar(9)", "nvarchar(max)", "uniqueidentifier", "xml", "binary(4)", "sql_variant", "sysname" })
                Assert.Equal((target, 10761), (target, (await Run([], $"SELECT {function}('1' AS {target}) AS v;")).Error));

            // An alias type is read as text, and refused as a target.
            Assert.Equal(10761, (await Run(["CREATE TYPE dbo.parsed_count FROM int;"], $"SELECT {function}('1' AS dbo.parsed_count) AS v;")).Error);
            Assert.Equal("v: 1", (await Run(["CREATE TYPE dbo.parsed_text FROM nvarchar(9);"], $"DECLARE @t dbo.parsed_text = N'1'; SELECT {function}(@t AS int) AS v;")).ToString());
            foreach (var text in new[] { "1", "NULL", "CAST('1' AS text)", "CAST(N'1' AS ntext)", "CAST('1' AS xml)", "CAST('1' AS sql_variant)", "CAST(0x31 AS varbinary(4))", "NEWID()", "GETDATE()" })
                Assert.Equal((text, 8116), (text, (await Run([], $"SELECT {function}({text} AS int) AS v;")).Error));
            foreach (var text in new[] { "CAST('1' AS char(3))", "CAST('1' AS varchar(max))", "CAST(N'1' AS nchar(3))", "CAST(N'1' AS nvarchar(max))" })
                Assert.Equal("v: 1", (await Run([], $"SELECT {function}({text} AS int) AS v;")).ToString());
            Assert.NotNull((await Run([], $"SELECT {function}('1' AS int USING 1) AS v;")).Error);
        }
    }
}
