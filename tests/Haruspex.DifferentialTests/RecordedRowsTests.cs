using System.Data.SqlTypes;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml.Linq;
using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;
using Haruspex.Ir;
using Haruspex.Tests.Snapshotting;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The rows SQL Server returned for each fixture's runs, kept beside the IR they belong to
/// (<c>expected/&lt;procedure&gt;.rows.verified.json</c>), so that a backend can be held to real output with no server. Each file is
/// compared here with what the server returns now, and is only ever written from that, with <c>HARUSPEX_ACCEPT=1</c>.
/// </summary>
/// <remarks>
/// A file holds each run's result sets in order: a <c>FOR JSON</c> result's text exactly, or null when no row came; and a rowset's
/// columns, each with its name and SQL type, and its rows as <see cref="WrittenRows"/> has the server write them (a <c>float</c> with
/// every digit it needs, which <c>FOR JSON</c> doesn't give), each a list by position, since a rowset's names may repeat or be empty. A run whose output isn't the same each time is left out, with the
/// reason, in <c>notRecorded</c> (<c>tests/fixtures/README.md</c>).
/// </remarks>
public class RecordedRowsTests(SqlServerFixture server)
{
    /// <summary>What follows a procedure's id in the name of its file.</summary>
    internal const string Suffix = ".rows.verified.json";

    // Text as it reads, with nothing escaped that JSON doesn't ask for: these files are read by people, not put in a page.
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // Refuses a lone surrogate, which UTF-8 can't hold: written otherwise, the file would hold a character the server never sent.
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static TheoryData<string> Fixtures { get; } = [.. Runs.Fixtures];

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task The_recorded_rows_are_what_the_server_returns(string fixture)
    {
        var can = await server.RunsAsync(fixture);
        var expected = Fixture.Named(fixture).Expected;
        var store = SnapshotStore.FromEnvironment(expected);

        var wrong = new List<string>();
        await using var session = await server.ReadAsync(TestContext.Current.CancellationToken);
        foreach (var runs in Recorded(fixture).Where(r => can.Any(c => c.Procedure == r.Key)))
        {
            var text = await Written(session, runs.Key, [.. runs]);
            _ = Strict.GetByteCount(text);
            var outcome = store.Check($"{runs.Key}.rows", "json", text);
            if (!outcome.Passed)
                wrong.Add(outcome.Message);
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong) + "\nIf only the order of rows or items changed, the server may have run the query another way: without an ORDER BY no order is promised.");
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Each_procedure_with_a_run_to_record_has_its_rows_and_no_other_file_is_there(string fixture)
    {
        var files = Directory.EnumerateFiles(Fixture.Named(fixture).Expected, "*" + Suffix).Select(f => Path.GetFileName(f)[..^Suffix.Length]);
        Assert.Equal(Recorded(fixture).Select(r => r.Key).Order(StringComparer.Ordinal), files.Order(StringComparer.Ordinal));
    }

