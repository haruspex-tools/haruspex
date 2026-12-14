using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Haruspex.Diagnostics;
using Haruspex.Schemas;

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
    /// The list naming <paramref name="entries"/>, a run's files by their paths in the output folder; or, for an entry that isn't
    /// a path generate writes, why the list can't be written, as a fault in haruspex (<see cref="CliCodes.NotConformant"/>) at
    /// <paramref name="file"/>, saying <paramref name="instead"/>.
    /// </summary>
    /// <remarks>
    /// No entry reaches the refusal today: a run's paths are the IR's and the module's file names, which decision 0074 holds to
    /// the characters a path may have, and the last run's entries carried over have passed the same rule as they were read
    /// (<see cref="StaleFiles"/>). It is there so that a fault that breaks that is reported, with exit 3, rather than ending the
    /// run with an exception.
    /// </remarks>
    public static Outcome<FilesList> Of(IEnumerable<string> entries, string file, string instead)
    {
        var paths = new List<OutputPath>();
        foreach (var entry in entries)
        {
            if (OutputPath.Refusal(entry) is { } why)
            {
                return new Failed<FilesList>([OwnSchemas.Fault(file,
                    $"it would name \"{entry}\", which {why}, a path its schema, {HaruspexSchema.FileList.Path}, refuses", instead)]);
            }

            paths.Add(OutputPath.Of(entry));
        }

        return new Succeeded<FilesList>(FilesList.Of(paths));
    }

    /// <summary>
    /// The text of <paramref name="list"/>, which is sorted and each path once (<see cref="FilesList"/>), so the same files always
    /// give the same bytes, with a line break at the end as every generated file has.
    /// </summary>
    /// <remarks>It takes the list's own type, not strings, so no caller can hand it a path out of order, twice or refused.</remarks>
    public static string Text(FilesList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, Options))
        {
            json.WriteStartObject();
            json.WriteString("about", About);
            json.WriteStartArray("files");
            foreach (var path in list.Files)
                json.WriteStringValue(path.Text);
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
        JsonElement files = default;
        try
        {
            if (document.RootElement.ValueKind == JsonValueKind.Object)
                document.RootElement.TryGetProperty("files", out files);
        }
        catch (InvalidOperationException)
        {
            // A key may be a lone surrogate escape as a path may (below), and looking for another key reads it out to compare.
            return new EarlierList.Unreadable("a key in it isn't text: it escapes half of a UTF-16 surrogate pair alone.");
        }

        if (files.ValueKind != JsonValueKind.Array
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
