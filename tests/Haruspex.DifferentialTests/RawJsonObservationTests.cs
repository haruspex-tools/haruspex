using System.Text.Json;
using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;

namespace Haruspex.DifferentialTests;

/// <summary>
/// SQL Server decides once for an expression whether its result is JSON, and then writes whatever text a row gives into a document as it
/// is: <c>JSON_OBJECT('a': ISNULL(JSON_QUERY(c.j), 'abc'))</c> gives <c>{"a":abc}</c>, with no error. Each form of <see cref="RawJson"/> not said
/// to be kept gives such a document, and what haruspex claims of every form holds of what the server returns (decision 0249).
/// Observed at levels 130 and 170 on SQL Server 2025 RTM-CU10, the same but for the forms whose name says from which level.
/// </summary>
public class RawJsonObservationTests(SqlServerFixture server)
{
    [Theory]
    [InlineData(130)]
    [InlineData(170)]
    public async Task A_value_that_may_be_json_is_written_into_a_document_as_it_is(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        var forms = RawJson.Forms.Where(f => server.HasAllIn(f.Value)).Select(f => f.Key).ToList();
        Assert.Equal(server.Has(ServerFeature.JsonType) ? 0 : 3, RawJson.Forms.Count - forms.Count);
        foreach (var batch in (string[])[$"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", server.WithTypesItHas(RawJson.Table), RawJson.RowsOf(server.Has(ServerFeature.JsonType)), .. RawJson.Objects, .. RawJson.Unseen, .. forms.Select(RawJson.Procedure)])
            await scratch.ExecuteAsync(batch, token);

        await using var session = await scratch.SessionAsync(token);
        var wrong = new List<string>();
        foreach (var form in forms)
        {
            var name = $"dbo.{form}";
            var observed = await ProcedureRunner.RunAsync(session, new ProcedureRun(name, "none", $"dbo.[{form}]", new Dictionary<string, RunArgument>()));
            wrong.AddRange(IrValidator.Validate(RawJson.Infer(form), name, observed).Violations.Select(v => $"{name}: {v}"));

            // A result FOR JSON writes comes in pieces, a row each.
            var texts = observed.SelectMany(r => r.Rows).Select(r => r[0]).OfType<string>().ToList();
            wrong.AddRange(Wrong(form, level, RawJson.IsDocument(form) ? [string.Concat(texts)] : texts));
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }

    [Theory]
    [InlineData(130)]
    [InlineData(170)]
    public async Task The_advice_for_a_document_holds_for_json_held_as_text_and_for_the_type_json(int level)
    {
        // The second row takes the other text. JSON held as text lets it in as it is, still does once it is cast to
        // nvarchar(max), which it is already, and is a string with + ''. A value of the type json has the other text converted
        // to json (13609 where it isn't JSON), is a string once it is cast, and is refused with + '' alone (402). So a cast and
        // + '' together make a string of both, and JSON in every row, under json_query, makes JSON of both.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        foreach (var batch in (string[])[$"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", server.WithTypesItHas(RawJson.Table), RawJson.RowsOf(server.Has(ServerFeature.JsonType))])
            await scratch.ExecuteAsync(batch, token);

        await using var session = await scratch.SessionAsync(token);
        var expected = new List<string>();
        var seen = new List<string>();

        // On 2022 there is JSON held as text alone, as every other kind is of the type json or read from it.
        var typed = server.Has(ServerFeature.JsonType);
        foreach (var (kind, choice) in RawJson.MixedKinds.Where(k => typed || k.Kind == "text"))
        {
            foreach (var remedy in RawJson.Remedies.Keys)
            {
                var gives = (kind, remedy) switch
                {
                    ("cast", _) or (_, "both") => "a string",
                    ("text", "plus") => "a string",

                    // CHOOSE and COALESCE of nvarchar(max) JSON and a literal are text to the server.
                    ("text", _) when choice is "choose" or "coalesce" => "a string",
                    ("text", _) => "raw text",
                    (_, "none") => "13609",
                    (_, "plus") => "402",
                    _ => "a string",
                };
                expected.Add($"{kind} {choice} {remedy}: {gives}");
                seen.Add($"{kind} {choice} {remedy}: {await Second(RawJson.Beside(kind, choice, remedy))}");
            }

            // JSON in every row, under json_query, which makes JSON of a choice the server takes for text too. JSON_MODIFY
            // takes no value of the type json (8116), json_query's of one among them, but json_query's of one cast to text.
            var whole = RawJson.Beside(kind, choice, "none", "'[]'");
            foreach (var (writer, document) in new[]
            {
                ("object", $"JSON_OBJECT('a': JSON_QUERY({whole}))"),
                ("array", $"JSON_ARRAY(JSON_QUERY({whole}))"),
                ("for json", $"(SELECT JSON_QUERY({whole}) AS a FOR JSON PATH)"),
                ("modify", $"JSON_MODIFY(N'{{}}', '$.a', JSON_QUERY(CAST({whole} AS nvarchar(max))))"),
                ("modify as it is", $"JSON_MODIFY(N'{{}}', '$.a', JSON_QUERY({whole}))"),
            })
            {
                expected.Add($"{kind} {choice} {writer}: {(writer == "modify as it is" && kind is not ("text" or "cast") ? "8116" : "JSON JSON JSON")}");
                seen.Add($"{kind} {choice} {writer}: {await Each($"SELECT {document} AS v {RawJson.Typed} ORDER BY c.i")}");
            }
        }

        if (typed)
        {
            // A cast around the whole value comes after the conversion to json, so it doesn't help a row whose text isn't JSON.
            expected.Add("cast around: 13609");
            seen.Add($"cast around: {await Second($"CAST({RawJson.Beside("column", "case", "none")} AS nvarchar(max))")}");

            // JSON_MODIFY writes the string the advice makes.
            expected.Add("modify string: a string a string a string");
            seen.Add($"modify string: {await Each($"SELECT JSON_MODIFY(N'{{}}', '$.a', {RawJson.Beside("column", "case", "both")}) AS v {RawJson.Typed} ORDER BY c.i")}");
        }

        Assert.Equal(expected, seen);

        // What the second row's document holds, or the error of the call.
        async Task<string> Second(string value)
        {
            var documents = await Documents(RawJson.Written(value));
            return documents.Count == 1 ? documents[0] : documents[1];
        }

        async Task<string> Each(string query) => string.Join(' ', await Documents(query));

        async Task<List<string>> Documents(string query)
        {
            await using var command = session.Command(query);
            var answer = await ObservedCall.Read(command, errorsAsMessages: false, token);
            return answer.Error is { } error
                ? [error.ToString(System.Globalization.CultureInfo.InvariantCulture)]
                : [.. Assert.Single(answer.Sets)["v: ".Length..].Split(';').Select(Holds)];
        }

        static string Holds(string document)
        {
            if (!IsJson(document))
                return "raw text";
            using var parsed = JsonDocument.Parse(document);
            var root = parsed.RootElement is { ValueKind: JsonValueKind.Array } array ? array[0] : parsed.RootElement;
            var value = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("a", out var a) ? a : root;
            return value.ValueKind == JsonValueKind.String ? "a string" : "JSON";
        }
    }

    [Fact]
    public async Task A_clr_function_s_text_is_a_string_in_a_document_until_json_query_reads_it()
    {
        await using var clr = await server.ClrAsync();
        foreach (var batch in (string[])[server.WithTypesItHas(RawJson.Table), RawJson.RowsOf(server.Has(ServerFeature.JsonType)), .. RawJson.Objects, .. RawJson.ClrObjects, .. RawJson.ClrForms.Keys.Select(RawJson.Procedure)])
            await clr.ExecuteAsync(batch);

        var wrong = new List<string>();
        foreach (var form in RawJson.ClrForms.Keys)
        {
            // One document for each row, gathered by a separator no document holds.
            await clr.ExecuteAsync("DROP TABLE IF EXISTS #documents; CREATE TABLE #documents (v nvarchar(max));");
            await clr.ExecuteAsync($"INSERT #documents EXEC dbo.{form};");
            var gathered = await clr.CallAsync("SELECT STRING_AGG(v, N'~') AS v FROM #documents;");
            Assert.Null(gathered.Error);
            wrong.AddRange(Wrong(form, 170, Assert.Single(gathered.Sets)["v: ".Length..].Split('~')));
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }

    /// <summary>What is wrong of a form's documents: it gives one that isn't JSON, unless it is said to give none.</summary>
    private static IEnumerable<string> Wrong(string form, int level, IReadOnlyList<string> documents)
    {
        var broken = documents.Count(d => !IsJson(d));
        if (documents.Count == 0 || (broken > 0) == RawJson.IsJsonAt(form, level))
            yield return $"dbo.{form} gave {broken} documents that aren't JSON of {documents.Count}: {string.Join(" ", documents.Select(d => d[..Math.Min(d.Length, 60)]))}";
    }

    private static bool IsJson(string text)
    {
        try
        {
            using var parsed = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
