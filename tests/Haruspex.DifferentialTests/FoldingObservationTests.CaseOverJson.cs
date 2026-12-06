namespace Haruspex.DifferentialTests;

/// <summary>
/// Where a CASE over JSON nests as JSON and where as escaped text, in each place that nests a value: a column of FOR JSON
/// PATH or AUTO, a value of <c>json_object</c> or <c>json_array</c>, the new value of <c>json_modify</c>, and a value of
/// <c>json_arrayagg</c> or <c>json_objectagg</c>. The server decides FOR JSON's when it derives the column's type, and the
/// others' later, after the plan has folded what it can (decision 0088).
/// </summary>
public partial class FoldingObservationTests
{
    /// <summary>
    /// Each place that nests a value: the query that nests <c>{e}</c> over the rows of <c>{from}</c> (whose source is
    /// <c>p</c>), and where each row's value is in what it returns (the path to an object and the key in it), or null where
    /// each item of what it returns is a row's value.
    /// </summary>
    private static readonly (string Name, string Query, string? Path, string? Key)[] Places =
    [
        ("FOR JSON PATH", "SELECT p.id, {e} AS x {from} ORDER BY p.id FOR JSON PATH", "$", "x"),
        ("FOR JSON AUTO", "SELECT p.id, {e} AS x {from} ORDER BY p.id FOR JSON AUTO", "$", "x"),
        ("json_object", "SELECT JSON_OBJECT('x': {e}) AS o {from} ORDER BY p.id FOR JSON PATH", "$.o", "x"),
        ("json_array", "SELECT JSON_ARRAY({e}) AS o {from} ORDER BY p.id FOR JSON PATH", "$.o", "0"),
        ("json_modify", "SELECT JSON_MODIFY(N'{}', '$.x', {e}) AS o {from} ORDER BY p.id FOR JSON PATH", "$.o", "x"),
        ("json_arrayagg", "SELECT JSON_ARRAYAGG({e} ORDER BY p.id) {from}", null, null),
        ("json_objectagg", "SELECT JSON_OBJECTAGG(CAST(p.id AS nvarchar(10)): {e}) {from}", null, null),
    ];

    /// <summary>The kind of an OPENJSON item's value: <c>text</c> for a string, <c>json</c> for an object or array, <c>null</c>.</summary>
    private const string Kind = "CASE {t} WHEN 0 THEN 'null' WHEN 1 THEN 'text' WHEN 4 THEN 'json' WHEN 5 THEN 'json' ELSE CONCAT('type ', {t}) END";

    /// <summary>
    /// How each expression nests in each of <paramref name="places"/> (all when none are named), over the rows of its FROM:
    /// one entry per expression and place, <c>place: kind kind</c>, a kind for each row in order (<see cref="Kind"/>; a value
    /// left out, as FOR JSON leaves out NULL, is <c>null</c>), with where each answer came from when they differ
    /// (<see cref="Everywhere"/>). The server reads what it nested with OPENJSON, in the same statement.
    /// </summary>
    private async Task<string[]> NestingIn(string[] places, params (string From, string Expression)[] expressions)
    {
        var chosen = Places.Where(p => places.Length == 0 || places.Contains(p.Name)).ToList();
        var queries = new List<string>();
        foreach (var (from, expression) in expressions)
        {
            foreach (var (_, query, path, key) in chosen)
            {
                var nested = query.Replace("{e}", expression, StringComparison.Ordinal).Replace("{from}", from, StringComparison.Ordinal);
                queries.Add(path is null
                    ? $"SELECT STRING_AGG({Kind.Replace("{t}", "r.[type]", StringComparison.Ordinal)}, ' ') WITHIN GROUP (ORDER BY CAST(r.[key] AS int)) FROM OPENJSON(({nested})) AS r{{0}}"
                    : $"SELECT STRING_AGG(ISNULL(x.kind, 'null'), ' ') WITHIN GROUP (ORDER BY CAST(r.[key] AS int)) FROM OPENJSON(({nested})) AS r "
                        + $"OUTER APPLY (SELECT {Kind.Replace("{t}", "i.[type]", StringComparison.Ordinal)} AS kind FROM OPENJSON(r.value, '{path}') AS i WHERE i.[key] = '{key}') AS x{{0}}");
            }
        }

        var answers = await Everywhere(Scalar, [.. queries]);
        return [.. answers.Select((a, i) => $"{chosen[i % chosen.Count].Name}: {a}")];
    }

