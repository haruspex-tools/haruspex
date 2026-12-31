namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// What of the deployed fixtures SQL Server 2022 can't hold or run, since they are written for 2025. Each list is exact: a file missing from
/// <see cref="Refused"/>, or one there that 2022 takes, fails the deployment (<see cref="Deployer"/>), and <c>OlderFixturesTests</c> runs every
/// procedure of <see cref="Failing"/> and expects its error. So a run on 2022 leaves out nothing that isn't named here.
/// </summary>
internal static class OlderFixtures
{
    /// <summary>The scripts 2022 refuses, by fixture: each file's name below the fixture's <c>database</c>, or <c>seed.sql</c>, with the error.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> Refused { get; } = new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.Ordinal)
    {
        ["flow"] = new Dictionary<string, int>
        {
            ["procedures/part_counts.sql"] = ServerFeature.TableAsSelect.Error,
            ["procedures/sale_adjustments.sql"] = ServerFeature.DoubleBar.Error,
            ["procedures/sale_letters.sql"] = ServerFeature.DoubleBar.Error,
        },
        ["folds"] = new Dictionary<string, int>
        {
            ["procedures/product_refs.sql"] = ServerFeature.JsonArrayAgg.Error,
            ["views/product_card.sql"] = OrderedAggregate,
        },
        ["guesthouse"] = new Dictionary<string, int>
        {
            ["procedures/best_room.sql"] = ServerFeature.JsonObjectAgg.Error,
            ["procedures/nights.sql"] = ServerFeature.JsonObjectAgg.Error,
            ["procedures/rooms.sql"] = ServerFeature.JsonObjectAgg.Error,
        },
        ["kennel"] = new Dictionary<string, int> { ["procedures/coalesce_into_variable.sql"] = ServerFeature.JsonArrayAgg.Error },

        // Its tables hold json columns, or refer to one that does, so it has no rows, and nothing of it runs.
        ["payloads"] = new Dictionary<string, int>
        {
            ["procedures/author_stats.sql"] = OrderedAggregate,
            ["procedures/get_author.sql"] = OrderedAggregate,
            ["procedures/list_books.sql"] = OrderedAggregate,
            ["procedures/review_digest.sql"] = OrderedAggregate,
            ["procedures/reviews_by_book.sql"] = OrderedAggregate,
            ["tables/author.sql"] = ServerFeature.JsonType.Error,
            ["tables/book.sql"] = NoSuchReferenced,
            ["tables/book_tag.sql"] = NoSuchReferenced,
            ["tables/review.sql"] = NoSuchReferenced,
            [Seed] = NoSuchObject,
        },
        ["till"] = new Dictionary<string, int> { ["procedures/add_lines.sql"] = ServerFeature.JsonType.Error },
        ["trees"] = new Dictionary<string, int>
        {
            ["functions/parts_by_name.sql"] = ServerFeature.JsonObjectAgg.Error,
            ["functions/parts_in_a_list.sql"] = OrderedAggregate,
            ["functions/parts_or_note.sql"] = ServerFeature.JsonObjectAgg.Error,
            ["functions/rows_by_name.sql"] = ServerFeature.JsonObjectAgg.Error,
        },
    };

    /// <summary>The procedures of <c>runs.json</c> that 2022 can't run, each with the error of every run of it.</summary>
    public static IReadOnlyDictionary<string, int> Failing { get; } = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["flow.part_counts"] = NoSuchProcedure,
        ["flow.sale_adjustments"] = NoSuchProcedure,
        ["flow.sale_letters"] = NoSuchProcedure,
        ["gym.name_matches"] = ServerFeature.RegexpRows.Error,
        ["store.product_cards"] = NoSuchObject,
        ["store.product_refs"] = NoSuchProcedure,
        ["inn.best_room"] = NoSuchProcedure,
        ["inn.nights"] = NoSuchProcedure,
        ["inn.rooms"] = NoSuchProcedure,
        ["kennel.coalesce_into_variable"] = NoSuchProcedure,
        ["pay.author_card_rows"] = NoSuchObject,
        ["pay.author_cards"] = NoSuchObject,
        ["pay.author_documents"] = NoSuchObject,
        ["pay.author_stats"] = NoSuchProcedure,
        ["pay.get_author"] = NoSuchProcedure,
        ["pay.list_books"] = NoSuchProcedure,
        ["pay.review_digest"] = NoSuchProcedure,
        ["pay.reviews_by_book"] = NoSuchProcedure,
        ["bom.show_nested"] = NoSuchFunction,
    };

    /// <summary>A fixture's seed, as <see cref="Refused"/> names it.</summary>
    public const string Seed = "seed.sql";

    // JSON_ARRAYAGG with an ORDER BY in it: the parser stops at the ORDER before it looks the name up.
    private const int OrderedAggregate = 156;
    private const int NoSuchReferenced = 1767;
    internal const int NoSuchObject = 208;
    private const int NoSuchProcedure = 2812;
    private const int NoSuchFunction = 4121;

    /// <summary>What <paramref name="version"/> refuses of a fixture: nothing on 2025.</summary>
    public static IReadOnlyDictionary<string, int> RefusedBy(ServerVersion version, string fixture) =>
        version == ServerVersion.V2022 && Refused.TryGetValue(fixture, out var refused) ? refused : new Dictionary<string, int>();

    /// <summary>Whether <paramref name="version"/> runs a fixture's procedure.</summary>
    public static bool Runs(ServerVersion version, string procedure) => version != ServerVersion.V2022 || !Failing.ContainsKey(procedure);
}
