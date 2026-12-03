using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// A <c>FOR JSON</c> key from a nullable column, so left out when null, that one database returns and the other doesn't: the
/// combined key may be left out and is never null, which is true of both, and the combined document fits both (decision 0068),
/// since a key left out when null never arrives as null. <c>CombinedTypesTests</c> calls pairs like these on a server.
/// </summary>
public partial class IrCombinationTests
{
    /// <summary>Each shape with the key and without it: the row's own, a nested object's and the rows of a nested array.</summary>
    public static TheoryData<string, string> LeftOutKeyShapes => new()
    {
        {
            "CREATE PROCEDURE shop.list_boxes AS SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH;",
            "CREATE PROCEDURE shop.list_boxes AS SELECT o.order_id FROM shop.orders AS o FOR JSON PATH;"
        },
        {
            "CREATE PROCEDURE shop.list_boxes AS SELECT o.order_id, o.qty AS [detail.qty], o.note AS [detail.note] FROM shop.orders AS o FOR JSON PATH;",
            "CREATE PROCEDURE shop.list_boxes AS SELECT o.order_id, o.qty AS [detail.qty] FROM shop.orders AS o FOR JSON PATH;"
        },
        {
            "CREATE PROCEDURE shop.list_boxes AS SELECT o.order_id, (SELECT i.qty, i.note FROM shop.orders AS i WHERE i.order_id = o.order_id FOR JSON PATH) AS lines FROM shop.orders AS o FOR JSON PATH;",
            "CREATE PROCEDURE shop.list_boxes AS SELECT o.order_id, (SELECT i.qty FROM shop.orders AS i WHERE i.order_id = o.order_id FOR JSON PATH) AS lines FROM shop.orders AS o FOR JSON PATH;"
        },
    };

    [Theory]
    [MemberData(nameof(LeftOutKeyShapes))]
    public void A_JSON_key_left_out_when_null_that_only_one_returns_may_be_left_out_is_never_null_and_fits_both(string with, string without)
    {
        var having = Infer(with);
        var lacking = Infer(without);

        foreach (var (baseline, candidate) in new[] { (lacking, having), (having, lacking) })
        {
            var combined = Combine(baseline, candidate);

            Assert.Empty(combined.Findings);
            var note = Assert.Single(combined.Document.Types.Values.SelectMany(t => t.Fields), f => f.Name == "note");
            Assert.Equal((IrPresence.Optional, false), (note.Presence, note.Nullable));

            // The side of the database that returns it says what that database does: left out when null.
            var side = note.Sides switch
            {
                IrCandidateOnly only when ReferenceEquals(candidate, having) => only.Candidate,
                IrBaselineOnly only when ReferenceEquals(baseline, having) => only.Baseline,
                var other => throw new Xunit.Sdk.XunitException($"sides {other}"),
            };
            Assert.Equal(IrPresence.OmittedWhenNull, side.Presence);
            Assert.NotEmpty(side.NullableBecause);

            FitsBoth(combined, baseline, candidate);
            FitsBoth(combined, baseline, candidate, strict: true);
        }
    }

    [Fact]
    public void A_JSON_key_sent_as_null_that_only_one_returns_may_be_left_out_or_null_and_fits_both()
    {
        // The fit's exemption is for a key left out when null alone: one sent as null is combined as nullable, which both accept.
        var having = Infer("CREATE PROCEDURE shop.list_boxes AS SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH, INCLUDE_NULL_VALUES;");
        var lacking = Infer("CREATE PROCEDURE shop.list_boxes AS SELECT o.order_id FROM shop.orders AS o FOR JSON PATH, INCLUDE_NULL_VALUES;");

        foreach (var (baseline, candidate) in new[] { (lacking, having), (having, lacking) })
        {
            var combined = Combine(baseline, candidate);

            Assert.Empty(combined.Findings);
            var note = Field(combined.Document, "shop.list_boxes", "note");
            Assert.Equal((IrPresence.Optional, true), (note.Presence, note.Nullable));
            FitsBoth(combined, baseline, candidate);
        }
    }

    [Fact]
    public void A_JSON_key_left_out_when_null_and_never_null_combines_as_itself_and_one_only_one_returns_may_be_left_out()
    {
        // Inference writes a key left out when null only with a reason, so this document is made by hand: such a key is always there.
        var inferred = Infer("CREATE PROCEDURE shop.list_boxes AS SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH;");
        var having = inferred with
        {
            Types = inferred.Types.ToDictionary(
                t => t.Key,
                t => t.Value with { Fields = [.. t.Value.Fields.Select(f => f.Name == "note" ? f with { NullableBecause = [] } : f)] },
                StringComparer.Ordinal),
        };
        var lacking = Infer("CREATE PROCEDURE shop.list_boxes AS SELECT o.order_id FROM shop.orders AS o FOR JSON PATH;");

        var itself = Combine(having, having);
        Assert.Empty(itself.Findings);
        Assert.Equal((IrPresence.OmittedWhenNull, false), (Field(itself.Document, "shop.list_boxes", "note").Presence, Field(itself.Document, "shop.list_boxes", "note").Nullable));
        FitsBoth(itself, having, having);

        foreach (var (baseline, candidate) in new[] { (lacking, having), (having, lacking) })
        {
            var combined = Combine(baseline, candidate);

            Assert.Empty(combined.Findings);
            var note = Field(combined.Document, "shop.list_boxes", "note");
            Assert.Equal((IrPresence.Optional, false), (note.Presence, note.Nullable));
            FitsBoth(combined, baseline, candidate);
        }
    }
}
