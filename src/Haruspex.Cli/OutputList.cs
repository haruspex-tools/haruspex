using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Haruspex.Cli;

/// <summary>
/// The list of the files <c>generate</c> wrote to an output folder, kept beside them as <c>haruspex.files.json</c>: the one thing a
/// later run trusts to say which files it may remove, so that it removes a file of its own that it no longer writes and never one
/// it didn't write (docs/decisions/0091-generate-removes-only-the-files-its-list-names.md). Each path is relative to the folder,
/// with <c>/</c> between names, and the paths are sorted, so the list is the same on every platform and diffs cleanly. It is a
/// generated file, committed with the others, and <c>check</c> compares it as it compares them.
/// </summary>
internal static class OutputList
{
    /// <summary>The list's name in the output folder.</summary>
    public const string FileName = "haruspex.files.json";

    /// <summary>
    /// What the list says of itself. JSON has no comments, so the warning every generated file starts with is a key; it says
    /// what the list is for, since a reader who finds it in a diff has no other way to know.
    /// </summary>
    private const string About = "The files haruspex generate wrote to this folder, which a later run removes when it no longer writes them. Generated: do not edit.";

    private static readonly JsonWriterOptions Options = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// The list's text for <paramref name="entries"/>: sorted ordinally, each once, so the same files always give the same bytes,
    /// with a line break at the end as every generated file has.
    /// </summary>
    public static string Text(IEnumerable<string> entries)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, Options))
        {
            json.WriteStartObject();
            json.WriteString("about", About);
            json.WriteStartArray("files");
            foreach (var entry in entries.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                json.WriteStringValue(entry);
            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    /// <summary>The list in <paramref name="folder"/>, read, or why there is none to go by.</summary>
    public static EarlierList Read(string folder)
    {
        var path = Path.Join(folder, FileName);
        try
        {
            if (!File.Exists(path))
                return new EarlierList.Absent();
            var text = File.ReadAllText(path);
            return Entries(text);
        }
        catch (JsonException e)
        {
            // Said by where the parser stopped, as an unreadable IR is (EarlierOutput.ReadIr).
            return new EarlierList.Unreadable($"it isn't JSON, from line {e.LineNumber + 1}.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new EarlierList.Unreadable(e.Message);
        }
    }

    /// <summary>The list <paramref name="text"/> holds: the paths it lists under <c>"files"</c>, or why it isn't such a list.</summary>
    private static EarlierList Entries(string text)
    {
        using var document = JsonDocument.Parse(text);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("files", out var files)
            || files.ValueKind != JsonValueKind.Array
            || files.EnumerateArray().Any(f => f.ValueKind != JsonValueKind.String))
        {
            return new EarlierList.Unreadable("it isn't an object whose \"files\" is a list of paths.");
        }

        var entries = new List<string>();
        foreach (var file in files.EnumerateArray())
        {
            try
            {
                if (file.GetString() is { } entry)
                    entries.Add(entry);
            }
            catch (InvalidOperationException)
            {
                // A lone surrogate escape ("\uD800") is valid JSON, so the parser takes it, but it is half a character, which no
                // string holds; reading it throws, and nothing else does here, since every element is a string.
                return new EarlierList.Unreadable("a path in it isn't text: it escapes half of a UTF-16 surrogate pair alone.");
            }
        }

        return new EarlierList.Readable([.. entries], text);
    }
}
