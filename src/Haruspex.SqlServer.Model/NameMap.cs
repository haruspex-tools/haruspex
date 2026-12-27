namespace Haruspex.SqlServer.Model;

/// <summary>
/// Values by name, found by a name written: every one whose name the database may take the written one for
/// (<see cref="NameComparison.May"/>), which a statement that takes a claim away must reach.
/// </summary>
/// <remarks>
/// A name of ASCII characters is looked up by what its collation compares (<see cref="NameComparison.AsciiKeys"/>), and only those
/// with other characters are compared one by one, so a large project's names are found as fast as in a dictionary.
/// </remarks>
/// <typeparam name="T">What each name stands for.</typeparam>
/// <param name="names">How the database compares names.</param>
public sealed class NameMap<T>(NameComparison names)
{
    private readonly Dictionary<string, int> exact = new(NameComparison.Folded);
    private readonly List<(string Name, T Value)> entries = [];
    private readonly Dictionary<string, List<int>> byKey = new(StringComparer.Ordinal);
    private readonly List<int> unkeyed = [];

    /// <summary>Each name with its value, in the order added.</summary>
    public IReadOnlyList<(string Name, T Value)> Entries => entries;

    /// <summary>How many names it holds.</summary>
    public int Count => entries.Count;

    /// <summary>Whether it holds <paramref name="name"/> itself, ignoring case and trailing spaces.</summary>
    public bool Contains(string name) => exact.ContainsKey(name);

    /// <summary>Adds a name; false, and nothing is added, when it holds the name already (<see cref="Contains"/>).</summary>
    public bool TryAdd(string name, T value)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (Contains(name))
            return false;
        Add(name, value);
        return true;
    }

    /// <summary>
    /// Adds a name, even one it holds in another case: where accents are ignored and case isn't, <c>cafe</c> may be <c>café</c> and
    /// not <c>CAFÉ</c>.
    /// </summary>
    public void Add(string name, T value)
    {
        ArgumentNullException.ThrowIfNull(name);
        var index = entries.Count;
        exact.TryAdd(name, index);
        entries.Add((name, value));
        if (names.AsciiKeys(name) is not { } keys)
        {
            unkeyed.Add(index);
            return;
        }

        foreach (var key in keys)
        {
            if (!byKey.TryGetValue(key, out var same))
                byKey[key] = same = [];
            same.Add(index);
        }
    }

    /// <summary>The value of <paramref name="name"/> itself, or null.</summary>
    public (string Name, T Value)? Find(string name) => exact.TryGetValue(name, out var index) ? entries[index] : null;

    /// <summary>Each name <paramref name="written"/> may be, with its value, in the order added; the name itself among them.</summary>
    public IEnumerable<(string Name, T Value)> MayBe(string written)
    {
        ArgumentNullException.ThrowIfNull(written);
        var candidates = names.AsciiKeys(written) is { } keys
            ? keys.SelectMany(k => byKey.GetValueOrDefault(k) ?? []).Concat(unkeyed).Distinct().Order()
            : Enumerable.Range(0, entries.Count);
        return candidates.Select(i => entries[i]).Where(e => NameComparison.Folds(e.Name, written) || names.May(e.Name, written));
    }
}
