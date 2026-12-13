using System.Text.RegularExpressions;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// The generated check of JSON text a caller writes for a <c>json</c> parameter or a table type's <c>json</c> column refuses each text of
/// <see cref="JsonTexts.Edges"/> as SQL Server was observed to (<c>JsonTextObservationTests</c>), with a message that names the limit and the
/// server's error, lets the nearest text the server takes through, and never throws, in the Zod and the Valibot module alike.
/// Why: docs/decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md.
/// </summary>
public partial class JsonTextTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_json_parameter_s_text_is_refused_at_each_limit_and_let_through_just_inside_it(bool valibot) => Judge(valibot, column: false);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_json_column_s_text_is_refused_at_each_limit_and_let_through_just_inside_it(bool valibot) => Judge(valibot, column: true);

    private static void Judge(bool valibot, bool column)
    {
        var said = JsonTextSchemas.Says(valibot, column, [.. JsonTexts.Edges.Select(e => e.Text)]);

        Assert.Equal(
            JsonTexts.Edges.Select(e => $"{e.Name}: {(e.Refused is { } error && !e.LetThrough ? $"error {error}" : "let through")}"),
            JsonTexts.Edges.Zip(said, (e, s) => $"{e.Name}: {(s is null ? "let through" : ErrorNumber().Match(s) is { Success: true } m ? m.Value : s)}"));
    }

    [GeneratedRegex(@"error \d+(?=\)$)")]
    private static partial Regex ErrorNumber();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_refusal_says_the_limit_in_words(bool valibot)
    {
        (string Text, string Says)[] refusals =
        [
            ("{", "Not JSON text, "), ("1", "A scalar at the top, where the json type takes an object or an array "),
            (new string('[', 129) + new string(']', 129), "Nested more than 128 levels deep, "), ("{\"" + new string('k', 7999) + "\":1}", "A key of more than 7998 bytes of UTF-8 as written, "),
            ("[0." + new string('1', 127) + "]", "A number of more than 128 characters, "), ("[1,1e29]", "The number 1e29, past the 1e28 that is the most the json type takes with an exponent or in more than 38 digits "),
        ];

        var said = JsonTextSchemas.Says(valibot, column: false, [.. refusals.Select(r => r.Text)]);

        Assert.All(refusals.Zip(said), r => Assert.StartsWith(r.First.Says, r.Second, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Of_modules_that_share_a_table_type_each_file_that_calls_the_check_defines_it(bool valibot)
    {
        // The shared file holds the row's schema; outlet's has a json parameter of its own, and outpost's calls nothing.
        var document = InferProcedure.Infer(
            "*.*",
            ("schemas.sql", "CREATE SCHEMA outlet;\nGO\nCREATE SCHEMA outpost;"),
            ("type.sql", "CREATE TYPE outlet.json_rows AS TABLE (j json NULL);"),
            ("take_rows.sql", "CREATE PROCEDURE outlet.take_rows @rows outlet.json_rows READONLY AS SELECT COUNT(*) AS taken FROM @rows;"),
            ("take_json.sql", "CREATE PROCEDURE outlet.take_json @j json AS SELECT CAST(@j AS nvarchar(max)) AS kept;"),
            ("post_rows.sql", "CREATE PROCEDURE outpost.post_rows @rows outlet.json_rows READONLY AS SELECT COUNT(*) AS posted FROM @rows;"));
        var modules = IrModules.Of(document, document.Objects.ToDictionary(o => o.Id, o => o.Id[..o.Id.IndexOf('.', StringComparison.Ordinal)], StringComparer.Ordinal));
        var files = valibot ? ValibotEmitter.Emit(document, new ValibotOptions(), modules).Expected() : ZodEmitter.Emit(document, new ZodOptions(), modules).Expected();

        Assert.Equal(["outlet", "outpost", IrModules.Shared], files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["outlet", IrModules.Shared], With("jsonTypeRefuses("));
        Assert.Equal(["outlet", IrModules.Shared], With("const jsonTypeRefuses = "));

        IEnumerable<string> With(string text) => files.Where(f => f.Value.Contains(text, StringComparison.Ordinal)).Select(f => f.Key).Order(StringComparer.Ordinal);
    }

    /// <summary>The engine's limit isn't one the server was seen to have, so the check claims nothing and the server decides.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Text_the_JavaScript_engine_fails_to_read_is_left_to_the_server(bool valibot) =>
        Assert.Equal([null], JsonTextSchemas.Says(valibot, column: false, ["{\"a\":1}"], engineFails: true));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void No_text_however_long_or_deep_makes_the_check_throw(bool valibot)
    {
        // The server takes a string of 20 million characters (JsonTextObservationTests). A regular expression over one overflows the JavaScript engine's stack.
        const int Million = 1_000_000;
        var escapes = new string('\\', 20 * Million);
        string[] taken = ["[\"" + new string('a', 20 * Million) + "\"]", "[\"" + escapes + "\"]", "{\"a\":1,\"a\":" + new string('1', Million) + "}"];
        string[] refused =
        [
            "", new string('[', Million) + new string(']', Million), new string('[', Million), "[\"" + escapes + "\\\"]", "[\"" + new string('a', Million),
            new string('"', Million), new string('\\', Million), "{\"" + new string('k', 20 * Million) + "\":1}", "[" + new string('1', Million) + "]", "\uD800", "[\"\uD800",
        ];

        var said = JsonTextSchemas.Says(valibot, column: false, [.. taken, .. refused]);

        Assert.All(said.Take(taken.Length), Assert.Null);
        Assert.All(said.Skip(taken.Length), s => Assert.Matches(@"\(error 13\d{3}\)$", s));
    }
}
