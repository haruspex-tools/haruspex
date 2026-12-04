using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// How a combined parameter is passed (<see cref="IrPassing"/>) when the two databases pass it differently, so that it claims no
/// more than both give. OUTPUT only where both are: sent as OUTPUT, a parameter not declared so fails the call (error 8162), and
/// sent plain, an OUTPUT one takes the value. Where one is OUTPUT and the other input, it is input, and its NULL argument is the one
/// the either-database rule gives (refused where either refuses), an OUTPUT parameter's being untested, since inference never walks one. A table-valued
/// parameter is one only where both take the one table type; any other pairing is reported and its procedure left out, as before.
/// </summary>
public partial class IrCombinationTests
{
    /// <summary>
    /// Each pairing of an OUTPUT parameter with an input one of each NULL argument, and with another OUTPUT one: the combined
    /// parameter is OUTPUT only where both are, and otherwise input, refused where the input one refuses, with its errors, and
    /// otherwise the candidate's NULL argument, which is untested where the candidate's is OUTPUT.
    /// </summary>
    [Theory]
    [InlineData("output", "output", "output")]
    [InlineData("output", "untested", "untested")]
    [InlineData("output", "accepted", "accepted")]
    [InlineData("output", "refused", "refused THROW 50002")]
    [InlineData("untested", "output", "untested")]
    [InlineData("accepted", "output", "untested")]
    [InlineData("refused", "output", "refused THROW 50001")]
    public void An_output_parameter_combined_is_output_only_where_both_are_and_otherwise_input_with_the_input_one_s_refusal(string baseline, string candidate, string combined)
    {
        static IrDocument With(string passing, string error)
        {
            IrPassing value = passing switch
            {
                "output" => new IrPassedOut(),
                "refused" => new IrPassedIn(new IrNullRefused([new IrRefusal("procedures.sql:2:1", error)], defaultRefused: false)),
                "accepted" => new IrPassedIn(new IrNullAccepted([new IrNullReason(IrNullRule.NullAccepted, "procedures.sql:3:1") { Detail = "a NULL @order_id reaches the end of the procedure with no error" }])),
                _ => new IrPassedIn(),
            };
            var document = Infer(GetOrder);
            return document with { Objects = [.. document.Objects.Select(o => o with { Parameters = [.. o.Parameters.Select(p => p with { Passing = value })] })] };
        }

        var result = Combine(With(baseline, "THROW 50001"), With(candidate, "THROW 50002"));
        var parameter = Assert.Single(Assert.Single(result.Document.Objects).Parameters);

        Assert.Empty(result.Findings);
        Assert.Equal(combined, parameter.Passing switch
        {
            IrPassedOut => "output",
            IrPassedIn { Null: IrNullRefused refused } => $"refused {Assert.Single(refused.By).Error}",
            IrPassedIn { Null: IrNullAccepted } => "accepted",
            IrPassedIn { Null: IrNullUntested } => "untested",
            var other => throw new InvalidOperationException($"a parameter passed as {other}"),
        });
        Assert.Equal(parameter, IrJsonReader.Read(IrJsonWriter.Write(result.Document)).Objects.Single().Parameters.Single());
    }

    /// <summary>
    /// A parameter table-valued in one database and not in the other can't be sent to both by one function: it is reported, and its
    /// procedure left out, whichever database's is table-valued.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_parameter_table_valued_in_one_database_only_can_t_be_bridged(bool baselineTableValued)
    {
        var tableValued = Taking(Lines);
        var scalar = InferProcedure.Infer("shop.*", ("tables.sql", Orders), ("type.sql", Lines), ("procedures.sql", "CREATE PROCEDURE shop.add_lines @lines int AS SELECT 1 AS one;"));

        var combined = baselineTableValued ? Combine(tableValued, scalar) : Combine(scalar, tableValued);

        var finding = Assert.Single(combined.Findings);
        Assert.Equal((IrCombinationKind.Unbridgeable, "shop.add_lines", "parameters[\"@lines\"]"), (finding.Kind, finding.Object, finding.Path));
        Assert.Contains("which one function can't send to both", finding.What, StringComparison.Ordinal);
        Assert.Empty(combined.Document.Objects);
    }

    /// <summary>Two table types, even of the same columns, can't be sent to both (error 206): reported, and the procedure left out.</summary>
    [Fact]
    public void A_parameter_of_another_table_type_in_each_database_can_t_be_bridged()
    {
        var other = InferProcedure.Infer(
            "shop.*",
            ("tables.sql", Orders),
            ("type.sql", Edit(Lines, "shop.lines", "shop.order_lines")),
            ("procedures.sql", Edit(AddLines, "shop.lines", "shop.order_lines")));

        var combined = Combine(Taking(Lines), other);

        var finding = Assert.Single(combined.Findings);
        Assert.Equal((IrCombinationKind.Unbridgeable, "shop.add_lines", "parameters[\"@lines\"]"), (finding.Kind, finding.Object, finding.Path));
        Assert.Contains("which one function can't send to both", finding.What, StringComparison.Ordinal);
        Assert.Empty(combined.Document.Objects);
    }

    /// <summary>One table type in both databases: the combined parameter is table-valued, of that type, and holds no NULL argument.</summary>
    [Fact]
    public void A_parameter_of_one_table_type_in_both_databases_stays_table_valued()
    {
        var document = Taking(Lines);

        var combined = Combine(document, document);

        Assert.Empty(combined.Findings);
        var parameter = Parameter(combined.Document, "shop.add_lines", "@lines");
        Assert.Equal(new IrPassedTable("shop.lines"), parameter.Passing);
        Assert.IsType<IrNullUntested>(parameter.Null);
    }
}
