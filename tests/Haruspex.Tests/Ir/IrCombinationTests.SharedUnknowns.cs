using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

public partial class IrCombinationTests
{
    private const string Shelves = "CREATE TABLE shop.shelves (id int NOT NULL PRIMARY KEY, parent_id int NULL, label nvarchar(max) NULL);";

    private const string Unshaped = "JSON_QUERY(s.label) AS note";

    private const string Known = "s.label AS note";

    /// <summary>A function that returns the shelves under one as JSON, each with those under it, and a procedure that selects it.</summary>
    private static string Tree(string note, string function = "tree", string procedure = "get_tree") => $"""
        CREATE FUNCTION shop.{function} (@id int) RETURNS nvarchar(max) AS
        BEGIN
            RETURN (SELECT s.id, {note}, JSON_QUERY(shop.{function}(s.id)) AS children FROM shop.shelves AS s WHERE s.parent_id = @id FOR JSON PATH);
        END;
        GO
        {GetTree(function, procedure)}
        """;

    private static string GetTree(string function, string procedure) =>
        $"CREATE PROCEDURE shop.{procedure} @id int AS SELECT JSON_QUERY(shop.{function}(@id)) AS tree;";

    /// <summary>The same function without its call of itself.</summary>
    private static string Flat(string note) => Edit(Tree(note), ", JSON_QUERY(shop.tree(s.id)) AS children", "");

    /// <summary>
    /// The unknowns of the two versions combined, as <c>object path</c>. Each is a place in the combined output, and every key of an
    /// unknown type there has one.
    /// </summary>
    private static string[] CombinedUnknowns(string released, string now)
    {
        var (baseline, candidate) = (Infer(released, Shelves), Infer(now, Shelves));
        var combined = Combine(baseline, candidate);
        FitsBoth(combined, baseline, candidate);
        var document = combined.Document;
        var graph = IrTypeGraph.Of(document);
        foreach (var obj in document.Objects.Where(o => o.Results is not null))
        {
            var unknown = graph.ReachableFrom(obj.Results!.Select(r => r.Type))
                .SelectMany(name => document.Types[name].Fields.Where(f => f.Type is IrUnknownType).Select(f => document.Types[name].Identity!.Path + "." + f.Name));
            Assert.Equal(unknown.Order(StringComparer.Ordinal), document.Unknowns.Where(u => u.Object == obj.Id).Select(u => u.Path).Order(StringComparer.Ordinal));
        }

        return [.. document.Unknowns.Select(u => $"{u.Object} {u.Path}").Order(StringComparer.Ordinal)];
    }

    [Fact]
    public void An_unknown_only_the_baseline_has_in_a_recursive_function_s_type_is_the_combined_document_s()
    {
        Assert.Equal(["shop.get_tree <shop.tree>.note"], CombinedUnknowns(Tree(Unshaped), Tree(Known)));
        Assert.Equal(["shop.get_tree <shop.tree>.note"], CombinedUnknowns(Tree(Known), Tree(Unshaped)));
    }

    [Fact]
    public void An_unknown_both_have_in_a_recursive_function_s_type_is_said_once() =>
        Assert.Equal(["shop.get_tree <shop.tree>.note"], CombinedUnknowns(Tree(Unshaped), Tree(Unshaped)));

    [Fact]
    public void An_unknown_in_a_type_two_procedures_share_is_each_one_s_that_the_combined_document_keeps()
    {
        var both = Tree(Unshaped) + "\nGO\n" + GetTree("tree", "list_tree");
        Assert.Equal(["shop.get_tree <shop.tree>.note", "shop.list_tree <shop.tree>.note"], CombinedUnknowns(both, Tree(Known) + "\nGO\n" + GetTree("tree", "list_tree")));

        // The release drops one, and the module leaves it out.
        Assert.Equal(["shop.get_tree <shop.tree>.note"], CombinedUnknowns(both, Tree(Known)));
    }

    [Fact]
    public void An_unknown_of_a_recursive_function_the_release_renames_is_at_its_place_in_the_release_s_type() =>
        Assert.Equal(["shop.get_tree <shop.branch>.note"], CombinedUnknowns(Tree(Unshaped), Tree(Known, "branch")));

    [Fact]
    public void An_unknown_of_a_function_that_no_longer_calls_itself_is_in_the_results_and_in_the_type_the_baseline_nests_there()
    {
        // The release's object is the results' own, and holds the baseline's children, whose type is the function's.
        Assert.Equal(["shop.get_tree <shop.tree>.note", "shop.get_tree results[0][].tree<json>[].note"], CombinedUnknowns(Tree(Unshaped), Flat(Known)));
        Assert.Equal(["shop.get_tree <shop.tree>.note", "shop.get_tree results[0][].tree<json>[].note"], CombinedUnknowns(Tree(Unshaped), Flat(Unshaped)));
    }

    [Fact]
    public void An_unknown_of_a_function_that_now_calls_itself_is_at_its_place_in_the_shared_type()
    {
        Assert.Equal(["shop.get_tree <shop.tree>.note"], CombinedUnknowns(Flat(Unshaped), Tree(Known)));
        Assert.Equal(["shop.get_tree <shop.tree>.note"], CombinedUnknowns(Flat(Unshaped), Tree(Unshaped)));
    }

    [Fact]
    public void An_unknown_of_a_key_the_release_no_longer_has_stays_with_the_key() =>
        Assert.Equal(["shop.get_tree <shop.tree>.note"], CombinedUnknowns(Tree(Unshaped), Tree("s.id AS code")));

    [Fact]
    public void An_unknown_of_a_recursive_type_only_the_baseline_has_is_the_combined_document_s()
    {
        // The release returns a number in the function's place, so the combined value is either, and the baseline's type is taken as it is.
        var now = Edit(Tree(Known), "SELECT JSON_QUERY(shop.tree(@id)) AS tree", "SELECT @id AS tree");
        Assert.Equal(["shop.get_tree <shop.tree>.note"], CombinedUnknowns(Tree(Unshaped), now));
    }

    [Fact]
    public void The_baseline_s_unknown_in_a_recursive_type_only_a_set_cut_off_holds_is_left_out_with_it()
    {
        var baseline = Infer(Edit(Tree(Unshaped), "AS SELECT JSON_QUERY", "AS SELECT @id AS id; SELECT JSON_QUERY"), Shelves);
        Assert.Equal(["<shop.tree>.note"], baseline.Unknowns.Select(u => u.Path));
        var candidate = NamedOrder(Infer(Edit(Tree(Known), "SELECT JSON_QUERY(shop.tree(@id)) AS tree", "SELECT @id AS id"), Shelves));

        var combined = Combine(baseline, candidate);

        Assert.Single(combined.Document.Objects.Single().Results!);
        Assert.Empty(combined.Document.Unknowns);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Where_either_s_results_can_t_be_listed_only_that_is_said_and_not_what_a_recursive_type_holds(bool released)
    {
        var listed = Infer(Tree(Unshaped), Shelves);
        var unlisted = Infer(Edit(Tree(Known), "SELECT JSON_QUERY(shop.tree(@id)) AS tree", "EXEC (N'SELECT 1 AS tree;')"), Shelves);

        var combined = released ? Combine(unlisted, listed) : Combine(listed, unlisted);

        Assert.Null(combined.Document.Objects.Single().Results);
        Assert.Equal(["results"], combined.Document.Unknowns.Select(u => u.Path));
    }
}
