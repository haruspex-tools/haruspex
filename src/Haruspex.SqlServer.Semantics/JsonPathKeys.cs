namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The keys of the object <c>FOR JSON PATH</c> writes a row as, a name with dots nesting its last part under the others, taken a column at
/// a time. The keys of one nested object must come from adjacent columns; they are compared exactly, whatever the collation, so
/// <c>id</c> and <c>ID</c>, or <c>a.x</c> and <c>A.y</c>, are two keys and two objects (observed:
/// <c>For_json_keys_that_differ_only_in_case_are_two_keys</c>, <c>A_for_json_value_s_names_are_refused_at_create</c>).
/// </summary>
/// <remarks>The one place that decides it, for the object inference types and for the module SQL Server refuses (decision 0234).</remarks>
public sealed class JsonPathKeys
{
    private readonly Level root = new();

    /// <summary>Takes the next column's name, and says whether it fits those before it. Once one doesn't, the rest mean nothing.</summary>
    /// <param name="name">The column's name, not empty.</param>
    public JsonPathKey Add(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var path = name.Split('.');
        if (path.Any(p => p.Length == 0))
            return JsonPathKey.EmptyPart;
        var level = root;
        foreach (var key in path[..^1])
        {
            if (level.Keys.Count > 0 && level.Keys[^1] is { Inside: { } inside } last && last.Key.Equals(key, StringComparison.Ordinal))
            {
                level = inside;
                continue;
            }

            if (level.Has(key))
                return JsonPathKey.Taken;
            var nested = new Level();
            level.Keys.Add((key, nested));
            level = nested;
        }

        if (level.Has(path[^1]))
            return JsonPathKey.Taken;
        level.Keys.Add((path[^1], null));
        return JsonPathKey.Fits;
    }

    private sealed class Level
    {
        public List<(string Key, Level? Inside)> Keys { get; } = [];

        public bool Has(string key) => Keys.Any(k => k.Key.Equals(key, StringComparison.Ordinal));
    }
}
