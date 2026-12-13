using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haruspex.Emit.TypeScript;
using Haruspex.Ir;

namespace Haruspex.Tests.Packaging;

/// <summary>
/// The IR package's helpers say what haruspex's own code says: the graph of a document's types (<see cref="IrTypeGraph"/>), a row
/// keyed by column name (<see cref="IrKeyedRow"/>), a result's fewest and most items, the walk over a type (<see cref="IrTypeTree"/>)
/// and the names a TypeScript module binds, each asked of every document in the repository.
/// </summary>
public class IrPackageHelpersTests
{
    [Fact]
    public void Each_helper_gives_haruspex_s_own_answer_for_every_document()
    {
        var documents = IrPackage.Documents();
        var read = documents.ToDictionary(d => d.Key, d => IrJsonReader.Read(d.Value), StringComparer.Ordinal);
        var names = Names(read.Values);
        using var folder = new TempDirectory();
        var files = IrPackage.WriteTo(folder, documents);
        folder.File("names.json", JsonSerializer.Serialize(names));

        var answers = JsonNode.Parse(IrPackage.Run("answers.mjs", folder))!;

        Assert.Equal(files.Count, answers["documents"]!.AsObject().Count);
        Assert.All(files, file => Same(Answer(read[file.Value]), answers["documents"]![file.Key]));
        Assert.All(names.Select((name, i) => (name, i)), n => Same(NameAnswer(n.name), answers["names"]![n.i]));
    }

    /// <summary>
    /// The package folds a name's case as <see cref="StringComparer.OrdinalIgnoreCase"/> does, which haruspex's reader compares by:
    /// asked of every character there is, since the two languages' capitals differ in a few dozen. One .NET's Unicode version hasn't
    /// assigned is left out: Node's version may be newer, and know its capital.
    /// </summary>
    [Fact]
    public void Every_character_s_case_is_folded_as_haruspex_folds_it()
    {
        using var folder = new TempDirectory();
        var first = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var ours = new List<string>();
        foreach (var rune in Enumerable.Range(0, 0x110000).Where(Rune.IsValid).Select(c => new Rune(c)))
        {
            if (!first.TryAdd(rune.ToString(), rune.Value))
                ours.Add($"{rune.Value:x} is {first[rune.ToString()]:x}");
        }

        var theirs = JsonSerializer.Deserialize<List<int[]>>(IrPackage.Run("folds.mjs", folder))!
            .Where(pair => pair.All(c => Rune.GetUnicodeCategory(new Rune(c)) != UnicodeCategory.OtherNotAssigned))
            .Select(pair => $"{pair[0]:x} is {pair[1]:x}");

        Assert.True(ours.Count > 1000);
        Assert.Equal(ours, theirs);
    }

    private static void Same(object ours, JsonNode? theirs) =>
        Assert.Equal(JsonNode.Parse(JsonSerializer.Serialize(ours))!.ToJsonString(), theirs?.ToJsonString());

    private static object Answer(IrDocument document)
    {
        var graph = IrTypeGraph.Of(document);
        var names = document.Types.Keys.Order(StringComparer.Ordinal).ToList();
        return new
        {
            dependenciesFirst = graph.DependenciesFirst,
            types = names.ToDictionary(name => name, name => (object)new
            {
                references = graph.ReferencesOf(name),
                recursive = graph.IsRecursive(name),
                encodings = graph.EncodingsOf(name).Select(e => e == IrEncoding.Json ? "json" : "rowset").Order(StringComparer.Ordinal),
                reached = graph.ReachableFrom(document.Types[name].Fields.Select(f => f.Type)).Order(StringComparer.Ordinal),
                onOneCycle = names.Where(other => graph.OnOneCycle(name, other)),
                row = IrKeyedRow.Fields(document.Types[name]).Select(f => $"\"{f.Name}\" {Presence(f.Presence)} {(f.Nullable ? "true" : "false")} {Shape(f.Type)}"),
            }),
            objects = document.Objects.Select(o => new
            {
                parameters = o.Parameters.Select(p => $"{TypeScriptModuleNames.Key(p)} {Shape(p.Type)}"),
                results = (o.Results ?? []).Select(r => new { fewest = r.FewestItems, most = r.MostItems, references = IrTypeTree.References(r.Type), within = IrTypeTree.Within(r.Type).Count() }),
            }),
        };
    }

