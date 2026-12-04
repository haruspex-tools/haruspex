using System.CommandLine;
using System.CommandLine.Completions;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Haruspex.Cli;

namespace Haruspex.Tests.Surface;

/// <summary>
/// Everything a person writes or a tool reads that the promise of 1.0 covers, one name a line, as the surface snapshot holds it:
/// every key and value of the config file (from its schema), every command, option, alias, option value and argument (from the
/// command line's tree), every environment variable haruspex reads (from the source), every exit code with its meaning, and every
/// deprecated name (from the table). Why: docs/decisions/0171-a-name-is-deprecated-before-it-is-removed.md.
/// </summary>
/// <remarks>
/// A line is a name, then sometimes a note in parentheses: <c>exit code 2 (a usage error)</c>. The note is what the name means (what
/// an alias stands for, what an exit code says, how many values an argument takes), so a released line may not change it. A
/// deprecated name's line starts <c>deprecated </c> and then the key the name had: <c>deprecated option generate --output -&gt;
/// --out (since 0.1.0, removed in 0.2.0)</c>. So a name renamed shows as its line turning into a deprecated one, and a name
/// removed as a line gone.
/// </remarks>
internal static partial class PublicSurface
{
    /// <summary>The surface of this build, with <paramref name="table"/>'s deprecations: each line, ending in a line break.</summary>
    public static string Of(Deprecations table) =>
        Of(table, JsonNode.Parse(File.ReadAllText(Path.Combine(RepositoryPaths.Root, "schemas", "haruspex.schema.json")))!.AsObject());

    /// <summary>The surface of this build, with <paramref name="table"/>'s deprecations and the config file's keys from <paramref name="schema"/>.</summary>
    public static string Of(Deprecations table, JsonObject schema)
    {
        var lines = new List<string>();
        lines.AddRange(Config(schema));
        lines.AddRange(CommandLine(HaruspexCli.Build(TextWriter.Null, TextWriter.Null, ".", Terminal.Plain)));
        lines.AddRange(Variables());
        lines.AddRange(HaruspexCli.ExitCodes.Meanings.Select(m => $"exit code {m.Code} ({m.Meaning})"));
        lines.AddRange(table.Entries.Select(Deprecated));
        return string.Concat(lines.Select(l => l + "\n"));
    }

    /// <summary>A line's name, without the note in parentheses that may follow it.</summary>
    public static string Name(string line) => line.IndexOf(" (", StringComparison.Ordinal) is var at and >= 0 ? line[..at] : line;

    /// <summary>The key an entry's old name had before it was deprecated, as the surface wrote it.</summary>
    public static string OldKey(Deprecation entry) => entry.Kind switch
    {
        DeprecatedKind.ConfigKey => $"config key {Joined(entry.Where, entry.Old)}",
        DeprecatedKind.ConfigValue => $"config value {entry.Where} \"{entry.Old}\"",
        DeprecatedKind.Command => $"command {Spaced(entry.Where, entry.Old)}",
        DeprecatedKind.Option => $"option {Spaced(entry.Where, entry.Old)}",
        DeprecatedKind.EnvironmentVariable => $"variable {entry.Old}",
        _ => throw new ArgumentOutOfRangeException(nameof(entry)),
    };

    /// <summary>The key the new name of an entry has in the surface, as a line of its own.</summary>
    public static string NewKey(Deprecation entry) => entry.Kind switch
    {
        DeprecatedKind.ConfigKey => $"config key {Joined(entry.Where, entry.New)}",
        DeprecatedKind.ConfigValue => $"config value {entry.Where} \"{entry.New}\"",
        DeprecatedKind.Command => $"command {Spaced(entry.Where, entry.New)}",
        DeprecatedKind.Option => $"option {Spaced(entry.Where, entry.New)}",
        DeprecatedKind.EnvironmentVariable => $"variable {entry.New}",
        _ => throw new ArgumentOutOfRangeException(nameof(entry)),
    };

    /// <summary>An entry's line: <c>deprecated</c>, its old key, its new name, and when it came and goes.</summary>
    public static string Deprecated(Deprecation entry) =>
        $"deprecated {OldKey(entry)} -> {entry.NewShown} (since {entry.Since}, removed in {entry.RemovedIn})";

