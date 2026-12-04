using System.Text.Json.Nodes;
using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.Schemas;
using Haruspex.Tests.Cli;

namespace Haruspex.Tests.Schemas;

/// <summary>
/// The schema of what <c>haruspex explain --json</c> writes (<c>schemas/haruspex.explain.schema.json</c>): every document it writes
/// for every fixture passes, for an object's or a type's surprises, a field in full and a parameter, in a document of one
/// database and in combined ones whose fields have each kind of side; and an invented broken document fails, in the validator the
/// writers use and in Ajv alike. Why: docs/decisions/0164-every-file-haruspex-writes-is-checked-against-its-schema.md.
/// </summary>
public class ExplainSchemaTests
{
    private static string Schema => Path.Combine(RepositoryPaths.Root, "schemas", "haruspex.explain.schema.json");

    public static TheoryData<string> Fixtures { get; } = [.. Fixture.All.Select(f => f.Name)];

    /// <summary>
    /// The fixture's document, and combined: with itself; with a baseline whose every type lacks its last key, so that key's
    /// sides are the candidate's alone; and the other way round, so they are the baseline's alone.
    /// </summary>
    private static Dictionary<string, IrDocument> Documents(IrDocument document)
    {
        var lacking = document with
        {
            Types = document.Types.ToDictionary(t => t.Key, t => t.Value.Fields.Count > 1 ? t.Value with { Fields = [.. t.Value.Fields.SkipLast(1)] } : t.Value, StringComparer.Ordinal),
        };
        return new Dictionary<string, IrDocument>(StringComparer.Ordinal)
        {
            ["alone"] = document,
            ["with itself"] = IrCombination.Of(document, document, new IrFitOptions()).Document,
            ["with a baseline lacking a key"] = IrCombination.Of(lacking, document, new IrFitOptions()).Document,
            ["with a candidate lacking a key"] = IrCombination.Of(document, lacking, new IrFitOptions()).Document,
        };
    }

