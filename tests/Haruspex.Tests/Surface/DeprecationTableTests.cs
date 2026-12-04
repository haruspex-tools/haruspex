using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Schemas;
using Haruspex.Tests.Cli;
using JsonValue = Haruspex.Config.JsonValue;

namespace Haruspex.Tests.Surface;

/// <summary>
/// The table of deprecations (<see cref="Deprecations"/>) is held to what it promises: every old name in it still works and warns,
/// its new name exists and the old one exists only through the table, it goes at its removal version and not later, and the
/// config file's schema (its <c>deprecated</c> marks), <c>--help</c> and the pages of HAR3026 and HAR6047 agree with it. Each check
/// runs on the shipped table, and on the tests' invented one (<see cref="InventedDeprecations"/>) to show it would catch a fault.
/// Why: docs/decisions/0171-a-name-is-deprecated-before-it-is-removed.md.
/// </summary>
public partial class DeprecationTableTests
{
    public static TheoryData<string> Tables { get; } = ["shipped", "invented"];

    private static Deprecations Table(string name) => name == "shipped" ? Deprecations.Shipped : InventedDeprecations.Table;

    [Fact]
    public void The_shipped_table_holds_none_of_the_tests_invented_names() =>
        Assert.DoesNotContain(Deprecations.Shipped.Entries, s => InventedDeprecations.Table.Entries.Any(i => i.Kind == s.Kind && i.Where == s.Where && (i.Old == s.Old || i.New == s.New)));