    /// <summary>
    /// Each name the surface of the last release (<paramref name="released"/>) had that <paramref name="current"/> lacks, and why
    /// that may not be: a name may leave only as a deprecated one, and a deprecated one only at its removal version, measured
    /// against <paramref name="upcoming"/>, the version the next release will carry.
    /// </summary>
    public static List<string> Gone(string released, string current, string upcoming)
    {
        var now = current.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToDictionary(Name, StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var line in released.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var key = Name(line);
            if (now.TryGetValue(key, out var kept))
            {
                // The note is the meaning: what an alias stands for, what an exit code means, how many values an argument takes.
                if (kept != line)
                    problems.Add($"{line}: a released name whose meaning changed, to \"{kept}\". A name never changes meaning: give the new meaning a name of its own.");
                continue;
            }

            if (!key.StartsWith("deprecated ", StringComparison.Ordinal))
            {
                if (!now.Keys.Any(k => k.StartsWith($"deprecated {key} -> ", StringComparison.Ordinal)))
                    problems.Add($"{key}: a released name, gone without a release that warned of it. Put it in the table of deprecations (Deprecations.Shipped) instead.");
            }
            else
            {
                var removal = Removal().Match(line);
                if (!removal.Success || Deprecation.Parse(upcoming) < Deprecation.Parse(removal.Groups["version"].Value))
                    problems.Add($"{key}: removed before its removal version{(removal.Success ? $", {removal.Groups["version"].Value}" : "")}; this is {upcoming}.");
            }
        }

        return problems;
    }

    [GeneratedRegex(@"removed in (?<version>\d+\.\d+\.\d+)\)$")]
    private static partial Regex Removal();

    /// <summary>The first version haruspex is released as: before it is made, no surface has been released.</summary>
    public const string FirstRelease = "0.1.0";

    /// <summary>
    /// Whether a release has been made before <paramref name="upcoming"/>, so that its surface must have been frozen (packaging/npm/README.md):
    /// every version after the first follows one.
    /// </summary>
    public static bool Released(string upcoming) => Deprecation.Parse(upcoming) > Deprecation.Parse(FirstRelease);

