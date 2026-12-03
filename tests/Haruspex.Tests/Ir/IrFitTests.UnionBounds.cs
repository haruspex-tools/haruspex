using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// How many rows a result has, where the database's result is a union of arrays: one branch's rows or another's. The result's
/// row bounds are facts of every call, whichever branch runs: a <c>FOR JSON</c> query over no rows returns no row, so any array
/// that arrives has an item, and a query the IR proves returns one row returns one in every branch. So each array the database
/// may send is bounded by them. The application's union is read as its schemas write it, with no bound of the result's.
/// </summary>
public partial class IrFitTests
{
    /// <summary>One <c>FOR JSON</c> array: the application's schema takes null or at least one item.</summary>
    private const string OneArray = "CREATE PROCEDURE shop.list_cards @mode int AS SELECT o.order_id, o.customer FROM shop.orders AS o FOR JSON PATH;";

    /// <summary>The same array from one branch, and from another with a key more.</summary>
    private const string TwoArrays = """
        CREATE PROCEDURE shop.list_cards @mode int AS
        IF @mode = 1 SELECT o.order_id, o.customer FROM shop.orders AS o FOR JSON PATH;
        ELSE SELECT o.order_id, o.customer, o.qty FROM shop.orders AS o FOR JSON PATH;
        """;

    /// <summary>The same with a third branch, of another key more.</summary>
    private const string ThreeArrays = """
        CREATE PROCEDURE shop.list_cards @mode int AS
        IF @mode = 1 SELECT o.order_id, o.customer FROM shop.orders AS o FOR JSON PATH;
        ELSE IF @mode = 2 SELECT o.order_id, o.customer, o.qty FROM shop.orders AS o FOR JSON PATH;
        ELSE SELECT o.order_id, o.customer, o.status FROM shop.orders AS o FOR JSON PATH;
        """;

    /// <summary>The findings the application refuses: a key the database adds, which it ignores, is no matter here.</summary>
    private static List<string> Refusals(IrDocument application, IrDocument database) =>
        [.. Fit(application, database).Where(f => f.StartsWith("refused:", StringComparison.Ordinal))];

    /// <summary>The variants of the database's one result.</summary>
    private static Haruspex.Collections.EquatableArray<IrType> Variants(IrDocument document) => ((IrUnion)document.Objects.Single().Results![0].Type).Variants;

    [Theory]
    [InlineData(TwoArrays, 2)]
    [InlineData(ThreeArrays, 3)]
    public void A_union_of_JSON_arrays_has_an_item_in_each_array_and_fits_an_application_that_counts_on_one(string branches, int count)
    {
        // Observed: each branch's FOR JSON over no rows returns no row, which reads as null, so every array that arrives has an item.
        var database = Infer(branches);
        Assert.Equal(count, Variants(database).Count);
        Assert.All(Variants(database), v => Assert.IsType<IrArray>(v));

        Assert.Empty(Refusals(Infer(OneArray), database));
    }

    [Fact]
    public void A_union_of_a_JSON_array_and_an_object_still_refuses_the_object_and_bounds_the_array()
    {
        // The array is bounded as one result's would be; the object (WITHOUT_ARRAY_WRAPPER) is another kind, which an array refuses.
        var database = Infer("""
            CREATE PROCEDURE shop.list_cards @mode int AS
            IF @mode = 1 SELECT o.order_id, o.customer FROM shop.orders AS o FOR JSON PATH;
            ELSE SELECT TOP (1) o.order_id, o.customer FROM shop.orders AS o FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;
            """);
        Assert.Collection(Variants(database), v => Assert.IsType<IrArray>(v), v => Assert.IsType<IrRef>(v));

        Assert.Equal(["refused: shop.list_cards results[0]: type changed from an array of the object ListCardsRow to the object ListCardsRow2"], Fit(Infer(OneArray), database));
    }

    [Fact]
    public void A_union_of_JSON_arrays_still_refuses_an_application_that_takes_one_item_at_most()
    {
        // TOP (1): the application's schema takes exactly one item, and either branch may now send more.
        var application = Infer(Edit(OneArray, "SELECT o.order_id", "SELECT TOP (1) o.order_id"));

        Assert.Equal(
            [
                "refused: shop.list_cards results[0]: number of items changed from exactly 1 to at least 1",
                "refused: shop.list_cards results[0]: number of items changed from exactly 1 to at least 1",
            ],
            Refusals(application, Infer(TwoArrays)));
    }

    [Fact]
    public void A_union_of_a_JSON_branch_of_one_row_and_one_of_many_is_bounded_as_many_in_each_array()
    {
        // The result's cardinality is joined over every branch, so one branch's TOP (1) bounds neither array: the application
        // that takes exactly one item is refused both, as at least one.
        var database = Infer("""
            CREATE PROCEDURE shop.list_cards @mode int AS
            IF @mode = 1 SELECT TOP (1) o.order_id, o.customer FROM shop.orders AS o FOR JSON PATH;
            ELSE SELECT o.order_id, o.customer, o.qty FROM shop.orders AS o FOR JSON PATH;
            """);
        var result = database.Objects.Single().Results![0];
        Assert.Equal((IrCardinality.Many, null, null), (result.Cardinality, result.FewestItems, result.MostItems));
        Assert.Equal(2, Variants(database).Count);

        Assert.Equal(
            [
                "refused: shop.list_cards results[0]: number of items changed from exactly 1 to at least 1",
                "refused: shop.list_cards results[0]: number of items changed from exactly 1 to at least 1",
            ],
            Refusals(Infer(Edit(OneArray, "SELECT o.order_id", "SELECT TOP (1) o.order_id")), database));
    }

