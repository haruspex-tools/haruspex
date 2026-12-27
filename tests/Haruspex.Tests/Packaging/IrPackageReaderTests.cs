using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haruspex.Ir;
using Haruspex.Tests.Ir;

namespace Haruspex.Tests.Packaging;

/// <summary>
/// The IR package's reader (<c>packaging/npm/ir</c>) reads what <see cref="IrJsonReader"/> reads and refuses what it refuses. A
/// backend that read a document haruspex refuses would write code from claims that contradict each other, so the two are asked of
/// the same documents and held to one verdict: every document in the repository, every way <see cref="IrReaderSchemaAgreementTests"/>
/// breaks one, and every value of the samples changed, removed or given twice.
/// </summary>
public class IrPackageReaderTests
{
    private static readonly JsonEdit Unchanged = new(0, 0, "", "unchanged");

    [Fact]
    public void Every_document_haruspex_reads_the_package_reads() =>
        Assert.All(Of(IrPackage.Documents()), verdict => Assert.True(verdict.Value is null, $"{verdict.Key} is refused at {verdict.Value}."));

    /// <summary>A document of a version it doesn't read is refused at its version, whatever else in it the reader would refuse.</summary>
    [Fact]
    public void A_version_the_reader_lacks_is_refused_at_the_version_before_anything_else()
    {
        var folder = Path.Combine(RepositoryPaths.Root, "tests", "ir-versions");
        var current = File.ReadAllText(Path.Combine(folder, IrDocument.CurrentVersion + ".ir.json"));
        var documents = Directory.GetFiles(folder, "*.ir.json").ToDictionary(file => Path.GetFileName(file)[..^".ir.json".Length], File.ReadAllText, StringComparer.Ordinal);
        foreach (var unknown in (string[])["0.50", "1.0", "2.0", "", "0.49.0", "latest"])
            documents.Add($"{unknown}, to come", current.Replace($"\"irVersion\": \"{IrDocument.CurrentVersion}\"", $"\"irVersion\": \"{unknown}\", \"from\": \"another version\", \"from\": 1", StringComparison.Ordinal));

        Assert.All(Of(documents), verdict => Assert.Equal(IrDocument.ReadableVersions.Contains(verdict.Key) ? null : "$.irVersion", verdict.Value));
    }

    [Fact]
    public void Every_broken_file_is_refused()
    {
        var broken = IrReaderSchemaAgreementTests.BrokenFiles();

        Assert.True(broken.Count > 100);
        Assert.All(Of(broken), verdict => Assert.True(verdict.Value is not null, $"{verdict.Key} is read, and haruspex's own reader refuses it."));
    }

    [Fact]
    public void Every_file_changed_and_still_right_is_read() =>
        Assert.All(Of(IrReaderSchemaAgreementTests.SoundFiles()), verdict => Assert.True(verdict.Value is null, $"{verdict.Key} is refused at {verdict.Value}, and haruspex's own reader reads it."));

    /// <summary>
    /// Documents that break a rule no single edit of a sample does alone: each ties one part of the document to another, and the
    /// edits that reach it break another rule too.
    /// </summary>
    private static readonly Dictionary<string, Action<JsonObject>> Contradictions = new(StringComparer.Ordinal)
    {
        ["a type that is the row of a table type the document lacks"] = json =>
            json["types"]!["Stray"] = JsonNode.Parse("""{ "kind": "object", "identity": { "tableType": "sales.nowhere", "path": "[]" }, "fields": [] }"""),
        ["a parameter of a table type the document lacks, whose rows it doesn't give"] = json => json["objects"]![0]!["parameters"]!.AsArray().Add(
            JsonNode.Parse("""{ "name": "@stray", "type": { "kind": "unknown", "reason": "unsupported-sql-type" }, "tableType": "sales.nowhere", "hasDefault": false, "output": false }""")),
        ["a CLR type on a value of a type that is modelled"] = json => Parameter(json, p => p["clrType"] is not null)["type"] = JsonNode.Parse("""{ "kind": "boolean" }"""),
        ["a read of a key as a type whose set names a fold the document lacks"] = json =>
        {
            var set = json["types"]!["OrderRow"]!["fields"]![2]!["type"]!["values"]!.DeepClone();
            set["fold"] = "nowhere";
            json["types"]!["GetOrderItemsJson"]!["fields"]![0]!["reads"]![0]!["type"]!["values"] = set;
        },
        ["a CLR type on a table-valued parameter"] = json => Parameter(json, p => p["tableType"] is not null)["clrType"] = "geo.point",
    };

