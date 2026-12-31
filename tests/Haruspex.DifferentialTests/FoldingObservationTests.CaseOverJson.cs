using System.Data.Common;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Where a CASE over JSON nests as JSON and where as escaped text, in each place that nests a value: a column of FOR JSON
/// PATH or AUTO, a value of <c>json_object</c> or <c>json_array</c>, the new value of <c>json_modify</c>, and a value of
/// <c>json_arrayagg</c> or <c>json_objectagg</c>. The server decides FOR JSON's when it derives the column's type, and the
/// others' later, after the plan has folded what it can (decision 0179).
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
            OfThoseRun(
                Here(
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
                ]),
                nesting),
            nesting);
    }

    [Fact]
    public async Task A_case_on_is_not_null_of_a_column_proved_not_null_nests_as_json_under_recompile_at_every_level_below_160()
    {
        // The same from level 100, read without OPENJSON, which needs 130: declared NOT NULL, kept from NULL by a CHECK, and by a
        // WHERE. FOR JSON decides before the plan, so it nests text at every level.
        string[] json = [.. server.Levels(EveryLevel).Where(l => l < 160).Select(l => $"{l} recompile")];
        string[] text = [.. server.Levels(EveryLevel).SelectMany(l => l < 160 ? new[] { $"{l}" } : [$"{l}", $"{l} recompile"])];
        var folded = $"text @ {string.Join(", ", text)} | json @ {string.Join(", ", json)}";
        const string Case = "CASE WHEN p.id IS NOT NULL THEN JSON_OBJECT('id': p.id) END";
        Assert.Equal(
            [folded, folded, folded],
            [
                .. await StyledNesting(InJsonObject, EveryLevel, [Case]),
                .. await StyledNesting("JSON_OBJECT('j': {c}) FROM k2.label AS p", EveryLevel, ["CASE WHEN p.code IS NOT NULL THEN JSON_OBJECT('id': p.id) END"]),
                .. await StyledNesting("JSON_OBJECT('j': {c}) FROM k2.product AS p WHERE p.ref > 0", EveryLevel, ["CASE WHEN p.ref IS NOT NULL THEN JSON_OBJECT('id': p.id) END"]),
            ]);
        Assert.Equal(["text"], await StyledNesting(InForJson, EveryLevel, [Case]));
    }

    [Fact]
    public async Task A_case_directly_a_column_of_for_json_is_text_wherever_its_first_condition_is_not_folded_when_the_type_is_derived()
    {
        // FOR JSON decides how a column nests when it derives the column's type, so a CASE or IIF there with a result of
        // nvarchar(max) JSON is text unless that folds it, which it does only where a condition holds no column, variable,
        // parameter or subquery: 1 = 1, OR 1 = 1, a comparison with NULL. A first condition on a parameter is not folded even
        // under OPTION (RECOMPILE), which folds it in json_object; nor one on a column the server can prove is never NULL; and the
        // last result may be JSON built here, which json_object nests as JSON. A later constant condition does not fold it.
        var nesting = await NestingIn(["FOR JSON PATH", "FOR JSON AUTO", "json_object"],
            (Product, "CASE WHEN @r = 7 THEN JSON_OBJECT('id': p.id) END"),
            (Product, "IIF(@r = 7, JSON_OBJECT('id': p.id), NULL)"),
            (Product, "CASE @r WHEN 7 THEN JSON_OBJECT('id': p.id) END"),
            (Product, "CASE WHEN p.ref = 42 THEN JSON_OBJECT('id': p.id) ELSE JSON_ARRAY(p.id) END"),
            (Product, "CASE WHEN p.id IS NOT NULL THEN JSON_QUERY(JSON_OBJECT('id': p.id)) END"),
            (Product, "CASE WHEN @r = 7 THEN JSON_OBJECT('id': p.id) WHEN 1 = 1 THEN JSON_ARRAY(p.id) END"),
            (Product, "CASE WHEN @r = 7 OR 1 = 1 THEN JSON_OBJECT('id': p.id) END"),
            (Product, "CASE WHEN @r = NULL THEN JSON_ARRAY(p.id) ELSE JSON_OBJECT('id': p.id) END"),
            (Product, "CASE WHEN 1 = 1 THEN JSON_OBJECT('id': p.id) END"));
        Assert.Equal(
            Here(
            [
                "FOR JSON PATH: text text",
                "FOR JSON AUTO: text text",
                "json_object: text text @ 130, 140, 150, 160, 170 | json json @ 130 recompile, 140 recompile, 150 recompile, 160 recompile, 170 recompile",
                "FOR JSON PATH: text text",
                "FOR JSON AUTO: text text",
                "json_object: text text @ 130, 140, 150, 160, 170 | json json @ 130 recompile, 140 recompile, 150 recompile, 160 recompile, 170 recompile",
                "FOR JSON PATH: text text",
                "FOR JSON AUTO: text text",
                "json_object: text text @ 130, 140, 150, 160, 170 | json json @ 130 recompile, 140 recompile, 150 recompile, 160 recompile, 170 recompile",
                "FOR JSON PATH: text text",
                "FOR JSON AUTO: text text",
                "json_object: json json",
                "FOR JSON PATH: text text",
                "FOR JSON AUTO: text text",
                "json_object: text text @ 130, 140, 150, 160, 160 recompile, 170, 170 recompile | json json @ 130 recompile, 140 recompile, 150 recompile",
                "FOR JSON PATH: text text",
                "FOR JSON AUTO: text text",
                "json_object: json json",
                "FOR JSON PATH: json json",
                "FOR JSON AUTO: json json",
                "json_object: json json",
                "FOR JSON PATH: json json",
                "FOR JSON AUTO: json json",
                "json_object: json json",
                "FOR JSON PATH: json json",
                "FOR JSON AUTO: json json",
                "json_object: json json",
            ]),
            nesting);
    }

    [Fact]
    public async Task A_case_directly_a_column_of_for_json_is_text_in_a_nested_path_a_function_and_a_batch()
    {
        // The same in a nested path, over a table variable in a FOR JSON nested in another, in an inline function called with a
        // literal, and on a batch's variable.
        var nesting = await Everywhere(Scalar, [
            "SELECT (SELECT p.id AS [a.id], CASE WHEN @r = 7 THEN JSON_OBJECT('id': p.id) END AS [a.x] FROM k2.product AS p ORDER BY p.id FOR JSON PATH){0}",
            """
            DECLARE @items TABLE (id int NOT NULL, ext_system nvarchar(20) NULL, ext_id int NULL);
            INSERT @items SELECT p.id, CASE WHEN p.ref IS NOT NULL THEN N'shop' END, p.ref FROM k2.product AS p;
            SELECT (SELECT 1 AS n, JSON_QUERY(COALESCE((SELECT i.id, CASE WHEN i.ext_id IS NOT NULL THEN JSON_QUERY(JSON_OBJECT('system': i.ext_system, 'id': i.ext_id)) END AS ref
                                                        FROM @items AS i ORDER BY i.id FOR JSON PATH), N'[]')) AS items
                    FOR JSON PATH, WITHOUT_ARRAY_WRAPPER){0}
            """,
            "SELECT l.j FROM k2.product_list(1) AS l{0}",
            "DECLARE @on bit = 1; SELECT (SELECT p.id, CASE WHEN @on = 1 THEN JSON_OBJECT('id': p.id) END AS x FROM k2.product AS p ORDER BY p.id FOR JSON PATH){0}",
        ]);
        Assert.Equal(
            [
                """[{"a":{"id":1,"x":"{\"id\":1}"}},{"a":{"id":2,"x":"{\"id\":2}"}}]""",
                """{"n":1,"items":[{"id":1,"ref":"{\"system\":\"shop\",\"id\":42}"},{"id":2}]}""",
                """[{"id":1,"x":"{\"id\":1}"},{"id":2,"x":"{\"id\":2}"}]""",
                """[{"id":1,"x":"{\"id\":1}"},{"id":2,"x":"{\"id\":2}"}]""",
            ],
            nesting);
    }

    [Fact]
    public async Task A_case_directly_a_value_of_a_constructor_whose_last_result_is_json_built_here_is_json_over_a_whole_table()
    {
        // Over a whole table (json_modify only so: see below), in json_object, json_array and json_modify a CASE or IIF whose
        // last result is nvarchar(max) JSON built here nests as JSON
        // where the server does not fold it, and where it does it is the JSON of the result it folds to, or NULL: every result
        // it folds to here is nvarchar(max) JSON (folded to a shorter one, it is text: FoldingObservationTests.ConstructorValue). Not in the aggregates, where it is text unless
        // folded, nor in FOR JSON. A string literal result is written into the JSON as it is unless the CASE is folded to it, and
        // then it is a string; CHOOSE is text.
        var nesting = await NestingIn(["json_object", "json_array", "json_modify", "json_arrayagg", "FOR JSON PATH"],
            (Product, "CASE WHEN p.ref = 42 THEN JSON_OBJECT('id': p.id) ELSE JSON_ARRAY(p.id) END"),
            (Product, "CASE WHEN @r = 7 THEN JSON_OBJECT('id': p.id) ELSE JSON_ARRAY(p.id) END"),
            (Product, "CASE WHEN 1 = 1 THEN JSON_OBJECT('id': p.id) ELSE JSON_ARRAY(p.id) END"),
            (Product, "CASE WHEN p.ref IS NULL THEN NULL ELSE JSON_QUERY(JSON_OBJECT('n': p.name)) END"),
            (Product, "CASE WHEN p.ref IS NULL THEN JSON_QUERY(N'[]') ELSE JSON_OBJECT('id': p.id) END"),
            (Product, "IIF(p.ref = 42, JSON_QUERY(p.doc), JSON_ARRAY(p.id))"),
            (Product, "CASE WHEN @r = 7 THEN N'[1]' ELSE JSON_ARRAY(p.id) END"),
            (Product, "CHOOSE(p.id, JSON_OBJECT('id': p.id), JSON_ARRAY(p.id))"));
        Assert.Equal(
            OfThoseRun(
                Here(
                [
                    "FOR JSON PATH: text text",
                    "json_object: json json",
                    "json_array: json json",
                    "json_modify: json json",
                    "json_arrayagg: text text",
                    "FOR JSON PATH: text text",
                    "json_object: json json",
                    "json_array: json json",
                    "json_modify: json json",
                    "json_arrayagg: json json",
                    "FOR JSON PATH: json json",
                    "json_object: json json",
                    "json_array: json json",
                    "json_modify: json json",
                    "json_arrayagg: json json",
                    "FOR JSON PATH: text null",
                    "json_object: json null",
                    "json_array: json null",
                    "json_modify: json null",
                    "json_arrayagg: text",
                    "FOR JSON PATH: text text",
                    "json_object: json json",
                    "json_array: json json",
                    "json_modify: json json",
                    "json_arrayagg: text text",
                    "FOR JSON PATH: text text",
                    "json_object: json json",
                    "json_array: json json",
                    "json_modify: json json",
                    "json_arrayagg: text text",
                    "FOR JSON PATH: text text",
                    "json_object: json json @ 130, 140, 150, 160, 170 | text text @ 130 recompile, 140 recompile, 150 recompile, 160 recompile, 170 recompile",
                    "json_array: json json @ 130, 140, 150, 160, 170 | text text @ 130 recompile, 140 recompile, 150 recompile, 160 recompile, 170 recompile",
                    "json_modify: json json @ 130, 140, 150, 160, 170 | text text @ 130 recompile, 140 recompile, 150 recompile, 160 recompile, 170 recompile",
                    "json_arrayagg: json json @ 130, 140, 150, 160, 170 | text text @ 130 recompile, 140 recompile, 150 recompile, 160 recompile, 170 recompile",
                    "FOR JSON PATH: text text",
                    "json_object: text text",
                    "json_array: text text",
                    "json_modify: text text",
                    "json_arrayagg: text text",
                ]),
                nesting),
            nesting);
    }

    [Fact]
    public async Task A_case_whose_last_result_is_a_for_json_or_aggregate_subquery_is_json_as_a_value_of_a_constructor()
    {
        // The same with a last result that is a FOR JSON or json_arrayagg subquery, or json_query of one, which an aggregate
        // can't take (130). The second product has no tags, so its subquery is NULL.
        const string Tags = "(SELECT t.name FROM k2.tag AS t WHERE t.product_id = p.id ORDER BY t.id FOR JSON PATH)";
        var nesting = await NestingIn(["json_object", "json_array", "json_modify", "FOR JSON PATH"],
            (Product, $"CASE WHEN p.ref = 42 THEN JSON_OBJECT('id': p.id) ELSE {Tags} END"),
            (Product, $"CASE WHEN p.ref IS NULL THEN JSON_QUERY(N'{{\"a\":1}}') ELSE JSON_QUERY({Tags}) END"),
            (Product, "CASE WHEN p.ref IS NULL THEN JSON_OBJECT('id': p.id) ELSE (SELECT JSON_ARRAYAGG(t.name) FROM k2.tag AS t WHERE t.product_id = p.id) END"));
        Assert.Equal(
            OfThoseRun(
                [
                    "FOR JSON PATH: text null",
                    "json_object: json null",
                    "json_array: json null",
                    "json_modify: json null",
                    "FOR JSON PATH: text text",
                    "json_object: json json",
                    "json_array: json json",
                    "json_modify: json json",
                    "FOR JSON PATH: text text",
                    "json_object: json json",
                    "json_array: json json",
                    "json_modify: json json",
                ],
                nesting),
            nesting);
    }

    [Fact]
    public async Task A_case_whose_last_result_is_json_built_here_is_json_in_json_object_and_json_array_in_any_query_with_a_from_but_not_in_json_modify()
    {
        // The same CASEs under a filter, a join and TOP. json_object and json_array nest each as JSON in every query; json_modify
        // nests it as JSON over a whole table, but as text under a filter on a column, a join or TOP, so the plan decides there.
        string[] sources =
        [
            "FROM k2.product AS p WHERE p.id < 100",
            "FROM k2.product AS p WHERE p.ref IS NOT NULL OR p.ref IS NULL",
            "FROM k2.product AS p JOIN k2.product AS q ON q.id = p.id",
        ];
        string[] expressions =
        [
            "CASE WHEN p.ref = 42 THEN JSON_OBJECT('id': p.id) ELSE JSON_ARRAY(p.id) END",
            "CASE WHEN @r = 7 THEN JSON_OBJECT('id': p.id) ELSE JSON_ARRAY(p.id) END",
            "CASE WHEN p.ref IS NULL THEN NULL ELSE JSON_OBJECT('id': p.id) END",
            "IIF(p.ref = 42, JSON_QUERY(N'[]'), JSON_OBJECT('id': p.id))",
        ];
        var nesting = await NestingIn(["json_object", "json_array", "json_modify"],
            [.. sources.SelectMany(f => expressions.Select(e => (f, e)))]);
        var top = await Everywhere(Scalar, [
            .. expressions.Select(e => $"SELECT CONCAT((SELECT TOP (1) JSON_OBJECT('x': {e}) FROM k2.product AS p ORDER BY p.id), ' ', (SELECT TOP (1) JSON_ARRAY({e}) FROM k2.product AS p ORDER BY p.id), ' ', (SELECT TOP (1) JSON_MODIFY(N'{{}}', '$.x', {e}) FROM k2.product AS p ORDER BY p.id)){{0}}"),
        ]);
        Assert.Equal(
            [
                """json_object: json json""",
                """json_array: json json""",
                """json_modify: text text""",
                """json_object: json json""",
                """json_array: json json""",
                """json_modify: json json""",
                """json_object: json null""",
                """json_array: json null""",
                """json_modify: text null""",
                """json_object: json json""",
                """json_array: json json""",
                """json_modify: text text""",
                """json_object: json json""",
                """json_array: json json""",
                """json_modify: json json""",
                """json_object: json json""",
                """json_array: json json""",
                """json_modify: json json""",
                """json_object: json null""",
                """json_array: json null""",
                """json_modify: json null""",
                """json_object: json json""",
                """json_array: json json""",
                """json_modify: json json""",
                """json_object: json json""",
                """json_array: json json""",
                """json_modify: text text""",
                """json_object: json json""",
                """json_array: json json""",
                """json_modify: json json""",
                """json_object: json null""",
                """json_array: json null""",
                """json_modify: text null""",
                """json_object: json json""",
                """json_array: json json""",
                """json_modify: text text""",
                """{"x":{"id":1}} [{"id":1}] {"x":"{\"id\":1}"}""",
                """{"x":{"id":1}} [{"id":1}] {"x":{"id":1}}""",
                """{"x":{"id":1}} [{"id":1}] {"x":"{\"id\":1}"}""",
                """{"x":[]} [[]] {"x":"[]"}""",
            ],
            [.. nesting, .. top]);
    }

    [Fact]
    public async Task A_case_the_plan_may_fold_nests_as_json_in_a_constructor_and_a_functions_column_as_its_reader_nests_it()
    {
        // What stays unknown. A CASE on a parameter is text in the constructors and aggregates as written but JSON under OPTION
        // (RECOMPILE); CHOOSE(1, …) is folded at 150 and above; a function's CASE on its parameter, called with a literal, is
        // folded in json_object at 150 and above. A function's column nests as its reader nests the CASE: text in FOR JSON,
        // JSON in json_object where the CASE's last result is JSON.
        var nesting = await NestingIn(["json_object", "json_array", "json_modify", "json_arrayagg", "FOR JSON PATH"],
            (Product, "CASE WHEN @r = 7 THEN JSON_OBJECT('id': p.id) END"),
            (Product, "CHOOSE(1, JSON_OBJECT('id': p.id), JSON_ARRAY(p.id))"),
            ("FROM k2.product_card(1) AS p", "p.x"),
            ("FROM k2.tag_choice() AS p", "p.x"));
        Assert.Equal(
            OfThoseRun(
                Here(
                [
                    "FOR JSON PATH: text text",
                    "json_object: text text @ 130, 140, 150, 160, 170 | json json @ 130 recompile, 140 recompile, 150 recompile, 160 recompile, 170 recompile",
                    "json_array: text text @ 130, 140, 150, 160, 170 | json json @ 130 recompile, 140 recompile, 150 recompile, 160 recompile, 170 recompile",
                    "json_modify: text text @ 130, 140, 150, 160, 170 | json json @ 130 recompile, 140 recompile, 150 recompile, 160 recompile, 170 recompile",
                    "json_arrayagg: text text @ 130, 140, 150, 160, 170 | json json @ 130 recompile, 140 recompile, 150 recompile, 160 recompile, 170 recompile",
                    "FOR JSON PATH: text text",
                    "json_object: text text @ 130, 140 | json json @ 130 recompile, 140 recompile, 150, 150 recompile, 160, 160 recompile, 170, 170 recompile",
                    "json_array: text text @ 130, 140 | json json @ 130 recompile, 140 recompile, 150, 150 recompile, 160, 160 recompile, 170, 170 recompile",
                    "json_modify: text text @ 130, 140 | json json @ 130 recompile, 140 recompile, 150, 150 recompile, 160, 160 recompile, 170, 170 recompile",
                    "json_arrayagg: text text @ 130, 140 | json json @ 130 recompile, 140 recompile, 150, 150 recompile, 160, 160 recompile, 170, 170 recompile",
                    "FOR JSON PATH: text text",
                    "json_object: text text @ 130, 140 | json json @ 130 recompile, 140 recompile, 150, 150 recompile, 160, 160 recompile, 170, 170 recompile",
                    "json_array: text text @ 130, 140 | json json @ 130 recompile, 140 recompile, 150, 150 recompile, 160, 160 recompile, 170, 170 recompile",
                    "json_modify: text text @ 130, 140 | json json @ 130 recompile, 140 recompile, 150, 150 recompile, 160, 160 recompile, 170, 170 recompile",
                    "json_arrayagg: text text @ 130, 140 | json json @ 130 recompile, 140 recompile, 150, 150 recompile, 160, 160 recompile, 170, 170 recompile",
                    "FOR JSON PATH: text null",
                    "json_object: json null",
                    "json_array: json null",
                    "json_modify: json null",
                    "json_arrayagg: json",
                ]),
                nesting),
            nesting);
    }

    /// <summary>Runs a query through <c>sp_executesql</c> with the parameters, and gives its first column's value in every row, in order.</summary>
    private static async Task<string> Rows(DbConnection connection, string query)
    {
        await using var command = Command(connection, "EXEC sp_executesql @q, N'@d int, @r int, @v nvarchar(max)', @d = 21, @r = 7, @v = N'[9]';", query);
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            rows.Add(await reader.IsDBNullAsync(0, TestContext.Current.CancellationToken) ? "NULL" : reader.GetString(0));
        return string.Join(" | ", rows);
    }

    [Fact]
    public async Task A_case_directly_a_column_the_statement_returns_as_rows_is_the_same_text_whether_or_not_the_server_folds_it()
    {
        // A column the statement returns as rows, where folding can't change the text: on a parameter (folded under OPTION
        // (RECOMPILE)), on IS NOT NULL of a column declared NOT NULL (folded at 130 to 150 under it) and on 1 = 1 (always
        // folded), the value is the text of the result taken, at every level and plan, as rows and through INSERT … EXEC.
        string[] expressions =
        [
            "CASE WHEN @r = 7 THEN JSON_OBJECT('id': p.id) ELSE JSON_ARRAY(p.id) END",
            "CASE WHEN p.id IS NOT NULL THEN JSON_OBJECT('id': p.id) END",
            "IIF(1 = 1, JSON_OBJECT('id': p.id), NULL)",
        ];
        var rows = await Everywhere(Rows, [
            .. expressions.Select(e => $"SELECT {e} AS x FROM k2.product AS p ORDER BY p.id{{0}}"),
            .. expressions.Select(e => $$"""
                DECLARE @t TABLE (n int IDENTITY, x nvarchar(max));
                INSERT @t (x) EXEC sp_executesql N'SELECT {{e.Replace("'", "''", StringComparison.Ordinal)}} AS x FROM k2.product AS p ORDER BY p.id{0}', N'@r int', @r = @r;
                SELECT t.x FROM @t AS t ORDER BY t.n;
                """),
        ]);
        Assert.Equal(6, rows.Length);
        Assert.All(rows, r => Assert.Equal("""{"id":1} | {"id":2}""", r));
    }

    private static readonly string[] JoinedColumns = ["t.i", "t.n"];
    private static readonly bool[] EitherOrder = [false, true];

    /// <summary>A CASE that is JSON where its <c>IS NULL</c> is folded and text otherwise, and an IIF that is the other way round.</summary>
    private static (string Expression, bool FoldedIsText)[] NullTests(string column) =>
        [($"CASE WHEN {column} IS NULL THEN {MaxJson} END", false), ($"IIF({column} IS NULL, {ShortJson}, {MaxJson})", true)];

    [Fact]
    public async Task Is_null_of_a_column_of_an_outer_join_without_a_match_is_folded_and_the_case_nests_as_its_result_does()
    {
        // The table's one row holds 2, so no join below finds a match.
        (string From, Func<int, bool, bool> Folded)[] joins =
        [
            ("FROM dbo.t AS u LEFT JOIN dbo.t AS t ON t.i = u.i + 1 WHERE t.i IS NULL", (level, _) => level == 170),
            ("FROM dbo.t AS t RIGHT JOIN dbo.t AS u ON t.i = u.i + 1 WHERE t.i IS NULL", (level, _) => level == 170),
            ("FROM dbo.t AS u LEFT JOIN (dbo.t AS t JOIN dbo.t AS w ON w.i = t.i) ON t.i = u.i + 1 WHERE t.i IS NULL", (level, _) => level == 170),
            ("FROM dbo.t AS u LEFT JOIN dbo.t AS t ON 1 = 0", (level, recompiled) => level >= 150 || (recompiled && level == 140)),

            // Not where the plan keeps the join's other rows too, and not seen to be under FULL JOIN.
            ("FROM dbo.t AS u LEFT JOIN dbo.t AS t ON t.i = u.i + 1", (_, _) => false),
            ("FROM dbo.t AS u FULL JOIN dbo.t AS t ON t.i = u.i + 1 WHERE t.i IS NULL", (_, _) => false),
        ];
        Assert.Equal("", await NotAsExpected(
            from kind in joins
            from column in JoinedColumns
            from test in NullTests(column)
            select (test.Expression, kind.From, (Func<int, bool, bool>)((level, recompiled) => kind.Folded(level, recompiled) == test.FoldedIsText))));
    }

    [Fact]
    public async Task Is_null_of_a_stored_column_is_not_folded_where_its_row_is_there()
    {
        // Folded, to FALSE here, the IIF whose last result is short JSON would be JSON.
        string[] sources =
        [
            "FROM dbo.t AS t", "FROM dbo.t AS t WHERE t.n = 2", "FROM dbo.t AS t JOIN dbo.t AS u ON u.i = t.i",
            "FROM dbo.t AS t LEFT JOIN dbo.t AS u ON u.i = t.i + 1 WHERE u.i IS NULL",
            "FROM dbo.t AS u LEFT JOIN dbo.t AS t ON t.i = u.i WHERE t.i = 2", "FROM dbo.t AS u LEFT JOIN dbo.t AS t ON t.i = u.i WHERE t.n > 1",
            "FROM dbo.t AS u LEFT JOIN dbo.t AS t ON t.i = u.i WHERE t.i IS NOT NULL", "FROM dbo.t AS u LEFT JOIN dbo.t AS t ON t.i = u.i JOIN dbo.t AS w ON w.i = t.i",
            "FROM dbo.t AS u FULL JOIN dbo.t AS t ON t.i = u.i WHERE t.i = 2 AND u.i = 2",
        ];
        Assert.Equal("", await NotAsExpected(
            from source in sources
            from column in JoinedColumns
            from shortFirst in EitherOrder
            select (shortFirst ? $"IIF({column} IS NULL, {ShortJson}, {MaxJson})" : $"IIF({column} IS NULL, {MaxJson}, {ShortJson})", source, (Func<int, bool, bool>)((_, _) => !shortFirst))));
    }
}
