using Haruspex.Ir;
using Haruspex.SqlServer.Inference;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;

namespace Haruspex.Tests.Inference;

/// <summary>
/// Which <c>WITH</c> columns certain to run convert a value of the parameter: recorded beside what the reads keep and fail on, for
/// what fails on only some values of a kind (a string that isn't a number, a number with a fraction at an integer type). Nothing
/// inferred reads it, so the schema is the same with it as without; the fixtures' snapshots hold that. Observed in
/// <c>ParameterReadObservationTests.A_value_a_with_column_can_t_convert_fails_whatever_the_session_s_options</c>.
/// </summary>
public partial class ParameterReadTests
{
    /// <summary>The tree of what <c>dbo.p</c>'s <paramref name="body"/> reads of <c>@p</c>, with <paramref name="others"/> beside it.</summary>
    private static ParameterReads.Node? Tree(string body, string others = "")
    {
        using var dir = new TempDirectory();
        dir.File("lines.sql", Lines + others);
        dir.File("p.sql", $"CREATE PROCEDURE dbo.p @p nvarchar(max), @f bit AS\n{body}");
        var model = SqlScriptFolder.Read(dir.Path).Model;
        var procedure = model.FindProcedure(new ObjectName("dbo", "p")) ?? throw new InvalidOperationException("dbo.p isn't read.");
        return new ParameterReads.Contents(model, _ => false).Tree(procedure, "@p");
    }

    private static string[] Converts(ParameterReads.Node? tree, string key) =>
        [.. (tree?.Row ?? tree)?.Fields[key].Converts.Select(c => c.Type.BuiltIn.ToString()) ?? []];

    [Fact]
    public void A_with_column_certain_to_run_records_the_type_that_converts_its_key()
    {
        var tree = Tree("SELECT sku, qty FROM OPENJSON(@p) WITH (sku varchar(20) '$.sku', qty smallint '$.qty');");

        Assert.Equal(["smallint"], Converts(tree, "qty"));
        Assert.Equal(["varchar(20)"], Converts(tree, "sku"));
    }

    [Theory]
    [InlineData("SELECT TOP (1) qty FROM OPENJSON(@p) WITH (qty smallint '$.qty');")]
    [InlineData("SELECT qty FROM OPENJSON(@p) WITH (qty smallint '$.qty') WHERE qty > 0;")]
    [InlineData("IF @f = 1 SELECT qty FROM OPENJSON(@p) WITH (qty smallint '$.qty');")]
    [InlineData("RETURN; SELECT qty FROM OPENJSON(@p) WITH (qty smallint '$.qty');")]
    public void A_with_column_that_may_not_run_records_no_type(string body) =>
        Assert.Empty(Converts(Tree(body), "qty"));

    /// <summary>A callee's columns are taken where its call is certain to run, as its failures are.</summary>
    [Theory]
    [InlineData("EXEC dbo.q @p;", "smallint")]
    [InlineData("IF @f = 1 EXEC dbo.q @p;", null)]
    public void A_callee_s_column_is_recorded_only_where_the_call_is_certain(string body, string? type) =>
        Assert.Equal(type is null ? [] : [type], Converts(Tree(body, "\nGO\nCREATE PROCEDURE dbo.q @lines nvarchar(max) AS SELECT qty FROM OPENJSON(@lines) WITH (qty smallint '$.qty');"), "qty"));

    /// <summary>A string column written with no length keeps one character, whatever the type; <c>max</c>, <c>text</c> and <c>sysname</c> say their own.</summary>
    [Theory]
    [InlineData("varchar", 1)]
    [InlineData("nvarchar", 1)]
    [InlineData("char", 1)]
    [InlineData("nchar", 1)]
    [InlineData("varchar(3)", 3)]
    [InlineData("varchar(max)", null)]
    [InlineData("text", null)]
    [InlineData("ntext", null)]
    [InlineData("sysname", 128)]
    public void A_string_column_with_no_length_keeps_one_character(string type, int? length)
    {
        var field = Field(Infer($"SELECT c FROM OPENJSON(@p) WITH (c {type} '$.code');"), "code");

        var text = Assert.Single(Assert.IsType<IrUnion>(field.Type).Variants.OfType<IrScalar>(), s => s.Kind == IrScalarKind.String);
        Assert.Equal(length, text.Facets?.Length?.Value);
    }
}
