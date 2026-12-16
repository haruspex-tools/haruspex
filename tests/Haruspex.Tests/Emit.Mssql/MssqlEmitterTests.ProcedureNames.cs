using Haruspex.Emit.Mssql;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Mssql;

/// <summary>
/// A procedure is executed by its name with every part in brackets, each <c>]</c> doubled, which the driver accepts and the server reads
/// as the parts the IR's id holds (docs/decisions/0222-a-procedure-is-executed-by-its-name-with-every-part-bracketed.md).
/// </summary>
public partial class MssqlEmitterTests
{
    [Theory]
    [InlineData("shop.get_order", "[shop].[get_order]")]
    [InlineData("lab.two words", "[lab].[two words]")]
    [InlineData("my lab.items", "[my lab].[items]")]
    [InlineData("la-b.get-order", "[la-b].[get-order]")]
    [InlineData("lab.order;2x", "[lab].[order;2x]")]
    [InlineData("lab.say\"hi", "[lab].[say\"hi]")]
    [InlineData("lab.[get.item]", "[lab].[get.item]")]
    [InlineData("[l.ab].[a]]b]", "[l.ab].[a]]b]")]
    [InlineData("[l[ab].[a[b]", "[l[ab].[a[b]")]
    [InlineData("lab. lead", "[lab].[ lead]")]
    [InlineData("trail .plain", "[trail ].[plain]")]
    [InlineData("[trail ].plain", "[trail ].[plain]")]
    [InlineData("get_order", "[get_order]")]
    [InlineData("db.shop.get_order", "[db].[shop].[get_order]")]
    [InlineData("[a]]].[]]b]", "[a]]].[]]b]")]
    [InlineData("[]].[]", "[]].[]")]
    public void A_procedure_is_executed_by_its_name_with_every_part_bracketed(string id, string executed)
    {
        var ts = MssqlEmitter.Emit(Document(new IrObject(id, "GetOrder", IrObjectKind.Procedure, "p.sql:1:1", [], [Rows]))).Expected();

        Assert.Equal($"request.execute('{executed.Replace("'", "\\'", StringComparison.Ordinal)}')", System.Text.RegularExpressions.Regex.Match(ts, @"request\.execute\([^\n]*").Value);
    }

    [Fact]
    public void A_procedure_s_id_stays_as_it_is_in_what_the_function_says()
    {
        var ts = MssqlEmitter.Emit(Document(new IrObject("lab.two words", "TwoWords", IrObjectKind.Procedure, "p.sql:1:1", [Parameter("@id", Int)], [Rows]))).Expected();

        Assert.Contains("Calls lab.two words.", ts, StringComparison.Ordinal);
        Assert.Contains("new ParameterError('lab.two words', issues)", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_query_file_is_still_run_through_sp_executesql_by_that_name()
    {
        var query = new IrObject("sql/two words.sql", "TwoWords", IrObjectKind.Query, "sql/two words.sql:1:1", [], [Rows]) { Text = "SELECT 1 AS n;" };

        Assert.Contains("request.execute('sys.sp_executesql')\n", MssqlEmitter.Emit(Document(query)).Expected(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("lab.[get")]
    [InlineData("lab.[a]b]")]
    [InlineData("lab.a]b")]
    [InlineData("lab.")]
    [InlineData(".plain")]
    [InlineData("lab..plain")]
    [InlineData("")]
    [InlineData("a.b.c.d.e")]
    [InlineData("lab.[x]y")]
    public void A_procedure_whose_id_does_not_split_into_bracketed_parts_is_refused(string id)
    {
        // Only a hand-written IR holds one: haruspex writes a part with a dot or a bracket in it, or a space at its end, in brackets,
        // each ] doubled.
        var diagnostics = MssqlEmitter.Emit(Document(new IrObject(id, "GetOrder", IrObjectKind.Procedure, "p.sql:1:1", [], [Rows]))).Diagnostics;

        Assert.Equal(
            $"haruspex: error HAR5207: {id} can't be split into the parts of a procedure's name, so its function can't execute it: write a part that holds a dot or a bracket in brackets, each ] in it doubled, as in shop.[order.v2].",
            Assert.Single(diagnostics).ToString());
    }
}
