using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// A result of several shapes (a procedure whose branches return rows or objects of different types) combined: each of the
/// baseline's variants joins the candidate's variant that corresponds to it, one to one, so an unchanged procedure combines
/// into itself and only a real change reaches a warning or a refusal.
/// Why: docs/decisions/0167-a-union-s-variants-pair-one-to-one.md.
/// </summary>
public partial class IrCombinationTests
{
    public static TheoryData<string> Fixtures { get; } = [.. Fixture.All.Select(f => f.Name)];

    /// <summary>Three branches of three row types, as rows, as JSON arrays, and as one JSON object each.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(" FOR JSON PATH")]
    [InlineData(" FOR JSON PATH, WITHOUT_ARRAY_WRAPPER")]
    public void A_procedure_whose_branches_return_different_types_combines_with_itself_into_itself(string json)
    {
        // On main each of the baseline's branches joined the candidate's first, so its type took the others' keys, each said as
        // a possible rename (HAR6034).
        var document = Infer($"""
            CREATE PROCEDURE shop.get_order @mode int AS
            IF @mode = 1 SELECT o.order_id, o.status FROM shop.orders AS o{json}
            ELSE IF @mode = 2 SELECT o.customer, o.note FROM shop.orders AS o{json}
            ELSE SELECT o.order_id, o.qty, o.total FROM shop.orders AS o{json};
            """);
        Assert.IsType<IrUnion>(document.Objects.Single().Results![0].Type);

        var combined = Combine(document, document);

        Assert.Empty(combined.Findings);
        Assert.Equal(document with { Source = document.Source with { Baseline = document.Source } }, combined.Document);
    }

    [Fact]
    public void Two_JSON_arrays_of_one_key_and_another_combine_with_themselves()
    {
        // flow.notes_or_names: { id, note } or { id, name }. On main both of the baseline's joined the first, which the fit then
        // refused against both databases (HAR6033), so the procedure was left out with itself.
        var document = Fixture.Named("flow").Ir;
        var only = document with { Objects = [document.Objects.Single(o => o.Id == "flow.notes_or_names")] };
        only = only with { Types = Reached(only) };

        var combined = Combine(only, only);

        Assert.Empty(combined.Findings);
        Assert.Equal(only with { Source = only.Source with { Baseline = only.Source } }, combined.Document);
    }

    /// <summary>Every fixture combined with itself is itself, with nothing found.</summary>
    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Every_fixture_combines_with_itself_into_itself(string name)
    {
        // A parameter typed by an XML schema collection is refused on purpose: the IR doesn't hold the collection, which may
        // have changed under its name, so not even a procedure combined with itself can be shown to fit.
        var document = Fixture.Named(name).Ir;
        document = document with { Objects = [.. document.Objects.Where(o => o.Id != "loom.check_drafts")] };
        document = document with { Types = Reached(document) };

        var combined = Combine(document, document);

        Assert.Empty(combined.Findings);
        Assert.Equal(document with { Source = document.Source with { Baseline = document.Source } }, combined.Document);
    }

    [Fact]
    public void A_branch_whose_type_gained_a_key_widens_only_its_own_type()
    {
        var baseline = Infer(Branches("o.order_id, o.status", "o.customer, o.note"));
        var candidate = Infer(Branches("o.order_id, o.status, o.channel", "o.customer, o.note"));

        var combined = Combine(baseline, candidate);

        // Nothing went, so nothing is a possible rename; the other branch's type is the candidate's own.
        Assert.Empty(combined.Findings);
        var (first, second) = RowTypes(combined.Document);
        var channel = first.Fields.Single(f => f.Name == "channel");
        Assert.Equal((IrPresence.Optional, "NullableColumn", "varchar(10)"), Claims(channel));
        Assert.Equal((null, (IrPresence.Always, "NullableColumn", "varchar(10)", "shop.orders.channel")), Sides(channel));
        Assert.Equal(["order_id", "status", "channel"], first.Fields.Select(f => f.Name));
        Assert.All(first.Fields.Where(f => f.Name != "channel"), f => Assert.Null(f.Sides));
        Assert.Equal(RowTypes(candidate).Second, second);
        FitsBoth(combined, baseline, candidate);
        WritesAndReadsBack(combined);
    }

