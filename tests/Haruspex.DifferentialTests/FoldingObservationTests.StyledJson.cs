namespace Haruspex.DifferentialTests;

// JSON converted with a style, at every compatibility level SQL Server 2025 has. Below 130 the server ignores a style given with
// the value's own type, as though the conversion were written without one, so the JSON is still JSON; from 130 it is text.
public partial class FoldingObservationTests
{
    private static readonly int[] EveryLevel = [100, 110, 120, .. Levels];

    private const string Below130 = "json @ 100, 100 recompile, 110, 110 recompile, 120, 120 recompile | text @ 130, 130 recompile, 140, 140 recompile, 150, 150 recompile, 160, 160 recompile, 170, 170 recompile";

    /// <summary>How each conversion of the first product nests where <paramref name="wrap"/> writes it as the key <c>j</c>: as <c>json</c>, or as <c>text</c>, at every level.</summary>
    private async Task<string[]> StyledNesting(string wrap, IReadOnlyList<int> levels, IEnumerable<string> conversions) =>
        await Everywhere(
            async (connection, query) =>
            {
                var answer = await Scalar(connection, query);
                return !answer.StartsWith("{\"j\":", StringComparison.Ordinal) ? answer : answer.StartsWith("{\"j\":\"", StringComparison.Ordinal) ? "text" : "json";
            },
            [.. conversions.Select(c => $"SELECT {wrap.Replace("{c}", c, StringComparison.Ordinal)}{{0}}")],
            levels);

    /// <summary>Styles JSON is converted with: ones a string may have, ones only a date or a binary has, a parameter's and an expression's.</summary>
    private static readonly string[] JsonStyles = ["0", "1", "2", "126", "-1", "@r", "0 + 0"];

    private const string InForJson = "(SELECT {c} AS j FROM k2.product AS p WHERE p.id = 1 FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)";
    private const string InJsonObject = "JSON_OBJECT('j': {c}) FROM k2.product AS p WHERE p.id = 1";

    [Fact]
    public async Task Json_converted_with_a_style_to_its_own_type_is_json_below_level_130_and_text_from_it()
    {
        // Built JSON is nvarchar(max), json_query of a max column too, and json_query of a literal nvarchar(4000). Any style,
        // a parameter's and one that means nothing included; and a conversion of that conversion.
        string[] conversions =
        [
            .. JsonStyles.Select(style => $"CONVERT(nvarchar(max), JSON_OBJECT('id': p.id), {style})"),
            "CONVERT(nvarchar(max), (SELECT t.name FROM k2.tag AS t FOR JSON PATH), 0)",
            "CONVERT(nvarchar(max), (SELECT t.name FROM k2.tag AS t FOR JSON AUTO), 0)",
            "CONVERT(nvarchar(max), JSON_ARRAY(p.id), 0)",
            "CONVERT(nvarchar(max), (SELECT JSON_ARRAYAGG(t.id) FROM k2.tag AS t), 0)",
            "CONVERT(nvarchar(max), (SELECT JSON_OBJECTAGG(t.name: t.id) FROM k2.tag AS t), 0)",
            "CONVERT(nvarchar(max), JSON_QUERY(p.doc), 0)",
            "CONVERT(nvarchar(4000), JSON_QUERY(N'[1]'), 0)",
            "CONVERT(nvarchar(max), CONVERT(nvarchar(max), JSON_ARRAY(p.id), 0))",
            "CONVERT(nvarchar(max), CONVERT(nvarchar(max), JSON_ARRAY(p.id)), 0)",
        ];
        foreach (var wrap in new[] { InForJson, InJsonObject })
        {
            var nesting = await StyledNesting(wrap, EveryLevel, conversions);
            Assert.Equal(OfThoseRun(Here([.. Enumerable.Repeat(Below130, conversions.Length)]), nesting), nesting);
        }

        // TRY_CONVERT alike, from 110, the first level with it (195 below).
        Assert.Equal(
            Here(Below130.Replace("100, 100 recompile, ", "", StringComparison.Ordinal)),
            await StyledNesting(InForJson, [.. EveryLevel.Skip(1)], ["TRY_CONVERT(nvarchar(max), JSON_ARRAY(p.id), 1)"]));

        // A style that is NULL is ignored below 130 too, and makes the conversion NULL from there, so the key is left out.
        Assert.Equal(Here(Below130.Replace("text", "{}", StringComparison.Ordinal)), await StyledNesting(InForJson, EveryLevel, ["CONVERT(nvarchar(max), JSON_ARRAY(p.id), NULL)"]));
    }

    [Fact]
    public async Task Json_converted_with_a_style_to_another_type_or_without_one_nests_the_same_at_every_level()
    {
        string[] text =
        [
            "CONVERT(nvarchar(4000), JSON_ARRAY(p.id), 0)", "CONVERT(nvarchar(50), JSON_ARRAY(p.id), 0)", "CONVERT(varchar(max), JSON_ARRAY(p.id), 0)", "CONVERT(nchar(20), JSON_ARRAY(p.id), 0)",
            "CONVERT(nvarchar(max), JSON_ARRAY(p.id RETURNING json), 0)", "CONVERT(nvarchar(max), JSON_QUERY(N'[1]'), 0)", "CONVERT(nvarchar(50), JSON_QUERY(N'[1]'), 0)",
            "CONVERT(nvarchar(max), (SELECT p.id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER), 0)",
        ];
        string[] json = ["CONVERT(nvarchar(max), JSON_ARRAY(p.id))", "CONVERT(json, JSON_ARRAY(p.id), 0)", "CONVERT(nvarchar(4000), JSON_QUERY(N'[1]'))"];
        foreach (var wrap in new[] { InForJson, InJsonObject })
        {
            var (asText, asJson) = (await StyledNesting(wrap, EveryLevel, text), await StyledNesting(wrap, EveryLevel, json));
            Assert.Equal(OfThoseRun([.. Enumerable.Repeat("text", text.Length)], asText), asText);
            Assert.Equal(OfThoseRun([.. Enumerable.Repeat("json", json.Length)], asJson), asJson);
        }
    }

    [Fact]
    public async Task Json_converted_with_a_style_is_the_same_text_at_every_level_where_only_its_text_is_read()
    {
        // A row's own column, json_query of it, and a variable and a table variable it is assigned to.
        const string Styled = "CONVERT(nvarchar(max), JSON_ARRAY(p.id), 0)";
        Assert.Equal(
            ["[1]", "[1]", """{"j":[1]}""", """{"j":"[1]"}""", """{"j":"[1]"}"""],
            await Everywhere(
                Scalar,
                [
                    $"SELECT {Styled} FROM k2.product AS p WHERE p.id = 1{{0}}",
                    $"SELECT CONVERT(nvarchar(4000), JSON_QUERY(N'[1]'), 0) FROM k2.product AS p WHERE p.id = 1{{0}}",
                    $"SELECT (SELECT JSON_QUERY({Styled}) AS j FROM k2.product AS p WHERE p.id = 1 FOR JSON PATH, WITHOUT_ARRAY_WRAPPER){{0}}",
                    $"DECLARE @x nvarchar(max); SELECT @x = {Styled} FROM k2.product AS p WHERE p.id = 1{{0}}; SELECT (SELECT @x AS j FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)",
                    $"DECLARE @x TABLE (j nvarchar(max)); INSERT @x SELECT {Styled} FROM k2.product AS p WHERE p.id = 1{{0}}; SELECT (SELECT j FROM @x FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)",
                ],
                EveryLevel));
    }
}
