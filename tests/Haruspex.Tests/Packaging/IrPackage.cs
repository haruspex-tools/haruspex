using System.Text.Json;
using Haruspex.Ir;
using Haruspex.Tests.Ir;

namespace Haruspex.Tests.Packaging;

/// <summary>
/// The npm package a backend in another language reads the IR with (<c>packaging/npm/ir</c>), as the tests ask it things: its
/// scripts in <c>tests/emit-check/src/ir</c>, each given a folder of documents, and the documents themselves.
/// </summary>
internal static class IrPackage
{
    /// <summary>
    /// Every document the tests hold the package to, by a name unique among them: each fixture's committed IR, the example
    /// application's, the file kept from each version the reader reads, and the samples that between them hold every property.
    /// </summary>
    public static Dictionary<string, string> Documents()
    {
        var files = Directory.GetDirectories(RepositoryPaths.Fixtures)
            .Select(fixture => Path.Combine(fixture, "expected"))
            .Where(Directory.Exists)
            .SelectMany(expected => Directory.GetFiles(expected, "*ir.verified.json"))
            .Append(Path.Combine(RepositoryPaths.Root, "examples", "greenhouse", "src", "db", "haruspex.ir.json"))
            .Concat(IrDocument.ReadableVersions.Select(version => Path.Combine(RepositoryPaths.Root, "tests", "ir-versions", version + ".ir.json")));
        var documents = files.ToDictionary(file => Path.GetRelativePath(RepositoryPaths.Root, file), File.ReadAllText, StringComparer.Ordinal);
        foreach (var (name, sample) in Samples())
            documents.Add(name, IrJsonWriter.Write(sample));
        Assert.True(documents.Count > 300, $"Only {documents.Count} documents were found: the fixtures' are not where they were.");
        return documents;
    }

    /// <summary>The samples: one with every property of the format, and one of one database, which a rule of its own holds.</summary>
    public static IEnumerable<(string Name, IrDocument Document)> Samples() =>
        [("IrSamples.Inferred", IrSamples.Inferred), ("IrSamples.Everything", IrSamples.Everything)];

    /// <summary>Writes each document to <paramref name="folder"/> as a file of its own, and returns each file's name with the document's.</summary>
    public static Dictionary<string, string> WriteTo(TempDirectory folder, IReadOnlyDictionary<string, string> documents)
    {
        var names = documents.Keys.Select((name, i) => (File: $"{i:D4}.json", Name: name)).ToDictionary(p => p.File, p => p.Name, StringComparer.Ordinal);
        foreach (var (file, name) in names)
            folder.File(file, documents[name]);
        return names;
    }

    /// <summary>Runs a script of <c>tests/emit-check/src/ir</c> over <paramref name="folder"/>, and returns what it wrote.</summary>
    public static string Run(string script, TempDirectory folder)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the IR package was not checked");
        Assert.True(
            EmitCheckPackage.TryRun("node", [Path.Combine("src", "ir", script), folder.Path], RepositoryPaths.EmitCheck, out var output, out var why),
            $"{script} failed ({why}):\n{output}");
        return output;
    }

    /// <summary>The path the package's reader refuses each edit of each document at, or null where it reads it, by the document's name.</summary>
    /// <param name="documents">Each document, with its edits: what the reader is given is the document with one made.</param>
    public static Dictionary<string, List<string?>> Verdicts(IReadOnlyDictionary<string, (string Text, IReadOnlyList<JsonEdit> Edits)> documents)
    {
        using var folder = new TempDirectory();
        var names = WriteTo(folder, documents.ToDictionary(d => d.Key, d => d.Value.Text, StringComparer.Ordinal));
        foreach (var (file, name) in names)
            folder.File(Path.ChangeExtension(file, ".edits.json"), JsonSerializer.Serialize(documents[name].Edits.Select(e => new object[] { e.Start, e.Length, e.Text })));

        var verdicts = JsonSerializer.Deserialize<Dictionary<string, List<string?>>>(Run("verdicts.mjs", folder)) ?? [];
        Assert.Equal(names.Keys.Order(StringComparer.Ordinal), verdicts.Keys.Order(StringComparer.Ordinal));
        return verdicts.ToDictionary(v => names[v.Key], v => v.Value, StringComparer.Ordinal);
    }
}
