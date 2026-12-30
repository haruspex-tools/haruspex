using System.Globalization;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// Where a value of <c>char(n)</c>, <c>nchar(n)</c> or <c>binary(n)</c> is claimed to be n long, and where at most n (decision 0285). What the server does with each
/// form is in <c>ExactLengthObservationTests</c>, whose claims are checked against it.
/// </summary>
public class ExactLengthTests
{
    private static IrDocument Selected(string body, params (string, string)[] more) => InferProcedure.Infer(
        "dbo.p",
        [("t.sql", "CREATE TABLE dbo.t (id int NOT NULL, cw char(5) NOT NULL, ck char(5) NULL, bw binary(5) NOT NULL, bk binary(5) NULL, nw nchar(5) NOT NULL, x xml NOT NULL, made AS CAST('a' AS char(5)), kept AS CAST('a' AS char(5)) PERSISTED NOT NULL);"),
            ("v.sql", "CREATE VIEW dbo.seen AS SELECT CAST('a' AS char(5)) AS made FROM dbo.t AS t;"),
            ("p.sql", $"CREATE PROCEDURE dbo.p AS {body}"), .. more]);

    private static string Length(IrDocument doc)
    {
        AllTyped(doc);
        return Assert.IsType<IrScalar>(Field(doc, "c").Type).Facets switch
        {
            { Length: { IsFixed: true, Value: var n } } => n.ToString(CultureInfo.InvariantCulture),
            { Length.Value: var n, MinLength.Value: var least } => string.Create(CultureInfo.InvariantCulture, $"{least}..{n}"),
            { Length.Value: var n } => string.Create(CultureInfo.InvariantCulture, $"<={n}"),
            _ => "any",
        };
    }

    [Theory]
    // Converted from another type or length, or made of the type.
    [InlineData("CAST(t.id AS binary(5))", "5")]
    [InlineData("CAST(t.bk AS binary(7))", "7")]
    [InlineData("CAST(t.ck AS nchar(5))", "4..5")]
    [InlineData("CAST(CAST(t.bk AS binary(7)) AS binary(5))", "5")]
    [InlineData("t.x.value('(/a)[1]', 'binary(5)')", "5")]
    [InlineData("CHAR(65)", "1")]
    // Its own type: as the value is.
    [InlineData("CAST(t.bw AS binary(5))", "5")]
    [InlineData("CAST(t.bk AS binary(5))", "<=5")]
    [InlineData("CONVERT(binary(5), t.bk, 1)", "<=5")]
    // One of several: exact where each is, or is of another type.
    [InlineData("CASE WHEN t.id > 1 THEN t.bw ELSE CAST(0x01 AS binary(5)) END", "5")]
    [InlineData("CASE WHEN t.id > 1 THEN t.bw ELSE t.bk END", "<=5")]
    [InlineData("COALESCE(t.bk, t.bw)", "<=5")]
    [InlineData("CASE WHEN t.id > 1 THEN t.nw ELSE CAST(N'a' AS nchar(5)) END", "4..5")]
    [InlineData("LAG(t.bw, 1, 0x01) OVER (ORDER BY t.id)", "5")]
    [InlineData("LAG(t.bk, 1, t.bw) OVER (ORDER BY t.id)", "<=5")]
    [InlineData("LAG(t.cw, 1, 'a') OVER (ORDER BY t.id)", "5")]
    [InlineData("LEFT_SHIFT(t.bw, 1)", "5")]
    [InlineData("LEFT_SHIFT(t.bk, 1)", "<=5")]
    // A sum is as long as what it adds.
    [InlineData("t.bw + t.bw", "10")]
    [InlineData("t.bw + t.bk", "<=10")]
    [InlineData("t.nw + t.nw", "9..10")]
    [InlineData("t.nw + CAST(N'a' AS nchar(5))", "9..10")]
    [InlineData("CAST(N'a' AS nchar(5)) + CAST(N'a' AS nchar(5))", "8..10")]
    // Only a table's own column is as it is under COLLATE.
    [InlineData("t.cw COLLATE Latin1_General_BIN2", "5")]
    [InlineData("t.ck COLLATE Latin1_General_BIN2", "<=5")]
    [InlineData("t.made COLLATE Latin1_General_BIN2", "<=5")]
    [InlineData("t.kept COLLATE Latin1_General_BIN2", "<=5")]
    [InlineData("(SELECT s.made COLLATE Latin1_General_BIN2 FROM dbo.seen AS s)", "<=5")]
    [InlineData("CAST('a' AS char(5)) COLLATE Latin1_General_BIN2", "<=5")]
    public void An_expression_is_as_long_as_the_values_it_is_made_of(string expression, string length) =>
        Assert.Equal(length, Length(Selected($"SELECT {expression} AS c FROM dbo.t AS t;")));