    /// <summary>A file anyone may read names nothing of the machine it was made on: its server, its database and its logins.</summary>
    [Fact]
    public async Task No_recorded_row_names_the_server_or_the_run_s_database()
    {
        await using var session = await server.ReadAsync(TestContext.Current.CancellationToken);
        await using var command = session.Command("SELECT CAST(SERVERPROPERTY('ServerName') AS nvarchar(128)), CAST(SERVERPROPERTY('MachineName') AS nvarchar(128)), DB_NAME(), USER_NAME(), ORIGINAL_LOGIN();");
        var names = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken))
        {
            Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
            for (var i = 0; i < reader.FieldCount; i++)
            {
                if (!await reader.IsDBNullAsync(i, TestContext.Current.CancellationToken))
                    names.Add(reader.GetString(i));
            }
        }

        // A name of a few letters (sa) is in many a word, so a short one is looked for as a whole value.
        var sought = names.Select(n => n.Length < 6 ? $"\"{n}\"" : n).Append("haruspex_").ToList();
        foreach (var file in Runs.Fixtures.SelectMany(f => Directory.EnumerateFiles(Fixture.Named(f).Expected, "*" + Suffix)))
        {
            var text = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
            Assert.False(sought.Any(name => text.Contains(name, StringComparison.OrdinalIgnoreCase)), $"{Path.GetFileName(file)} names the server, the database, or a login.");
        }
    }

    /// <summary>
    /// The runs of <paramref name="fixture"/> to record, by procedure: those of a procedure whose results the IR lists, at least one,
    /// since of any other a backend claims nothing, less those that aren't the same each time.
    /// </summary>
    internal static IEnumerable<IGrouping<string, ProcedureRun>> Recorded(string fixture)
    {
        var typed = Fixture.Named(fixture).Ir.Objects.Where(o => o.Results is { Count: > 0 }).Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
        return Runs.All
            .Where(r => r.Fixture == fixture && typed.Contains(r.Procedure) && !Runs.NotRecorded.ContainsKey(r.Name))
            .GroupBy(r => r.Procedure, StringComparer.Ordinal);
    }

    /// <summary>A run's name as its fixture's <c>runs.json</c> gives it, without the fixture's.</summary>
    internal static string NameInFile(ProcedureRun run) => run.Name[(run.Fixture.Length + 2)..];

    /// <summary>The file of a procedure: a row to a line, so that a change reads as the rows it changes.</summary>
    private async Task<string> Written(ReadSession session, string procedure, IReadOnlyList<ProcedureRun> runs)
    {
        var results = Fixture.Named(runs[0].Fixture).Ir.Objects.Single(o => o.Id == procedure).Results!;
        var text = new StringBuilder();
        text.Append("{\n  \"procedure\": ").Append(Json(procedure)).Append(",\n  \"runs\": [");
        for (var r = 0; r < runs.Count; r++)
        {
            var sets = await server.ObserveAsync(runs[r]);
            Assert.True(sets.Count <= results.Count, $"{runs[r].Name} returned more result sets than its IR lists.");
            text.Append(r == 0 ? "\n" : ",\n").Append("    {\n      \"run\": ").Append(Json(NameInFile(runs[r]))).Append(",\n      \"results\": [");
            for (var i = 0; i < sets.Count; i++)
            {
                text.Append(i == 0 ? "\n" : ",\n").Append("        ");
                if (results[i].Encoding == IrEncoding.Json)
                    text.Append("{ \"json\": ").Append(sets[i].Rows.Count == 0 ? "null" : Json(string.Concat(sets[i].Rows.Select(row => row[0] as string)))).Append(" }");
                else
                    await Rowset(session, text, sets[i], runs[r].Name);
            }

            text.Append(sets.Count == 0 ? "]" : "\n      ]").Append("\n    }");
        }

        return text.Append("\n  ]\n}\n").ToString();
    }

    private static async Task Rowset(ReadSession session, StringBuilder text, ObservedResultSet set, string run)
    {
        var rows = await WrittenRows.OfAsync(session, set, TestContext.Current.CancellationToken, lossless: true);
        text.Append("{\n          \"columns\": [");
        text.AppendJoin(", ", set.Columns.Select((name, c) => $"{{ \"name\": {Json(name)}, \"type\": {Json(set.ColumnTypes[c])} }}"));
        text.Append("],\n          \"rows\": [");
        for (var r = 0; r < rows.Count; r++)
        {
            using var row = JsonDocument.Parse(rows[r]);
            var values = new List<string>();
            for (var c = 0; c < set.Columns.Count; c++)
            {
                var read = set.Rows[r][c];
                var written = row.RootElement.GetProperty(WrittenRows.Position(c));
                var value = read is not null && WrittenRows.IsFloat(set.ColumnTypes[c]) ? written.GetString()! : written.GetRawText();
                using var kept = JsonDocument.Parse(value);
                Assert.True(Holds(kept.RootElement, read, set.ColumnTypes[c]), $"{run}: SQL Server writes {value} for a {set.ColumnTypes[c]} whose value that isn't, so its row can't be kept in this form.");
                values.Add(value);
            }

            text.Append(r == 0 ? "\n" : ",\n").Append("            [").AppendJoin(", ", values).Append(']');
        }

        text.Append(rows.Count == 0 ? "]" : "\n          ]").Append("\n        }");
    }

    /// <summary>Whether the text SQL Server wrote holds the whole value the driver read, so that none is recorded as another.</summary>
    private static bool Holds(JsonElement written, object? read, string type) => read switch
    {
        null => written.ValueKind == JsonValueKind.Null,
        double d => written.GetDouble().Equals(d),
        float f => ((float)written.GetDouble()).Equals(f),
        decimal or SqlDecimal => ExactNumber.Same(written.GetRawText(), ((IFormattable?)(read as decimal?))?.ToString(null, CultureInfo.InvariantCulture) ?? read.ToString()!),
        string s when type == "xml" => SameXml(written.GetString()!, s),
        string s => written.GetString() == s,
        byte[] b => written.GetBytesFromBase64().AsSpan().SequenceEqual(b),
        long or int or short or byte => written.GetRawText() == ((IFormattable)read).ToString(null, CultureInfo.InvariantCulture),
        bool b => written.GetBoolean() == b,
        Guid g => written.GetGuid() == g,
        _ => written.ValueKind == JsonValueKind.String,
    };

    /// <summary>Whether two texts are the same XML, a fragment of any number of elements: SqlClient rewrites what the server sends (<c>&lt;a/&gt;</c> as <c>&lt;a /&gt;</c>).</summary>
    private static bool SameXml(string one, string other) =>
        XNode.DeepEquals(XElement.Parse($"<all>{one}</all>", LoadOptions.PreserveWhitespace), XElement.Parse($"<all>{other}</all>", LoadOptions.PreserveWhitespace));

    private static string Json(string text) => JsonSerializer.Serialize(text, Readable);
}