    private static string Presence(IrPresence presence) => presence switch
    {
        IrPresence.Always => "always",
        IrPresence.OmittedWhenNull => "omitted-when-null",
        IrPresence.Optional => "optional",
    };

    /// <summary>A type as text: what each node is, and how it holds each inside it.</summary>
    private static string Shape(IrType type) =>
        $"{(type is IrRef reference ? $"ref {reference.Name}" : Kind(type))}({string.Join(",", IrTypeTree.Children(type).Select((child, i) => $"{Step(child.Segment, i)}:{Shape(child.Type)}"))})";

    private static string Step(IrPathSegment? segment, int i) => segment switch
    {
        null => $"variant{i}",
        IrPathItems => "item",
        IrPathIndex index => $"element{index.Index}",
        IrPathValues => "value",
        IrPathJson => "content",
        _ => throw new InvalidOperationException($"{segment} is no step from a type to one inside it."),
    };

    /// <summary>A node's <c>kind</c>, as the file has it.</summary>
    private static string Kind(IrType type) => type switch
    {
        IrScalar scalar => IrWireNames.Of(scalar.Kind),
        IrArray => "array",
        IrTuple => "tuple",
        IrRecord => "record",
        IrUnion => "union",
        IrJsonText => "json-text",
        IrAnyJson => "any-json",
        IrImport => "import",
        IrUnknownType => "unknown",
        IrRef => throw new InvalidOperationException("A reference has no kind."),
    };

    /// <summary>The names asked of: every type's and field's, and those that a language or an object keeps for itself.</summary>
    private static List<string> Names(IEnumerable<IrDocument> documents) =>
        [.. documents.SelectMany(d => d.Types).SelectMany(t => t.Value.Fields.Select(f => f.Name).OfType<string>().Append(t.Key))
            .Concat([
                "await", "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete", "do", "else", "enum", "export", "extends", "false",
                "finally", "for", "function", "if", "implements", "import", "in", "instanceof", "interface", "let", "new", "null", "package", "private", "protected",
                "public", "return", "static", "super", "switch", "this", "throw", "true", "try", "typeof", "var", "void", "while", "with", "yield", "arguments", "eval",
                "any", "bigint", "boolean", "never", "number", "object", "string", "symbol", "undefined", "unknown", "async", "of", "type",
                "__proto__", "constructor", "prototype", "toString", "valueOf", "hasOwnProperty", "toLocaleString", "isPrototypeOf", "propertyIsEnumerable",
                "__defineGetter__", "__defineSetter__", "__lookupGetter__", "__lookupSetter__", "", " ", "1a", "a-b", "é", "$", "_", "tab\t", "quote\"", "back\\slash", "back\\u00e9", "\u2028", "\u2029", "\u0001", "\b\f\n\r", "\u007f", "\u0085", "\u00a0", "\u00ad", "\u0600", "\ue000", $"{(char)0xFEFF}", $"{(char)0xFFFF}", "\ud83d\ude00", "<&>'+",
            ])
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    private static object[] NameAnswer(string name) =>
    [
        IrIdentifiers.IsIdentifier(name), TypeScriptNames.IsReserved(name), TypeScriptNames.IsUnusableKey(name), TypeScriptNames.IsInheritedMember(name),
        IrPath.Key(name), TypeScriptModuleNames.SchemaOf(name), TypeScriptModuleNames.ParametersOf(name), TypeScriptModuleNames.OutputOf(name),
    ];
}
