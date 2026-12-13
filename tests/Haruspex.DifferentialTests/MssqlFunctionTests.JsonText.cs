using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// JSON text a caller writes for a <c>json</c> parameter or a table type's <c>json</c> column, through the generated function: what
/// SQL Server was observed to refuse is refused before any connection, so a refused row can't end the caller's transaction, and its nearest accepted
/// neighbour reaches the server, which takes it
/// (docs/decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md).
/// </summary>
public partial class MssqlFunctionTests
{
    private const string LabelRows = "CREATE TYPE outlet.label_rows AS TABLE (attrs json NOT NULL);";

    private const string SendLabel = "CREATE PROCEDURE outlet.send_label @attrs json AS SELECT CAST(@attrs AS nvarchar(max)) AS kept;";

    private const string SendLabels = "CREATE PROCEDURE outlet.send_labels @rows outlet.label_rows READONLY AS SELECT CAST(attrs AS nvarchar(max)) AS kept FROM @rows;";

    private static GeneratedFunctions.Call Labelled(bool column, JsonTexts.Edge edge, string? db = null)
    {
        var attrs = Params(("attrs", edge.Text));
        var (function, sent) = column ? ("sendLabels", Params(("rows", new[] { Params(("attrs", "{}")), attrs }))) : ("sendLabel", attrs);
        return db is null ? new(edge.Name, function, sent) : new(edge.Name, function, sent, Db: db);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_json_value_s_text_past_a_limit_is_refused_before_the_connection_and_text_at_the_limit_reaches_the_server(bool valibot, bool column)
    {
        // A lone surrogate can't be written in the calls' file, so JsonTextTests and JsonTextObservationTests alone cover one.
        var edges = JsonTexts.Edges.Where(e => !e.Text.Any(char.IsSurrogate)).ToList();
        var refused = edges.Where(e => e is { Refused: not null, LetThrough: false }).ToList();
        var taken = edges.Where(e => e.Refused is null).ToList();

        var responses = await RunWithTypes(
            valibot,
            [LabelRows],
            [SendLabel, SendLabels],
            [.. refused.Select(e => Labelled(column, e, "untouchable")), .. taken.Select(e => Labelled(column, e))]);

        Assert.Equal(
            [.. refused.Select(e => $"{e.Name}: HaruspexParameterError at {(column ? "rows.1.attrs" : "attrs")}, error {e.Refused}"), .. taken.Select(e => $"{e.Name}: taken")],
            responses.Select(r => r.Error is not { } error ? $"{r.Name}: taken"
                : $"{r.Name}: {error.Name} at {string.Join('.', error.Issues.SelectMany(i => i.Path))}, {System.Text.RegularExpressions.Regex.Match(string.Concat(error.Issues.Select(i => i.Message)), @"error \d+(?=\)$)")}"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_json_column_s_text_the_check_lets_through_is_refused_by_the_server_with_its_own_error(bool valibot)
    {
        var response = Assert.Single(await RunWithTypes(valibot, [LabelRows], [SendLabels], Labelled(column: true, JsonTexts.Edges.Single(e => e.Name == "the double after 1e28"))));

        Assert.Equal([1007, 8061], response.Error!.Preceding);
    }
}
