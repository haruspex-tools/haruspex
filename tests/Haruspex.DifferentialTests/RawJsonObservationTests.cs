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
        foreach (var batch in (string[])[$"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", RawJson.Table, RawJson.Rows, .. RawJson.Objects, .. RawJson.Unseen, .. RawJson.Forms.Keys.Select(RawJson.Procedure)])
            await scratch.ExecuteAsync(batch, token);

        await using var session = await scratch.SessionAsync(token);
        var wrong = new List<string>();
        foreach (var form in RawJson.Forms.Keys)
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

    [Fact]
    public async Task A_clr_function_s_text_is_a_string_in_a_document_until_json_query_reads_it()
    {
        await using var clr = await server.ClrAsync();
        foreach (var batch in (string[])[RawJson.Table, RawJson.Rows, .. RawJson.Objects, .. RawJson.ClrObjects, .. RawJson.ClrForms.Keys.Select(RawJson.Procedure)])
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
