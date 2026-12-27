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
    public void An_unknown_the_release_lists_for_a_procedure_left_out_is_counted_for_the_one_whose_combined_type_holds_it()
    {
        // The release's get_tree no longer calls the function, and the one that does is new. The baseline's type of the function takes the release's.
        var release = OrderTree("JSON_QUERY(o.status)").Replace("shop.get_tree", "shop.new_tree", StringComparison.Ordinal)
            + "\nGO\nCREATE PROCEDURE shop.get_tree @id int AS SELECT JSON_QUERY((SELECT o.order_id FROM shop.orders AS o FOR JSON PATH)) AS tree;";
        using var folder = Project(OrderTree("o.status"), release);

        var (exitCode, output, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal(0, exitCode);
        Assert.Contains("note: z.unknown()", Written(folder, HaruspexCli.ZodFileName), StringComparison.Ordinal);
        Assert.Contains("1 procedure, 1 unknown.", output, StringComparison.Ordinal);
        Assert.Contains("HAR6035", error, StringComparison.Ordinal);

        // The value is the release's own, so it isn't said to be the baseline's.
        Assert.DoesNotContain("HAR6048", error, StringComparison.Ordinal);

        folder.File("haruspex.json", Config[..^1] + """, "check": { "unknowns": "fail" } }""");
        var (checkExit, _, checkError) = Run(folder, "check", "--baseline", "release/db");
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

    [Fact]
    public void An_unknown_the_release_has_in_a_recursive_function_s_type_is_not_the_baseline_s_alone_whichever_procedure_lists_it()
    {
        // In a type of a procedure's own, another procedure's unknown at the same path is another place.
        var release = new IrDocument(new IrSource("sqlserver"), [], new Dictionary<string, IrObjectType>(),
            [Unknown("shop.new_tree", "<shop.order_tree>.note"), Unknown("shop.new_tree", "results[0][].note")]);
        var said = CombinedTypes.SaidBy(release);

        Assert.True(said(Unknown("shop.get_tree", "<shop.order_tree>.note")));
        Assert.True(said(Unknown("shop.new_tree", "results[0][].note")));
        Assert.False(said(Unknown("shop.get_tree", "results[0][].note")));
        Assert.False(said(Unknown("shop.get_tree", "<shop.order_tree>.other")));

        static IrUnknown Unknown(string id, string path) => new(id, path, IrUnknownReason.EncryptedDefinition, "The definition is encrypted.", "db/shop.sql:1:1");
    }
}
