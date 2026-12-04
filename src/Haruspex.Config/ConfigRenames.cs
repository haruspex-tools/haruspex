using Haruspex.Diagnostics;

namespace Haruspex.Config;

/// <summary>
/// The config file read under the names it has now: each key and value written under a name the table of deprecations replaces
/// (<see cref="Deprecations"/>) is renamed in the tree before the reader checks it, with a warning (HAR3026) at the place it is
/// written. The reader then sees only the new names, so a file that uses an old one gives exactly what the new one gives.
/// </summary>
/// <remarks>
/// A renamed key keeps the name it was written with (<see cref="JsonMember.Written"/>), which every problem's path names, and
/// every value keeps its line and column: a problem in what <c>outFolder</c> holds says <c>outFolder</c>, at its line. A key
/// written under both names in one object is an error (HAR3003, a key written twice): the two are one setting, and taking either
/// would ignore the other without a word.
/// </remarks>
internal sealed class ConfigRenames(Deprecations table, string file, List<Diagnostic> problems)
{
    private readonly Deprecation[] keys = [.. table.Of(DeprecatedKind.ConfigKey)];

    private readonly Deprecation[] values = [.. table.Of(DeprecatedKind.ConfigValue)];

    /// <summary>
    /// <paramref name="value"/>, found at <paramref name="segments"/> (as the table writes a place) and <paramref name="path"/> (as a
    /// problem names it), with every old name below it renamed.
    /// </summary>
    public JsonValue Rename(JsonValue value, IReadOnlyList<string> segments, string path)
    {
        if (keys.Length == 0 && values.Length == 0)
            return value;
        return Walk(value, segments, path);
    }

    private JsonValue Walk(JsonValue value, IReadOnlyList<string> segments, string path) => value switch
    {
        JsonObjectValue o => Object(o, segments, path),
        JsonArrayValue a => a with { Items = [.. a.Items.Select((item, i) => Walk(Value(item, [.. segments, "[]"], ConfigPath.Index(path, i)), [.. segments, "[]"], ConfigPath.Index(path, i)))] },
        _ => value,
    };

    private JsonObjectValue Object(JsonObjectValue o, IReadOnlyList<string> segments, string path)
    {
        var renamed = new List<JsonMember>();
        foreach (var member in o.Members)
        {
            var key = keys.FirstOrDefault(k => k.Old == member.Name && Matches(k.Where, segments));
            var written = ConfigPath.Child(path, member.Name);
            var at = new JsonLocation(file, written, member.Line, member.Column);
            var current = member;
            if (key is not null)
            {
                if (o.Members.Any(m => m.Name == key.New))
                {
                    problems.Add(ConfigCodes.KeyTwice.At(at, $"\"{key.Old}\" and \"{key.New}\" are one setting, \"{key.Old}\" its old name, so one of the two would be ignored: keep \"{key.New}\" alone."));
                    continue;
                }

                problems.Add(ConfigCodes.DeprecatedSetting.At(at, $"\"{key.Old}\" is deprecated: write \"{key.New}\" instead. haruspex {key.RemovedIn} removes it."));
                current = member with { Name = key.New, Written = member.Name };
            }

            string[] below = [.. segments, current.Name];
            renamed.Add(current with { Value = Walk(Value(current.Value, below, written), below, written) });
        }

        return o with { Members = [.. renamed] };
    }

    /// <summary>A setting's value, or an array's item, renamed when it is a word the table replaces at that place.</summary>
    private JsonValue Value(JsonValue value, IReadOnlyList<string> segments, string path)
    {
        if (value is not JsonStringValue text || values.FirstOrDefault(v => v.Old == text.Value && Matches(v.Where, segments)) is not { } replaced)
            return value;
        problems.Add(ConfigCodes.DeprecatedSetting.At(new JsonLocation(file, path, value.Line, value.Column),
            $"\"{replaced.Old}\" is deprecated: write \"{replaced.New}\" instead. haruspex {replaced.RemovedIn} removes it."));
        return text with { Value = replaced.New };
    }

    /// <summary>
    /// Whether a place the table writes (<c>procedures.*.paths</c>, <c>emit[]</c>) is <paramref name="segments"/>: each key in turn,
    /// <c>*</c> for any key a person chooses (a procedure's name), <c>[]</c> for an array's items.
    /// </summary>
    internal static bool Matches(string where, IReadOnlyList<string> segments)
    {
        var pattern = Segments(where);
        return pattern.Count == segments.Count && pattern.Zip(segments).All(p => p.First == p.Second || (p.First == "*" && p.Second != "[]"));
    }

    /// <summary>A place as the table writes it, in segments: <c>emit[]</c> is <c>emit</c> then <c>[]</c>.</summary>
    internal static List<string> Segments(string where)
    {
        var segments = new List<string>();
        foreach (var part in where.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = part;
            var items = 0;
            while (name.EndsWith("[]", StringComparison.Ordinal))
            {
                name = name[..^2];
                items++;
            }

            if (name.Length > 0)
                segments.Add(name);
            segments.AddRange(Enumerable.Repeat("[]", items));
        }

        return segments;
    }
}
