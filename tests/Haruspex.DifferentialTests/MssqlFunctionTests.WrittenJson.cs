using System.Data;
using System.Text;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// JSON the generated function writes for a <c>json</c> parameter: past 128 levels, past a key of 7998 bytes and for a scalar at the top
/// it is refused before any connection, and its nearest accepted neighbour reaches the server, which takes it
/// (docs/decisions/0210-json-a-function-writes-is-checked-for-the-json-type-s-limits.md). The server's own verdict is observed on the
/// very text: each value is also passed to a procedure of an <c>nvarchar(max)</c> parameter of the same content, whose text nothing
/// refuses and which hands it back.
/// </summary>
public partial class MssqlFunctionTests
{
    /// <summary>What a parameter may be declared to hold, or inferred to where there is no schema, by the name of the procedure that takes it.</summary>
    private static readonly (string Name, string? Schema)[] WrittenContents =
    [
        ("any", "{}"),
        ("open", """{ "type": "object", "properties": { "note": { "type": "string" } } }"""),
        ("map", """{ "type": "object", "additionalProperties": { "type": "number" } }"""),
        ("word", """{ "type": "string" }"""),
        ("lines", """{ "type": "object", "additionalProperties": false, "required": ["lines"], "properties": { "lines": { "type": "array", "items": { "type": "object", "additionalProperties": false, "required": ["extra"], "properties": { "extra": {} } } } } }"""),
        ("read", null),
    ];

    /// <summary>An array nested to <paramref name="levels"/>, in JavaScript.</summary>
    private static string Deep(int levels) => $"JSON.parse('['.repeat({levels}) + ']'.repeat({levels}))";

    private static string LongKey(string character, int count) => $"{{ ['{character}'.repeat({count})]: 1 }}";

    /// <summary>Each value, in JavaScript, with the procedure it is passed to and the error the server gives its text, or null where it takes it.</summary>
    private static readonly (string Content, string Value, int? Refused)[] WrittenValues =
    [
        ("any", Deep(128), null), ("any", Deep(129), 13645),
        ("any", LongKey("k", 7998), null), ("any", LongKey("k", 7999), 13646), ("any", LongKey("é", 3999), null), ("any", LongKey("é", 4000), 13646),
        ("any", LongKey("\\n", 3999), null), ("any", LongKey("\\n", 4000), 13646), ("any", LongKey("\\u0001", 1333), null), ("any", LongKey("\\u0001", 1334), 13646),
        ("any", LongKey("\\ud800", 1333), null), ("any", LongKey("\\ud800", 1334), 13646), ("any", LongKey("中", 2666), null), ("any", LongKey("中", 2667), 13646),
        ("any", "5", 13609), ("any", "'text'", 13609), ("any", "[5]", null),
        ("open", $"{{ z: {Deep(127)} }}", null), ("open", $"{{ z: {Deep(128)} }}", 13645),
        ("open", "{ z: JSON.rawJSON('1.00000000000e-1') }", null), ("open", "{ z: JSON.rawJSON('1.' + '0'.repeat(126)) }", null), ("open", "{ z: JSON.rawJSON('1.' + '0'.repeat(127)) }", 13648),
        ("open", LongKey("k", 7998), null), ("open", LongKey("k", 7999), 13646), ("open", "{ ['k'.repeat(7999)]: undefined }", null),
        ("open", $"{{ z: {{ toJSON: () => {Deep(127)} }} }}", null), ("open", $"{{ z: {{ toJSON: () => {Deep(128)} }} }}", 13645),
        ("open", $"{{ z: {{ deep: {Deep(200)}, toJSON: () => 1 }} }}", null), ("open", "{ toJSON: () => 5 }", 13609), ("open", "{ toJSON: () => null }", 13609),
        ("map", LongKey("k", 7998), null), ("map", LongKey("k", 7999), 13646),
        ("word", "'text'", 13609),
        ("lines", $"{{ lines: [{{ extra: {Deep(125)} }}] }}", null), ("lines", $"{{ lines: [{{ extra: {Deep(126)} }}] }}", 13645),
        ("lines", $"{{ lines: [{{ extra: {LongKey("k", 7998)} }}] }}", null), ("lines", $"{{ lines: [{{ extra: {LongKey("k", 7999)} }}] }}", 13646),
        ("read", $"{{ lines: [{{ extra: {Deep(125)} }}] }}", null), ("read", $"{{ lines: [{{ extra: {Deep(126)} }}] }}", 13645),
        ("read", $"{{ lines: [{{ extra: {LongKey("k", 7998)} }}] }}", null), ("read", $"{{ lines: [{{ extra: {LongKey("k", 7999)} }}] }}", 13646),
    ];

