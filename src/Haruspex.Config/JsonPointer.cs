using System.Globalization;

namespace Haruspex.Config;

/// <summary>
/// A JSON Pointer (RFC 6901) into a document, as a <c>$ref</c>'s fragment or a declaration's path after its <c>#</c> writes one:
/// <c>/$defs/person</c>, each token naming a key of an object or an index of an array, <c>~1</c> standing for <c>/</c> and
/// <c>~0</c> for <c>~</c>. A fragment is part of a URI, so it is percent-decoded first.
/// </summary>
internal static class JsonPointer
{
    /// <summary>
    /// The value <paramref name="pointer"/> names in <paramref name="root"/>, with its place as problems write it from
    /// <paramref name="rootPath"/>; null when it names nothing, or is not a pointer (it doesn't start with <c>/</c>).
    /// </summary>
    /// <param name="root">The value the pointer starts from.</param>
    /// <param name="rootPath">Its place.</param>
    /// <param name="pointer">The pointer.</param>
    /// <param name="passed">Takes each value between <paramref name="root"/> and the one named, with the pointer to it.</param>
    public static (JsonValue Value, string Path)? Resolve(JsonValue root, string rootPath, string pointer, ICollection<(JsonValue Value, string Pointer)>? passed = null)
    {
        if (pointer.Length == 0)
            return (root, rootPath);
        if (pointer[0] != '/')
            return null;
        var (value, path, at) = (root, rootPath, "");
        foreach (var raw in Uri.UnescapeDataString(pointer)[1..].Split('/'))
        {
            if (at.Length > 0)
                passed?.Add((value, at));
            at += "/" + raw;
            if (Step(value, raw) is not var (next, token))
                return null;
            path = value is JsonArrayValue ? ConfigPath.Index(path, int.Parse(token, CultureInfo.InvariantCulture)) : ConfigPath.Child(path, token);
            value = next;
        }

        return (value, path);
    }

    /// <summary>The value one token of a pointer names in <paramref name="value"/>, with the token unescaped; null when it names nothing.</summary>
    /// <param name="value">The value the token is read in.</param>
    /// <param name="raw">The token as the pointer writes it, percent-decoded.</param>
    public static (JsonValue Value, string Token)? Step(JsonValue value, string raw)
    {
        var token = raw.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
        return value switch
        {
            JsonObjectValue obj when obj.Members.LastOrDefault(m => m.Name == token) is { } member => (member.Value, token),
            JsonArrayValue array when int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < array.Items.Count => (array.Items[index], token),
            _ => null,
        };
    }
}
