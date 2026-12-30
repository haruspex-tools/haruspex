using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Emit.TypeScript.Planning;

/// <summary>
/// The first stage: decides what the module declares and in what order, and refuses a document it can't write before
/// anything is built. It reads the IR and its type graph, and knows the names TypeScript binds, but no syntax.
/// </summary>
internal static class TypeScriptPlanner
{
    /// <summary>The plan for <paramref name="document"/>.</summary>
    /// <typeparam name="TOptions">The emitter's settings.</typeparam>
    /// <param name="document">The document emitted.</param>
    /// <param name="options">The emitter's settings, which the plan carries to the later stages.</param>
    /// <param name="library">The name the module imports its validator under (<c>z</c>), which no imported name may take.</param>
    /// <param name="namespaceImport">
    /// Whether the validator is imported as a namespace, <c>import * as v</c>, which no declared type may then take either: a
    /// local namespace and an exported type of one name can't merge (TS2395).
    /// </param>
    /// <param name="recursiveBinding">
    /// The name of what the module binds for each recursive type besides the type and its schema, from the type's name; null when it binds nothing.
    /// No imported name may take it.
    /// </param>
    /// <returns>
    /// The plan; or, when a name is not an identifier, an import clashes or a type is read both as rows and as JSON, every
    /// such refusal.
    /// </returns>
    public static Outcome<TypeScriptPlan<TOptions>> Plan<TOptions>(IrDocument document, TOptions options, string library, bool namespaceImport = false, Func<string, string>? recursiveBinding = null)
        where TOptions : class
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(library);
        var refusals = new List<Diagnostic>();
        var graph = IrTypeGraph.Of(document);
        var imports = Imports(document, library, recursiveBinding is null ? [] : document.Types.Keys.Where(graph.IsRecursive).Select(recursiveBinding), refusals);
        var entries = Entries(document, graph, refusals);
        ParameterNames(document, refusals);
        if (namespaceImport)
            RequireOtherThan(document, library, refusals);
        return Outcome.Of(new TypeScriptPlan<TOptions>(document, graph, options, imports, entries), refusals);
    }

    /// <summary>
    /// Every procedure by id, each after the named types its results reach that no earlier procedure reached, those in the
    /// graph's order, so that a schema is declared before the schemas that use it. A cycle has no such order; its references
    /// back are deferred (a getter, or a lazy schema), so they may name a schema declared later.
    /// </summary>
    private static EquatableArray<TypeScriptPlanEntry> Entries(IrDocument document, IrTypeGraph graph, List<Diagnostic> refusals)
    {
        var variants = new IrVariants(document.Types, graph);
        var position = graph.DependenciesFirst.Select((name, i) => (name, i)).ToDictionary(x => x.name, x => x.i, StringComparer.Ordinal);
        var declared = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<TypeScriptPlanEntry>();
        foreach (var obj in document.Objects.OrderBy(o => o.Id, StringComparer.Ordinal))
        {
            RequireIdentifier(obj.Name, refusals);
            foreach (var set in obj.SetNames?.Where(TypeScriptNames.IsUnusableKey) ?? [])
                refusals.Add(TypeScriptCodes.SetNameUnusable.At(null, $"A result set of {obj.Id} is named {set}, which as a key of an object sets its prototype rather than adding a key; rename the set."));
            foreach (var parameter in obj.Parameters.Where(p => TypeScriptNames.IsUnusableKey(TypeScriptModuleNames.Key(p))))
                refusals.Add(TypeScriptCodes.KeyUnusable.At(ProcedurePlace.Of(obj), $"{obj.Id} has a parameter named {parameter.Name}, which as a key of its parameters' object the schema never checks and an object literal can't hold; rename the parameter."));
            foreach (var parameter in obj.Parameters.Where(p => MayBeAbsent(p) && TypeScriptNames.IsInheritedMember(TypeScriptModuleNames.Key(p)) && !TypeScriptNames.IsUnusableKey(TypeScriptModuleNames.Key(p))))
                refusals.Add(TypeScriptCodes.LeftOutKeyInherited.At(ProcedurePlace.Of(obj), $"{obj.Id} has a parameter named {parameter.Name}, which may be left out, and every object inherits a member of that name, so a call that leaves it out is checked as if it gave that member; rename the parameter."));
            // A table type's row is sent, and is only scalars (the reader holds a document to both), so it is declared as it is,
            // once, before the first procedure that takes it.
            foreach (var row in obj.Parameters.SelectMany(p => IrTypeTree.References(p.Type)).Where(n => !declared.Contains(n)).Distinct())
            {
                RequireIdentifier(row, refusals);
                RequireUsableKeys(row, document.Types[row], $"which {obj.Id} takes", ProcedurePlace.Of(obj), refusals);
                entries.Add(new TypeScriptPlanEntry.TableRow(row, document.Types[row]));
                declared.Add(row);
            }

            // What a parameter is declared or inferred to hold as JSON is checked before it is sent, as JSON, so its types are
            // declared too.
            var returned = graph.ReachableFrom(obj.Results?.Select(r => r.Type) ?? []);
            var reached = returned.Concat(graph.ReachableFrom(obj.Parameters.Select(p => p.JsonContent).OfType<IrType>()))
                .Distinct(StringComparer.Ordinal)
                .Where(name => !declared.Contains(name))
                .OrderBy(name => position[name])
                .ToList();
            foreach (var name in reached)
            {
                RequireIdentifier(name, refusals);
                RequireUsableKeys(name, document.Types[name], $"which {obj.Id} {(returned.Contains(name) ? "returns" : "takes")}", KeyPlace(document, graph, obj, name, returned.Contains(name)), refusals);

                // Scalars map differently by encoding (a date is a string in JSON, a Date in a row), so a type shared between
                // encodings would need two schemas. haruspex's front end never shares one so, but an IR is a file anything can
                // write, so it is refused, as a name that isn't an identifier is.
                if (graph.EncodingsOf(name) is not { Count: 1 } encodings)
                {
                    refusals.Add(TypeScriptCodes.TwoEncodings.At(null, $"The type {name} is read both as rows and as JSON, so one schema can't check it."));
                    declared.Add(name);
                    continue;
                }

                if (encodings.Single() == IrEncoding.Rowset)
                    RequireDriverColumns(name, document.Types[name], obj, KeyPlace(document, graph, obj, name, returned: true), refusals);
                else
                    RequireKeysAbsentAsWritten(name, document.Types[name], $"which {obj.Id} {(returned.Contains(name) ? "returns" : "takes")}", refusals);
                entries.Add(new TypeScriptPlanEntry.NamedType(name, document.Types[name], encodings.Single()));
                declared.Add(name);
            }

            RequireKeysOfEveryVariant(obj, returned, reached, document, graph, variants, refusals);
            entries.Add(new TypeScriptPlanEntry.Procedure(obj));
        }

        return [.. entries];
    }

    /// <summary>
    /// A procedure with parameters declares their schema under its name and <c>Params</c> (<see cref="TypeScriptModuleNames.ParametersOf"/>),
    /// and one with <c>OUTPUT</c> parameters what they hold under its name and <c>Output</c> (<see cref="TypeScriptModuleNames.OutputOf"/>),
    /// names the config's naming never sees: so a procedure or type that already has one is refused, as a clash the config would
    /// have refused, naming both.
    /// </summary>
    private static void ParameterNames(IrDocument document, List<Diagnostic> refusals)
    {
        var taken = document.Objects.Select(o => o.Name).Concat(document.Types.Keys).ToHashSet(StringComparer.Ordinal);
        foreach (var obj in document.Objects.OrderBy(o => o.Id, StringComparer.Ordinal))
        {
            foreach (var (name, what) in ParameterDeclarations(obj))
            {
                if (taken.Contains(name))
                    refusals.Add(TypeScriptCodes.ParametersNameTaken.At(null, $"The {what} of {obj.Id} are declared as {name}, which is also the name of another procedure or type; rename one of them in the config file."));
            }
        }
    }

    /// <summary>The names <paramref name="obj"/>'s parameters' declarations take, with what each holds.</summary>
    private static IEnumerable<(string Name, string What)> ParameterDeclarations(IrObject obj)
    {
        if (obj.Parameters.Count > 0)
            yield return (TypeScriptModuleNames.ParametersOf(obj.Name), "parameters");
        if (obj.Parameters.Any(p => p.IsOutput))
            yield return (TypeScriptModuleNames.OutputOf(obj.Name), "OUTPUT parameters' values");
    }

    /// <summary>
    /// One import per module the config file pointed a value at (<see cref="IrImport"/>), modules and names sorted so the
    /// output is stable. An imported name must be an identifier, come from one module only, and not be one this module
    /// defines, or two declarations would clash.
    /// </summary>
    private static EquatableArray<TypeScriptImport> Imports(IrDocument document, string library, IEnumerable<string> bound, List<Diagnostic> refusals)
    {
        var imports = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var modules = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var import in Nodes(document).OfType<IrImport>())
        {
            if (!IrIdentifiers.IsIdentifier(import.Name) || TypeScriptNames.IsReserved(import.Name))
            {
                refusals.Add(TypeScriptCodes.BadImportName.At(null, $"The imported name '{import.Name}' is not a valid TypeScript identifier."));
                continue;
            }

            if (modules.TryGetValue(import.Name, out var other) && other != import.From)
            {
                refusals.Add(TypeScriptCodes.ImportedTwice.At(null, $"'{import.Name}' is imported from both '{other}' and '{import.From}'."));
                continue;
            }

            modules[import.Name] = import.From;
            if (!imports.TryGetValue(import.From, out var names))
                imports[import.From] = names = new SortedSet<string>(StringComparer.Ordinal);
            names.Add(import.Name);
        }

        var defined = document.Objects.Select(o => o.Name).Concat(document.Objects.SelectMany(o => ParameterDeclarations(o).Select(d => d.Name))).Concat(document.Types.Keys)
            .SelectMany(n => new[] { n, TypeScriptModuleNames.SchemaOf(n) }).Append(library).Append(TypeScriptModuleNames.JsonTextHelperName).Append(TypeScriptModuleNames.MultipleOfHelperName).Append(TypeScriptModuleNames.JsonTypeHelperName).Append(TypeScriptModuleNames.JsonTypeRefusalHelperName).Append(TypeScriptModuleNames.EscapedJsonHelperName).Append(TypeScriptModuleNames.SentJsonHelperName)
            .Append(TypeScriptModuleNames.NoArrayHelperName).Append(TypeScriptModuleNames.PlainObjectHelperName).Append(TypeScriptModuleNames.PlainRecordHelperName)
            .Append(TypeScriptModuleNames.OpenObjectHelperName).Append(TypeScriptModuleNames.OwnKeyHelperName).Concat(TypeScriptModuleNames.CanonicalNames).Concat(bound).ToHashSet(StringComparer.Ordinal);
        foreach (var name in modules.Keys.Where(defined.Contains).Order(StringComparer.Ordinal))
            refusals.Add(TypeScriptCodes.ImportClashes.At(null, $"The imported name '{name}' is also a name this module defines or uses."));

        return [.. imports.Select(i => new TypeScriptImport(ModuleSpecifier(i.Key), [.. i.Value]))];
    }

    /// <summary>
    /// An IR module (<see cref="IrImport.From"/>) as an ES module specifier, in a module written beside the IR file, as the
    /// CLI writes <c>haruspex.zod.ts</c> beside <c>haruspex.ir.json</c>. The IR's path, relative to the IR file's folder and
    /// starting <c>./</c> or <c>../</c>, is already a relative specifier from that folder, and its other modules are bare
    /// specifiers that the application's module resolution looks up, so each is written as it is. A module written to
    /// another folder would re-base the path here.
    /// </summary>
    private static string ModuleSpecifier(string from) => from;

    /// <summary>
    /// Every type node of the type table's fields and of the results, nested ones included; a table type's row's fields are left
    /// out, since a row is what a caller sends, which holds no import, as a parameter doesn't.
    /// </summary>
    private static IEnumerable<IrType> Nodes(IrDocument document) =>
        document.Types.Values.Where(t => t.Identity is not { Owner: IrTypeOwner.TableType }).SelectMany(t => t.Fields.Select(f => f.Type))
            .Concat(document.Objects.SelectMany(o => o.Results ?? []).Select(r => r.Type))
            .SelectMany(IrTypeTree.Within);

    /// <summary>
    /// A type's keys become keys of an object literal. A key a schema can't check (<see cref="TypeScriptNames.IsUnusableKey"/>) is
    /// refused at the type's first declaration, naming the procedure that reaches it there, since SQL gives it (an alias, a
    /// <c>json_object</c> key, a declared result) and only SQL can rename it.
    /// </summary>
    /// <param name="name">The type's name.</param>
    /// <param name="type">The type.</param>
    /// <param name="reachedBy">What reaches it, as the message says it.</param>
    /// <param name="at">Where the key was made (<see cref="KeyPlace"/>).</param>
    /// <param name="refusals">What is refused.</param>
    private static void RequireUsableKeys(string name, IrObjectType type, string reachedBy, DiagnosticLocation? at, List<Diagnostic> refusals)
    {
        if (type.Fields.FirstOrDefault(f => f.Name is { } key && TypeScriptNames.IsUnusableKey(key)) is { } field)
            refusals.Add(TypeScriptCodes.KeyUnusable.At(at, $"The type {name}, {reachedBy}, has a key named {field.Name}, which the schema never checks and an object literal can't hold; {TypeScriptCodes.NameOtherwise}"));
    }

    /// <summary>
    /// Where the keys of a type that <paramref name="obj"/> returns or takes were made: at the procedure, whose SQL names them, or null for a key that
    /// a schema file the config file names may have made, which a run reports at the config file.
    /// </summary>
    /// <remarks>
    /// The IR records which procedures rest on a declaration, not which keys. Declared results name any key of a result. Declared JSON of a column, an
    /// endpoint, a parameter or a function names keys inside a value, never a row's columns, which the SQL names. So a key of an object made in the
    /// SQL is taken for a declared one where the same procedure returns declared JSON too. The IR keeps no place for a parameter or a column, so the
    /// procedure's is the nearest.
    /// </remarks>
    private static SourceLocation? KeyPlace(IrDocument document, IrTypeGraph graph, IrObject obj, string name, bool returned)
    {
        var settings = document.Overrides.Where(o => o.Object == obj.Id).Select(o => o.Setting).ToHashSet();
        var declared = returned
            ? settings.Contains(IrOverrideSetting.Results)
                || (!(obj.Results ?? []).Any(r => r.Encoding == IrEncoding.Rowset && r.Type is IrArray { Items: IrRef row } && row.Name == name)
                    && settings.Overlaps([IrOverrideSetting.ColumnJson, IrOverrideSetting.EndpointJson, IrOverrideSetting.ParameterJson, IrOverrideSetting.FunctionJson]))
            : obj.Parameters.Any(p => p.Content is { } content && graph.ReachableFrom([content]).Contains(name));
        return declared ? null : ProcedurePlace.Of(obj);
    }

    /// <summary>
    /// Whether a parameter's key may be absent from the parameters' object: one with a default, an <c>OUTPUT</c> one and a
    /// table-valued one are optional keys of its schema.
    /// </summary>
    /// <remarks>
    /// An absent key named as a member of <c>Object.prototype</c> reads that member, and Zod and Valibot each check it as the value
    /// given, so leaving the parameter out is refused ("expected number, received function"), even from a copy with no prototype,
    /// since what either returns has one again. The function's guards read the key the same way. A parameter that must be given is
    /// an own key of every object the schema accepts, so its name is ordinary
    /// (docs/decisions/0092-a-key-named-proto-is-refused-by-the-typescript-emitters.md).
    /// </remarks>
    private static bool MayBeAbsent(IrParameter parameter) => parameter.MayBeLeftOut || parameter.IsOutput || parameter.TableType is not null;

    /// <summary>
    /// A row's schema checks the row the mssql driver builds, which reads each column's name on the row before writing it, to
    /// find a column repeated: a name every object inherits is found there already, so the driver hands over the inherited
    /// member and the value as an array (observed: A_column_named_as_a_member_every_object_inherits_comes_back_as_an_array), and
    /// no schema of the column's value holds. Such a column is refused; <c>__proto__</c> is refused already
    /// (<see cref="RequireUsableKeys"/>). Decision 0092.
    /// </summary>
    private static void RequireDriverColumns(string name, IrObjectType type, IrObject obj, DiagnosticLocation? at, List<Diagnostic> refusals)
    {
        if (type.Fields.FirstOrDefault(f => f.Name is { } key && TypeScriptNames.IsInheritedMember(key) && !TypeScriptNames.IsUnusableKey(key)) is { } field)
            refusals.Add(TypeScriptCodes.ColumnUnusable.At(at, $"The type {name}, which {obj.Id} returns as rows, has a column named {field.Name}, which the mssql driver hands over as an array of the member every object inherits and the value; {TypeScriptCodes.NameOtherwise}"));
    }

    /// <summary>
    /// A key of JSON that may be absent, for the reason <see cref="MayBeAbsent"/> gives of a parameter: an object without a
    /// <c>constructor</c> key still reads the one it inherits, a function, and each library checks that as the key's value (observed:
    /// <c>ValibotObservationTests</c>, <c>ZodObservationTests</c>). A key always written is an own key, and ordinary. Decision 0092.
    /// </summary>
    private static void RequireKeysAbsentAsWritten(string name, IrObjectType type, string reachedBy, List<Diagnostic> refusals)
    {
        if (type.Fields.FirstOrDefault(f => f.Name is { } key && IsAbsentAsInherited(key) && (f.Presence == IrPresence.Optional || (f.Presence == IrPresence.OmittedWhenNull && f.Nullable))) is { } field)
            refusals.Add(TypeScriptCodes.AbsentKeyInherited.At(null, $"The type {name}, {reachedBy}, has a key named {field.Name}, which may be absent, and every object inherits a member of that name, so a value without the key is checked as if it held that member; name it otherwise in the SQL, or have it always written."));
    }

    /// <summary>
    /// A key that one variant of a union has and another refuses (<see cref="IrVariants"/>), which the other's schema asks of a value without it;
    /// and a key one always has whose type takes the inherited member, a function, so that it would take another's value without the key.
    /// </summary>
    private static void RequireKeysOfEveryVariant(IrObject obj, IReadOnlyCollection<string> returned, IReadOnlyList<string> reached, IrDocument document, IrTypeGraph graph, IrVariants variants, List<Diagnostic> refusals)
    {
        List<IrType> results = [.. (obj.Results ?? []).Select(r => r.Type), .. reached.Where(returned.Contains).SelectMany(Fields)];
        List<IrType> parameters = [.. obj.Parameters.Select(p => p.JsonContent).OfType<IrType>(), .. reached.Where(n => !returned.Contains(n)).SelectMany(Fields)];
        foreach (var (types, verb) in new[] { (results, "returns"), (parameters, "takes") })
        {
            if (Refused(types) is { } key)
                Refuse(key, verb);
            else if (Taken(types) is { } taken)
                refusals.Add(TypeScriptCodes.AbsentKeyInherited.At(null, $"{obj.Id} {verb} one of several values, of which one has a key named {taken} that any value is accepted for, and every object inherits a member of that name, so another of them without the key could be taken for it, with that member added; name it otherwise in the SQL."));
        }

        IEnumerable<IrType> Fields(string name) => document.Types[name].Fields.Select(f => f.Type);
        string? Refused(IEnumerable<IrType> types) => types.SelectMany(t => Keys(variants.Of(t))).FirstOrDefault(IsAbsentAsInherited);

        // Asked of every object inside a union of two values that aren't scalars, whether or not a sibling may lack the key there.
        string? Taken(IEnumerable<IrType> types) => types.SelectMany(IrTypeTree.Within).OfType<IrUnion>()
            .Where(u => u.Variants.Count(v => v is not IrScalar) > 1)
            .SelectMany(u => graph.ReachableFrom([u]))
            .SelectMany(name => document.Types[name].Fields)
            .FirstOrDefault(f => f.Name is { } key && IsAbsentAsInherited(key) && TakesAFunction(f.Type))?.Name;
        static bool TakesAFunction(IrType type) => type is IrUnknownType or IrImport || (type is IrUnion union && union.Variants.Any(TakesAFunction));
        void Refuse(string key, string verb) =>
            refusals.Add(TypeScriptCodes.AbsentKeyInherited.At(null, $"{obj.Id} {verb} one of several objects, of which only some have a key named {key}, and every object inherits a member of that name, so a value without the key is checked as if it held that member; name it otherwise in the SQL."));
    }

    /// <summary>Every key <paramref name="refusal"/> refuses, at any depth.</summary>
    private static IEnumerable<string> Keys(IrVariantKeys? refusal) =>
        refusal is null ? [] : refusal.Keys.Concat(refusal.Children.SelectMany(Keys)).Concat(refusal.Fields.Where(f => !f.AsDeclared).SelectMany(f => Keys(f.Refusal)));

    /// <summary>Whether an object without a key of this name reads a member it inherits; <c>__proto__</c> is refused already (<see cref="RequireUsableKeys"/>).</summary>
    private static bool IsAbsentAsInherited(string key) => TypeScriptNames.IsInheritedMember(key) && !TypeScriptNames.IsUnusableKey(key);

    /// <summary>
    /// A procedure or type named as the namespace the module imports its validator under (<c>v</c>), whose exported type would
    /// clash with the import (TS2395); a naming rule that keeps case may give one.
    /// </summary>
    private static void RequireOtherThan(IrDocument document, string library, List<Diagnostic> refusals)
    {
        if (document.Objects.Select(o => o.Name).Concat(document.Types.Keys).Contains(library, StringComparer.Ordinal))
            refusals.Add(TypeScriptCodes.BadName.At(null, $"The IR name '{library}' is the name the module imports its validator under, which a type can't share; name it otherwise."));
    }

    /// <summary>
    /// Names become TypeScript identifiers. The front end only settles valid ones, but the IR is a file that anything can
    /// write, so a name that would not be an identifier is refused rather than emitted.
    /// </summary>
    private static void RequireIdentifier(string name, List<Diagnostic> refusals)
    {
        if (!IrIdentifiers.IsIdentifier(name) || TypeScriptNames.IsReserved(name))
            refusals.Add(TypeScriptCodes.BadName.At(null, $"The IR name '{name}' is not a valid TypeScript identifier."));
    }
}