    [Fact]
    public void A_branch_whose_type_lost_a_key_widens_only_its_own_type()
    {
        var baseline = Infer(Branches("o.order_id, o.status", "o.customer, o.note"));
        var candidate = Infer(Branches("o.order_id", "o.customer, o.note"));

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Findings);
        var (first, second) = RowTypes(combined.Document);
        var status = first.Fields.Single(f => f.Name == "status");
        Assert.Equal((IrPresence.Optional, "", "varchar(10)"), Claims(status));
        Assert.Equal(((IrPresence.Always, "", "varchar(10)", "shop.orders.status"), null), Sides(status));
        Assert.Equal(["order_id", "status"], first.Fields.Select(f => f.Name));
        Assert.Equal(RowTypes(candidate).Second, second);
        FitsBoth(combined, baseline, candidate);
        WritesAndReadsBack(combined);
    }

    [Fact]
    public void A_branch_added_before_the_others_leaves_each_unchanged_branch_its_own_type()
    {
        // The types are numbered in the order the branches are written, so the new first branch takes the first name and each
        // branch after it the next: pairing by name alone would join each unchanged branch with the one before it.
        var baseline = Infer(Branches("o.order_id, o.status", "o.customer, o.note"));
        var candidate = Infer(Branches("o.qty, o.total", "o.order_id, o.status", "o.customer, o.note"));

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Findings);
        Assert.Equal(candidate.Types, combined.Document.Types);
        FitsBoth(combined, baseline, candidate);
        WritesAndReadsBack(combined);
    }

    [Fact]
    public void A_branch_removed_joins_a_branch_of_the_candidate_s_whose_type_accepts_it_too()
    {
        // The candidate has no branch of the removed one's type, so its rows still arrive from the baseline's database and some
        // type of the candidate's must accept them: the first, whose keys then differ, said as a possible rename.
        var baseline = Infer(Branches("o.order_id, o.status", "o.customer, o.note", "o.qty, o.total"));
        var candidate = Infer(Branches("o.order_id, o.status", "o.qty, o.total"));

        var combined = Combine(baseline, candidate);

        var finding = Assert.Single(combined.Findings);
        Assert.Equal(IrCombinationKind.PossibleRename, finding.Kind);
        Assert.Equal("customer and note went and order_id and status appeared; if one was renamed, read both until the baseline moves on", finding.What);
        var (first, second) = RowTypes(combined.Document);
        Assert.Equal(["order_id", "status", "customer", "note"], first.Fields.Select(f => f.Name));
        Assert.All(first.Fields, f => Assert.Equal(IrPresence.Optional, f.Presence));
        Assert.Equal(RowTypes(candidate).Second, second);
        FitsBoth(combined, baseline, candidate);
        WritesAndReadsBack(combined);
    }

    [Fact]
    public void A_branch_removed_joins_the_taken_branch_that_shares_most_of_its_keys()
    {
        // The third branch is gone, and every branch of the candidate's is taken, so it joins one that already has a partner: the
        // one that shares most of its keys, the second, of which only qty is missing. Joined to the first, as the first alike, it
        // would widen a type it shares nothing with, and say all its keys as renamed.
        var baseline = Infer(Branches("o.order_id, o.status", "o.customer, o.note", "o.customer, o.note, o.qty"));
        var candidate = Infer(Branches("o.order_id, o.status", "o.customer, o.note"));

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Findings);
        var (first, second) = RowTypes(combined.Document);
        Assert.Equal(RowTypes(candidate).First, first);
        Assert.Equal(["customer", "note", "qty"], second.Fields.Select(f => f.Name));
        var qty = second.Fields.Single(f => f.Name == "qty");
        Assert.Equal((IrPresence.Optional, "", "tinyint"), Claims(qty));
        Assert.Equal(((IrPresence.Always, "", "tinyint", "shop.orders.qty"), null), Sides(qty));
        FitsBoth(combined, baseline, candidate);
        WritesAndReadsBack(combined);
    }

    [Fact]
    public void A_changed_branch_joins_the_candidate_s_branch_of_its_name_not_one_another_has_taken()
    {
        // The first branch is unchanged and pairs with its own; the second's keys changed, so it pairs by name with the
        // candidate's second, which is free, rather than with the first, which is taken.
        var baseline = Infer(Branches("o.order_id, o.status", "o.customer, o.note"));
        var candidate = Infer(Branches("o.order_id, o.status", "o.order_id, o.note"));

        var combined = Combine(baseline, candidate);

        var finding = Assert.Single(combined.Findings);
        Assert.Equal("customer went and order_id appeared; if it was renamed, read both until the baseline moves on", finding.What);
        var (first, second) = RowTypes(combined.Document);
        Assert.Equal(RowTypes(candidate).First, first);
        Assert.Equal(["order_id", "note", "customer"], second.Fields.Select(f => f.Name));
        FitsBoth(combined, baseline, candidate);
        WritesAndReadsBack(combined);
    }

    [Fact]
    public void A_branch_replaced_joins_the_new_branch_which_is_free_not_one_another_has_taken()
    {
        // The second branch is gone and a new one ends the procedure; the third moved up and took the second's name. The removed
        // branch matches nothing by keys or name, and the new branch is the only one of the candidate's not yet taken, so it pairs
        // there. Joined to the first alike, the unchanged first branch would take the removed one's keys.
        var baseline = Infer(Branches("o.order_id, o.status", "o.customer, o.note", "o.qty, o.total"));
        var candidate = Infer(Branches("o.order_id, o.status", "o.qty, o.total", "o.channel"));

        var combined = Combine(baseline, candidate);

        var finding = Assert.Single(combined.Findings);
        Assert.Equal("customer and note went and channel appeared; if one was renamed, read both until the baseline moves on", finding.What);
        var union = (IrUnion)combined.Document.Objects.Single().Results![0].Type;
        var types = union.Variants.Select(v => combined.Document.Types[((IrRef)((IrArray)v).Items).Name]).ToList();
        Assert.Equal(RowTypes(candidate).First, types[0]);
        Assert.Equal(RowTypes(candidate).Second, types[1]);
        Assert.Equal(["channel", "customer", "note"], types[2].Fields.Select(f => f.Name));
        FitsBoth(combined, baseline, candidate);
        WritesAndReadsBack(combined);
    }

    [Fact]
    public void Each_pass_pairs_every_one_of_the_baseline_s_before_a_weaker_pass_pairs_any()
    {
        // The second branch is unchanged but moved up, taking the first name; the first changed. Paired one of the baseline's at
        // a time, its first would take the candidate's first by name before its second found the same keys there, splitting the
        // unchanged branch from itself.
        var baseline = Infer(Branches("o.qty", "o.order_id, o.status"));
        var candidate = Infer(Branches("o.order_id, o.status", "o.total"));

        var combined = Combine(baseline, candidate);

        var finding = Assert.Single(combined.Findings);
        Assert.Equal("qty went and total appeared; if it was renamed, read both until the baseline moves on", finding.What);
        var (first, second) = RowTypes(combined.Document);
        Assert.Equal(RowTypes(candidate).First, first);
        Assert.Equal(["total", "qty"], second.Fields.Select(f => f.Name));
        FitsBoth(combined, baseline, candidate);
        WritesAndReadsBack(combined);
    }

    [Fact]
    public void Variants_of_the_baseline_s_alike_to_none_of_the_candidate_s_are_each_added_as_they_are()
    {
        // The baseline returned a string of at most 10 or of at most 20, the candidate an int. Neither string is alike to the int,
        // so each is added as it is, rather than the longer joined into the shorter added before it: the union still accepts
        // every value of both, and says each as the baseline does.
        var @int = new IrScalar(IrScalarKind.Number, IrFormat.Int32, "int");
        var @short = new IrScalar(IrScalarKind.String, null, "nvarchar(10)");
        var @long = new IrScalar(IrScalarKind.String, null, "nvarchar(20)");
        var baseline = Returning(new IrUnion([@short, @long]));
        var candidate = Returning(@int);

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Findings);
        var amount = combined.Document.Types["AmountRow"].Fields.Single();
        Assert.Equal(new IrUnion([@int, @short, @long]), amount.Type);
        FitsBoth(combined, baseline, candidate);

        static IrDocument Returning(IrType type) => new(
            new IrSource("tsql") { WrittenBy = new IrBuild("0.0.0-test") },
            [new IrObject("shop.amount", "Amount", IrObjectKind.Procedure, "procedures/amount.sql:1:1", [], [new IrResult(IrEncoding.Rowset, new IrArray(new IrRef("AmountRow")), [])])],
            new Dictionary<string, IrObjectType>(StringComparer.Ordinal)
            {
                ["AmountRow"] = new([new IrField("amount", type, IrPresence.Always, [])]) { Identity = new IrTypeIdentity(IrTypeOwner.Procedure, "shop.amount", "results[0][]") },
            },
            []);
    }

    /// <summary>A procedure of one branch per list of columns, by <c>@mode</c>.</summary>
    private static string Branches(params string[] columns) =>
        "CREATE PROCEDURE shop.get_order @mode int AS\n"
        + string.Join("\nELSE ", columns.Select((c, i) => i == columns.Length - 1 && i > 0 ? $"SELECT {c} FROM shop.orders AS o" : $"IF @mode = {i + 1} SELECT {c} FROM shop.orders AS o"))
        + ";";

    /// <summary><c>shop.get_order</c>'s first two row types, in the order its union lists them.</summary>
    private static (IrObjectType First, IrObjectType Second) RowTypes(IrDocument document)
    {
        var union = (IrUnion)document.Objects.Single(o => o.Id == "shop.get_order").Results![0].Type;
        var types = union.Variants.Select(v => document.Types[((IrRef)((IrArray)v).Items).Name]).ToList();
        return (types[0], types[1]);
    }

    /// <summary>The types the document's objects reach.</summary>
    private static Dictionary<string, IrObjectType> Reached(IrDocument document)
    {
        var graph = IrTypeGraph.Of(document);
        var reached = graph.ReachableFrom([.. document.Objects.SelectMany(o =>
            o.Parameters.Select(p => p.Type).Concat(o.Parameters.Select(p => p.Content).OfType<IrType>()).Concat(o.Results?.Select(r => r.Type) ?? []))]);
        return document.Types.Where(t => reached.Contains(t.Key)).ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal);
    }
}
