using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// One <c>FOR JSON</c> array against a procedure whose branches each return one: the combined result may be one array, which is
/// read as null or at least one item. That is true of both databases, since a <c>FOR JSON</c> query over no rows returns no row
/// in every branch, and the combined document fits both (decision 0068). <c>CombinedTypesTests</c> calls pairs like these on a
/// server.
/// </summary>
public partial class IrCombinationTests
{
    private const string ListNotes = "CREATE PROCEDURE shop.list_notes @mode int AS SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH;";

    /// <summary>One branch leaves the note out when null and the other sends it as null.</summary>
    private const string ListNotesBranches = """
        CREATE PROCEDURE shop.list_notes @mode int AS
        IF @mode = 1 SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH;
        ELSE SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH, INCLUDE_NULL_VALUES;
        """;

    /// <summary>One array, and branches of arrays that hold it, each pair combined both ways round.</summary>
    public static TheoryData<string, string> OneArrayAgainstBranches => new()
    {
        { ListNotes, ListNotesBranches },
        {
            // Three branches, two of them with a key more.
            ListNotes,
            """
            CREATE PROCEDURE shop.list_notes @mode int AS
            IF @mode = 1 SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH;
            ELSE IF @mode = 2 SELECT o.order_id, o.note, o.qty FROM shop.orders AS o FOR JSON PATH;
            ELSE SELECT o.order_id, o.note, o.status FROM shop.orders AS o FOR JSON PATH, INCLUDE_NULL_VALUES;
            """
        },
        {
            // A branch of one object, without the array wrapper, beside one of an array.
            ListNotes,
            """
            CREATE PROCEDURE shop.list_notes @mode int AS
            IF @mode = 1 SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH, INCLUDE_NULL_VALUES;
            ELSE SELECT TOP (1) o.order_id, o.note FROM shop.orders AS o FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;
            """
        },
    };

    [Theory]
    [MemberData(nameof(OneArrayAgainstBranches))]
    public void One_JSON_array_against_branches_of_arrays_combines_and_fits_both_either_way_round(string one, string branches)
    {
        var single = Infer(one);
        var branched = Infer(branches);

        foreach (var (baseline, candidate) in new[] { (branched, single), (single, branched) })
        {
            var combined = Combine(baseline, candidate);

            Assert.Empty(combined.Findings);
            var result = Assert.Single(Assert.Single(combined.Document.Objects).Results!);
            Assert.Equal(IrEncoding.Json, result.Encoding);
            Assert.True(result.MayBeAbsent);
            FitsBoth(combined, baseline, candidate);
            FitsBoth(combined, baseline, candidate, strict: true);
        }
    }

    [Fact]
    public void One_JSON_array_against_a_baseline_whose_branches_join_into_it_is_one_array_read_as_at_least_one_item()
    {
        // The case the fit refused: the baseline's two arrays pair with the candidate's one, so the combined result is one array,
        // whose schema takes null or at least one item, which is what each of the baseline's branches sends.
        var combined = Combine(Infer(ListNotesBranches), Infer(ListNotes));

        var result = Assert.Single(Assert.Single(combined.Document.Objects).Results!);
        Assert.IsType<IrArray>(result.Type);
        Assert.Equal((1, null), (result.FewestItems, result.MostItems));
    }
}
