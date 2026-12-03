namespace Haruspex.DifferentialTests;

/// <summary>
/// One <c>FOR JSON</c> array against a procedure whose branches each return one, both ways round. The combined result is one
/// array where the branches' arrays join the one, read as null or at least one item; each branch is called against both
/// databases, in a procedure of its own, and so is a call whose branch matches no rows, which returns no row.
/// </summary>
public partial class CombinedTypesTests
{
    /// <summary>Boxes, one with no size: a key left out when null in one row and sent in the other.</summary>
    private const string Boxes = "FROM (VALUES (1, CAST(NULL AS int)), (2, 5)) AS v(box_id, size)";

    /// <summary>The procedure of one array, by name.</summary>
    private static string OneArray(string name) => $"CREATE PROCEDURE blend.{name} @mode int AS SELECT v.box_id, v.size {Boxes} FOR JSON PATH;";

    /// <summary>
    /// The procedure of two branches: the first leaves the size out when null, and the second sends it as null, or, where
    /// <paramref name="wrapped"/> is false, is one object without the array wrapper. The second matches no rows for any mode but 2.
    /// </summary>
    private static string Branches(string name, bool wrapped = true) =>
        $"CREATE PROCEDURE blend.{name} @mode int AS IF @mode = 1 SELECT v.box_id, v.size {Boxes} FOR JSON PATH "
        + $"ELSE SELECT TOP (1) v.box_id, v.size {Boxes} WHERE @mode = 2 FOR JSON PATH, {(wrapped ? "INCLUDE_NULL_VALUES" : "WITHOUT_ARRAY_WRAPPER")};";

    private static IEnumerable<Pair> BranchPairs =>
        from mode in Enumerable.Range(1, 3)
        from pair in new[]
        {
            new Pair($"one JSON array against the baseline's branches, mode {mode}", Branches($"list_lots_{mode}"), OneArray($"list_lots_{mode}"), []),
            new Pair($"the baseline's one JSON array against branches, mode {mode}", OneArray($"list_bays_{mode}"), Branches($"list_bays_{mode}"), []),
            new Pair($"one JSON array against the baseline's array or object, mode {mode}", Branches($"list_pens_{mode}", wrapped: false), OneArray($"list_pens_{mode}"), []),
            new Pair($"the baseline's one JSON array against an array or object, mode {mode}", OneArray($"list_pots_{mode}"), Branches($"list_pots_{mode}", wrapped: false), []),
        }
        select pair with { Params = new() { ["mode"] = mode } };
}
