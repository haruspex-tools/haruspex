using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Config;

/// <summary>
/// Reads <c>haruspex.json</c>: finds it, parses it (JSON with comments and trailing commas, as tsconfig.json allows) and
/// checks every setting, reporting each problem with the path inside the file and its line. An unknown key is an error, never
/// ignored: a misspelt setting would otherwise silently do nothing.
/// </summary>
/// <remarks>
/// Its checks are the published JSON Schema's (<c>schemas/haruspex.schema.json</c>), which an editor checks the file with, and
/// the rules a schema can't say, which <c>docs/configuration.md</c> lists under "What an editor can't check" (a key written
/// twice, names that differ only in case, a file that isn't there, and the rest). <c>ConfigSchemaTests</c> holds the two
/// together: an example each refuses alike, and a config for each rule only this reader checks.
/// </remarks>
public static class ConfigReader
{
    /// <summary>How long one naming replacement may run on one name; regular expressions come from users.</summary>
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The config file that applies in <paramref name="directory"/>: <c>haruspex.json</c> there or in the nearest folder
    /// above it, or null when there is none.
    /// </summary>
    public static string? Find(string directory)
    {
        ArgumentNullException.ThrowIfNull(directory);
        for (var folder = new DirectoryInfo(Path.GetFullPath(directory)); folder is not null; folder = folder.Parent)
        {
            var candidate = Path.Join(folder.FullName, HaruspexConfig.FileName);
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    /// <summary>Reads and checks the file at <paramref name="path"/>.</summary>
    /// <param name="path">The file.</param>
    /// <param name="reserved">The words the generated code's language keeps, which no name in the file may be; none if null.</param>
    /// <param name="deprecations">The names the file is still read under, though replaced; <see cref="Deprecations.Shipped"/> if null.</param>
    /// <returns>The config, with any warnings; or, when it has an error, every problem found.</returns>
    public static Outcome<HaruspexConfig> Read(string path, ReservedWords? reserved = null, Deprecations? deprecations = null) =>
        ReadFile(path, reserved, deprecations, documents: true);

    /// <summary>
    /// Reads and checks the file at <paramref name="path"/> without its services' OpenAPI documents: each service is checked as it is
    /// written, and its document is neither read nor fetched, so the config declares none of its operations. For a command that needs
    /// only where the config file's folders are.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="reserved">The words the generated code's language keeps, which no name in the file may be; none if null.</param>
    /// <param name="deprecations">The names the file is still read under, though replaced; <see cref="Deprecations.Shipped"/> if null.</param>
    /// <returns>The config, with any warnings; or, when it has an error, every problem found.</returns>
    public static Outcome<HaruspexConfig> ReadWithoutDocuments(string path, ReservedWords? reserved = null, Deprecations? deprecations = null) =>
        ReadFile(path, reserved, deprecations, documents: false);

    private static Outcome<HaruspexConfig> ReadFile(string path, ReservedWords? reserved, Deprecations? deprecations, bool documents)
    {
        ArgumentNullException.ThrowIfNull(path);
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Failed<HaruspexConfig>([ConfigCodes.Unreadable.At(new FileLocation(path), $"cannot read the config file: {e.Message}")]);
        }

        // Never null: the full path of the file read above, which is never a root.
        return Read(bytes, path, Path.GetDirectoryName(Path.GetFullPath(path))!, reserved, deprecations, documents);
    }

    /// <summary>Reads and checks config text.</summary>
    /// <param name="utf8">The file's bytes.</param>
    /// <param name="file">The file's name, for problems.</param>
    /// <param name="directory">The folder its relative paths are relative to.</param>
    /// <param name="reserved">The words the generated code's language keeps, which no name in the file may be; none if null.</param>
    /// <param name="deprecations">The names the file is still read under, though replaced; <see cref="Deprecations.Shipped"/> if null.</param>
    /// <returns>The config, with any warnings; or, when it has an error, every problem found.</returns>
    public static Outcome<HaruspexConfig> Read(byte[] utf8, string file, string directory, ReservedWords? reserved = null, Deprecations? deprecations = null) =>
        Read(utf8, file, directory, reserved, deprecations, documents: true);

    private static Outcome<HaruspexConfig> Read(byte[] utf8, string file, string directory, ReservedWords? reserved, Deprecations? deprecations, bool documents)
    {
        ArgumentNullException.ThrowIfNull(utf8);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(directory);
        return ConfigJson.Parse(utf8, file).Then(root =>
        {
            var reader = new Checker(file, directory, reserved ?? ReservedWords.None, byUser: true, documents);
            var renamed = new ConfigRenames(deprecations ?? Deprecations.Shipped, file, reader.Problems).Rename(root, [], "");
            var config = reader.Root(renamed, directory);

            // A warning (a JSON Schema keyword in a declaration that is not checked) leaves the config usable.
            return Outcome.Of(config, reader.Problems);
        });
    }

    /// <summary>
    /// A procedure's results declared in a file of their own, as the extended property <c>haruspex.results</c> names one
    /// (<see cref="ResultsAnnotations"/>): an object holding what a <c>procedures</c> entry declares, <c>results</c> and its
    /// <c>why</c>, read by the same code as the config file's, so that the two declare alike. A schema it names by path is
    /// relative to <paramref name="file"/>, as the config file's are relative to the config file.
    /// </summary>
    /// <param name="file">The file, as a full path.</param>
    /// <param name="value">The object the declaration is: the file's root, or what a pointer names in it.</param>
    /// <param name="path">Where <paramref name="value"/> is in the file, as problems write a place; empty for the whole file.</param>
    /// <param name="procedure">The procedure, as the declared types are keyed and a declared null is attributed.</param>
    /// <returns>The declaration, or null when it has an error; and every problem found, reported in the file.</returns>
    /// <param name="deprecations">The names the declaration is still read under, though replaced: those of a <c>procedures</c> entry.</param>
    internal static (ResultsDeclaration? Declared, IReadOnlyList<Diagnostic> Problems) ReadResults(string file, JsonValue value, string path, string procedure, Deprecations? deprecations = null)
    {
        var reader = new Checker(file, Path.GetDirectoryName(file) ?? ".", ReservedWords.None, byUser: false);
        // What the file holds is what a procedures entry holds, so the entry's renames apply to it.
        var renamed = new ConfigRenames(deprecations ?? Deprecations.Shipped, file, reader.Problems).Rename(value, ["procedures", "*"], path);
        return (reader.ResultsFile(renamed, path, procedure), reader.Problems);
    }

    /// <param name="byUser">Whether <paramref name="file"/> is the config file, which may name a share, and not one the SQL names.</param>
    private sealed class Checker(string file, string directory, ReservedWords reserved, bool byUser, bool documents = true)
    {
        public List<Diagnostic> Problems { get; } = [];

        /// <summary>The schema files the declarations read, each read once.</summary>
        private SchemaFiles SchemaFiles => field ??= new(directory, Problems);

        /// <summary>The OpenAPI documents the services read, each read or fetched once.</summary>
        private OpenApiDocuments Documents => field ??= new(directory, Problems);

        public HaruspexConfig Root(JsonValue value, string directory)
        {
            var config = new HaruspexConfig { File = file, Directory = directory, Reserved = reserved };
            if (Object(value, "") is not { } root)
                return config;

            // serverOnly is about the functions' file, which "emit" may name after it.
            JsonValue? serverOnlyAt = null;
            List<EndpointDeclaration> operations = [];

            foreach (var member in root.Members)
            {
                var path = Child("", member);
                switch (member.Name)
                {
                    case "$schema":
                        String(member.Value, path);
                        break;
                    case "source":
                        config = Source(member.Value, path, directory, config);
                        break;
                    case "baseline":
                        if (FilePath(member.Value, path) is { } baseline)
                            config = config with { Baseline = Path.GetFullPath(Path.Combine(directory, baseline)) };
                        break;
                    case "references":
                        config = config with { References = [.. Folders(member.Value, path, directory)] };
                        break;
                    case "builds":
                        config = config with { Builds = [.. Packages(member.Value, path)] };
                        break;
                    case "descriptions":
                        config = config with { Descriptions = [.. Descriptions(member.Value, path)] };
                        break;
                    case "collation":
                        if (NonEmpty(member.Value, path) is { } collation)
                        {
                            // A name off the list is refused rather than read as some collation's: misspelt, it would have
                            // been read as single-byte, and a char(n) typed as exactly n characters. A collation of no code page
                            // holds only nvarchar, and SQL Server refuses it as a database's (Msg 453, observed:
                            // A_unicode_only_collation_is_no_databases_collation), so it can't be this setting either.
                            if (CollationCatalogue.CodePage(collation) == CollationCatalogue.UnicodeOnly)
                                Report(ConfigCodes.WrongKind, member.Value, path, $"is \"{collation}\", a collation of Unicode only, which no database can have (SQL Server refuses it with error 453): give the database's own, which SELECT DATABASEPROPERTYEX(DB_NAME(), 'Collation') shows.");
                            else if (CollationCatalogue.IsKnown(collation))
                                config = config with { Collation = collation };
                            else if (collation.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                                Report(ConfigCodes.WrongKind, member.Value, path, $"is \"{collation}\", which SQL Server has no collation of: check its spelling against sys.fn_helpcollations(), such as Latin1_General_100_CI_AS.");
                            else
                                Report(ConfigCodes.WrongKind, member.Value, path, $"is \"{collation}\", which is no collation's name: a name such as Latin1_General_100_CI_AS has only letters, digits and underscores.");
                        }

                        break;
                    case "catalogCollation":
                        if (Choice(member.Value, path, [.. CatalogCollations.Values]) is { } catalog)
                            config = config with { CatalogCollation = catalog };
                        break;
                    case "compatibilityLevel":
                        // Compared as a decimal, so that 120.0 is the 120 it is to the config file's schema.
                        if (member.Value is JsonOtherValue { Kind: JsonTokenType.Number } number && decimal.TryParse(number.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var level) && HaruspexConfig.CompatibilityLevels.Any(l => l == level))
                            config = config with { CompatibilityLevel = (int)level };
                        else
                            Report(ConfigCodes.WrongKind, member.Value, path, $"must be a compatibility level SQL Server 2025 supports, as a number: {string.Join(", ", HaruspexConfig.CompatibilityLevels.SkipLast(1))} or {HaruspexConfig.CompatibilityLevels[^1]}. SELECT compatibility_level FROM sys.databases WHERE name = DB_NAME() shows the database's own.");
                        break;
                    case "queries":
                        config = config with { Queries = [.. Queries(member.Value, path)] };
                        break;
                    case "out":
                        if (FilePath(member.Value, path) is { } output)
                            config = config with { Out = Path.GetFullPath(Path.Combine(directory, output)) };
                        break;
                    case "split":
                        config = config with { Split = Split(member.Value, path) };
                        break;
                    case "schemas":
                        config = config with { Schemas = [.. Schemas(member.Value, path)] };
                        break;
                    case "objects":
                        if (Choice(member.Value, path, "strip", "strict") is { } objects)
                            config = config with { Objects = objects == "strict" ? ObjectsPolicy.Strict : ObjectsPolicy.Strip };
                        break;
                    case "comments":
                        if (Choice(member.Value, path, "none", "surprises", "all") is { } comments)
                            config = config with { Comments = comments switch { "none" => IrComments.None, "all" => IrComments.All, _ => IrComments.Surprises } };
                        break;
                    case "emit":
                        if (Emitters(member.Value, path) is { } emitters)
                            config = config with { Emitters = emitters };
                        break;
                    case "naming":
                        var naming = Naming(member.Value, path);
                        config = config with { Naming = new NamingRules(naming.Replace, naming.Case ?? NamingCase.Pascal), NamingAt = naming.At };
                        break;
                    case "procedures":
                        config = config with { Procedures = [.. Procedures(member.Value, path)] };
                        break;
                    case "columns":
                        config = config with { Columns = [.. Columns(member.Value, path)] };
                        break;
                    case "parameters":
                        config = config with { Parameters = [.. Parameters(member.Value, path)] };
                        break;
                    case "functions":
                        config = config with { Functions = [.. Functions(member.Value, path)] };
                        break;
                    case "endpoints":
                        config = config with { Endpoints = [.. Endpoints(member.Value, path)] };
                        break;
                    case "services":
                        operations = Services(member.Value, path);
                        break;
                    case "session":
                        config = config with { Session = Session(member.Value, path) };
                        break;
                    case "assume":
                        config = config with { Assume = Assume(member.Value, path) };
                        break;
                    case "check":
                        config = config with { CheckUnknowns = Check(member.Value, path) };
                        break;
                    case "acknowledge":
                        config = config with { Acknowledged = [.. Acknowledge(member.Value, path)] };
                        break;
                    case "serverOnly":
                        if (member.Value is JsonOtherValue { Kind: JsonTokenType.True or JsonTokenType.False } serverOnly)
                        {
                            config = config with { ServerOnly = serverOnly.Kind == JsonTokenType.True };
                            serverOnlyAt = member.Value;
                        }
                        else
                        {
                            Report(ConfigCodes.WrongKind, member.Value, path, "must be true or false.");
                        }

                        break;
                    default:
                        Unknown(member, path, "$schema, source, baseline, references, builds, collation, catalogCollation, compatibilityLevel, descriptions, queries, out, split, schemas, objects, comments, emit, serverOnly, naming, procedures, columns, parameters, functions, endpoints, services, session, assume, check, acknowledge");
                        break;
                }
            }

            // An endpoint the config file declares is the person's word on it, so it takes the place of an operation of a service's
            // document for the same method and URL: a gateway may change what the service sends. An operation whose path may stand for
            // other URLs too stays, and gives way for those the endpoint matches (DeclaredEndpoints).
            if (operations.Count > 0)
            {
                var declared = config.Endpoints.Select(e => Template(e.Record.Method, e.Record.Address)).ToHashSet(StringComparer.Ordinal);
                config = config with { Endpoints = [.. config.Endpoints, .. operations.Where(o => o.PathUnread || !declared.Contains(Template(o.Record.Method, o.Record.Address)))] };
            }

            if (serverOnlyAt is not null && !config.Emitters.Contains(Emitter.Mssql))
                Report(ConfigCodes.NeedsAnother, serverOnlyAt, "serverOnly", "is about the functions' file, which \"emit\" writes when it names \"mssql\"; it names none here.");
            return config;
        }

        /// <summary>
        /// How the output is split into modules: <c>"schema"</c>, or an object of modules, each an array of the schemas it holds.
        /// Each module's name names its files, so it is checked as one (<see cref="ModuleNames"/>), and two names differing only in
        /// case are refused; a schema is in one module, compared ignoring case as SQL Server compares schema names. Null when the
        /// value is wrong, which is reported.
        /// </summary>
        private ModuleSplit? Split(JsonValue value, string path)
        {
            var at = At(value, path);
            if (value is JsonStringValue { Value: "schema" })
                return new ModuleSplit(null, at);
            if (value is not JsonObjectValue block)
            {
                Report(ConfigCodes.WrongKind, value, path, "must be \"schema\", for a module per schema, or an object naming each module and the schemas it holds, such as { \"sales\": [\"sales\", \"shop\"] }.");
                return null;
            }

            var modules = new List<SplitModule>();
            var schemaIn = new Dictionary<string, SplitModule>(StringComparer.OrdinalIgnoreCase);
            var valid = true;
            foreach (var member in block.Members)
            {
                var modulePath = Child(path, member);
                var moduleAt = new JsonLocation(file, modulePath, member.Line, member.Column);
                var problem = ModuleNames.Problem(member.Name)
                    ?? (modules.FirstOrDefault(m => string.Equals(m.Name, member.Name, StringComparison.OrdinalIgnoreCase)) is { } same
                        ? $"the module {same.Name}, at line {same.At.Line}, has the name in another case, and a file system that ignores case would hold one file for both."
                        : null);
                if (problem is not null)
                {
                    Problems.Add(ConfigCodes.BadModuleName.At(moduleAt, $"'{member.Name}' can't name a module: {problem}"));
                    valid = false;
                    continue;
                }

                if (member.Value is not JsonArrayValue array)
                {
                    Report(ConfigCodes.WrongKind, member.Value, modulePath, "must be an array of the schemas the module holds, such as [\"sales\", \"shop\"]; [] for a module of query files alone.");
                    valid = false;
                    continue;
                }

                var module = new SplitModule(member.Name, [], moduleAt);
                var schemas = new List<string>();
                for (var i = 0; i < array.Items.Count; i++)
                {
                    var itemPath = Index(modulePath, i);
                    if (NonEmpty(array.Items[i], itemPath) is not { } schema)
                    {
                        valid = false;
                    }
                    else if (schemaIn.TryGetValue(schema, out var earlier))
                    {
                        Report(ConfigCodes.SchemaInTwoModules, array.Items[i], itemPath,
                            $"the schema {schema} is in the module {earlier.Name} already, at line {earlier.At.Line}; a schema's procedures are in one module. Schema names are compared ignoring case, as SQL Server compares them.");
                        valid = false;
                    }
                    else
                    {
                        schemaIn[schema] = module;
                        schemas.Add(schema);
                    }
                }

                modules.Add(module with { Schemas = [.. schemas] });
            }

            return valid ? new ModuleSplit([.. modules], at) : null;
        }

        /// <summary>
        /// The options the callers' connections set, each true or false; one left out is not known. Only the options a rule
        /// reads are settings (<see cref="SessionOptions.Names"/>): any other, a database's default or a driver's, is unknown
        /// rather than silently ignored (<c>docs/decisions/0038-the-callers-session-is-declared.md</c>).
        /// </summary>
        private SessionOptions Session(JsonValue value, string path)
        {
            var session = SessionOptions.NotKnown;
            if (Object(value, path) is not { } block)
                return session;
            foreach (var member in block.Members)
            {
                var memberPath = Child(path, member);
                if (!SessionOptions.Names.Contains(member.Name, StringComparer.Ordinal))
                    Unknown(member, memberPath, string.Join(", ", SessionOptions.Names));
                else if (member.Value is JsonOtherValue { Kind: JsonTokenType.True or JsonTokenType.False } flag)
                    session = session.With(member.Name, flag.Kind == JsonTokenType.True);
                else
                    Report(ConfigCodes.WrongKind, member.Value, memberPath, "must be true or false; leave the option out when it is not known.");
            }

            return session;
        }

        /// <summary>
        /// What haruspex is to assume though SQL Server doesn't promise it, each true or false; false is as leaving it out. One decided on and not built is refused
        /// by name, since a reader who finds it in the decision may try it (docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md).
        /// </summary>
        private Assumptions Assume(JsonValue value, string path)
        {
            var assumed = Assumptions.None;
            if (Object(value, path) is not { } block)
                return assumed;
            foreach (var member in block.Members)
            {
                var memberPath = Child(path, member);
                if (member.Name == "checksHoldUnderNolock")
                    Problems.Add(ConfigCodes.UnknownSetting.At(new JsonLocation(file, memberPath, member.Line, member.Column), $"unknown setting \"{member.Name}\": this version of haruspex can't assume it. A row read with NOLOCK keeps no claim from a CHECK constraint. The settings here are {string.Join(", ", Assumptions.Names)}."));
                else if (!Assumptions.Names.Contains(member.Name, StringComparer.Ordinal))
                    Unknown(member, memberPath, string.Join(", ", Assumptions.Names));
                else if (member.Value is JsonOtherValue { Kind: JsonTokenType.True or JsonTokenType.False } flag)
                    assumed = assumed.With(member.Name, flag.Kind == JsonTokenType.True);
                else
                    Report(ConfigCodes.WrongKind, member.Value, memberPath, "must be true or false.");
            }

            return assumed;
        }

        /// <summary>
        /// What is written beside the IR: at least one emitter, each named once, kept in the file's order. Null, leaving the
        /// default, when the value is wrong, which is reported.
        /// </summary>
        private EquatableArray<Emitter>? Emitters(JsonValue value, string path)
        {
            const string Expected = "must be an array of what to write beside the IR: any of \"zod\", \"valibot\", \"types\", \"json-schema\", \"mssql\" and \"mapping\".";
            if (value is not JsonArrayValue array)
            {
                Report(ConfigCodes.WrongKind, value, path, Expected);
                return null;
            }

            if (array.Items.Count == 0)
            {
                Report(ConfigCodes.WrongKind, value, path, "must name at least one emitter; with none, generate would write the IR alone. Use [\"zod\"], the default, or leave it out.");
                return null;
            }

            var emitters = new List<Emitter>();
            var valid = true;
            for (var i = 0; i < array.Items.Count; i++)
            {
                var item = array.Items[i];
                switch (Choice(item, Index(path, i), "zod", "valibot", "types", "json-schema", "mssql", "mapping"))
                {
                    case null:
                        valid = false;
                        break;
                    case var name when emitters.Contains(Of(name)):
                        Report(ConfigCodes.WrongKind, item, Index(path, i), $"names \"{name}\" again; each emitter is listed once.");
                        valid = false;
                        break;
                    case var name:
                        emitters.Add(Of(name));
                        break;
                }
            }

            // The functions import the schema module's schemas, so they can't be written without one; and they import one module
            // under one name, so they can't be written beside two. A module of types has no schema for them to check with.
            var schemas = emitters.Contains(Emitter.Zod) || emitters.Contains(Emitter.Valibot);
            var types = emitters.Contains(Emitter.Types);
            if (valid && emitters.Contains(Emitter.Mssql) && !schemas)
            {
                Report(ConfigCodes.NeedsAnother, value, path, types
                    ? "names \"mssql\" with \"types\" but neither \"zod\" nor \"valibot\": the functions check values with the schema module's schemas, and \"types\" has none, so name one of those two too."
                    : "names \"mssql\" without \"zod\" or \"valibot\": the functions import the schema module's schemas, so name one of them too.");
                valid = false;
            }

            if (valid && emitters.Contains(Emitter.Mssql) && emitters.Contains(Emitter.Zod) && emitters.Contains(Emitter.Valibot))
            {
                Report(ConfigCodes.WrongKind, value, path, "names \"mssql\" with both \"zod\" and \"valibot\": the functions check through one schema module, so pick one of the two.");
                valid = false;
            }

            // The helper works on the types a module declares; without them it has nothing to account for.
            if (valid && emitters.Contains(Emitter.Mapping) && !schemas && !types)
            {
                Report(ConfigCodes.NeedsAnother, value, path, "names \"mapping\" without \"zod\", \"valibot\" or \"types\": the mapping helper works on the types one of those modules declares, so name one of them too.");
                valid = false;
            }

            return valid ? [.. emitters] : null;

            static Emitter Of(string name) => name switch
            {
                "zod" => Emitter.Zod,
                "valibot" => Emitter.Valibot,
                "types" => Emitter.Types,
                "json-schema" => Emitter.JsonSchema,
                "mssql" => Emitter.Mssql,
                _ => Emitter.Mapping,
            };
        }

        /// <summary>
        /// The warnings acknowledged: each an object with its <c>code</c> (a warning's, <c>HAR</c> and four digits), its
        /// <c>subject</c> and <c>why</c>, all three required, so a warning is never acknowledged by its code alone, nor without a
        /// reason; and each once.
        /// </summary>
        private List<Acknowledgement> Acknowledge(JsonValue value, string path)
        {
            var acknowledged = new List<Acknowledgement>();
            if (value is not JsonArrayValue array)
            {
                Report(ConfigCodes.WrongKind, value, path, "must be an array of warnings acknowledged, each { \"code\", \"subject\", \"why\" }.");
                return acknowledged;
            }

            for (var i = 0; i < array.Items.Count; i++)
            {
                var itemPath = Index(path, i);
                if (Object(array.Items[i], itemPath) is not { } entry)
                    continue;
                string? code = null, subject = null, why = null;
                foreach (var member in entry.Members)
                {
                    var memberPath = Child(itemPath, member);
                    switch (member.Name)
                    {
                        case "code":
                            code = NonEmpty(member.Value, memberPath);
                            if (code is not null && !(code.Length == 7 && code.StartsWith("HAR", StringComparison.Ordinal) && code[3..].All(char.IsAsciiDigit)))
                            {
                                Report(ConfigCodes.WrongKind, member.Value, memberPath, $"is \"{code}\", which is no diagnostic's code: a code is HAR and four digits, such as HAR1008.");
                                code = null;
                            }

                            break;
                        case "subject":
                            subject = NonEmpty(member.Value, memberPath);
                            break;
                        case "why":
                            why = NonEmpty(member.Value, memberPath);
                            break;
                        default:
                            Unknown(member, memberPath, "code, subject, why");
                            break;
                    }
                }

                var at = new JsonLocation(file, itemPath, array.Items[i].Line, array.Items[i].Column);
                var missing = new[] { ("code", code), ("subject", subject), ("why", why) }.Where(m => m.Item2 is null && !entry.Members.Any(e => e.Name == m.Item1)).Select(m => $"\"{m.Item1}\"").ToList();
                if (missing.Count > 0)
                {
                    Problems.Add(ConfigCodes.WrongKind.At(at, $"an acknowledgement needs {string.Join(" and ", missing)}: a warning is acknowledged by its code and its subject together, never by its code alone, and says why."));
                    continue;
                }

                if (code is null || subject is null || why is null)
                    continue;
                if (acknowledged.FirstOrDefault(a => a.Code == code && a.Subject == subject) is { } earlier)
                {
                    Problems.Add(ConfigCodes.WrongKind.At(at, $"acknowledges {code} for \"{subject}\" again; it is acknowledged at line {earlier.At.Line}."));
                    continue;
                }

                acknowledged.Add(new Acknowledgement(code, subject, why, at));
            }

            return acknowledged;
        }

        /// <summary>What <c>haruspex check</c> does beyond comparing: today, whether an unknown fails it.</summary>
        private CheckUnknowns Check(JsonValue value, string path)
        {
            var unknowns = CheckUnknowns.Report;
            if (Object(value, path) is not { } block)
                return unknowns;
            foreach (var member in block.Members)
            {
                var memberPath = Child(path, member);
                if (member.Name != "unknowns")
                    Unknown(member, memberPath, "unknowns");
                else if (Choice(member.Value, memberPath, "report", "fail") is { } choice)
                    unknowns = choice == "fail" ? CheckUnknowns.Fail : CheckUnknowns.Report;
            }

            return unknowns;
        }

        private List<SchemaSettings> Schemas(JsonValue value, string path)
        {
            var schemas = new List<SchemaSettings>();
            if (Object(value, path) is not { } members)
                return schemas;

            foreach (var member in members.Members)
            {
                var schemaPath = Child(path, member);
                var at = new JsonLocation(file, schemaPath, member.Line, member.Column);
                if (member.Name.Length == 0)
                {
                    Problems.Add(ConfigCodes.WrongKind.At(at, "a schema's name must not be empty."));
                    continue;
                }

                if (schemas.FirstOrDefault(s => string.Equals(s.Name, member.Name, StringComparison.OrdinalIgnoreCase)) is { } earlier)
                {
                    Problems.Add(ConfigCodes.SchemaTwice.At(at,
                        $"the schema \"{earlier.Name}\" already has a block, at line {earlier.At.Line}; schema names are compared ignoring case, as SQL Server compares them. Merge the two."));
                    continue;
                }

                if (Object(member.Value, schemaPath) is not { } block)
                    continue;

                var schema = new SchemaSettings(member.Name, at);
                JsonMember? exclude = null;
                foreach (var setting in block.Members)
                {
                    var settingPath = Child(schemaPath, setting);
                    switch (setting.Name)
                    {
                        case "include":
                            schema = schema with { Include = [.. Patterns(setting.Value, settingPath, requireOne: true)] };
                            break;
                        case "exclude":
                            exclude = setting;
                            schema = schema with { Exclude = [.. Patterns(setting.Value, settingPath, requireOne: false)] };
                            break;
                        case "prefix":
                            schema = schema with { Prefix = String(setting.Value, settingPath) ?? "" };
                            break;
                        case "naming":
                            schema = schema with { Naming = Naming(setting.Value, settingPath) };
                            break;
                        default:
                            Unknown(setting, settingPath, "include, exclude, prefix, naming");
                            break;
                    }
                }

                // Without an include nothing in the schema is selected, so an exclude there could only ever be stale.
                if (exclude is not null && schema.Include is null)
                {
                    Problems.Add(ConfigCodes.ExcludeWithoutInclude.At(new JsonLocation(file, Child(schemaPath, "exclude"), exclude.Line, exclude.Column),
                        "does nothing without an \"include\" in the same block, since nothing in the schema is selected. Add the include, or remove the exclude."));
                }

                schemas.Add(schema);
            }

            return schemas;
        }

        /// <summary>
        /// The folders <c>references</c> names, each resolved against the config file's folder, in order: where referenced DACPACs
        /// are looked for after the folder of the package that refers to them, or where a project's build takes them from.
        /// </summary>
        private List<string> Folders(JsonValue value, string path, string directory)
        {
            var folders = new List<string>();
            if (value is not JsonArrayValue array)
            {
                Report(ConfigCodes.WrongKind, value, path, "must be an array of folders to look for referenced DACPACs in, such as \"../shared/bin/Release\".");
                return folders;
            }

            for (var i = 0; i < array.Items.Count; i++)
            {
                if (FilePath(array.Items[i], Index(path, i)) is not { } folder)
                    continue;
                var full = Path.GetFullPath(Path.Combine(directory, folder));
                if (Directory.Exists(full))
                    folders.Add(full);
                else
                    Report(ConfigCodes.NoSuchFolder, array.Items[i], Index(path, i), $"\"{folder}\" is not a folder, so no referenced DACPAC can be found in it.");
            }

            return folders;
        }

        /// <summary>
        /// The source: one path (a folder of scripts, a <c>.sqlproj</c> or a <c>.dacpac</c>), or a list of folders of scripts read as one
        /// database. A list holds only folders, since a project or a package is a whole database of its own; each is named once as
        /// written, and whether two name one folder is the folder reader's to say (decision 0127). A list of one is that folder.
        /// </summary>
        private HaruspexConfig Source(JsonValue value, string path, string directory, HaruspexConfig config)
        {
            if (value is not JsonArrayValue array)
                return FilePath(value, path) is { } source ? config with { Source = Path.GetFullPath(Path.Combine(directory, source)) } : config;
            if (array.Items.Count == 0)
            {
                Report(ConfigCodes.WrongKind, value, path, "must name at least one folder; give a folder, a .sqlproj or a .dacpac as one path, or list the folders of scripts the database is in.");
                return config;
            }

            var folders = new List<string>();
            var written = new List<string>();
            var wrong = false;
            for (var i = 0; i < array.Items.Count; i++)
            {
                if (FilePath(array.Items[i], Index(path, i)) is not { } folder)
                {
                    wrong = true;
                    continue;
                }

                if (folder.EndsWith(".sqlproj", StringComparison.OrdinalIgnoreCase) || folder.EndsWith(".dacpac", StringComparison.OrdinalIgnoreCase))
                {
                    Report(ConfigCodes.WrongKind, array.Items[i], Index(path, i), $"is \"{folder}\", a project or a package, which is a whole database: a list names folders of .sql files only. Give the {Path.GetExtension(folder)} alone, as \"source\": \"{folder}\".");
                    wrong = true;
                    continue;
                }

                if (written.Contains(folder, StringComparer.Ordinal))
                {
                    Report(ConfigCodes.WrongKind, array.Items[i], Index(path, i), $"is \"{folder}\", listed already: list each folder once.");
                    wrong = true;
                    continue;
                }

                written.Add(folder);
                folders.Add(Path.GetFullPath(Path.Combine(directory, folder)));
            }

            return wrong ? config
                : folders.Count == 1 ? config with { Source = folders[0] }
                : config with { SourceFolders = [.. written] };
        }

        /// <summary>
        /// The DACPACs <c>builds</c> names, each by its file name, as a package is named wherever it is found: a path would tie the
        /// declaration to one machine's folders.
        /// </summary>
        private List<string> Packages(JsonValue value, string path)
        {
            const string Expected = "must be an array of DACPACs' file names, such as \"sales.dacpac\", each built from a project though nothing in it says so.";
            var packages = new List<string>();
            if (value is not JsonArrayValue array)
            {
                Report(ConfigCodes.WrongKind, value, path, Expected);
                return packages;
            }

            for (var i = 0; i < array.Items.Count; i++)
            {
                if (NonEmpty(array.Items[i], Index(path, i)) is not { } name)
                    continue;
                if (Path.GetFileName(name) != name || name.IndexOfAny(['\\', ':']) >= 0 || !name.EndsWith(".dacpac", StringComparison.OrdinalIgnoreCase))
                    Report(ConfigCodes.WrongKind, array.Items[i], Index(path, i), $"is \"{name}\", which is no DACPAC's file name: name the package as \"sales.dacpac\", without its folder.");
                else
                    packages.Add(name);
            }

            return packages;
        }

        /// <summary>
        /// The extended properties' names <c>descriptions</c> gives, read as descriptions: an empty array reads none
        /// (docs/decisions/0128-a-column-s-description-reaches-the-fields-that-are-that-column.md).
        /// </summary>
        private List<string> Descriptions(JsonValue value, string path)
        {
            var names = new List<string>();
            if (value is not JsonArrayValue array)
            {
                Report(ConfigCodes.WrongKind, value, path, "must be an array of the names of the extended properties that hold descriptions, such as [\"MS_Description\"].");
                return names;
            }

            for (var i = 0; i < array.Items.Count; i++)
            {
                if (NonEmpty(array.Items[i], Index(path, i)) is { } name)
                    names.Add(name);
            }

            return names;
        }

        /// <summary>
        /// The query files' entries: one, or an array of them, each a folder, a file or a pattern relative to the config file's
        /// folder and inside it, since a query file belongs to the module whose folder holds it.
        /// </summary>
        private List<QueryPattern> Queries(JsonValue value, string path)
        {
            const string Expected = "must name the application's query files: a folder, a file or a pattern such as \"queries/**/*.sql\", or an array of them.";
            var entries = value switch
            {
                JsonStringValue => [(value, path)],
                JsonArrayValue array when array.Items.Count > 0 => array.Items.Select((item, i) => (item, Index(path, i))).ToList(),
                _ => null,
            };
            if (entries is null)
            {
                Report(ConfigCodes.WrongKind, value, path, Expected);
                return [];
            }

            var patterns = new List<QueryPattern>();
            foreach (var (item, itemPath) in entries)
            {
                if (NonEmpty(item, itemPath) is not { } text)
                    continue;
                var entry = text.Replace('\\', '/');
                if (Path.IsPathRooted(entry) || entry.Split('/').Contains(".."))
                {
                    Report(ConfigCodes.QueriesOutside, item, itemPath, $"\"{text}\" reaches outside the folder of the config file; a query file belongs to the module whose folder holds it, so name only files below this one.");
                    continue;
                }

                // "./queries" is "queries", and "." the config file's folder itself.
                while (entry.StartsWith("./", StringComparison.Ordinal))
                    entry = entry[2..];
                patterns.Add(new QueryPattern(entry.TrimEnd('/') is "" or "." ? "." : entry.TrimEnd('/'), At(item, itemPath)));
            }

            return patterns;
        }

        private List<NamePatternEntry> Patterns(JsonValue value, string path, bool requireOne)
        {
            var patterns = new List<NamePatternEntry>();
            if (value is not JsonArrayValue array)
            {
                Report(ConfigCodes.WrongKind, value, path, "must be an array of patterns matching the schema's procedures by name, such as \"get_*\".");
                return patterns;
            }

            if (requireOne && array.Items.Count == 0)
                Report(ConfigCodes.WrongKind, value, path, "must list at least one pattern; with none, nothing is selected. Use \"*\" to select every procedure of the schema.");

            for (var i = 0; i < array.Items.Count; i++)
            {
                var itemPath = Index(path, i);
                if (String(array.Items[i], itemPath) is not { } text)
                    continue;
                if (NamePattern.TryParse(text, out var pattern, out var problem))
                    patterns.Add(new NamePatternEntry(pattern, At(array.Items[i], itemPath)));
                else
                    Report(ConfigCodes.BadPattern, array.Items[i], itemPath, problem);
            }

            return patterns;
        }

        /// <summary>A <c>naming</c> object, top-level or a schema's: the case is null when it doesn't say.</summary>
        private SchemaNaming Naming(JsonValue value, string path)
        {
            var naming = new SchemaNaming([], null) { At = At(value, path) };
            if (Object(value, path) is not { } members)
                return naming;

            foreach (var member in members.Members)
            {
                var memberPath = Child(path, member);
                switch (member.Name)
                {
                    case "replace":
                        naming = naming with { Replace = [.. Replacements(member.Value, memberPath)] };
                        break;
                    case "case":
                        if (Choice(member.Value, memberPath, "pascal", "camel", "preserve") is { } style)
                        {
                            naming = naming with
                            {
                                Case = style switch
                                {
                                    "camel" => NamingCase.Camel,
                                    "preserve" => NamingCase.Preserve,
                                    _ => NamingCase.Pascal,
                                },
                            };
                        }

                        break;
                    default:
                        Unknown(member, memberPath, "replace, case");
                        break;
                }
            }

            return naming;
        }

        private List<NamingReplacement> Replacements(JsonValue value, string path)
        {
            var replacements = new List<NamingReplacement>();
            if (value is not JsonArrayValue array)
            {
                Report(ConfigCodes.WrongKind, value, path, "must be an array of { \"pattern\": \"…\", \"with\": \"…\" }.");
                return replacements;
            }

            for (var i = 0; i < array.Items.Count; i++)
            {
                var itemPath = Index(path, i);
                if (Object(array.Items[i], itemPath) is not { } rule)
                    continue;

                Regex? regex = null;
                string? with = null;
                foreach (var member in rule.Members)
                {
                    var memberPath = Child(itemPath, member);
                    switch (member.Name)
                    {
                        case "pattern":
                            if (NonEmpty(member.Value, memberPath) is { } text)
                            {
                                try
                                {
                                    // NonBacktracking: the expression comes from a user, so matching stays linear in the
                                    // name's length. It has no backreferences or lookarounds, which names don't need.
                                    regex = new Regex(text, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, RegexTimeout);
                                }
                                catch (Exception e) when (e is ArgumentException or NotSupportedException)
                                {
                                    Report(ConfigCodes.BadRegex, member.Value, memberPath, $"is not a regular expression haruspex can use: {e.Message}");
                                }
                            }

                            break;
                        case "with":
                            with = String(member.Value, memberPath);
                            break;
                        default:
                            Unknown(member, memberPath, "pattern, with");
                            break;
                    }
                }

                if (!rule.Members.Any(m => m.Name == "pattern"))
                    Report(ConfigCodes.NeedsAnother, rule, itemPath, "needs \"pattern\", the regular expression to replace.");
                if (!rule.Members.Any(m => m.Name == "with"))
                    Report(ConfigCodes.NeedsAnother, rule, itemPath, "needs \"with\", the replacement (\"\" to remove the match).");
                if (regex is not null && with is not null)
                    replacements.Add(new NamingReplacement(regex, with, At(rule, itemPath)));
            }

            return replacements;
        }

        private List<ProcedureOverride> Procedures(JsonValue value, string path)
        {
            var procedures = new List<ProcedureOverride>();
            if (Object(value, path) is not { } members)
                return procedures;

            foreach (var member in members.Members)
            {
                if (Procedure(member, Child(path, member)) is { } procedure)
                    procedures.Add(procedure);
            }

            return procedures;
        }

        /// <summary>The settings a procedure's block holds, as read.</summary>
        private sealed record ProcedureSettings(string? Name, JsonLocation? NameAt, EquatableArray<PathOverride> Paths, JsonMember? Results, string? Why)
        {
            /// <summary>The names of its result sets, in order, when given and each usable.</summary>
            public EquatableArray<string>? Sets { get; init; }

            /// <summary>Where they are written.</summary>
            public JsonLocation? SetsAt { get; init; }
        }

        /// <summary>One procedure's overrides (<c>procedures["s.p"]</c>), or null when its key or its block has a problem.</summary>
        private ProcedureOverride? Procedure(JsonMember member, string path)
        {
            var at = new JsonLocation(file, path, member.Line, member.Column);
            var procedure = ProcedureKey(member.Name, at);
            if (Object(member.Value, path) is not { } body)
                return null;

            var settings = Settings(body, path);
            CheckTogether(body, path);

            // A declaration with paths is refused above; one that has problems of its own leaves none to add.
            if (procedure is not { } named)
                return null;
            if (settings.Results is null)
                return new InferredResultsOverride(named, member.Name, settings.Name, settings.Paths, at, settings.NameAt) { Sets = settings.Sets, SetsAt = settings.SetsAt };
            return Declared(settings.Results, Child(path, "results"), named.ToString(), settings.Why ?? "") switch
            {
                null => null,

                // As if not declared: the entry's name and sets still stand, and one that held nothing else is no entry, since one for a
                // procedure that isn't selected may hold results alone (docs/decisions/0289-a-schema-is-read-by-the-draft-it-names.md).
                { Unread: true } when settings is { Name: null, Sets: null } => null,
                { Unread: true } => new InferredResultsOverride(named, member.Name, settings.Name, settings.Paths, at, settings.NameAt) { Sets = settings.Sets, SetsAt = settings.SetsAt },
                var declared => new DeclaredResultsOverride(named, member.Name, settings.Name, declared, at, settings.NameAt) { Sets = settings.Sets, SetsAt = settings.SetsAt },
            };
        }

        /// <summary>The procedure a key of <c>procedures</c> names: one procedure, so a pattern without wildcards.</summary>
        private ObjectName? ProcedureKey(string key, JsonLocation at)
        {
            if (!ObjectPattern.TryParse(key, out var pattern, out var problem))
            {
                Problems.Add(ConfigCodes.BadPattern.At(at, problem));
                return null;
            }

            if (Wildcard(key) || pattern.Name is not { } literal)
            {
                Problems.Add(ConfigCodes.WildcardProcedure.At(at, "names one procedure, so it cannot use * or ?; write a part that holds them in brackets, as [a*b]."));
                return null;
            }

            return literal;
        }

        /// <summary>A procedure's block, each setting read where it is written.</summary>
        private ProcedureSettings Settings(JsonObjectValue body, string path)
        {
            var settings = new ProcedureSettings(null, null, [], null, null);
            foreach (var setting in body.Members)
            {
                var settingPath = Child(path, setting);
                switch (setting.Name)
                {
                    case "results":
                        settings = settings with { Results = setting };
                        break;
                    case "why":
                        settings = settings with { Why = NonEmpty(setting.Value, settingPath) };
                        break;
                    case "name":
                        settings = settings with { Name = Identifier(setting.Value, settingPath), NameAt = At(setting.Value, settingPath) };
                        break;
                    case "paths":
                        settings = settings with { Paths = [.. PathOverrides(setting.Value, settingPath)] };
                        break;
                    case "sets":
                        settings = settings with { Sets = SetNames(setting.Value, settingPath), SetsAt = At(setting.Value, settingPath) };
                        break;
                    default:
                        Unknown(setting, settingPath, "name, paths, results, sets, why");
                        break;
                }
            }

            return settings;
        }

        /// <summary>
        /// <c>sets</c>: a name for each of the procedure's result sets, in order (<see cref="SetNameRules"/>); or null when one
        /// can't be used, which is reported.
        /// </summary>
        private EquatableArray<string>? SetNames(JsonValue value, string path)
        {
            if (value is not JsonArrayValue { Items.Count: > 0 } array)
            {
                Report(ConfigCodes.BadSetNames, value, path, "must be an array of names, one for each result set in order, such as [\"order\", \"lines\"].");
                return null;
            }

            var names = new List<string>();
            var errors = Problems.Count(p => p.IsError);
            for (var i = 0; i < array.Items.Count; i++)
            {
                var item = array.Items[i];
                if (String(item, Index(path, i)) is not { } name)
                    continue;
                if (SetNameRules.Problem(name, names, reserved) is { } problem)
                    Report(ConfigCodes.BadSetNames, item, Index(path, i), $"'{name}' {problem}");
                names.Add(name);
            }

            return Problems.Count(p => p.IsError) > errors ? null : [.. names];
        }

        private List<PathOverride> PathOverrides(JsonValue value, string path)
        {
            var paths = new List<PathOverride>();
            if (Object(value, path) is { } overrides)
            {
                foreach (var entry in overrides.Members)
                {
                    if (PathOverride(entry, Child(path, entry)) is { } parsed)
                        paths.Add(parsed);
                }
            }

            return paths;
        }

        /// <summary>
        /// A results file's declaration (<see cref="ReadResults"/>): <c>results</c> and <c>why</c>, checked together as a
        /// <c>procedures</c> entry's are, and <c>$schema</c> for an editor. What only names the procedure in one application
        /// (<c>name</c>, <c>sets</c>) or corrects its inferred results (<c>paths</c>) belongs in that application's config file.
        /// </summary>
        public ResultsDeclaration? ResultsFile(JsonValue value, string path, string procedure)
        {
            if (Object(value, path) is not { } body)
                return null;
            JsonMember? results = null;
            string? why = null;
            foreach (var member in body.Members)
            {
                var memberPath = Child(path, member);
                switch (member.Name)
                {
                    case "$schema":
                        String(member.Value, memberPath);
                        break;
                    case "results":
                        results = member;
                        break;
                    case "why":
                        why = NonEmpty(member.Value, memberPath);
                        break;
                    case "name" or "sets" or "paths":
                        Problems.Add(ConfigCodes.UnknownSetting.At(
                            new JsonLocation(file, memberPath, member.Line, member.Column),
                            $"\"{member.Name}\" isn't read in a file of declared results: it is one application's, so give it in that application's {HaruspexConfig.FileName}, under procedures[\"{procedure}\"]. The settings here are results, why."));
                        break;
                    default:
                        Unknown(member, memberPath, "results, why");
                        break;
                }
            }

            if (results is null)
            {
                Report(ConfigCodes.NeedsAnother, body, path, "needs \"results\": \"none\", a result or an array of them, as procedures[…].results in the config file takes.");
                return null;
            }

            // "paths" is refused above, so of CheckTogether's rules only "why" is left to check.
            if (!body.Members.Any(m => m.Name == "why"))
                Report(ConfigCodes.ClaimWithoutWhy, body, path, WhyNeeded);
            return Declared(results, Child(path, "results"), procedure, why ?? "");
        }

        private const string WhyNeeded = "\"results\" needs \"why\": the project doesn't show them, so say what does.";

        /// <summary>The settings of a procedure's block that must come together, or never.</summary>
        private void CheckTogether(JsonObjectValue body, string path)
        {
            var has = body.Members.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
            if (has.Contains("results") && !has.Contains("why"))
                Report(ConfigCodes.ClaimWithoutWhy, body, path, WhyNeeded);
            if (has.Contains("why") && !has.Contains("results"))
                Report(ConfigCodes.WhyWithoutClaim, body, path, "\"why\" explains declared results, but there are none here: give \"results\", or move \"why\" into the path it explains.");
            if (has.Contains("results") && has.Contains("paths"))
                Report(ConfigCodes.PathsWithResults, body, path, "\"paths\" can't be used with \"results\": the declared schema says it all, so put the detail there.");
        }

        /// <summary>
        /// <c>results</c>: <c>"none"</c>, one result (<c>{ "rowset": schema }</c> or <c>{ "json": schema, "mayBeAbsent": … }</c>),
        /// or an array of them; a schema is an object, or the path of a file holding one, relative to this file.
        /// </summary>
        private ResultsDeclaration? Declared(JsonMember member, string path, string procedure, string why)
        {
            var at = new JsonLocation(file, path, member.Line, member.Column);
            var errors = Problems.Count(p => p.IsError);
            var types = new Dictionary<string, DeclaredType>(StringComparer.Ordinal);
            var results = new List<IrResult>();
            var unread = false;
            switch (member.Value)
            {
                case JsonStringValue { Value: "none" }:
                    break;
                case JsonObjectValue one:
                    if (Result(one, path, 0, procedure, types, ref unread) is { } single)
                        results.Add(single);
                    break;
                case JsonArrayValue { Items.Count: 0 } empty:
                    Report(ConfigCodes.WrongKind, empty, path, "must list at least one result; for none, use \"none\".");
                    break;
                case JsonArrayValue many:
                    for (var i = 0; i < many.Items.Count; i++)
                    {
                        if (Object(many.Items[i], Index(path, i)) is { } item && Result(item, Index(path, i), i, procedure, types, ref unread) is { } result)
                            results.Add(result);
                    }

                    break;
                default:
                    Report(ConfigCodes.WrongKind, member.Value, path, "must be \"none\", a result ({ \"rowset\": … } or { \"json\": … }) or an array of them, in the order the procedure returns them.");
                    break;
            }

            return Problems.Count(p => p.IsError) == errors ? new ResultsDeclaration([.. results], [.. types], why, at) { Unread = unread } : null;
        }

        private IrResult? Result(JsonObjectValue result, string path, int index, string procedure, Dictionary<string, DeclaredType> types, ref bool unread)
        {
            JsonMember? schema = null;
            var json = false;
            var mayBeAbsent = false;
            foreach (var member in result.Members)
            {
                var memberPath = Child(path, member);
                switch (member.Name)
                {
                    case "rowset" or "json":
                        if (schema is not null)
                        {
                            Report(ConfigCodes.RowsetOrJson, result, path, "must have either \"rowset\" or \"json\", the schema of a row or of the JSON document, not both.");
                            return null;
                        }

                        schema = member;
                        json = member.Name == "json";
                        break;
                    case "mayBeAbsent":
                        if (member.Value is JsonOtherValue { Kind: JsonTokenType.True or JsonTokenType.False } flag)
                            mayBeAbsent = flag.Kind == JsonTokenType.True;
                        else
                            Report(ConfigCodes.WrongKind, member.Value, memberPath, "must be true or false.");
                        break;
                    default:
                        Unknown(member, memberPath, "rowset, json, mayBeAbsent");
                        break;
                }
            }

            if (schema is null)
            {
                Report(ConfigCodes.RowsetOrJson, result, path, "must have either \"rowset\" or \"json\", the schema of a row or of the JSON document.");
                return null;
            }

            if (!json && result.Members.Any(m => m.Name == "mayBeAbsent"))
            {
                Report(ConfigCodes.AbsentRowset, result, path, "\"mayBeAbsent\" is for a JSON result, which FOR JSON leaves out when it matches no rows; a rowset with no rows is still there.");
                return null;
            }

            if (SchemaRoot(schema, Child(path, schema)) is not { } document)
                return null;

            var translator = DeclaredSchema.ForResults(document, Problems, SchemaFiles, procedure, types);
            var read = json ? translator.Json(index, mayBeAbsent) : translator.Rowset(index);
            unread |= translator.Unread is not null;
            return read;
        }

        /// <summary>
        /// Where a declared result's schema is: written in place, or in a file of its own, relative to this one like every path
        /// here, whose problems are reported in it. Null when it can't be read.
        /// </summary>
        private SchemaDocument? SchemaRoot(JsonMember schema, string schemaPath)
        {
            switch (schema.Value)
            {
                case JsonObjectValue or JsonOtherValue { Kind: JsonTokenType.True or JsonTokenType.False }:
                    return new SchemaDocument(file, schema.Value, schemaPath);
                case JsonStringValue { Value.Length: > 0 } reference:
                    return SchemaFiles.Load(directory, reference.Value, At(reference, schemaPath), reference.Value, byUser);
                default:
                    Report(ConfigCodes.WrongKind, schema.Value, schemaPath, "must be a JSON Schema, or the path of a file holding one, relative to this file.");
                    return null;
            }
        }

        /// <summary>
        /// <c>columns</c>: each a column, <c>schema.table.column</c>, and what it holds, <c>{ "jsonSchema": "file#pointer" }</c>: the JSON
        /// Schema file of its JSON, relative to this file, and a JSON Pointer to the schema inside it when it isn't the whole file.
        /// Whether the project has the column, and whether it can hold text, is checked against the project
        /// (<c>DeclaredColumns</c> in the inference).
        /// </summary>
        private List<ColumnDeclaration> Columns(JsonValue value, string path)
        {
            var columns = new List<ColumnDeclaration>();
            if (Object(value, path) is not { } block)
                return columns;
            foreach (var entry in block.Members)
            {
                var entryPath = Child(path, entry);
                var at = new JsonLocation(file, entryPath, entry.Line, entry.Column);
                if (!ColumnDeclaration.TryParseKey(entry.Name, out var table, out var column, out var problem))
                {
                    Problems.Add(ConfigCodes.BadPattern.At(at, problem));
                    continue;
                }

                if (columns.Any(c => c.Table == table && string.Equals(c.Column, column, StringComparison.OrdinalIgnoreCase)))
                {
                    Problems.Add(ConfigCodes.KeyTwice.At(at, "names a column declared above under another spelling: a column is declared once."));
                    continue;
                }

                if (Object(entry.Value, entryPath) is not { } body)
                    continue;
                if (SchemaFile(body, entryPath, "column holds") is not { } schemaFile)
                    continue;

                if (Column(entry.Name, table, column, schemaFile, Child(entryPath, "jsonSchema"), at) is { } declared)
                    columns.Add(declared);
            }

            return columns;
        }

        /// <summary>
        /// <c>parameters</c>: each a procedure's or function's parameter, <c>schema.object.@name</c>, and what it holds,
        /// <c>{ "jsonSchema": "file#pointer" }</c>, as <c>columns</c> takes it. Whether the project has the parameter, and whether it can
        /// hold text, is checked against the project (<see cref="ParameterDeclarationCheck"/>).
        /// </summary>
        private List<ParameterDeclaration> Parameters(JsonValue value, string path)
        {
            var parameters = new List<ParameterDeclaration>();
            if (Object(value, path) is not { } block)
                return parameters;
            foreach (var entry in block.Members)
            {
                var entryPath = Child(path, entry);
                var at = new JsonLocation(file, entryPath, entry.Line, entry.Column);
                if (!ParameterDeclaration.TryParseKey(entry.Name, out var owner, out var parameter, out var problem))
                {
                    Problems.Add(ConfigCodes.BadPattern.At(at, problem));
                    continue;
                }

                if (parameters.Any(p => p.Owner == owner && string.Equals(p.Parameter, parameter, StringComparison.OrdinalIgnoreCase)))
                {
                    Problems.Add(ConfigCodes.KeyTwice.At(at, "names a parameter declared above under another spelling: a parameter is declared once."));
                    continue;
                }

                if (Object(entry.Value, entryPath) is not { } body)
                    continue;
                if (SchemaFile(body, entryPath, "parameter holds") is not { } schemaFile)
                    continue;

                if (ColumnSchema.DeclareParameter(SchemaFiles, directory, owner, parameter, schemaFile.Value, At(schemaFile, Child(entryPath, "jsonSchema")), Problems) is { } declared)
                    parameters.Add(declared with { At = at });
            }

            return parameters;
        }

        /// <summary>
        /// <c>functions</c>: each a CLR scalar function, <c>schema.function</c>, and what it returns, <c>{ "jsonSchema": "file#pointer" }</c>,
        /// as <c>columns</c> takes it. Whether the project has the function, and whether its value can be declared, is checked against
        /// the project (<see cref="FunctionDeclarationCheck"/>).
        /// </summary>
        private List<FunctionDeclaration> Functions(JsonValue value, string path)
        {
            var functions = new List<FunctionDeclaration>();
            if (Object(value, path) is not { } block)
                return functions;
            foreach (var entry in block.Members)
            {
                var entryPath = Child(path, entry);
                var at = new JsonLocation(file, entryPath, entry.Line, entry.Column);
                if (!FunctionDeclaration.TryParseKey(entry.Name, out var function, out var problem))
                {
                    Problems.Add(ConfigCodes.BadPattern.At(at, problem));
                    continue;
                }

                if (functions.Any(f => f.Function == function))
                {
                    Problems.Add(ConfigCodes.KeyTwice.At(at, "names a function declared above under another spelling: a function is declared once."));
                    continue;
                }

                if (Object(entry.Value, entryPath) is not { } body)
                    continue;
                if (SchemaFile(body, entryPath, "function returns") is not { } schemaFile)
                    continue;

                if (ColumnSchema.DeclareFunction(SchemaFiles, directory, function, schemaFile.Value, At(schemaFile, Child(entryPath, "jsonSchema")), Problems) is { } declared)
                    functions.Add(declared with { At = at });
            }

            return functions;
        }

        /// <summary>
        /// The schema file a declaration in <c>columns</c>, <c>parameters</c> or <c>functions</c> names in <c>jsonSchema</c>, its only
        /// key; null when it has a problem (reported). <paramref name="what"/> says what the schema describes, in the error when the
        /// key is missing.
        /// </summary>
        /// <remarks>
        /// The key is the SQL's own word, <c>haruspex.jsonSchema</c>, and was <c>json</c> before 0.1. With no release to keep
        /// working, <c>json</c> is refused as any unknown key is, but its message says what it became, and the "needs" error that
        /// would follow is left out, since the user has written the key under its old name. Decided 2 Dec 2026:
        /// docs/decisions/0163-what-no-release-has-carried-changes-without-compatibility.md.
        /// </remarks>
        private JsonStringValue? SchemaFile(JsonObjectValue body, string entryPath, string what)
        {
            JsonStringValue? named = null;
            foreach (var member in body.Members)
            {
                var memberPath = Child(entryPath, member);
                if (member.Name == "jsonSchema")
                    named = NonEmpty(member.Value, memberPath) is not null ? (JsonStringValue)member.Value : null;
                else if (member.Name == "json")
                    Problems.Add(ConfigCodes.UnknownSetting.At(new JsonLocation(file, memberPath, member.Line, member.Column), "\"json\" is now \"jsonSchema\", the word the SQL's haruspex.jsonSchema uses: rename the key."));
                else
                    Unknown(member, memberPath, "jsonSchema");
            }

            if (!body.Members.Any(m => m.Name is "jsonSchema" or "json"))
                Report(ConfigCodes.NeedsAnother, body, entryPath, $"needs \"jsonSchema\": the path of the JSON Schema of what the {what}, relative to this file.");
            return named;
        }

        /// <summary>One column's declaration, its schema read and translated; null when it has a problem (reported).</summary>
        /// <remarks>A problem with the reference is reported at it; the declaration is at its key, <paramref name="at"/>.</remarks>
        private ColumnDeclaration? Column(string key, ObjectName table, string column, JsonStringValue json, string jsonPath, JsonLocation at) =>
            ColumnSchema.Declare(SchemaFiles, directory, key, table, column, json.Value, At(json, jsonPath), Problems) is { } declared
                ? declared with { At = at }
                : null;

        /// <summary>
        /// <c>endpoints</c>: each <c>{ "url", "method", "response" }</c>, the response the schema file <c>response</c> describes
        /// (<c>"file#pointer"</c>, relative to this file) for the endpoint the method and URL name; each method and URL once. The
        /// method is one SQL Server sends whose reply may have a body (<see cref="IrEndpointDeclaration.Methods"/>). Whether the URL
        /// is a template the inference reads is checked where the inference is.
        /// </summary>
        private List<EndpointDeclaration> Endpoints(JsonValue value, string path)
        {
            var endpoints = new List<EndpointDeclaration>();
            var declared = new HashSet<(string Method, string Url)>();
            if (value is not JsonArrayValue array)
            {
                Report(ConfigCodes.WrongKind, value, path, "must be an array of endpoints, each { \"url\", \"method\", \"response\" }.");
                return endpoints;
            }

            for (var i = 0; i < array.Items.Count; i++)
            {
                var itemPath = Index(path, i);
                if (Object(array.Items[i], itemPath) is not { } entry)
                    continue;
                string? url = null, method = null;
                JsonStringValue? response = null;
                JsonLocation? urlAt = null;
                foreach (var member in entry.Members)
                {
                    var memberPath = Child(itemPath, member);
                    switch (member.Name)
                    {
                        case "url":
                            url = NonEmpty(member.Value, memberPath);
                            urlAt = new JsonLocation(file, memberPath, member.Value.Line, member.Value.Column);
                            break;
                        case "method":
                            method = Choice(member.Value, memberPath, [.. IrEndpointDeclaration.Methods]);
                            break;
                        case "response":
                            response = NonEmpty(member.Value, memberPath) is not null ? (JsonStringValue)member.Value : null;
                            break;
                        default:
                            Unknown(member, memberPath, "url, method, response");
                            break;
                    }
                }

                var at = new JsonLocation(file, itemPath, array.Items[i].Line, array.Items[i].Column);
                var missing = new[] { ("url", url is null), ("method", method is null), ("response", response is null) }
                    .Where(m => m.Item2 && !entry.Members.Any(e => e.Name == m.Item1)).Select(m => $"\"{m.Item1}\"").ToList();
                if (missing.Count > 0)
                {
                    Problems.Add(ConfigCodes.NeedsAnother.At(at, $"an endpoint needs {string.Join(" and ", missing)}: its URL, its method, and the JSON Schema of its response, relative to this file."));
                    continue;
                }

                if (url is null || method is null || response is null || urlAt is null)
                    continue;
                if (!declared.Add((method, url)))
                {
                    Problems.Add(ConfigCodes.KeyTwice.At(at, $"declares {method} {url} again: an endpoint is declared once."));
                    continue;
                }

                var key = $"{method} {url}";
                if (ColumnSchema.Read(SchemaFiles, directory, key, response.Value, At(response, Child(itemPath, "response")), Problems, DeclaredJson.Response) is var (content, types, schema, pointer, files, unread))
                    endpoints.Add(new EndpointDeclaration(content, types, new IrEndpointDeclaration(method, url, schema, pointer, files), at, urlAt) { Unknown = unread });
            }

            return endpoints;
        }

        /// <summary>
        /// <c>services</c>: each <c>{ "url", "openapi", "unlisted" }</c>, a service the SQL calls at <c>url</c> (its gateway's prefix
        /// included) and the OpenAPI document of its operations, a file relative to this file or a URL, which is fetched. Each URL
        /// once. Read into the endpoints its operations declare (<see cref="OpenApiService"/>).
        /// </summary>
        private List<EndpointDeclaration> Services(JsonValue value, string path)
        {
            var endpoints = new List<EndpointDeclaration>();
            var urls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (value is not JsonArrayValue array)
            {
                Report(ConfigCodes.WrongKind, value, path, "must be an array of services, each { \"url\", \"openapi\" }.");
                return endpoints;
            }

            for (var i = 0; i < array.Items.Count; i++)
            {
                var itemPath = Index(path, i);
                if (Object(array.Items[i], itemPath) is not { } entry)
                    continue;
                string? url = null, document = null;
                JsonLocation? urlAt = null, documentAt = null;
                (string File, string Pointer, JsonLocation At)? unlisted = null;
                foreach (var member in entry.Members)
                {
                    var memberPath = Child(itemPath, member);
                    switch (member.Name)
                    {
                        case "url":
                            url = NonEmpty(member.Value, memberPath);
                            urlAt = At(member.Value, memberPath);
                            if (url is not null && ServiceUrlProblem(url) is { } problem)
                            {
                                Problems.Add(ConfigCodes.BadPattern.At(urlAt, problem));
                                url = null;
                            }

                            break;
                        case "openapi":
                            document = FilePath(member.Value, memberPath);
                            documentAt = At(member.Value, memberPath);
                            break;
                        case "unlisted":
                            if (FilePath(member.Value, memberPath) is not { } reference)
                                break;
                            var hash = reference.IndexOf('#', StringComparison.Ordinal);
                            var schemaPath = hash < 0 ? reference : reference[..hash];
                            if (DeclaredSchema.IsRemote(schemaPath))
                            {
                                Problems.Add(ConfigCodes.ForeignReference.At(At(member.Value, memberPath), DeclaredSchema.Remote(schemaPath)));
                                break;
                            }

                            unlisted = (Path.GetFullPath(Path.Combine(directory, schemaPath)), hash < 0 ? "" : reference[(hash + 1)..], At(member.Value, memberPath));
                            break;
                        default:
                            Unknown(member, memberPath, "url, openapi, unlisted");
                            break;
                    }
                }

                var at = new JsonLocation(file, itemPath, array.Items[i].Line, array.Items[i].Column);
                var missing = new[] { ("url", url is null), ("openapi", document is null) }
                    .Where(m => m.Item2 && !entry.Members.Any(e => e.Name == m.Item1)).Select(m => $"\"{m.Item1}\"").ToList();
                if (missing.Count > 0)
                {
                    Problems.Add(ConfigCodes.NeedsAnother.At(at, $"a service needs {string.Join(" and ", missing)}: the URL the SQL calls it at, and its OpenAPI document, a file relative to this file or a URL."));
                    continue;
                }

                if (url is null || document is null || urlAt is null || documentAt is null)
                    continue;
                url = url.TrimEnd('/');
                if (!urls.Add(url))
                {
                    Problems.Add(ConfigCodes.KeyTwice.At(at, $"declares the service at {url} again: a service is declared once."));
                    continue;
                }

                if (!documents)
                    continue;
                var key = OpenApiDocuments.IsUrl(document) ? new Uri(document).AbsoluteUri : Path.GetFullPath(Path.Combine(directory, document));
                endpoints.AddRange(new OpenApiService(Documents, SchemaFiles, Problems).Read(url, key, unlisted, at, documentAt, urlAt));
            }

            return endpoints;
        }

        /// <summary>Why a service's URL can't be the start of the URLs the SQL calls; null when it can.</summary>
        private static string? ServiceUrlProblem(string url) =>
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Host.Length == 0
                ? $"'{url}' is not an https URL with its host: SQL Server calls only https endpoints (31610)."
                : url.IndexOfAny(['{', '}', '?', '#']) >= 0
                    ? $"'{url}' has a {{name}}, a query or a fragment: a service's URL is the start of every URL it is called at, and its document's paths follow it."
                    : null;

        /// <summary>A method and URL with each <c>{name}</c> written <c>{}</c>, and its scheme and host in upper case: the same endpoint whatever its names.</summary>
        private static string Template(string method, string address)
        {
            var host = address.IndexOf('/', address.IndexOf("://", StringComparison.Ordinal) is var s and >= 0 ? s + 3 : 0);
            var text = host < 0 ? address.ToUpperInvariant() : address[..host].ToUpperInvariant() + address[host..];
            return method + " " + Regex.Replace(text, @"\{[^{}]*\}", "{}");
        }

        /// <summary>For a path that names a result set as <c>haruspex explain</c> does, <c>#2</c>, how the config file names it.</summary>
        private static string SetHint(string path) =>
            Regex.Match(path, "^#([1-9][0-9]{0,8})(?![0-9])") is { Success: true } set
                ? $" The config file names a result set by its place from 0, so write results[{int.Parse(set.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture) - 1}]."
                : "";

        private PathOverride? PathOverride(JsonMember entry, string path)
        {
            var at = new JsonLocation(file, path, entry.Line, entry.Column);
            if (!IrPath.TryParse(entry.Name, out _, out var problem))
                Problems.Add(ConfigCodes.BadPath.At(at, problem + SetHint(entry.Name)));
            if (Object(entry.Value, path) is not { } body)
                return null;

            var result = new PathOverride(entry.Name, at);
            var errors = Problems.Count;
            string? importedName = null;
            string? importedFrom = null;
            foreach (var member in body.Members)
            {
                var memberPath = Child(path, member);
                switch (member.Name)
                {
                    case "name":
                        result = result with { Name = Identifier(member.Value, memberPath) };
                        break;
                    case "nullable":
                        if (member.Value is JsonOtherValue { Kind: JsonTokenType.False })
                            result = result with { NotNull = true };
                        else if (member.Value is JsonOtherValue { Kind: JsonTokenType.True })
                            Report(ConfigCodes.NullableTrue, member.Value, memberPath, "can only be false. A value is nullable unless the database proves otherwise, so there is nothing to declare.");
                        else
                            Report(ConfigCodes.WrongKind, member.Value, memberPath, "must be false.");
                        break;
                    case "why":
                        result = result with { Why = NonEmpty(member.Value, memberPath) };
                        break;
                    case "type":
                        if (String(member.Value, memberPath) is { } type)
                        {
                            if (Regex.IsMatch(type, @"^[A-Za-z_$][A-Za-z0-9_$]*(\[\])*$", RegexOptions.CultureInvariant)
                                && !reserved.Contains(type.TrimEnd('[', ']')))
                            {
                                importedName = type;
                            }
                            else
                            {
                                Report(ConfigCodes.BadName, member.Value, memberPath, "must be the name of an exported schema, with [] for each level of array, such as \"TagSchema[]\".");
                            }
                        }

                        break;
                    case "import":
                        importedFrom = FilePath(member.Value, memberPath);
                        break;
                    case "values":
                        if (Choice(member.Value, memberPath, "exact") is not null)
                            result = result with { ExactValues = true };
                        break;
                    default:
                        Unknown(member, memberPath, "name, nullable, why, type, import, values");
                        break;
                }
            }

            if (importedName is not null && importedFrom is not null)
                result = result with { Imported = new ImportedType(importedName, importedFrom) };

            var has = body.Members.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
            if (!has.Overlaps(["name", "nullable", "type", "values"]) && has.IsSubsetOf(["why", "import"]))
                Report(ConfigCodes.EmptyOverride, body, path, "says nothing to override: give \"name\", \"nullable\", \"type\" or \"values\".");
            if (has.Contains("nullable") && !has.Contains("why"))
                Report(ConfigCodes.ClaimWithoutWhy, body, path, "\"nullable\": false needs \"why\": the database doesn't prove it, so say what does.");
            if (has.Contains("values") && !has.Contains("why"))
                Report(ConfigCodes.ClaimWithoutWhy, body, path, "\"values\": \"exact\" needs \"why\": the database compares the values under its collation, so say why they are exact.");
            if (has.Contains("type") && !has.Contains("import"))
                Report(ConfigCodes.NeedsAnother, body, path, "\"type\" needs \"import\": the module that exports the schema.");
            if (has.Contains("import") && !has.Contains("type"))
                Report(ConfigCodes.NeedsAnother, body, path, "\"import\" needs \"type\": the schema to import from it.");
            if (has.Contains("why") && !has.Overlaps(["nullable", "type", "values"]))
                Report(ConfigCodes.WhyWithoutClaim, body, path, "\"why\" explains a claim, but there is none here: give \"nullable\", \"type\" or \"values\".");
            return Problems.Count == errors ? result : null;
        }

        private static bool Wildcard(string pattern)
        {
            var inBrackets = false;
            for (var i = 0; i < pattern.Length; i++)
            {
                if (pattern[i] == '[' && !inBrackets)
                    inBrackets = true;
                else if (pattern[i] == ']' && inBrackets && (i + 1 >= pattern.Length || pattern[i + 1] != ']'))
                    inBrackets = false;
                else if (pattern[i] == ']' && inBrackets)
                    i++;
                else if (!inBrackets && pattern[i] is '*' or '?')
                    return true;
            }

            return false;
        }

        private string? Identifier(JsonValue value, string path)
        {
            if (String(value, path) is not { } name)
                return null;
            if (IrIdentifiers.IsIdentifier(name) && !reserved.Contains(name))
                return name;
            Report(ConfigCodes.BadName, value, path, $"'{name}' is not a valid name: an ASCII letter, _ or $, then letters, digits, _ or $, and not a reserved word.");
            return null;
        }

        private JsonObjectValue? Object(JsonValue value, string path)
        {
            if (value is JsonObjectValue obj)
                return obj;
            Report(ConfigCodes.WrongKind, value, path, "must be an object.");
            return null;
        }

        private string? String(JsonValue value, string path)
        {
            if (value is JsonStringValue text)
                return text.Value;
            Report(ConfigCodes.WrongKind, value, path, "must be a string.");
            return null;
        }

        private string? NonEmpty(JsonValue value, string path)
        {
            var text = String(value, path);
            if (text is { Length: 0 })
            {
                Report(ConfigCodes.WrongKind, value, path, "must not be empty.");
                return null;
            }

            return text;
        }

        /// <summary>A path the file gives, or null, reported, where it is empty or holds a NUL character (<see cref="SchemaFiles.MayName"/>).</summary>
        private string? FilePath(JsonValue value, string path)
        {
            if (NonEmpty(value, path) is not { } text)
                return null;
            if (SchemaFiles.MayName(text))
                return text;
            Report(ConfigCodes.WrongKind, value, path, "must not hold a NUL character, which no path can.");
            return null;
        }

        private string? Choice(JsonValue value, string path, params string[] choices)
        {
            var text = String(value, path);
            if (text is null || choices.Contains(text, StringComparer.Ordinal))
                return text;
            Report(ConfigCodes.WrongKind, value, path, $"must be {string.Join(" or ", choices.Select(c => $"\"{c}\""))}, not \"{text}\".");
            return null;
        }

        private void Unknown(JsonMember member, string path, string known) =>
            Problems.Add(ConfigCodes.UnknownSetting.At(new JsonLocation(file, path, member.Line, member.Column), $"unknown setting \"{member.Name}\". The settings here are {known}."));

        private void Report(DiagnosticCode code, JsonValue value, string path, string message) =>
            Problems.Add(code.At(At(value, path), message));

        private JsonLocation At(JsonValue value, string path) => new(file, path, value.Line, value.Column);

        private static string Child(string path, string key) => ConfigPath.Child(path, key);

        /// <summary>The path of a member's value, by its key as the file writes it, which a key renamed keeps (<see cref="JsonMember.Written"/>).</summary>
        private static string Child(string path, JsonMember member) => ConfigPath.Child(path, member.Written);

        private static string Index(string path, int index) => ConfigPath.Index(path, index);
    }
}