    [Fact]
    public void Every_document_whose_parts_contradict_each_other_is_refused_by_both_readers()
    {
        var documents = Contradictions.ToDictionary(
            c => c.Key,
            c =>
            {
                var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.Inferred))!.AsObject();
                c.Value(json);
                return json.ToJsonString();
            },
            StringComparer.Ordinal);

        Assert.All(documents, d => Assert.True(Refusal(d.Value) is not null, $"{d.Key}: haruspex's own reader reads it."));
        Assert.All(Of(documents), verdict => Assert.True(verdict.Value is not null, $"{verdict.Key}: the package reads it."));
    }

    private static JsonObject Parameter(JsonObject json, Func<JsonObject, bool> which) =>
        json["objects"]!.AsArray().SelectMany(o => o!["parameters"]!.AsArray()).Select(p => p!.AsObject()).First(which);

    /// <summary>
    /// Every edit of the samples gets haruspex's own verdict. Where the two refuse a document for different reasons first, they may
    /// name different places, so only whether it is read is compared.
    /// </summary>
    [Fact]
    public void Every_edit_of_a_document_gets_the_verdict_haruspex_s_own_reader_gives()
    {
        var documents = IrPackage.Samples().ToDictionary(
            s => s.Name,
            s => (Text: IrJsonWriter.Write(s.Document), Edits: (IReadOnlyList<JsonEdit>)JsonEdit.Of(Encoding.UTF8.GetBytes(IrJsonWriter.Write(s.Document)))),
            StringComparer.Ordinal);

        var verdicts = IrPackage.Verdicts(documents);

        foreach (var (name, (text, edits)) in documents)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            var ours = edits.AsParallel().AsOrdered().Select(edit => Refusal(edit.In(bytes))).ToList();
            var differing = edits.Select((edit, i) => (Edit: edit, Ours: ours[i], Theirs: verdicts[name][i])).Where(v => (v.Ours is null) != (v.Theirs is null)).ToList();
            Assert.True(
                differing.Count == 0,
                $"{name}: {differing.Count} of {edits.Count} edits get two verdicts (haruspex's, then the package's; null is read):\n" +
                string.Join("\n", differing.Take(40).Select(v => $"  {v.Edit.What}: {v.Ours ?? "null"}; {v.Theirs ?? "null"}")));

            // Most edits break a document, and some don't: a test that met only one of the two would say nothing of the other.
            Assert.Contains(null, ours);
            Assert.True(ours.Count(path => path is not null) > 1000);
        }
    }

    /// <summary>
    /// A table type's columns are named apart ignoring case, as haruspex folds it and not as JavaScript does: SQL Server makes a type
    /// with the columns <c>[I]</c> and <c>[ı]</c>, so haruspex writes a document with both.
    /// </summary>
    [Theory]
    [InlineData("I", "\u0131", true)]
    [InlineData("S", "\u017f", true)]
    [InlineData("\u00df", "SS", true)]
    [InlineData("I", "i", false)]
    [InlineData("\u1f88", "\u1f80", false)]
    [InlineData("\ud801\udc00", "\ud801\udc28", false)]
    public void Two_columns_whose_names_differ_in_case_alone_are_one_name_to_both_readers(string one, string other, bool apart)
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.Inferred))!;
        var columns = json["tableTypes"]!.AsObject().First().Value!["columns"]!.AsArray();
        foreach (var name in (string[])[one, other])
            columns.Add(JsonNode.Parse($$"""{ "name": {{JsonSerializer.Serialize(name)}}, "sql": "int", "nullable": true }"""));
        var text = json.ToJsonString();

        Assert.Equal(apart, Refusal(text) is null);
        Assert.Equal(apart, Of(new Dictionary<string, string>(StringComparer.Ordinal) { ["columns"] = text })["columns"] is null);
    }

    private static Dictionary<string, string?> Of(IReadOnlyDictionary<string, string> documents) =>
        IrPackage.Verdicts(documents.ToDictionary(d => d.Key, d => (d.Value, (IReadOnlyList<JsonEdit>)[Unchanged]), StringComparer.Ordinal))
            .ToDictionary(v => v.Key, v => v.Value.Single(), StringComparer.Ordinal);

    private static string? Refusal(string text)
    {
        try
        {
            IrJsonReader.Read(text);
            return null;
        }
        catch (IrFormatException e)
        {
            return e.Path;
        }
    }
}
