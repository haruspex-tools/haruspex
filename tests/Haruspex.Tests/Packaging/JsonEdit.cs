using System.Text;
using System.Text.Json;

namespace Haruspex.Tests.Packaging;

/// <summary>
/// One change to a JSON text: the bytes of it from <paramref name="Start"/> to be replaced by <paramref name="Text"/>. The text is
/// changed, and not a value parsed from it, so that every byte beside the change stays as it was, the digits of a number included.
/// </summary>
/// <param name="Start">The first byte replaced.</param>
/// <param name="Length">How many bytes are replaced; none for an insertion.</param>
/// <param name="Text">What replaces them.</param>
/// <param name="What">What the edit does, for a failure's message.</param>
internal sealed record JsonEdit(int Start, int Length, string Text, string What)
{
    private static readonly string[] Values = ["null", "true", "false", "1", "\"\"", "\"x\"", "{}", "[]"];

    /// <summary>For a number, others: the least a count may be, one below it, one above the most, and two that are no count.</summary>
    private static readonly string[] Numbers = ["0", "-1", "2147483648", "1.5", "1e2"];

    /// <summary>For the keys whose value decides what else an object may say, other values the format has there.</summary>
    private static readonly Dictionary<string, string[]> Known = new(StringComparer.Ordinal)
    {
        ["irVersion"] = ["0.45", "0.46", "0.47", "0.48", "0.49", "0.50"],
        ["kind"] = ["string", "number", "bytes", "xml", "array", "tuple", "record", "union", "json-text", "any-json", "unknown", "query", "procedure"],
        ["presence"] = ["always", "omitted-when-null", "optional"],
        ["rule"] = ["null-accepted", "key-unusable", "proposed-row", "not-in-both", "no-rows", "not-run", "declared"],
        ["encoding"] = ["rowset", "json"],
        ["match"] = ["exact", "canonical"],
        ["setting"] = ["column-json", "endpoint-json", "parameter-json", "function-json", "type"],
        ["unit"] = ["bytes", "utf16", "code-points"],
    };

    /// <summary>The text with the edit made.</summary>
    public string In(byte[] text) =>
        Encoding.UTF8.GetString([.. text.AsSpan(0, Start), .. Encoding.UTF8.GetBytes(Text), .. text.AsSpan(Start + Length)]);

    /// <summary>
    /// The edits of <paramref name="text"/> that between them break each thing a document says: every value replaced by one of each
    /// kind, and by others the format has there; every property and item removed, or given twice; and a key added to every object.
    /// </summary>
    public static List<JsonEdit> Of(byte[] text)
    {
        var edits = new List<JsonEdit>();
        var reader = new Utf8JsonReader(text, new JsonReaderOptions { MaxDepth = 1000 });
        Assert.True(reader.Read());
        Value(ref reader, text, "$", "", edits);
        return edits;
    }

    private static void Value(ref Utf8JsonReader reader, byte[] text, string path, string key, List<JsonEdit> edits)
    {
        var start = (int)reader.TokenStartIndex;
        var isNumber = reader.TokenType == JsonTokenType.Number;
        if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
        {
            var isObject = reader.TokenType == JsonTokenType.StartObject;
            var members = new List<(int Start, int End, string Path)>();
            while (reader.Read() && reader.TokenType is not (JsonTokenType.EndObject or JsonTokenType.EndArray))
            {
                var from = (int)reader.TokenStartIndex;
                var name = isObject ? reader.GetString()! : "";
                var at = isObject ? $"{path}/{name}" : $"{path}/{members.Count}";
                if (isObject)
                    reader.Read();
                Value(ref reader, text, at, name, edits);
                members.Add((from, (int)reader.BytesConsumed, at));
            }

            if (isObject)
                edits.Add(new(start + 1, 0, members.Count > 0 ? "\"notInTheFormat\": 1, " : "\"notInTheFormat\": 1", $"{path}: a key the format lacks"));
            for (var i = 0; i < members.Count; i++)
            {
                // With the comma after it, or before it for the last.
                var (from, to) = i + 1 < members.Count ? (members[i].Start, members[i + 1].Start) : (i > 0 ? members[i - 1].End : members[i].Start, members[i].End);
                edits.Add(new(from, to - from, "", $"{members[i].Path}: removed"));
                edits.Add(new(members[i].End, 0, "," + Encoding.UTF8.GetString(text[members[i].Start..members[i].End]), $"{members[i].Path}: given twice"));
            }
        }

        var length = (int)reader.BytesConsumed - start;
        foreach (var value in Values.Concat(isNumber ? Numbers : []).Concat(Known.GetValueOrDefault(key, []).Select(known => $"\"{known}\"")))
            edits.Add(new(start, length, value, $"{path}: made {value}"));
    }
}
