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
                .SelectMany(name => document.Types[name].Fields.Where(f => f.Type is IrUnknownType).Select(f => document.Types[name].Identity!.Path + "." + f.Name))
                .Distinct(StringComparer.Ordinal);
            Assert.Equal(unknown.Order(StringComparer.Ordinal), document.Unknowns.Where(u => u.Object == obj.Id).Select(u => u.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        }

        Assert.Equal(document.Unknowns.Distinct(), document.Unknowns);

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
    public void The_release_s_unknown_is_that_of_each_procedure_whose_combined_type_holds_it()
    {
        // The release's get_tree no longer calls the function. Its combined type is still the function's, which takes the release's.
        var now = Tree(Unshaped, procedure: "list_tree") + "\nGO\nCREATE PROCEDURE shop.get_tree @id int AS SELECT JSON_QUERY((SELECT s.id FROM shop.shelves AS s FOR JSON PATH)) AS tree;";

        // The release adds list_tree, and the module leaves it out.
        Assert.Equal(["shop.get_tree <shop.tree>.note"], CombinedUnknowns(Tree(Known), now));

        // With both kept, each has it.
        Assert.Equal(["shop.get_tree <shop.tree>.note", "shop.list_tree <shop.tree>.note"], CombinedUnknowns(Tree(Known) + "\nGO\n" + GetTree("tree", "list_tree"), now));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_baseline_s_unknown_is_that_of_each_procedure_whose_combined_type_holds_it(bool recursive)
    {
        // The baseline's list_tree doesn't call the function, and the release's does: it is given the type that get_tree's baseline widens.
        var released = (recursive ? Tree(Unshaped) : Flat(Unshaped)) + "\nGO\nCREATE PROCEDURE shop.list_tree @id int AS SELECT @id AS tree;";

        Assert.Equal(["shop.get_tree <shop.tree>.note", "shop.list_tree <shop.tree>.note"], CombinedUnknowns(released, Tree(Known) + "\nGO\n" + GetTree("tree", "list_tree")));
    }

    [Fact]
    public void An_unknown_several_procedures_list_is_said_once_of_another_whose_combined_type_holds_it()
    {
        var others = "\nGO\n" + GetTree("tree", "list_tree") + "\nGO\n";
        var released = Tree(Unshaped) + others + "CREATE PROCEDURE shop.find_tree @id int AS SELECT @id AS tree;";

        Assert.Equal(["shop.find_tree <shop.tree>.note", "shop.get_tree <shop.tree>.note", "shop.list_tree <shop.tree>.note"],
            CombinedUnknowns(released, Tree(Known) + others + GetTree("tree", "find_tree")));
    }

    [Fact]
    public void The_release_s_unknown_in_a_recursive_type_no_kept_result_holds_is_left_out()
    {
        // The baseline's value is unknown as a whole, so the combined one is, and nothing of the function's type is left.
        var released = Edit(Tree(Known), "SELECT JSON_QUERY(shop.tree(@id)) AS tree", "SELECT JSON_QUERY((SELECT TOP (1) s.label FROM shop.shelves AS s)) AS tree");

        Assert.Equal(["shop.get_tree results[0][].tree"], CombinedUnknowns(released, Tree(Unshaped)));
    }

    [Fact]
    public void An_unknown_in_one_of_two_types_at_a_path_is_only_in_the_combined_type_that_takes_that_one()
    {
        // Both of the baseline's objects are at results[0][].tree<json>[], and each meets another function's type in the release.
        var released = """
            CREATE PROCEDURE shop.get_tree @id int AS SELECT JSON_QUERY(CASE WHEN @id > 1
                THEN (SELECT s.id, JSON_QUERY(s.label) AS note FROM shop.shelves AS s FOR JSON PATH)
                ELSE (SELECT s.parent_id AS code, s.id AS twig FROM shop.shelves AS s FOR JSON PATH) END) AS tree;
            """;
        var now = Tree(Known, procedure: "unused") + """

            GO
            CREATE FUNCTION shop.twigs (@id int) RETURNS nvarchar(max) AS
            BEGIN
                RETURN (SELECT s.parent_id AS code, s.id AS twig, JSON_QUERY(shop.twigs(s.id)) AS children FROM shop.shelves AS s WHERE s.parent_id = @id FOR JSON PATH);
            END;
            GO
            CREATE PROCEDURE shop.get_tree @id int AS SELECT JSON_QUERY(CASE WHEN @id > 1 THEN shop.tree(@id) ELSE shop.twigs(@id) END) AS tree;
            """;

        Assert.Equal(["shop.get_tree <shop.tree>.note"], CombinedUnknowns(released, now));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_unknown_inside_a_value_that_is_unknown_as_a_whole_in_the_other_isn_t_said(bool released)
    {
        // One version's note is an object whose deep is unknown, and the other's is unknown itself, so the combined note is and has no deep.
        const string Nested = "JSON_QUERY((SELECT s.id, JSON_QUERY(s.label) AS deep FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)) AS note";
        static string Rows(string note) => $"CREATE PROCEDURE shop.get_tree @id int AS SELECT s.id, {note} FROM shop.shelves AS s FOR JSON PATH;";

        Assert.Equal(["shop.get_tree results[0][].note"], released ? CombinedUnknowns(Rows(Nested), Rows(Unshaped)) : CombinedUnknowns(Rows(Unshaped), Rows(Nested)));
        Assert.Equal(["shop.get_tree <shop.tree>.note"], released ? CombinedUnknowns(Tree(Nested), Tree(Unshaped)) : CombinedUnknowns(Tree(Unshaped), Tree(Nested)));

        // Where the other's is known, what is inside stays.
        Assert.Equal(["shop.get_tree results[0][].note.deep"], released ? CombinedUnknowns(Rows(Nested), Rows(Known)) : CombinedUnknowns(Rows(Known), Rows(Nested)));
    }

    [Fact]
    public void An_unknown_of_one_of_two_types_at_a_path_isn_t_said_of_the_type_that_takes_the_other()
    {
        // The baseline's two objects are at one path, and only the first's note is unknown. The release's function takes the first, and its own object the second.
        var released = """
            CREATE PROCEDURE shop.get_tree @id int AS SELECT JSON_QUERY(CASE WHEN @id > 1
                THEN (SELECT s.id, JSON_QUERY(s.label) AS note, s.id AS twig FROM shop.shelves AS s FOR JSON PATH)
                ELSE (SELECT s.parent_id AS code, s.id AS note FROM shop.shelves AS s FOR JSON PATH) END) AS tree;
            """;
        var now = Edit(Tree("s.label AS note, s.id AS twig"), GetTree("tree", "get_tree"), """
            CREATE PROCEDURE shop.get_tree @id int AS SELECT JSON_QUERY(CASE WHEN @id > 1
                THEN shop.tree(@id)
                ELSE (SELECT s.parent_id AS code, s.id AS note FROM shop.shelves AS s FOR JSON PATH) END) AS tree;
            """);

        Assert.Equal(["shop.get_tree <shop.tree>.note"], CombinedUnknowns(released, now));
    }

    [Fact]
    public void An_unknown_that_only_makes_one_of_two_types_at_a_path_nullable_isn_t_said_of_the_type_that_takes_the_other()
    {
        // As above, but note is an int in both of the baseline's objects, and in the first may be null for the unknown it was assigned.
        static string Rows(string first) => $"""
            CREATE PROCEDURE shop.get_tree @id int AS DECLARE @most int; SELECT @most = MAX(s.missing) FROM shop.shelves AS s;
            SELECT JSON_QUERY(CASE WHEN @id > 1
                THEN {first}
                ELSE (SELECT s.parent_id AS code, s.id AS note FROM shop.shelves AS s FOR JSON PATH) END) AS tree;
            """;
        var baseline = Infer(Rows("(SELECT s.id, @most AS note, s.id AS twig FROM shop.shelves AS s FOR JSON PATH)"), Shelves);
        var candidate = Infer(Edit(Tree("s.id AS note, s.id AS twig"), GetTree("tree", "get_tree"), Rows("shop.tree(@id)")), Shelves);
        Assert.Equal(["results[0][].tree<json>[].note"], baseline.Unknowns.Select(u => u.Path));
        Assert.Empty(candidate.Unknowns);

        Assert.Equal(["<shop.tree>.note"], Combine(baseline, candidate).Document.Unknowns.Select(u => u.Path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_unknown_at_a_place_whose_types_don_t_say_that_it_rests_on_one_stays(bool released)
    {
        // As another writer of the IR may give it: the place is there in both, with a known type that is never null.
        var known = Infer("CREATE PROCEDURE shop.get_tree @id int AS SELECT s.id FROM shop.shelves AS s;", Shelves);
        var said = known with { Unknowns = [new IrUnknown("shop.get_tree", "results[0][].id", IrUnknownReason.UnresolvedColumn, "Not said how.", "shop.sql:1:1")] };

        var combined = released ? Combine(said, known) : Combine(known, said);

        Assert.Equal(["results[0][].id"], combined.Document.Unknowns.Select(u => u.Path));
    }

    /// <summary>A column without a name is paired by order, and only one database's is put after the rest, so its unknown is followed to where it is.</summary>
    [Theory]
    [InlineData("s.id, JSON_QUERY(s.label)", "s.id, s.parent_id, s.label + N'x'", "[#3]")]
    [InlineData("s.id, s.parent_id, s.missing + 1", "s.id, s.id + 1", "[#2]")]
    [InlineData("s.missing + 1, s.id", "s.id, s.parent_id", "[#3]")]
    [InlineData("s.id, s.missing + 1", "s.id, s.id + 1", "[#2]")]
    [InlineData("s.id, @most + 1", "s.id, s.parent_id, s.id + 1", "[#3]")]
    [InlineData("s.missing + 1, s.id, s.id + 1", "s.id, s.id + 1, s.id + 2", "[#2]")]
    [InlineData("s.id, JSON_QUERY((SELECT s.id, JSON_QUERY(s.label) AS note FOR JSON PATH, WITHOUT_ARRAY_WRAPPER))", "s.id, s.parent_id, JSON_QUERY((SELECT s.id, s.label AS note FOR JSON PATH, WITHOUT_ARRAY_WRAPPER))", "[#3]<json>.note")]
    [InlineData("JSON_QUERY((SELECT s.id, JSON_QUERY(s.label) AS note FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)), s.id", "s.id, s.parent_id", "[#3]<json>.note")]
    public void An_unknown_of_a_column_without_a_name_is_where_the_combined_row_holds_it(string released, string now, string place)
    {
        static IrDocument Read(string columns) =>
            Infer($"CREATE PROCEDURE shop.get_tree @id int AS DECLARE @most int; SELECT @most = MAX(s.missing) FROM shop.shelves AS s; SELECT {columns} FROM shop.shelves AS s;", Shelves);

        Assert.Equal([$"results[0][]{place}"], Combine(Read(released), Read(now)).Document.Unknowns.Select(u => u.Path));
    }

    [Fact]
    public void An_unknown_of_a_column_without_a_name_isn_t_said_of_another_column_that_rests_on_one_at_its_old_place()
    {
        // The baseline's [#3] is the combined [#2], and the combined third column, the release's odd, rests on an unknown of its own.
        var baseline = Infer("CREATE PROCEDURE shop.get_tree @id int AS SELECT s.id, s.parent_id, s.missing + 1 FROM shop.shelves AS s;", Shelves);
        var candidate = Infer("CREATE PROCEDURE shop.get_tree @id int AS SELECT s.id, s.id + 1, s.absent AS odd FROM shop.shelves AS s;", Shelves);

        var combined = Combine(baseline, candidate).Document;

        Assert.Equal(["id", null, "odd", "parent_id"], combined.Types.Values.Single().Fields.Select(f => f.Name));
        Assert.Equal(["results[0][].odd", "results[0][][#2]"], combined.Unknowns.Select(u => u.Path));
    }

    [Fact]
    public void An_unknown_of_a_column_without_a_name_is_where_each_of_a_union_s_rows_holds_it()
    {
        // JSON can't hold a column without a name, so the two rows are the branches' own, each of which takes one of the baseline's.
        static IrDocument Read(string first, string second) =>
            Infer($"CREATE PROCEDURE shop.get_tree @id int AS IF @id > 1 SELECT {first} FROM shop.shelves AS s; ELSE SELECT {second} FROM shop.shelves AS s;", Shelves);

        var combined = Combine(Read("s.id, s.missing + 1", "s.parent_id AS code, s.id AS twig, s.id + 2"), Read("s.id, s.label, s.id + 1", "s.parent_id AS code, s.id AS twig, s.id + 2")).Document;

        Assert.Equal(["results[0][][#3]"], combined.Unknowns.Select(u => u.Path));
    }

    [Fact]
    public void An_unknown_two_types_at_a_path_both_take_is_said_once()
    {
        // The release writes the function's query out in each of two objects, whose own types are at one path.
        static string Rows(string first, string second) => $"""
            CREATE PROCEDURE shop.get_tree @id int AS SELECT JSON_QUERY(CASE WHEN @id > 1
                THEN (SELECT s.id, {first} AS tree FROM shop.shelves AS s FOR JSON PATH)
                ELSE (SELECT s.parent_id AS code, {second} AS tree FROM shop.shelves AS s FOR JSON PATH) END) AS rows;
            """;
        const string Written = "JSON_QUERY((SELECT t.id, t.label AS note FROM shop.shelves AS t FOR JSON PATH))";
        const string Other = "JSON_QUERY((SELECT t.id, t.label AS note, t.parent_id FROM shop.shelves AS t FOR JSON PATH))";
        var released = Tree(Unshaped, procedure: "unused") + "\nGO\n" + Rows("JSON_QUERY(shop.tree(s.id))", "JSON_QUERY(shop.tree(s.id))");

        Assert.Equal(["shop.get_tree <shop.tree>.note", "shop.get_tree results[0][].rows<json>[].tree[].note"], CombinedUnknowns(released, Rows(Written, Other)));
    }

    [Fact]
    public void An_unknown_of_one_procedure_s_own_type_is_not_another_s_at_the_same_path()
    {
        // Both procedures' own types are at results[0][].tree<json>[], and only get_tree's note is unknown in the baseline.
        static string Both(string note) => $"""
            CREATE PROCEDURE shop.get_tree @id int AS SELECT JSON_QUERY((SELECT s.id, {note} FROM shop.shelves AS s FOR JSON PATH)) AS tree;
            GO
            CREATE PROCEDURE shop.list_tree @id int AS SELECT JSON_QUERY((SELECT s.id, s.label AS note FROM shop.shelves AS s FOR JSON PATH)) AS tree;
            """;

        Assert.Equal(["shop.get_tree results[0][].tree<json>[].note"], CombinedUnknowns(Both(Unshaped), Both(Known)));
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Two_functions_that_call_each_other_combine_with_one_that_calls_itself(bool released)
    {
        // The release's one type takes the baseline's two: widening it by the first is what pairs it with the second.
        static string Function(string name, string calls, string note) => $"""
            CREATE FUNCTION shop.{name} (@id int) RETURNS nvarchar(max) AS
            BEGIN
                RETURN (SELECT s.id, {note}, JSON_QUERY(shop.{calls}(s.id)) AS children FROM shop.shelves AS s WHERE s.parent_id = @id FOR JSON PATH);
            END;
            GO

            """;
        var two = Function("tree", "branch", Known) + Function("branch", "tree", Unshaped) + GetTree("tree", "get_tree");
        var one = Tree(Known);

        var unknown = CombinedUnknowns(released ? two : one, released ? one : two);

        Assert.Equal([released ? "shop.get_tree <shop.tree>.note" : "shop.get_tree <shop.branch>.note"], unknown);
    }
}