    private const string Product = "FROM k2.product AS p";

    [Fact]
    public async Task A_column_proved_not_null_is_folded_in_is_not_null_at_levels_130_to_150_under_recompile_and_then_nests_as_json_outside_for_json()
    {
        // A CASE whose condition is IS NOT NULL of a column the server can prove is never NULL: declared NOT NULL, kept from NULL by
        // a CHECK, or by a WHERE that rejects NULL (a join's ON does as much). At levels 130, 140 and 150, under OPTION (RECOMPILE),
        // the server folds the condition to TRUE and the CASE to its result, which then nests as JSON everywhere but FOR JSON.
        // NOT (… IS NULL) is the same. Of a column that may be NULL, IS NOT NULL is never folded, nor IS NULL of one a WHERE
        // proves NULL. The second product's ref is NULL, so a WHERE that rejects NULL keeps only the first.
        var nesting = await NestingIn([],
            (Product, "CASE WHEN p.id IS NOT NULL THEN JSON_OBJECT('id': p.id) END"),
            (Product, "CASE WHEN NOT (p.id IS NULL) THEN JSON_OBJECT('id': p.id) END"),
            ("FROM k2.label AS p", "CASE WHEN p.code IS NOT NULL THEN JSON_OBJECT('id': p.id) END"),
            ($"{Product} WHERE p.ref > 0", "CASE WHEN p.ref IS NOT NULL THEN JSON_OBJECT('id': p.id) END"),
            (Product, "CASE WHEN p.ref IS NOT NULL THEN JSON_OBJECT('id': p.id) END"),
            ($"{Product} WHERE p.ref IS NULL", "CASE WHEN p.ref IS NULL THEN JSON_OBJECT('id': p.id) END"));
        Assert.Equal(
            [
                "FOR JSON PATH: text text",
                "FOR JSON AUTO: text text",
                "json_object: text text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json json @ 130 recompile, 140 recompile, 150 recompile",
                "json_array: text text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json json @ 130 recompile, 140 recompile, 150 recompile",
                "json_modify: text text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json json @ 130 recompile, 140 recompile, 150 recompile",
                "json_arrayagg: text text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json json @ 130 recompile, 140 recompile, 150 recompile",
                "json_objectagg: text text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json json @ 130 recompile, 140 recompile, 150 recompile",
                "FOR JSON PATH: text text",
                "FOR JSON AUTO: text text",
                "json_object: text text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json json @ 130 recompile, 140 recompile, 150 recompile",
                "json_array: text text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json json @ 130 recompile, 140 recompile, 150 recompile",
                "json_modify: text text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json json @ 130 recompile, 140 recompile, 150 recompile",
                "json_arrayagg: text text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json json @ 130 recompile, 140 recompile, 150 recompile",
                "json_objectagg: text text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json json @ 130 recompile, 140 recompile, 150 recompile",
                "FOR JSON PATH: text text",
                "FOR JSON AUTO: text text",
                "json_object: text text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json json @ 130 recompile, 140 recompile, 150 recompile",
                "json_array: text text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json json @ 130 recompile, 140 recompile, 150 recompile",
                "json_modify: text text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json json @ 130 recompile, 140 recompile, 150 recompile",
                "json_arrayagg: text text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json json @ 130 recompile, 140 recompile, 150 recompile",
                "json_objectagg: text text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json json @ 130 recompile, 140 recompile, 150 recompile",
                "FOR JSON PATH: text",
                "FOR JSON AUTO: text",
                "json_object: text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json @ 130 recompile, 140 recompile, 150 recompile",
                "json_array: text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json @ 130 recompile, 140 recompile, 150 recompile",
                "json_modify: text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json @ 130 recompile, 140 recompile, 150 recompile",
                "json_arrayagg: text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json @ 130 recompile, 140 recompile, 150 recompile",
                "json_objectagg: text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json @ 130 recompile, 140 recompile, 150 recompile",
                "FOR JSON PATH: text null",
                "FOR JSON AUTO: text null",
                "json_object: text null",
                "json_array: text null",
                "json_modify: text null",
                "json_arrayagg: text",
                "json_objectagg: text null",
                "FOR JSON PATH: text",
                "FOR JSON AUTO: text",
                "json_object: text",
                "json_array: text",
                "json_modify: text",
                "json_arrayagg: text",
                "json_objectagg: text",
            ],
            nesting);
    }
}
