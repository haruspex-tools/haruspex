using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;

namespace Haruspex.Config;

/// <summary>
/// A procedure's results declared in the SQL, by the extended property <c>haruspex.results</c> on the procedure, read from scripts
/// and packages alike (<see cref="DatabaseModel.ExtendedProperties"/>). It names a file, relative to the config file's folder with
/// a JSON Pointer after <c>#</c> allowed, holding what a <c>procedures</c> entry declares: <c>results</c> and its <c>why</c>
/// (<see cref="ConfigReader.ReadResults"/>). The declaration joins the config file's as a <see cref="DeclaredResultsOverride"/>, so
/// every rule of declared results holds of it alike, by the same code: compared with what is inferred, given to every caller as a
/// claim, never beside <c>paths</c>. Where both declare a procedure's results they must say the same; a disagreement is an error,
/// never a choice (docs/decisions/0152-a-procedure-s-results-may-be-declared-in-the-sql.md).
/// </summary>
public static class ResultsAnnotations
{
    /// <summary>The extended property's name, compared ignoring case, as the server compares it in a database that ignores case (observed).</summary>
    public const string PropertyName = "haruspex.results";

    /// <summary>
    /// The config file with the SQL's declarations of results added to its <c>procedures</c>, and the problems found, each an error
    /// that stops the run.
    /// </summary>
    /// <param name="config">The config file, whose <c>procedures</c> and folder (the file's path is relative to it) are used.</param>
    /// <param name="model">The project, with every extended property its source sets.</param>
    /// <param name="leftOut">
    /// Where the config file is applied to a baseline (<see cref="HaruspexConfig.AppliedToBaseline"/>), each of its declarations that
    /// the baseline's SQL declares otherwise: the SQL's stands, as the deployed database's own, and the config file's, which describes
    /// the release, is left out and added here rather than refused.
    /// </param>
    public static (HaruspexConfig Config, IReadOnlyList<Diagnostic> Diagnostics) Merge(HaruspexConfig config, DatabaseModel model, ICollection<BaselineLeftOut>? leftOut = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(model);
        var problems = new List<Diagnostic>();
        var found = new Dictionary<Procedure, List<ExtendedProperty>>(ReferenceEqualityComparer.Instance);
        foreach (var property in model.ExtendedProperties)
        {
            // A name that isn't a literal is no annotation that can be read; descriptions report it (HAR1024) if it is theirs.
            if (property.Name is not { } name || !name.Equals(PropertyName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (Target(property, model, problems) is not { } procedure)
                continue;
            if (!found.TryGetValue(procedure, out var adds))
                found[procedure] = adds = [];
            adds.Add(property);
        }

        if (found.Count == 0)
            return (config, problems);

        var files = new SchemaFiles(config.Directory, problems);
        var procedures = config.Procedures.ToList();
        foreach (var (procedure, adds) in found)
        {
            if (Reference(adds, procedure.Name, problems) is not var (property, reference))
                continue;

            // The config file's entry for the same procedure, found through the model, so that its spelling doesn't matter; its
            // spelling keys the declared types, so that the two declarations can be compared.
            var index = procedures.FindIndex(p => ReferenceEquals(model.FindProcedure(p.Procedure), procedure));
            var configured = index < 0 ? null : procedures[index];
            var key = configured?.Procedure.ToString() ?? procedure.Name.ToString();
            if (Read(files, config.Directory, key, reference, property.At, problems) is not { } declared)
                continue;

            var by = $"{procedure.Name}'s {PropertyName}, in {files.Relative(declared.At.File)}";
            switch (configured)
            {
                case null:
                    procedures.Add(new DeclaredResultsOverride(procedure.Name, key, null, declared, declared.At, null) { DeclaredAt = property.At, DeclaredBy = by });
                    break;
                case InferredResultsOverride { Paths.Count: > 0 } paths:
                    problems.Add(ConfigCodes.PathsWithResults.At(
                        paths.Paths[0].At,
                        $"\"paths\" can't be used with results declared in the SQL ({PropertyName} on {procedure.Name}, at {property.At}): the declared schema says it all, so put the detail there."));
                    break;
                case InferredResultsOverride named:
                    // The config file names the procedure or its sets, and the SQL declares what it returns.
                    procedures[index] = new DeclaredResultsOverride(named.Procedure, named.Key, named.Name, declared, named.At, named.NameAt)
                    {
                        Sets = named.Sets,
                        SetsAt = named.SetsAt,
                        DeclaredAt = property.At,
                        DeclaredBy = by,
                    };
                    break;
                case DeclaredResultsOverride both when !Same(both.Results, declared) && config.AppliedToBaseline:
                    procedures[index] = new DeclaredResultsOverride(both.Procedure, both.Key, both.Name, declared, both.At, both.NameAt)
                    {
                        Sets = both.Sets,
                        SetsAt = both.SetsAt,
                        DeclaredAt = property.At,
                        DeclaredBy = by,
                    };
                    leftOut?.Add(new BaselineLeftOut(BaselineDeclarations.Entry(both.Results.At, $"procedures[\"{both.Key}\"].results"), procedure.Name.ToString(),
                        Ir.IrOverrideSetting.Results, $"its SQL declares the results of {procedure.Name} differently, in {files.Relative(declared.At.File)}", Present: true));
                    break;
                case DeclaredResultsOverride both when !Same(both.Results, declared):
                    problems.Add(ConfigCodes.AnnotationDisagrees.At(
                        property.At,
                        $"The results of {procedure.Name} are declared here, in {files.Relative(declared.At.File)}, and differently in the config file, at {both.Results.At.Path}: declare them once, or make the two say the same, the same results and the same why."));
                    break;
                case DeclaredResultsOverride:
                    // The same declaration twice: the config file's stands, and says what the SQL says.
                    break;
            }
        }

        return (config with { Procedures = [.. procedures] }, problems);
    }

    /// <summary>
    /// Whether two declarations say the same: the same result sets and types once translated, and the same reason. They are compared
    /// exactly, not as far as <see cref="ResultsComparison"/> compares a declaration with inference, since each would be a claim the
    /// IR records and the generated code checks: a value set or a length one gives and the other doesn't is a difference.
    /// </summary>
    private static bool Same(ResultsDeclaration a, ResultsDeclaration b) =>
        a.Results.Equals(b.Results) && a.IrTypes.Equals(b.IrTypes) && string.Equals(a.Why, b.Why, StringComparison.Ordinal);

    /// <summary>The one annotation of a procedure, and the file it names; null when there is more than one or it names none, with the problem reported.</summary>
    private static (ExtendedProperty Property, string Reference)? Reference(List<ExtendedProperty> adds, ObjectName procedure, List<Diagnostic> problems)
    {
        var property = adds[0];
        if (adds.Count > 1)
        {
            // The server refuses a second add (15233), and two names that differ only in case may be one.
            problems.Add(ConfigCodes.AnnotationNotRead.At(adds[1].At, $"The results of {procedure} are declared more than once, so which stands isn't known."));
            return null;
        }

        if (property.Value is not { Length: > 0 } reference || string.IsNullOrWhiteSpace(reference))
        {
            problems.Add(ConfigCodes.AnnotationNotRead.At(property.At, $"The results of {procedure} are declared by no text: give the path of the file that declares them, relative to the config file's folder."));
            return null;
        }

        return (property, reference);
    }

    /// <summary>
    /// The declaration the file <paramref name="reference"/> names holds; null when it has a problem, reported at <paramref name="at"/>
    /// when it is with the reference and in the file when it is inside it.
    /// </summary>
    private static ResultsDeclaration? Read(SchemaFiles files, string directory, string procedure, string reference, DiagnosticLocation at, List<Diagnostic> problems)
    {
        var hash = reference.IndexOf('#', StringComparison.Ordinal);
        var filePath = hash < 0 ? reference : reference[..hash];
        var pointer = hash < 0 ? "" : reference[(hash + 1)..];
        if (string.IsNullOrWhiteSpace(filePath))
        {
            problems.Add(ConfigCodes.AnnotationNotRead.At(at, $"The results of {procedure} are declared by \"{reference}\", which names no file: give the path of the file that declares them, relative to the config file's folder, before any #."));
            return null;
        }

        if (DeclaredSchema.IsRemote(filePath))
        {
            problems.Add(ConfigCodes.ForeignReference.At(at, DeclaredSchema.Remote(filePath)));
            return null;
        }

        if (SharePath.Is(filePath))
        {
            problems.Add(ConfigCodes.ForeignReference.At(at, DeclaredSchema.OnShare(filePath)));
            return null;
        }

        var full = Path.GetFullPath(Path.Combine(directory, filePath));
        if (files.Load(full, at, filePath) is not { } document)
            return null;
        if (JsonPointer.Resolve(document.Root, "", pointer) is not var (root, rootPath))
        {
            problems.Add(ConfigCodes.MissingReference.At(at, $"points at \"{pointer}\" in {filePath}, which names nothing: a pointer is a JSON Pointer, such as #/apply_changes."));
            return null;
        }

        var (declared, found) = ConfigReader.ReadResults(full, root, rootPath, procedure);
        problems.AddRange(found);
        return found.Any(p => p.IsError) ? null : declared;
    }

    /// <summary>The procedure an annotation is on; null when it isn't on one, or can't be read, with the problem reported.</summary>
    private static Procedure? Target(ExtendedProperty property, DatabaseModel model, List<Diagnostic> problems)
    {
        static bool Is(PropertyLevel level, string type) => level.Type.Equals(type, StringComparison.OrdinalIgnoreCase);
        var levels = property.Levels;
        var named = levels.Count == 0 ? "the database" : string.Join(".", levels.Select(l => l.Name));
        if (property.Unread is { } why)
        {
            problems.Add(ConfigCodes.AnnotationNotRead.At(property.At, $"The results declared on {named} are passed over: {Lower(why)}"));
            return null;
        }

        if (property.Action != PropertyAction.Add)
        {
            var verb = property.Action == PropertyAction.Update ? "updated" : "dropped";
            problems.Add(ConfigCodes.AnnotationNotRead.At(property.At, $"The results declared on {named} are {verb} here, and what stands depends on the order the scripts run: declare them once, with sp_addextendedproperty."));
            return null;
        }

        if (levels is not [var schema, var owner] || !Is(schema, "SCHEMA") || !Is(owner, "PROCEDURE"))
        {
            problems.Add(ConfigCodes.AnnotationNotRead.At(property.At, $"The results declared on {named} aren't read: {PropertyName} declares a procedure's results, so it goes on the procedure itself, and on nothing else."));
            return null;
        }

        var name = new ObjectName(schema.Name, owner.Name);
        if (model.FindProcedure(name) is { Numbered: true } numbered)
        {
            // The server takes the property on a numbered group (observed), where it says nothing of which number's results it
            // declares, though haruspex reads only number 1.
            problems.Add(ConfigCodes.AnnotationNotRead.At(property.At, $"The results declared on {named} aren't read: {numbered.Name} is a numbered procedure, and a property on its name is on the whole group, so it can't say which number's results it declares. Give the procedure a name of its own."));
            return null;
        }

        if (model.FindProcedure(name) is { } procedure)
            return procedure;

        // SQL Server takes no extended property on a numbered procedure (15135, observed), and haruspex reads only number 1 (HAR1025).
        problems.Add(ConfigCodes.AnnotationNotRead.At(property.At, $"The results declared on {named} are passed over: the source doesn't define {name}."));
        return null;
    }

    private static string Lower(string sentence) => sentence.Length == 0 ? sentence : char.ToLowerInvariant(sentence[0]) + sentence[1..];
}