    /// <summary>
    /// Each document <c>explain --json</c> writes for <paramref name="document"/>, by the command that wrote it: for every object,
    /// its surprises, each field in full and each parameter, and for every type, its surprises.
    /// </summary>
    private static Dictionary<string, string> Written(IrDocument document)
    {
        using var folder = new TempDirectory();
        folder.File("haruspex.ir.json", IrJsonWriter.Write(document));
        var commands = new List<string[]>();
        foreach (var obj in document.Objects)
        {
            commands.Add([obj.Id]);
            commands.AddRange(IrFieldPlaces.Fields(document, obj).Select(p => new[] { obj.Id, p.Path }));
            commands.AddRange(obj.Parameters.Select(p => new[] { obj.Id, p.Name }));
            if (IrFieldPlaces.Find(document, obj, "[\"\"]") is null && IrFieldPlaces.Unnamed(document, obj, "[\"\"]") is { Count: > 0 })
                commands.Add([obj.Id, "[\"\"]"]);
        }

        commands.AddRange(document.Types.Keys.Where(t => !document.Objects.Any(o => o.Id == t || o.Name == t)).Select(t => new[] { t }));
        var written = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var command in commands)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var exitCode = HaruspexCli.Run(["explain", .. command, "--ir", "haruspex.ir.json", "--json"], output, error, folder.Path, FixedBuild.Terminal);
            var name = "explain " + string.Join(' ', command);
            Assert.True(exitCode == 0, $"{name} exited with {exitCode}: {error}");
            written[name] = output.ToString();
        }

        return written;
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Every_document_explain_writes_for_a_fixture_alone_and_combined_passes_the_schema(string name)
    {
        var checkedSides = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (how, document) in Documents(Fixture.Named(name).Ir))
        {
            foreach (var (command, text) in Written(document))
            {
                Assert.True(SchemaErrors.Of(HaruspexSchema.Explain, text).Count == 0, $"{name} {how}, {command}: {string.Join("; ", SchemaErrors.Of(HaruspexSchema.Explain, text))}");
                if (text.Contains("\"absent\"", StringComparison.Ordinal))
                    checkedSides.Add("absent");
                if (text.Contains("\"sides\"", StringComparison.Ordinal))
                    checkedSides.Add("sides");
            }
        }

        // A fixture with any type of two keys or more reaches a combined field with sides, which says why it may be left out.
        if (Fixture.Named(name).Ir.Types.Values.Any(t => t.Fields.Count > 1))
            Assert.Equal(["absent", "sides"], checkedSides.Order(StringComparer.Ordinal));
    }

    /// <summary>A field in full of a combined document, whose candidate's key the baseline doesn't return, as written.</summary>
    private static string FieldInFull()
    {
        var document = Fixture.Named("flow").Ir;
        var lacking = document with { Types = document.Types.ToDictionary(t => t.Key, t => t.Value.Fields.Count > 1 ? t.Value with { Fields = [.. t.Value.Fields.SkipLast(1)] } : t.Value, StringComparer.Ordinal) };
        var written = Written(IrCombination.Of(lacking, document, new IrFitOptions()).Document);
        return written.Values.First(t => t.Contains("\"sides\"", StringComparison.Ordinal) && t.Contains("\"baseline\": null", StringComparison.Ordinal));
    }

    /// <summary>Documents broken one way each, by name, from a real one.</summary>
    private static Dictionary<string, string> Broken()
    {
        var field = FieldInFull();
        var broken = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["a key the format lacks"] = field.Replace("\"version\": 1,", "\"version\": 1,\n  \"planted\": true,", StringComparison.Ordinal),
            ["another version"] = field.Replace("\"version\": 1,", "\"version\": 2,", StringComparison.Ordinal),
            ["no schema named"] = field[..field.IndexOf("\"$schema\"", StringComparison.Ordinal)] + field[(field.IndexOf('\n', field.IndexOf("\"$schema\"", StringComparison.Ordinal)) + 1)..],
            ["an optional key that doesn't say why"] = RemoveLine(field, "\"absent\""),
            ["why a key always there is left out"] = field.Replace("\"presence\": \"optional\",", "\"presence\": \"always\",", StringComparison.Ordinal),
            ["neither side"] = Edited(field, f => f["sides"]!["candidate"] = null),
            ["a side with a key a side lacks"] = Edited(field, f => f["sides"]!["candidate"]!["planted"] = true),
            ["a surprise with sides, which only a field in full has"] = Edited(field, f => f.Remove("waysOut")),
            ["no field in full"] = """{ "$schema": "x", "version": 1, "derived": true, "object": "a", "fields": [] }""",
            ["two fields in full with names"] = Edited(field, f => f.Parent!.AsArray().Add(f.DeepClone())),
            ["a parameter refused with no error"] = """{ "$schema": "x", "version": 1, "derived": true, "object": "a", "parameter": { "name": "@a", "value": "x", "hasDefault": false, "output": false, "refusesNull": true } }""",
            ["a refused default on a parameter with none"] = """{ "$schema": "x", "version": 1, "derived": true, "object": "a", "parameter": { "name": "@a", "value": "x", "hasDefault": false, "output": false, "defaultRefused": true, "refusesNull": true, "refusedBy": [{ "at": "a.sql:1:1", "error": "THROW 50001" }] } }""",
        };

        // Each was broken: a replacement that found nothing to replace would test the document again.
        Assert.All(broken, b => Assert.NotEqual(field, b.Value));
        return broken;

        // The first field of the document, edited.
        static string Edited(string text, Action<JsonObject> edit)
        {
            var root = JsonNode.Parse(text)!.AsObject();
            edit(root["fields"]![0]!.AsObject());
            return root.ToJsonString();
        }

        static string RemoveLine(string text, string key)
        {
            var at = text.IndexOf(key, StringComparison.Ordinal);
            Assert.True(at >= 0, $"No {key} to remove.");
            var start = text.LastIndexOf('\n', at) + 1;
            return text[..start] + text[(text.IndexOf('\n', at) + 1)..];
        }
    }

    [Fact]
    public void A_broken_document_fails_the_schema() =>
        Assert.All(Broken(), b => Assert.True(SchemaErrors.Of(HaruspexSchema.Explain, b.Value).Count > 0, $"{b.Key} passes the schema."));

    /// <summary>Ajv gives every document above the verdict the writers' validator gives, so the two, written apart, agree.</summary>
    [Fact]
    public void Ajv_gives_every_document_the_verdict_the_writers_validator_gives()
    {
        var documents = Written(Fixture.Named("flow").Ir)
            .Concat(new Dictionary<string, string>(StringComparer.Ordinal) { ["a field in full, combined"] = FieldInFull() })
            .Concat(Broken())
            .ToDictionary(StringComparer.Ordinal);

        var verdicts = AjvVerdicts.Of(Schema, documents);

        Assert.All(documents, d => Assert.True(
            SchemaErrors.Of(HaruspexSchema.Explain, d.Value).Count == 0 == (verdicts[d.Key].Count == 0),
            $"{d.Key}: Ajv says {(verdicts[d.Key].Count == 0 ? "valid" : string.Join("; ", verdicts[d.Key]))}, the writers' validator {(SchemaErrors.Of(HaruspexSchema.Explain, d.Value) is { Count: > 0 } e ? string.Join("; ", e) : "valid")}."));
    }
}
