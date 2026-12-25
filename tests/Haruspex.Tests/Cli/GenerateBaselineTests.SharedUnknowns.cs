using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.Tests.Cli;

public partial class GenerateBaselineTests
{
    /// <summary>A function that returns the orders under one as JSON by calling itself, with <paramref name="note"/> in each, and a procedure that selects it.</summary>
    private static string OrderTree(string note) => $"""
        CREATE FUNCTION shop.order_tree (@id int) RETURNS nvarchar(max) AS
        BEGIN
            RETURN (SELECT o.order_id, {note} AS note, JSON_QUERY(shop.order_tree(o.order_id)) AS children FROM shop.orders AS o WHERE o.order_id > @id FOR JSON PATH);
        END;
        GO
        CREATE PROCEDURE shop.get_tree @id int AS SELECT JSON_QUERY(shop.order_tree(@id)) AS tree;
        """;

    [Theory]
    [InlineData("release/db")]
    [InlineData("release/haruspex.ir.json")]
    public void An_unknown_only_the_baseline_has_in_a_recursive_function_s_type_is_counted_and_fails_a_check_that_fails_on_unknowns(string baseline)
    {
        using var folder = Project(OrderTree("JSON_QUERY(o.status)"), OrderTree("o.status"));
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);

        var (exitCode, output, error) = Run(folder, "generate", "--baseline", baseline);

        Assert.Equal(0, exitCode);
        Assert.Contains("note: z.unknown()", Written(folder, HaruspexCli.ZodFileName), StringComparison.Ordinal);
        Assert.Contains("1 procedure, 1 unknown.", output, StringComparison.Ordinal);
        Assert.Equal(["<shop.order_tree>.note"], IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName)).Unknowns.Select(u => u.Path));
        EachCountedUnknownIsNamedOnce(folder, output, error);

        folder.File("haruspex.json", Config[..^1] + """, "check": { "unknowns": "fail" } }""");
        var (checkExit, _, checkError) = Run(folder, "check", "--baseline", baseline);
        Assert.Equal(1, checkExit);
        Assert.Contains("HAR6017", checkError, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_in_a_recursive_function_s_type_with_no_note_of_its_own_is_named_by_the_warning()
    {
        // A view that a package holds encrypted gives such an unknown, which no script can, so the baseline's IR is given the reason.
        const string Baseline = "release/haruspex.ir.json";
        using var folder = Project(OrderTree("JSON_QUERY(o.status)"), OrderTree("o.status"));
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        var ir = File.ReadAllText(Path.Combine(folder.Path, Baseline));
        folder.File(Baseline, ir.Replace(IrWireNames.Of(IrUnknownReason.JsonShapeUnknown), IrWireNames.Of(IrUnknownReason.EncryptedDefinition), StringComparison.Ordinal));

        var (exitCode, output, error) = Run(folder, "generate", "--baseline", Baseline);

        Assert.Equal(0, exitCode);
        Assert.Contains("warning HAR6048: shop.get_tree <shop.order_tree>.note: the combined value is unknown", error, StringComparison.Ordinal);
        Assert.Contains("No path in the config file reaches it.", error, StringComparison.Ordinal);
        EachCountedUnknownIsNamedOnce(folder, output, error);
    }
}
