namespace Haruspex.TestSupport;

/// <summary>Queries of a set operation that have <c>FOR XML</c> or <c>FOR JSON</c>, and whether SQL Server refuses the module that holds them (1086).</summary>
public static class SetOperationDocuments
{
    private const string One = "SELECT N'a' AS a";
    private const string Two = "SELECT label FROM dbo.item";

    /// <summary>Each clause.</summary>
    public static IReadOnlyList<string> Clauses { get; } = ["FOR JSON PATH", "FOR XML PATH", "FOR XML RAW, ROOT('r')"];

    /// <summary>
    /// Each set operation, with <c>{0}</c> where a clause stands, and whether it is refused: in a subquery, a derived table or a CTE. The clause
    /// is on the last query, on one in parentheses first, last or between, or on one inside a group.
    /// </summary>
    public static IReadOnlyList<(string Query, bool Refused)> Forms { get; } =
    [
        .. new[] { "UNION", "UNION ALL", "EXCEPT", "INTERSECT" }.SelectMany(o => new (string, bool)[]
        {
            ($"{One} {o} {Two} {{0}}", o != "INTERSECT"),
            ($"{One} {o} ({Two} {{0}})", o != "INTERSECT"),
            ($"{One} {o} (({Two} {{0}}))", o != "INTERSECT"),
            ($"({Two} {{0}}) {o} {One}", o != "INTERSECT"),
        }),
        // INTERSECT is taken before the others, wherever it stands.
        ($"{One} UNION {One} INTERSECT {Two} {{0}}", false),
        ($"{One} INTERSECT {One} UNION {Two} {{0}}", true),
        ($"{One} EXCEPT ({Two} {{0}}) INTERSECT {One}", false),
        ($"{One} INTERSECT ({Two} {{0}}) EXCEPT {One}", false),
        ($"{One} UNION ({Two} {{0}}) EXCEPT {One}", true),
        ($"({Two} {{0}}) UNION {One} INTERSECT {One}", true),
        // Only an INTERSECT beside the query itself, not beside the group that holds it.
        ($"{One} INTERSECT ({One} UNION {Two} {{0}})", true),
        ($"({One} UNION {Two} {{0}}) INTERSECT {One}", true),
        ($"{One} UNION ({One} INTERSECT {Two} {{0}})", false),
        ($"({One} UNION {One}) INTERSECT {Two} {{0}}", false),
        // With two clauses, each query needs its own INTERSECT.
        ($"({Two} {{0}}) INTERSECT {One} UNION {Two} {{0}}", true),
        ($"({Two} {{0}}) INTERSECT {Two} {{0}}", false),
        // A clause after the parentheses of the last query, and one that no set operation holds.
        ($"SELECT d.a FROM ({One} UNION {Two}) AS d {{0}}", false),
    ];
}