    /// <summary>
    /// Two procedures of each content: <c>send_</c>, whose parameter is of the <c>json</c> type, and <c>hand_</c>, whose parameter is
    /// <c>nvarchar(max)</c> and which returns its text, as a string the result's schema asks nothing of. One whose content is inferred reads it.
    /// </summary>
    private static (IrDocument Module, string[] Procedures) Writers()
    {
        const string Read = "SELECT extra FROM OPENJSON(@j, '$.lines') WITH (extra nvarchar(max) '$.extra' AS JSON);";
        using var dir = new TempDirectory();
        var procedures = WrittenContents.SelectMany(c => (string[])[
            c.Schema is null ? $"CREATE PROCEDURE outlet.send_{c.Name} @j json AS {Read}" : $"CREATE PROCEDURE outlet.send_{c.Name} @j json AS SELECT CAST(@j AS nvarchar(max)) AS kept;",
            $"CREATE PROCEDURE outlet.hand_{c.Name} @j nvarchar(max) AS SELECT CONCAT(@j, N'') AS kept;"]).ToArray();
        dir.File("db/schema.sql", Schema);
        for (var i = 0; i < procedures.Length; i++)
            dir.File($"db/p{i}.sql", procedures[i]);

        // What hands back the text inferred content is written as is declared to hold any JSON, since it reads none of it.
        var declared = WrittenContents.SelectMany(c => c.Schema is null ? [($"hand_{c.Name}", c.Name, "{}")] : (IEnumerable<(string, string, string)>)[($"send_{c.Name}", c.Name, c.Schema), ($"hand_{c.Name}", c.Name, c.Schema)]).ToList();
        foreach (var (_, name, schema) in declared)
            dir.File($"schemas/{name}.schema.json", schema);
        var parameters = string.Join(", ", declared.Select(d => $$"""
            "outlet.{{d.Item1}}.@j": { "jsonSchema": "schemas/{{d.Item2}}.schema.json" }
            """));
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        Assert.Empty(project.Diagnostics);
        var config = ConfigReader.Read(Encoding.UTF8.GetBytes($$"""{ "parameters": { {{parameters}} } }"""), Path.Combine(dir.Path, "haruspex.json"), dir.Path).Expected();
        return (project.Infer(project.Procedures, config).Expected(), procedures);
    }

    private static GeneratedFunctions.Call Written(string name, string procedure, string value, string? db = null)
    {
        var function = procedure[..4] + char.ToUpperInvariant(procedure[5]) + procedure[6..];
        var parameters = Params(("j", Params(("expression", value))));
        return db is null ? new(name, function, parameters) : new(name, function, parameters, Db: db);
    }

    [Theory]
    [InlineData(false, 160)]
    [InlineData(false, 170)]
    [InlineData(true, 160)]
    [InlineData(true, 170)]
    public async Task JSON_the_function_writes_is_refused_before_the_connection_exactly_where_the_server_refuses_its_text(bool valibot, int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(FormattableString.Invariant($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await scratch.ExecuteAsync(Schema, token);
        await scratch.ExecuteAsync("CREATE PROCEDURE dbo.take_text @j json AS SELECT 1 AS taken;", token);
        var (module, procedures) = Writers();

        var responses = await GeneratedFunctions.RunAsync(
            server,
            module,
            procedures,
            [
                .. WrittenValues.Select(v => Written(v.Value, "send_" + v.Content, v.Value, v.Refused is null ? null : "untouchable")),
                .. WrittenValues.Select(v => Written(v.Value, "hand_" + v.Content, v.Value)),
            ],
            token,
            committed: scratch,
            valibot: valibot);

        var said = new List<string>();
        foreach (var ((content, value, _), (function, text)) in WrittenValues.Zip(responses.Take(WrittenValues.Length).Zip(responses.Skip(WrittenValues.Length))))
        {
            Assert.True(text.Error is null, $"{content} {value}: the text wasn't handed back: {text.Error}");
            var verdict = function.Error is not { } error ? "taken"
                : $"{error.Name} {Regex.Match(Assert.Single(error.Issues).Message, @"(?<=\(error )\d+(?=\)$)")}";
            said.Add($"{content} {value}: {verdict}, the server {await TakenAsync(scratch, text.Value!.Value[0].GetProperty("kept").GetString()!, token)}");
        }

        Assert.Equal(
            WrittenValues.Select(v => $"{v.Content} {v.Value}: {(v.Refused is { } error ? FormattableString.Invariant($"HaruspexParameterError {error}, the server {error}") : "taken, the server taken")}"),
            said);
    }

    /// <summary>The number of the error the server refuses <paramref name="text"/> with as a <c>json</c> parameter, or <c>taken</c>.</summary>
    private static async Task<string> TakenAsync(ScratchDatabase scratch, string text, CancellationToken token)
    {
        await using var connection = await scratch.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = "dbo.take_text";
        command.CommandType = CommandType.StoredProcedure;
        command.Parameters.Add(new SqlParameter("@j", SqlDbType.NVarChar, -1) { Value = text });
        try
        {
            await command.ExecuteScalarAsync(token);
            return "taken";
        }
        catch (SqlException error) when (error.Number is > 0 and not 1205)
        {
            return error.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// The driver sends a text of more than 65,535 bytes whole, where the longest above is some 16,000. That the generated checks pass a
    /// string of 20 million characters is tested without a server (<c>JsonTypeNumbersTests</c>), and that the server takes one by itself
    /// (<c>JsonTextObservationTests</c>), so this one needn't be as long: every run sends it to a server other runs may be using.
    /// </summary>
    [Fact]
    public async Task A_string_of_100_000_characters_in_JSON_the_function_writes_reaches_the_server()
    {
        const string Count = "CREATE PROCEDURE outlet.count_note @j json AS SELECT CAST(DATALENGTH(note) / 2 AS int) AS units FROM OPENJSON(@j) WITH (note nvarchar(max) '$.note');";

        var response = Assert.Single(await RunWithTypes(valibot: false, [], [Count], new GeneratedFunctions.Call("long", "countNote", Params(("j", Params(("expression", "{ note: 'x'.repeat(100_000) }")))))));

        Assert.Null(response.Error);
        Assert.Equal(100_000, response.Value!.Value[0].GetProperty("units").GetInt32());
    }
}
