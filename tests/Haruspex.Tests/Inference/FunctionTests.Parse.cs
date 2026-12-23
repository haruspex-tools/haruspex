using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// PARSE and TRY_PARSE, observed in the differential tests' FunctionObservationTests.Parse.cs.
public partial class FunctionTests
{
    /// <summary>A procedure reading <paramref name="call"/> over a nullable and a never-null text, beside an alias type for each.</summary>
    private static IrDocument Parsing(string call) => InferProcedure.Infer(
        "dbo.p",
        ("types.sql", "CREATE TYPE dbo.code FROM varchar(9);\nGO\nCREATE TYPE dbo.tally FROM int;"),
        ("tables.sql", "CREATE TABLE dbo.entry (id int NOT NULL PRIMARY KEY, written varchar(20) NOT NULL, spare nvarchar(20) NULL, code dbo.code NOT NULL, old text NOT NULL, n int NOT NULL, mark uniqueidentifier NOT NULL);"),
        ("p.sql", $"CREATE PROCEDURE dbo.p @culture nvarchar(10) AS SELECT {call} AS a FROM dbo.entry;"));

    [Theory]
    // Parse_is_the_target_type_and_null_only_for_null_text_and_try_parse_also_for_text_it_cannot_read.
    [InlineData("PARSE(written AS int)", "int")]
    [InlineData("PARSE(spare AS int)", "int nullable-column")]
    [InlineData("PARSE(written AS decimal(9,2))", "numeric(9,2)")]
    [InlineData("PARSE(written AS decimal)", "numeric(18,0)")]
    [InlineData("PARSE(written AS float(24))", "real")]
    [InlineData("PARSE(code AS smallmoney)", "smallmoney")]
    [InlineData("PARSE(written AS datetime2(3))", "datetime2(3)")]
    [InlineData("TRY_PARSE(written AS date)", "date failed-conversion")]
    [InlineData("TRY_PARSE(spare AS time)", "time(7) nullable-column failed-conversion")]
    [InlineData("TRY_PARSE('1' AS int)", "int failed-conversion")]
    [InlineData("COALESCE(TRY_PARSE(written AS int), 0)", "int")]
    // A_null_culture_is_an_error_for_parse_and_try_parse_never_null: no reason of the culture's, a NULL literal's or a parameter's.
    [InlineData("PARSE(written AS int USING 'en-GB')", "int")]
    [InlineData("PARSE(written AS int USING @culture)", "int")]
    [InlineData("PARSE(written AS int USING spare)", "int")]
    [InlineData("PARSE(written AS int USING NULL)", "int")]
    [InlineData("TRY_PARSE(written AS int USING @culture)", "int failed-conversion")]
    public void A_parsed_text_is_of_the_target_type_and_null_as_the_text_is(string call, string expected) => Assert.Equal(expected, Typed(Parsing(call), "a"));

    [Theory]
    // Parse_and_try_parse_refuse_other_targets_and_anything_but_characters.
    [InlineData("PARSE(written AS bit)")]
    [InlineData("TRY_PARSE(written AS varchar(9))")]
    [InlineData("PARSE(written AS uniqueidentifier)")]
    [InlineData("PARSE(written AS dbo.tally)")]
    [InlineData("TRY_PARSE(written AS sysname)")]
    public void What_sql_server_refuses_to_parse_is_unknown_and_says_so(string call)
    {
        var doc = Parsing(call);
        Unknown(doc, "a");
        Assert.Contains(": SQL Server refuses", Why(doc, "a"), StringComparison.Ordinal);
    }

    [Theory]
    // Parse_and_try_parse_refuse_other_targets_and_anything_but_characters.
    [InlineData("PARSE(n AS int)", "int", 8116)]
    [InlineData("TRY_PARSE(mark AS int)", "uniqueidentifier", 8116)]
    [InlineData("PARSE(NULL AS int)", "NULL", 8116)]
    [InlineData("PARSE(written AS int USING n)", "int as argument 2", 8116)]
    [InlineData("PARSE(old AS int)", "text", 8116)]
    public void A_parse_of_anything_but_characters_is_not_typed(string call, string given, int error) => AssertRefused(Parsing(call), call, given, error);

    [Fact]
    public void A_culture_or_a_text_not_modelled_makes_the_parse_unknown()
    {
        Unknown(Parsing("PARSE((SELECT written FROM dbo.entry FOR JSON PATH) AS int)"), "a");
        Unknown(Parsing("PARSE(written AS int USING SQL_VARIANT_PROPERTY(n, 'BaseType'))"), "a");
    }
}