    [Theory]
    [MemberData(nameof(Tables))]
    public void Each_new_name_is_in_the_surface_and_each_old_one_only_as_deprecated(string table)
    {
        var keys = PublicSurface.Of(Table(table)).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(PublicSurface.Key).ToHashSet(StringComparer.Ordinal);

        Assert.All(Table(table).Entries, e =>
        {
            Assert.Contains(PublicSurface.NewKey(e), keys);
            Assert.DoesNotContain(PublicSurface.OldKey(e), keys);
        });
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void A_variable_renamed_is_haruspex_s_own_never_another_program_s(string table) =>
        Assert.All(Table(table).Of(DeprecatedKind.EnvironmentVariable), e => Assert.StartsWith("HARUSPEX_", e.Old, StringComparison.Ordinal));

    [Theory]
    [MemberData(nameof(Tables))]
    public void Each_entry_was_first_deprecated_no_later_than_the_upcoming_release(string table) =>
        Assert.All(Table(table).Entries, e => Assert.True(Deprecation.Parse(e.Since) <= Deprecation.Parse(PublicSurface.Upcoming), $"{e.Old}: since {e.Since}, after {PublicSurface.Upcoming}"));

    /// <summary>The entries whose old name has reached its removal version, and must go with the entry: the warning said it would.</summary>
    private static List<string> Forgotten(Deprecations table, string upcoming) =>
        [.. table.Entries.Where(e => Deprecation.Parse(upcoming) >= Deprecation.Parse(e.RemovedIn)).Select(e => $"{e.Old}: haruspex {e.RemovedIn} removes it, and this is {upcoming}. Remove the name and its entry.")];

    [Fact]
    public void No_shipped_name_outlives_its_removal_version() =>
        Assert.Empty(Forgotten(Deprecations.Shipped, PublicSurface.Upcoming));

    [Fact]
    public void A_name_still_there_at_its_removal_version_is_found()
    {
        Assert.Empty(Forgotten(InventedDeprecations.Table, "0.1.0"));
        Assert.Equal(InventedDeprecations.Table.Entries.Count, Forgotten(InventedDeprecations.Table, "0.2.0").Count);
    }

    [Theory]
    [InlineData("0.1.0", "0.2.0")]
    [InlineData("0.9.3", "0.10.0")]
    [InlineData("1.0.0", "2.0.0")]
    [InlineData("1.4.2", "2.0.0")]
    public void A_name_is_removed_at_the_next_minor_version_before_1_0_and_the_next_major_after(string since, string removed) =>
        Assert.Equal(removed, Deprecation.RemovalOf(since));

    [Theory]
    [MemberData(nameof(Tables))]
    public void Each_old_command_and_option_is_still_read_and_warns(string table)
    {
        foreach (var entry in Table(table).Entries.Where(e => e.Kind is DeprecatedKind.Command or DeprecatedKind.Option))
        {
            var root = HaruspexCli.Build(TextWriter.Null, TextWriter.Null, ".", Terminal.Plain);
            CommandLineDeprecations.Alias(root, Table(table));
            string[] args = entry.Kind == DeprecatedKind.Command
                ? [.. entry.Where.Split(' ', StringSplitOptions.RemoveEmptyEntries), entry.Old]
                : [.. entry.Where.Split(' ', StringSplitOptions.RemoveEmptyEntries), entry.Old, "x"];
            var parsed = root.Parse(args);

            Assert.Empty(UnknownOptions.In(parsed));
            Assert.DoesNotContain(parsed.Errors, e => e.Message.Contains(entry.Old, StringComparison.Ordinal));
            Assert.Contains(CommandLineDeprecations.Found(parsed, Table(table)).Warnings, w => w.Code == CliCodes.DeprecatedName && w.Message.Contains(entry.Old, StringComparison.Ordinal));
        }
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void Each_old_key_and_value_is_still_read_and_warns(string table)
    {
        foreach (var entry in Table(table).Entries.Where(e => e.Kind is DeprecatedKind.ConfigKey or DeprecatedKind.ConfigValue))
        {
            var segments = ConfigRenames.Segments(entry.Where);
            var (holder, key) = entry.Kind == DeprecatedKind.ConfigKey ? (segments, entry.Old) : (segments[..^1], segments[^1]);
            var written = entry.Kind == DeprecatedKind.ConfigKey ? "v" : entry.Old;
            if (key == "[]")
            {
                // A value an array holds: the array is the last key's.
                (holder, key) = (holder[..^1], holder[^1]);
                written = entry.Old;
            }

            var leaf = new JsonMember(key, entry.Kind == DeprecatedKind.ConfigValue && segments[^1] == "[]" ? new JsonArrayValue([new JsonStringValue(written, 1, 1)], 1, 1) : new JsonStringValue(written, 1, 1), 1, 1);
            var problems = new List<Diagnostic>();
            var renamed = new ConfigRenames(Table(table), "haruspex.json", problems).Rename(Nest(holder, leaf), [], "");

            Assert.Contains(problems, p => p.Code == ConfigCodes.DeprecatedSetting && p.Message.Contains($"\"{entry.Old}\"", StringComparison.Ordinal));
            Assert.Contains($"\"{entry.New}\"", Flat(renamed), StringComparison.Ordinal);
            Assert.DoesNotContain($"\"{entry.Old}\"", Flat(renamed), StringComparison.Ordinal);
        }
    }

    /// <summary>An object holding <paramref name="leaf"/> at <paramref name="segments"/>: <c>*</c> as a key a person chose, <c>[]</c> as an array's one item.</summary>
    private static JsonValue Nest(List<string> segments, JsonMember leaf)
    {
        JsonValue value = new JsonObjectValue([leaf], 1, 1);
        for (var i = segments.Count - 1; i >= 0; i--)
        {
            value = segments[i] == "[]"
                ? new JsonArrayValue([value], 1, 1)
                : new JsonObjectValue([new JsonMember(segments[i] == "*" ? "chosen" : segments[i], value, 1, 1)], 1, 1);
        }

        return value;
    }

    /// <summary>Every key and string in a tree, each quoted, as one text to search.</summary>
    private static string Flat(JsonValue value) => value switch
    {
        JsonObjectValue o => string.Concat(o.Members.Select(m => $"\"{m.Name}\" {Flat(m.Value)} ")),
        JsonArrayValue a => string.Concat(a.Items.Select(Flat)),
        JsonStringValue s => $"\"{s.Value}\" ",
        _ => "",
    };

    [Theory]
    [MemberData(nameof(Tables))]
    public void Each_old_variable_is_still_read_and_warns(string table)
    {
        foreach (var entry in Table(table).Of(DeprecatedKind.EnvironmentVariable))
        {
            var terminal = new Terminal { Deprecations = Table(table), Environment = new Dictionary<string, string> { [entry.Old] = "value" } };
            var (settled, warnings) = CommandLineDeprecations.Environment(terminal);

            Assert.Equal("value", settled.Variable(entry.New));
            Assert.Contains(warnings, w => w.Code == CliCodes.DeprecatedName && w.Message.Contains(entry.Old, StringComparison.Ordinal));
        }
    }

    private static readonly string[][] HelpCommands = [["--help"], ["init", "--help"], ["generate", "--help"], ["check", "--help"], ["explain", "--help"]];

    [Fact]
    public void Help_shows_no_shipped_old_name()
    {
        var shown = HelpCommands
            .Select(args =>
            {
                using var output = new StringWriter();
                HaruspexCli.Run(args, output, TextWriter.Null, ".", FixedBuild.Terminal);
                return output.ToString();
            })
            .ToList();

        Assert.All(Deprecations.Shipped.Entries.Where(e => e.Kind is DeprecatedKind.Option or DeprecatedKind.Command), e =>
            Assert.All(shown, help => Assert.DoesNotMatch($@"(^|[\s,]){Regex.Escape(e.Old)}([\s,]|$)", help)));
    }

    /// <summary>
    /// Where the config file's schema and the table disagree: each key the table renames must be in the schema under its old name,
    /// marked <c>deprecated</c> (so an editor strikes it through while it still validates), beside its new name, with the two refused
    /// together; and each key the schema marks <c>deprecated</c> must be one the table renames.
    /// </summary>
    internal static List<string> SchemaDisagreements(JsonObject schema, Deprecations table)
    {
        var problems = new List<string>();
        var entries = table.Of(DeprecatedKind.ConfigKey).ToList();
        foreach (var entry in entries)
        {
            var holders = Holders(schema, schema, ConfigRenames.Segments(entry.Where)).ToList();
            if (holders.Count == 0)
                problems.Add($"{entry.OldShown}: the schema has no object at \"{entry.Where}\"");
            foreach (var holder in holders)
            {
                var properties = holder["properties"]?.AsObject();
                if (properties?[entry.New] is null)
                    problems.Add($"{entry.OldShown}: the schema has no \"{entry.New}\" beside it");
                if (properties?[entry.Old] is not JsonObject old || old["deprecated"]?.GetValue<bool>() != true)
                    problems.Add($"{entry.OldShown}: the schema doesn't mark \"{entry.Old}\" deprecated");
                if (holder["dependentSchemas"]?[entry.Old]?.ToJsonString() != new JsonObject { ["not"] = new JsonObject { ["required"] = new JsonArray(entry.New) } }.ToJsonString())
                    problems.Add($"{entry.OldShown}: the schema doesn't refuse \"{entry.Old}\" beside \"{entry.New}\" (dependentSchemas)");
            }
        }

        foreach (var marked in Marked(schema, schema, [], []))
        {
            if (!entries.Any(e => e.Old == marked[^1] && ConfigRenames.Matches(e.Where, marked[..^1])))
                problems.Add($"{string.Join('.', marked)}: the schema marks it deprecated, and the table has no such entry");
        }

        return problems;
    }

    /// <summary>The object schemas at <paramref name="segments"/>, through each <c>$ref</c> and each branch of an <c>anyOf</c> or <c>oneOf</c>.</summary>
    private static IEnumerable<JsonObject> Holders(JsonObject root, JsonNode? node, IReadOnlyList<string> segments)
    {
        if (node is not JsonObject schema)
            yield break;
        if (schema["$ref"]?.GetValue<string>() is { } reference)
        {
            foreach (var found in Holders(root, PublicSurface.Resolve(root, reference), segments))
                yield return found;
        }

        foreach (var branch in (schema["anyOf"]?.AsArray() ?? []).Concat(schema["oneOf"]?.AsArray() ?? []))
        {
            foreach (var found in Holders(root, branch, segments))
                yield return found;
        }

        if (segments.Count == 0)
        {
            if (schema["properties"] is not null)
                yield return schema;
            yield break;
        }

        var next = segments[0] switch
        {
            "[]" => schema["items"],
            "*" => schema["additionalProperties"],
            var name => schema["properties"]?[name],
        };
        foreach (var found in Holders(root, next, [.. segments.Skip(1)]))
            yield return found;
    }

    /// <summary>Each property the schema marks <c>deprecated</c>, by its place in segments, its own name last.</summary>
    private static IEnumerable<List<string>> Marked(JsonObject root, JsonNode? node, List<string> path, HashSet<string> refs)
    {
        if (node is not JsonObject schema)
            yield break;
        if (schema["$ref"]?.GetValue<string>() is { } reference && refs.Add(reference))
        {
            foreach (var found in Marked(root, PublicSurface.Resolve(root, reference), path, refs))
                yield return found;
            refs.Remove(reference);
        }

        foreach (var branch in (schema["anyOf"]?.AsArray() ?? []).Concat(schema["oneOf"]?.AsArray() ?? []).Concat(schema["allOf"]?.AsArray() ?? []))
        {
            foreach (var found in Marked(root, branch, path, refs))
                yield return found;
        }

        foreach (var (name, property) in schema["properties"]?.AsObject() ?? [])
        {
            if (property is JsonObject marked && marked["deprecated"]?.GetValue<bool>() == true)
                yield return [.. path, name];
            foreach (var found in Marked(root, property, [.. path, name], refs))
                yield return found;
        }

        foreach (var (next, segment) in new[] { (schema["additionalProperties"], "*"), (schema["items"], "[]") })
        {
            foreach (var found in Marked(root, next, [.. path, segment], refs))
                yield return found;
        }
    }

    private static JsonObject ConfigSchema() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(RepositoryPaths.Root, "schemas", "haruspex.schema.json")))!.AsObject();