    [Fact]
    public void A_union_of_JSON_arrays_that_may_be_missing_keeps_an_item_in_each_array_and_is_refused_as_missing()
    {
        // With no ELSE the set may not be sent, which reads as null, not as an array: any array that does arrive still has an
        // item, so the only refusal is the set's own.
        var database = Infer("""
            CREATE PROCEDURE shop.list_cards @mode int AS
            IF @mode = 1 SELECT o.order_id, o.customer FROM shop.orders AS o FOR JSON PATH;
            ELSE IF @mode = 2 SELECT o.order_id, o.customer, o.qty FROM shop.orders AS o FOR JSON PATH;
            """);
        Assert.True(database.Objects.Single().Results![0].MayBeMissing);

        Assert.Equal(["refused: shop.list_cards results[0]: may now be missing"], Refusals(Infer(OneArray), database));
    }

    /// <summary>One row, from an aggregate with no <c>GROUP BY</c>: the application's schema takes exactly one.</summary>
    private const string OneRow = "CREATE PROCEDURE shop.count_orders @mode int AS SELECT COUNT(*) AS n FROM shop.orders AS o;";

    [Fact]
    public void A_union_of_rowsets_that_each_return_one_row_fits_an_application_that_counts_on_one()
    {
        var database = Infer("""
            CREATE PROCEDURE shop.count_orders @mode int AS
            IF @mode = 1 SELECT COUNT(*) AS n FROM shop.orders AS o;
            ELSE SELECT COUNT(*) AS n, MAX(o.qty) AS most FROM shop.orders AS o;
            """);
        Assert.Equal(IrCardinality.One, database.Objects.Single().Results![0].Cardinality);
        Assert.Equal(2, Variants(database).Count);

        Assert.Empty(Refusals(Infer(OneRow), database));
    }

    [Fact]
    public void A_union_of_rowsets_one_of_which_may_return_none_is_still_refused_by_an_application_that_counts_on_one()
    {
        // The real narrowing: a branch that may return no rows, met by an application whose schema takes exactly one.
        var database = Infer("""
            CREATE PROCEDURE shop.count_orders @mode int AS
            IF @mode = 1 SELECT COUNT(*) AS n FROM shop.orders AS o;
            ELSE SELECT o.order_id AS n, o.qty AS most FROM shop.orders AS o;
            """);
        Assert.Equal(IrCardinality.Many, database.Objects.Single().Results![0].Cardinality);

        Assert.Equal(
            [
                "refused: shop.count_orders results[0]: number of items changed from exactly 1 to any",
                "refused: shop.count_orders results[0]: number of items changed from exactly 1 to any",
            ],
            Refusals(Infer(OneRow), database));
    }

    [Fact]
    public void A_union_of_rowsets_that_each_return_one_row_when_sent_is_still_refused_where_the_set_may_be_missing()
    {
        // With no ELSE the set may not be sent, and a missing rowset reads as no rows: no branch's bound holds for what is read.
        var database = Infer("""
            CREATE PROCEDURE shop.count_orders @mode int AS
            IF @mode = 1 SELECT COUNT(*) AS n FROM shop.orders AS o;
            ELSE IF @mode = 2 SELECT COUNT(*) AS n, MAX(o.qty) AS most FROM shop.orders AS o;
            """);
        Assert.True(database.Objects.Single().Results![0].MayBeMissing);

        Assert.Equal(
            [
                "refused: shop.count_orders results[0]: may now be missing",
                "refused: shop.count_orders results[0]: number of items changed from exactly 1 to at most 1",
                "refused: shop.count_orders results[0]: number of items changed from exactly 1 to at most 1",
            ],
            Refusals(Infer(OneRow), database));
    }

    [Fact]
    public void An_application_s_union_of_arrays_is_read_without_the_result_s_bounds_as_its_schemas_write_it()
    {
        // The application's schemas bound no array of a union by the result, so it takes any number of rows: one branch now
        // returning many fits.
        var application = Infer("""
            CREATE PROCEDURE shop.count_orders @mode int AS
            IF @mode = 1 SELECT COUNT(*) AS n FROM shop.orders AS o;
            ELSE SELECT COUNT(*) AS n, MAX(o.qty) AS most FROM shop.orders AS o;
            """);
        var database = Infer("""
            CREATE PROCEDURE shop.count_orders @mode int AS
            IF @mode = 1 SELECT COUNT(*) AS n FROM shop.orders AS o;
            ELSE SELECT o.order_id AS n, o.qty AS most FROM shop.orders AS o;
            """);

        Assert.Empty(Refusals(application, database));
    }
}
