using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// Why a key of a combined document may be left out whatever its value, said for the field from its own sides
/// (<see cref="IrFieldText.LeftOutWhateverItsValue"/>): one database doesn't return the key; another of the baseline's types at
/// that place doesn't; one leaves it out when null where the other sends null; or a database's own field may be left out. Each
/// case names only what the field's sides show, never a cause they contradict.
/// </summary>
public partial class IrFieldTextTests
{
    /// <summary>The two combined, each optional key checked to have a cause the two show (<see cref="IrLeftOutCauseTests"/>).</summary>
    private static IrDocument Combined(string baseline, string candidate)
    {
        var (before, after) = (Infer(baseline), Infer(candidate));
        var combined = IrCombination.Of(before, after, new IrFitOptions()).Document;
        Assert.Empty(IrLeftOutCauseTests.Unexplained(before, after, combined));
        return combined;
    }

    /// <summary>The line of a combined field that says why it may be left out.</summary>
    private static string LeftOut(IrDocument document, string path, string id)
    {
        var place = Place(document, path, id);
        Assert.Equal(IrPresence.Optional, place.Field.Presence);
        return Assert.Single(IrFieldText.Of(document, place.TypeName, place.Field, IrComments.All), l => l.StartsWith("May be left out", StringComparison.Ordinal));
    }

    [Fact]
    public void A_key_another_of_the_baseline_s_types_lacks_is_said_so_and_not_as_a_cause_its_sides_contradict()
    {
        // Both of the baseline's branches pair with the candidate's one row type; only one returns note. Each side says note is
        // always there, so neither database's own field leaves it out: the key is left out by the branch that doesn't return it.
        var document = Combined(
            """
            CREATE PROCEDURE shop.order_note @order_id int AS
            IF @order_id = 1 SELECT o.order_id, o.note FROM shop.customer_order AS o
            ELSE SELECT o.order_id FROM shop.customer_order AS o;
            """,
            "CREATE PROCEDURE shop.order_note @order_id int AS\nSELECT o.order_id, o.note FROM shop.customer_order AS o;");
        var sides = Assert.IsType<IrBothSides>(Place(document, "note", "shop.order_note").Field.Sides);
        Assert.Equal(IrPresence.Always, sides.Baseline.Presence);
        Assert.Equal(IrPresence.Always, sides.Candidate.Presence);

        Assert.Equal("May be left out: another of the baseline's types at this place doesn't return the key.", LeftOut(document, "note", "shop.order_note"));
    }

    [Fact]
    public void A_key_only_the_candidate_returns_is_said_to_be_missing_from_the_baseline() =>
        Assert.Equal(
            "May be left out: the baseline's types this one accepts don't return the key.",
            LeftOut(
                Combined(
                    "CREATE PROCEDURE shop.order_note AS SELECT o.order_id FROM shop.customer_order AS o;",
                    "CREATE PROCEDURE shop.order_note AS SELECT o.order_id, o.note FROM shop.customer_order AS o;"),
                "note",
                "shop.order_note"));

    [Fact]
    public void A_key_only_the_baseline_returns_is_said_to_be_missing_from_the_candidate() =>
        Assert.Equal(
            "May be left out: the candidate's type here doesn't return the key.",
            LeftOut(
                Combined(
                    "CREATE PROCEDURE shop.order_note AS SELECT o.order_id, o.note FROM shop.customer_order AS o;",
                    "CREATE PROCEDURE shop.order_note AS SELECT o.order_id FROM shop.customer_order AS o;"),
                "note",
                "shop.order_note"));

    [Fact]
    public void A_key_only_the_candidate_s_type_returns_claims_nothing_of_another_baseline_type_that_returns_it()
    {
        // Each branch pairs with its own: the candidate's first type has note, the baseline's first doesn't, so note has only the
        // candidate's side there; but the baseline's second branch returns note at the same place, so "the baseline doesn't
        // return the key" would be false.
        var document = Combined(
            """
            CREATE PROCEDURE shop.order_note @order_id int AS
            IF @order_id = 1 SELECT o.order_id, o.placed_at FROM shop.customer_order AS o
            ELSE SELECT o.order_id, o.note FROM shop.customer_order AS o;
            """,
            """
            CREATE PROCEDURE shop.order_note @order_id int AS
            IF @order_id = 1 SELECT o.order_id, o.placed_at, o.note FROM shop.customer_order AS o
            ELSE SELECT o.order_id, o.note FROM shop.customer_order AS o;
            """);
        var (type, note) = document.Types.SelectMany(t => t.Value.Fields.Select(f => (t.Key, Field: f))).Single(p => p.Field.Name == "note" && p.Field.Sides is IrCandidateOnly);
        Assert.Contains(document.Types.Values, t => t.Fields.Any(f => f.Name == "note" && f.Presence != IrPresence.Optional));

        Assert.Equal(
            "May be left out: the baseline's types this one accepts don't return the key.",
            Assert.Single(IrFieldText.Of(document, type, note, IrComments.All), l => l.StartsWith("May be left out", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(" FOR JSON PATH", " FOR JSON PATH, INCLUDE_NULL_VALUES", "the baseline leaves the key out when null where the candidate sends null")]
    [InlineData(" FOR JSON PATH, INCLUDE_NULL_VALUES", " FOR JSON PATH", "the candidate leaves the key out when null where the baseline sends null")]
    public void A_key_one_leaves_out_when_null_where_the_other_sends_null_says_which_does_which(string baseline, string candidate, string expected) =>
        Assert.Equal(
            $"May be left out: {expected}.",
            LeftOut(
                Combined(
                    $"CREATE PROCEDURE shop.order_note AS SELECT o.order_id, o.note FROM shop.customer_order AS o{baseline};",
                    $"CREATE PROCEDURE shop.order_note AS SELECT o.order_id, o.note FROM shop.customer_order AS o{candidate};"),
                "note",
                "shop.order_note"));

    [Fact]
    public void A_baseline_side_standing_for_types_that_send_the_key_two_ways_says_so_and_names_no_declaration_the_document_lacks()
    {
        // The candidate removed the branch that sent note as null: the baseline's side stands for both, so it says optional
        // (decision 0166), and the document declares no JSON, so no declared schema is named.
        var document = Combined(
            """
            CREATE PROCEDURE shop.order_note @order_id int AS
            IF @order_id = 1 SELECT o.order_id, o.note FROM shop.customer_order AS o FOR JSON PATH, INCLUDE_NULL_VALUES
            ELSE SELECT o.order_id, o.note FROM shop.customer_order AS o FOR JSON PATH;
            """,
            "CREATE PROCEDURE shop.order_note @order_id int AS\nSELECT o.order_id, o.note FROM shop.customer_order AS o FOR JSON PATH;");
        Assert.Equal(IrPresence.Optional, Assert.IsType<IrBothSides>(Place(document, "note", "shop.order_note").Field.Sides).Baseline.Presence);

        Assert.Equal(
            "May be left out: the baseline may leave the key out whatever its value, since its types here send it as null in one and leave it out when null in another.",
            LeftOut(document, "note", "shop.order_note"));
    }

    [Fact]
    public void A_document_of_one_database_says_the_declared_causes_alone_as_before()
    {
        var document = Infer();
        var place = Place(document, "note");
        var field = place.Field with { Presence = IrPresence.Optional };

        Assert.Equal(
            "May be left out: the reply of a REST endpoint had no body, or the schema its response is declared with doesn't require the key.",
            Assert.Single(IrFieldText.Of(document, place.TypeName, field, IrComments.All), l => l.StartsWith("May be left out", StringComparison.Ordinal)));
    }
}