    [Fact]
    public void The_config_file_s_schema_marks_deprecated_exactly_the_keys_the_shipped_table_renames() =>
        Assert.Empty(SchemaDisagreements(ConfigSchema(), Deprecations.Shipped));

    /// <summary>
    /// The real schema with the invented keys added as the rule asks: each old key beside its new one, a copy of it marked
    /// <c>deprecated</c>, the two refused together.
    /// </summary>
    private static JsonObject Marked(JsonObject schema)
    {
        foreach (var entry in InventedDeprecations.Table.Of(DeprecatedKind.ConfigKey))
        {
            foreach (var holder in Holders(schema, schema, ConfigRenames.Segments(entry.Where)).ToList())
            {
                var properties = holder["properties"]!.AsObject();
                var old = properties[entry.New]!.DeepClone().AsObject();
                old["deprecated"] = true;
                properties[entry.Old] = old;
                if (holder["dependentSchemas"] is not JsonObject dependent)
                    holder["dependentSchemas"] = dependent = [];
                dependent[entry.Old] = new JsonObject { ["not"] = new JsonObject { ["required"] = new JsonArray(entry.New) } };
            }
        }

        return schema;
    }

    [Fact]
    public void A_schema_that_marks_an_invented_key_agrees_with_the_invented_table_and_still_takes_the_old_key()
    {
        var schema = Marked(ConfigSchema());
        var compiled = HaruspexSchema.FromText("haruspex.schema.json", schema.ToJsonString(), comments: true);

        Assert.Empty(SchemaDisagreements(schema, InventedDeprecations.Table));
        Assert.Empty(Schemas.SchemaErrors.Of(compiled, """{ "outFolder": "out", "procedures": { "sales.get_order": { "typeName": "Order" } } }"""));
        Assert.NotEmpty(Schemas.SchemaErrors.Of(compiled, """{ "outFolder": "out", "out": "out" }"""));
        Assert.NotEmpty(SchemaDisagreements(ConfigSchema(), InventedDeprecations.Table));
    }