    /// <summary>
    /// The version the next release from this branch will carry, as <c>HaruspexUpcomingVersion</c> in Directory.Build.props says,
    /// which a release build is held to: the "now" the table's dates are measured against, since a preview build's own version is
    /// <c>0.0.0-preview</c>.
    /// </summary>
    public static string Upcoming
    {
        get
        {
            var props = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "Directory.Build.props"));
            var match = Regex.Match(props, "<HaruspexUpcomingVersion>(?<version>[^<]*)</HaruspexUpcomingVersion>", RegexOptions.None, TimeSpan.FromSeconds(1));
            Assert.True(match.Success, "Directory.Build.props sets no HaruspexUpcomingVersion");
            return match.Groups["version"].Value;
        }
    }

    /// <summary>
    /// The config file's keys and values, from its schema: each property is a key, each word an <c>enum</c> or <c>const</c> allows a
    /// value. A key a person chooses (a procedure's name) is <c>*</c>, an array's items <c>[]</c>. The schema's <c>not</c> and
    /// <c>dependentSchemas</c> say what isn't allowed, so they are not read. A key marked <c>deprecated</c> is an old name the table
    /// renames, and so is a value marked so: each is listed from the table, as a deprecated line.
    /// </summary>
    private static SortedSet<string> Config(JsonObject schema)
    {
        var lines = new SortedSet<string>(StringComparer.Ordinal);
        Walk(schema, schema, "", lines, []);
        return lines;
    }

    private static void Walk(JsonObject root, JsonNode? node, string path, SortedSet<string> lines, HashSet<string> refs)
    {
        if (node is not JsonObject schema)
            return;
        if (schema["$ref"]?.GetValue<string>() is { } reference)
        {
            // A definition may refer to itself, as a declared JSON Schema does: its names are listed once, at the first place.
            if (refs.Add(reference))
                Walk(root, Resolve(root, reference), path, lines, refs);
            refs.Remove(reference);
        }

        foreach (var keyword in new[] { "anyOf", "oneOf", "allOf" })
        {
            foreach (var branch in schema[keyword]?.AsArray() ?? [])
                Walk(root, branch, path, lines, refs);
        }

        foreach (var (name, property) in schema["properties"]?.AsObject() ?? [])
        {
            if (property is JsonObject marked && marked["deprecated"]?.GetValue<bool>() == true)
                continue;
            lines.Add($"config key {Joined(path, name)}");
            Walk(root, property, Joined(path, name), lines, refs);
        }

        if (schema["additionalProperties"] is JsonObject any)
            Walk(root, any, Joined(path, "*"), lines, refs);
        foreach (var (_, pattern) in schema["patternProperties"]?.AsObject() ?? [])
            Walk(root, pattern, Joined(path, "*"), lines, refs);
        if (schema["items"] is JsonObject items)
            Walk(root, items, path + "[]", lines, refs);
        // A value marked deprecated is an old word the table renames, listed from the table.
        foreach (var word in schema["deprecated"]?.GetValue<bool>() == true ? [] : (schema["enum"]?.AsArray() ?? []).Append(schema["const"]).OfType<System.Text.Json.Nodes.JsonValue>())
        {
            if (word.TryGetValue<string>(out var text))
                lines.Add($"config value {path} \"{text}\"");
        }
    }

    public static JsonObject Resolve(JsonObject root, string reference)
    {
        Assert.StartsWith("#/", reference, StringComparison.Ordinal);
        JsonNode node = root;
        foreach (var part in reference[2..].Split('/'))
            node = node[part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)]!;
        return node.AsObject();
    }

    /// <summary>
    /// The command line's names, from its tree: each command, each name of each option (its aliases each on a line of their own, so
    /// that one can be deprecated alone), each word an option takes from a fixed list, each argument, and each directive the root
    /// takes (<c>[suggest]</c>, were it on).
    /// </summary>
    private static SortedSet<string> CommandLine(RootCommand root)
    {
        var lines = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var directive in root.Directives)
            lines.Add($"directive [{directive.Name}]");
        Command(root, "", lines);
        return lines;
    }

    private static void Command(Command command, string path, SortedSet<string> lines)
    {
        if (command is not RootCommand)
            lines.Add($"command {path}");
        foreach (var option in command.Options)
        {
            lines.Add($"option {Spaced(path, option.Name)}");
            foreach (var alias in option.Aliases)
                lines.Add($"option {Spaced(path, alias)} (alias of {option.Name})");
            if (option.ValueType != typeof(bool) && option.Arity.MaximumNumberOfValues > 0)
            {
                foreach (var word in option.GetCompletions(CompletionContext.Empty).Select(c => c.Label))
                    lines.Add($"option value {Spaced(path, option.Name)} \"{word}\"");
            }
        }

        foreach (var argument in command.Arguments)
            lines.Add($"argument {Spaced(path, $"<{argument.Name}>")} ({Arity(argument.Arity)})");
        foreach (var sub in command.Subcommands)
            Command(sub, Spaced(path, sub.Name), lines);
    }

    private static string Arity(ArgumentArity arity) =>
        arity.MaximumNumberOfValues > 1000
            ? $"{arity.MinimumNumberOfValues.ToString(CultureInfo.InvariantCulture)} or more"
            : $"{arity.MinimumNumberOfValues.ToString(CultureInfo.InvariantCulture)} to {arity.MaximumNumberOfValues.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// The environment variables haruspex reads, found in its source: every <c>Variable("…")</c> (the terminal's, which every
    /// command reads through) and every <c>GetEnvironmentVariable("…")</c>, so that a variable read can't be left off. Those that
    /// aren't haruspex's own (<c>HARUSPEX_</c>) are other programs' conventions, which haruspex can't rename, and are marked so.
    /// Only a name written in the call is found: a variable read through a constant, or through <c>GetEnvironmentVariables()</c>,
    /// would be missed without a word, so read each by its name written out. None is read otherwise today.
    /// </summary>
    public static IEnumerable<string> Variables() =>
        Directory.EnumerateFiles(Path.Combine(RepositoryPaths.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => VariableRead().Matches(File.ReadAllText(f)).Select(m => m.Groups["name"].Value))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(name => name.StartsWith("HARUSPEX_", StringComparison.Ordinal) ? $"variable {name}" : $"variable {name} (third party)");

    [GeneratedRegex(@"(?:\bVariable|\bGetEnvironmentVariable)\(""(?<name>[A-Za-z_][A-Za-z0-9_]*)""")]
    private static partial Regex VariableRead();

    private static string Joined(string path, string name) => path.Length == 0 ? name : $"{path}.{name}";

    private static string Spaced(string path, string name) => path.Length == 0 ? name : $"{path} {name}";
}
