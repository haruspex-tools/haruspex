namespace Haruspex.Cli;

/// <summary>
/// A path <c>generate</c> writes in its output folder, as <c>haruspex.files.json</c> names it: relative, names of ASCII letters,
/// digits, <c>.</c>, <c>-</c> and <c>_</c> joined by <c>/</c>, no name <c>.</c> or <c>..</c>. Built only by <see cref="Of"/>, which
/// refuses any other, so a list of these can't name a path its schema or its reader refuses
/// (docs/decisions/0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md).
/// </summary>
/// <remarks>
/// The rule is the list's reader's, <see cref="StaleFiles"/>, which refuses any other entry before it could remove a file, and
/// the schema's <c>pattern</c> says the same; <c>FilesListTypeTests</c> holds the two to agree path by path.
/// </remarks>
internal sealed class OutputPath : IComparable<OutputPath>, IEquatable<OutputPath>
{
    private OutputPath(string text)
    {
        Text = text;
    }

    /// <summary>The path, <c>/</c> between names.</summary>
    public string Text { get; }

    /// <summary><paramref name="path"/> as an output path.</summary>
    /// <exception cref="ArgumentException">It isn't a path <c>generate</c> writes; the message says why, as <see cref="Refusal"/> does.</exception>
    public static OutputPath Of(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Refusal(path) is { } why
            ? throw new ArgumentException($"\"{path}\" {why}, so it can't be on the list of files generate wrote.", nameof(path))
            : new OutputPath(path);
    }

    /// <summary>
    /// Why <paramref name="path"/> can't be a path <c>generate</c> wrote, which its form alone says without touching the disk:
    /// absolute, or climbing out, or with a character no name <c>generate</c> writes has, as a clause after the path (<c>climbs out
    /// of the output folder</c>). Null for one that can be.
    /// </summary>
    /// <remarks>
    /// generate writes names alone, so anything more is an edit; accepting only plain relative names makes the folder the only
    /// place a path can reach, links aside. Its names are of ASCII letters, digits, <c>.</c>, <c>-</c> and <c>_</c> alone (a
    /// module's name is held to them, docs/decisions/0074-a-config-may-split-its-output-into-modules.md), so any other character
    /// is an edit. Holding paths to them also makes <see cref="StaleFiles"/>' comparison with a run's files exact: a file system
    /// that ignores case folds ASCII as <c>ToUpperInvariant</c> does, but may fold other letters its own way (macOS's takes the
    /// Kelvin sign for K) and take an accent composed another way as the same, so a path with either could name a file a run wrote
    /// under a name that compares as another. A backslash, a colon and a name of <c>.</c> or nothing are refused too.
    /// </remarks>
    public static string? Refusal(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Length == 0)
            return "is empty";
        if (path.StartsWith('/') || Path.IsPathRooted(path))
            return "is an absolute path";
        var names = path.Split('/');
        if (names.Contains(".."))
            return "climbs out of the output folder";
        if (names.Any(n => n.Length == 0 || n == "." || !n.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')))
            return "isn't a path generate writes, names of ASCII letters, digits, '.', '-' and '_' joined by /";
        return null;
    }

    /// <inheritdoc/>
    public int CompareTo(OutputPath? other) => string.CompareOrdinal(Text, other?.Text);

    /// <inheritdoc/>
    public bool Equals(OutputPath? other) => other is not null && string.Equals(Text, other.Text, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as OutputPath);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Text);

    /// <inheritdoc/>
    public override string ToString() => Text;
}