    [Theory]
    [InlineData("binary(5)", "<=5")]
    [InlineData("nchar(5)", "<=5")]
    [InlineData("char(5)", "5")]
    public void A_value_of_openjson_a_variable_a_parameter_a_call_and_a_declared_result_may_be_short_but_for_a_char(string type, string length)
    {
        var json = $"OPENJSON(N'{{}}') WITH (v {type}) AS j";

        Assert.Equal(length, Length(Selected($"SELECT j.v AS c FROM {json};")));
        Assert.Equal(length, Length(Selected($"DECLARE @v {type}; SELECT @v = j.v FROM {json}; SELECT @v AS c;")));
        Assert.Equal(length, Length(Selected($"SELECT dbo.f(t.id) AS c FROM dbo.t AS t;", ("f.sql", $"CREATE FUNCTION dbo.f(@i int) RETURNS {type} AS BEGIN RETURN NULL; END;"))));
        Assert.Equal(length, Length(Selected($"EXEC (N'SELECT 1') WITH RESULT SETS ((c {type}));")));
        Assert.Equal(length, Length(InferProcedure.Infer("dbo.p", ("p.sql", $"CREATE PROCEDURE dbo.p @v {type} AS SELECT @v AS c;"))));
        Assert.Equal(length, Length(Selected($"DECLARE @v {type}; EXEC dbo.q @v OUTPUT; SELECT @v AS c;", ("q.sql", $"CREATE PROCEDURE dbo.q @v {type} OUTPUT AS SET @v = NULL;"))));
    }

    [Theory]
    [InlineData("binary(5) NOT NULL", "5")]
    [InlineData("binary(5) NULL", "<=5")]
    [InlineData("varbinary(9) NOT NULL", "<=5")]
    [InlineData("varbinary(max) NULL", "5")]
    public void A_whole_value_stored_in_a_temporary_table_may_be_cut_but_in_a_max_column_or_one_never_null(string type, string length) =>
        Assert.Equal(length, Length(Selected($"CREATE TABLE #t (c {type}); INSERT #t SELECT t.bw FROM dbo.t AS t; SELECT x.c FROM #t AS x;")));

    [Theory]
    [InlineData("SELECT t.bw AS c FROM dbo.t AS t UNION ALL SELECT t.bk FROM dbo.t AS t;", "<=5")]
    [InlineData("SELECT CAST(0x01 AS binary(3)) AS c UNION ALL SELECT t.bk FROM dbo.t AS t;", "<=5")]
    [InlineData("SELECT CAST(0x01 AS binary(3)) AS c UNION ALL SELECT t.bw FROM dbo.t AS t;", "5")]
    [InlineData("SELECT CAST(N'a' AS nchar(3)) AS c UNION ALL SELECT t.nw FROM dbo.t AS t;", "4..5")]
    [InlineData("SELECT t.bw AS c FROM dbo.t AS t UNION ALL SELECT CAST(0x AS varbinary(9)) FROM dbo.t AS t;", "<=9")]
    public void A_set_operation_is_exact_only_where_each_query_is_or_is_padded(string body, string length) =>
        Assert.Equal(length, Length(Selected(body)));

    [Fact]
    public void An_output_parameter_is_checked_as_its_type_when_it_is_sent_and_as_at_most_that_when_it_comes_back()
    {
        var doc = InferProcedure.Infer("dbo.p", ("p.sql", "CREATE PROCEDURE dbo.p @b binary(5) OUTPUT, @n nchar(5) OUTPUT, @c char(5) OUTPUT AS SET @b = NULL;"));
        var declared = doc.Objects[0].Parameters.Select(p => Assert.IsType<IrScalar>(p.Type).Facets!.Length!.IsFixed);

        Assert.All(declared, Assert.True);
        Assert.Contains("z.instanceof(Buffer).check(z.maxLength(5))", Returned(ZodEmitter.Emit(doc).Expected()), StringComparison.Ordinal);
        Assert.Contains("v.instance(Buffer), v.maxLength(5)", Returned(ValibotEmitter.Emit(doc).Expected()), StringComparison.Ordinal);

        static string Returned(string module) => module[module.IndexOf("what its OUTPUT parameters hold", StringComparison.Ordinal)..];
    }
}