    [Fact]
    public void A_schema_without_a_mark_the_table_asks_for_disagrees_with_it()
    {
        var schema = Marked(ConfigSchema());
        schema["properties"]!["outFolder"]!.AsObject().Remove("deprecated");

        Assert.Equal(["outFolder: the schema doesn't mark \"outFolder\" deprecated"], SchemaDisagreements(schema, InventedDeprecations.Table));
    }

    [Fact]
    public void A_schema_that_marks_a_key_the_table_does_not_rename_disagrees_with_it()
    {
        var schema = ConfigSchema();
        schema["properties"]!["out"]!["deprecated"] = true;

        Assert.Equal(["out: the schema marks it deprecated, and the table has no such entry"], SchemaDisagreements(schema, Deprecations.Shipped));
    }

    /// <summary>
    /// The list a diagnostic page gives of the names its code warns of, between its markers, as the table says it: each old name,
    /// its new one and its removal version, or that there are none.
    /// </summary>
    internal static string PageList(IEnumerable<Deprecation> entries)
    {
        var lines = entries.Select(e => $"- `{e.OldShown}`: write `{e.NewShown}`. Deprecated in {e.Since}; haruspex {e.RemovedIn} removes it.").ToList();
        return lines.Count == 0 ? "None: no name is deprecated in this version.\n" : string.Concat(lines.Select(l => l + "\n"));
    }

    [Theory]
    [InlineData("HAR3026", new[] { DeprecatedKind.ConfigKey, DeprecatedKind.ConfigValue })]
    [InlineData("HAR6047", new[] { DeprecatedKind.Command, DeprecatedKind.Option, DeprecatedKind.EnvironmentVariable })]
    public void Each_page_lists_the_names_its_code_warns_of_as_the_table_says(string code, DeprecatedKind[] kinds)
    {
        var page = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "docs", "diagnostics", code + ".md")).ReplaceLineEndings("\n");
        var listed = Listed().Match(page);

        Assert.True(listed.Success, $"{code}.md has no list between <!-- deprecated names --> and <!-- end of deprecated names -->");
        Assert.Equal(PageList(Deprecations.Shipped.Entries.Where(e => kinds.Contains(e.Kind))), listed.Groups["list"].Value);
    }

    [Fact]
    public void A_page_s_list_names_each_entry_with_its_replacement_and_removal_version() =>
        Assert.Equal(
            "- `generate --output`: write `generate --out`. Deprecated in 0.1.0; haruspex 0.2.0 removes it.\n- `\"loose\"`: write `\"strip\"`. Deprecated in 0.1.0; haruspex 0.2.0 removes it.\n",
            PageList([InventedDeprecations.Output, InventedDeprecations.Loose]));

    [GeneratedRegex(@"<!-- deprecated names -->\n\n(?<list>(?:.*\n)*?)\n<!-- end of deprecated names -->")]
    private static partial Regex Listed();

    [Fact]
    public void Init_writes_a_starter_file_that_uses_no_deprecated_name()
    {
        using var folder = new TempDirectory();
        folder.File("db/tables.sql", "CREATE TABLE lib.book (id int NOT NULL PRIMARY KEY);");

        Assert.Equal(0, HaruspexCli.Run(["init"], TextWriter.Null, TextWriter.Null, folder.Path, FixedBuild.Terminal));
        var read = ConfigReader.Read(Path.Combine(folder.Path, HaruspexConfig.FileName));
        Assert.DoesNotContain(read.Diagnostics, d => d.Code == ConfigCodes.DeprecatedSetting);
        Assert.All(Deprecations.Shipped.Of(DeprecatedKind.ConfigKey), e =>
            Assert.DoesNotContain($"\"{e.Old}\"", File.ReadAllText(Path.Combine(folder.Path, HaruspexConfig.FileName)), StringComparison.Ordinal));
    }
}
