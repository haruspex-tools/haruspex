namespace Haruspex.Ir;

/// <summary>
/// What a team can do about a value that is unknown or may be null, by the reason and by the place: a change to the SQL, or an entry in
/// the config file that haruspex takes there. Every text that gives such advice (a generated comment, <c>haruspex explain</c>, a
/// warning, a failed check) gets it here, so that none asks for what the next run refuses.
/// Why: docs/decisions/0250-advice-is-given-for-the-place-as-well-as-the-reason.md.
/// </summary>
/// <remarks>
/// <para><b>The reason</b> decides the change to the SQL, in the words of its page under <c>docs/reasons/</c>, and whether a
/// declaration helps at all: none makes a refused call return, and a list can't say what differs by the path taken.</para>
/// <para><b>The place</b> decides the entry, by the rules the config file's <c>paths</c> are applied by
/// (<c>OverrideApplier</c> in Haruspex.Config): a value inside one of several types can't be chosen, so the whole value is typed; a
/// recursive function's type belongs to every procedure that reaches it, so the value that holds it is typed; and a query file's
/// values, and a procedure's whose results are declared, take no entry.</para>
/// </remarks>
public static class IrWaysOut
{
    /// <summary>What can be done about a field of <paramref name="typeName"/>: about its type, when that is unknown, then about each reason it may be null.</summary>
    public static IReadOnlyList<IrWayOut> Of(IrDocument document, string typeName, IrField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return [.. OfType(document, typeName, field).Concat(field.NullableBecause.Select(r => r.Rule).Distinct().SelectMany(rule => OfNull(document, typeName, field, rule))).Distinct()];
    }

    /// <summary>What can be done about the type of a field of <paramref name="typeName"/>: nothing where it is known.</summary>
    public static IReadOnlyList<IrWayOut> OfType(IrDocument document, string typeName, IrField field)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(field);
        return field.Type is IrUnknownType unknown
            ? OfValue(unknown.Reason, Place(document, document.Types[typeName], field) ?? Holder(document, typeName))
            : [];
    }

    /// <summary>What can be done about one reason a field of <paramref name="typeName"/> may be null.</summary>
    public static IReadOnlyList<IrWayOut> OfNull(IrDocument document, string typeName, IrField field, IrNullRule rule)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(field);
        return OfNull(rule, Place(document, document.Types[typeName], field));
    }

    /// <summary>What can be done about an unknown: about what the object returns, or about the value at its path.</summary>
    public static IReadOnlyList<IrWayOut> Of(IrDocument document, IrUnknown unknown)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(unknown);
        var obj = document.Objects.FirstOrDefault(o => o.Id == unknown.Object);
        if (unknown.Path == "results")
        {
            var declare = obj?.Kind == IrObjectKind.Procedure && !NotDeclared(unknown.Reason)
                ? new IrWayOut("declare the results in the config file's \"results\"", new IrConfigEntry(obj.Id, null, IrOverrideSetting.Results))
                : null;
            return [.. new[] { SqlChange(unknown.Reason) is { } change ? new IrWayOut(change) : null, declare }.OfType<IrWayOut>()];
        }

        var place = obj is not null && IrPath.TryParse(unknown.Path, out var path, out _) ? Place(document, obj, path) : null;
        return OfValue(unknown.Reason, place);
    }

    /// <summary>Whether the config file's <c>paths</c> reach the value at an unknown's place itself, not only one that holds it.</summary>
    public static bool Reaches(IrDocument document, IrUnknown unknown)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(unknown);
        return document.Objects.FirstOrDefault(o => o.Id == unknown.Object) is { } obj && IrPath.TryParse(unknown.Path, out var path, out _)
            && Place(document, obj, path) is { Whole: false };
    }

    /// <summary>The ways out as one sentence, for "To change it: …": each after the first begins "Or".</summary>
    public static string Sentence(IEnumerable<IrWayOut> ways)
    {
        ArgumentNullException.ThrowIfNull(ways);
        return string.Join(". Or ", ways.Select(w => w.Text)) + ".";
    }

    /// <summary>
    /// The change to the SQL, or to what the source holds, that settles an unknown; null where the SQL is as it has to be and only
    /// the config file can say more.
    /// </summary>
    public static string? SqlChange(IrUnknownReason reason) => reason switch
    {
        IrUnknownReason.UnsupportedStatement or IrUnknownReason.UnsupportedQuery or IrUnknownReason.UnsupportedExpression or IrUnknownReason.UnsupportedSource =>
            "write it with what haruspex models, where that is as clear",
        IrUnknownReason.Redefined => "keep one definition: write the change into the object's CREATE",
        IrUnknownReason.UnsupportedSqlType => "declare the column with a type haruspex models, where one fits its data",
        IrUnknownReason.UnresolvedTable => "add the table's definition to the source, or its package's folder to the config file's \"references\"",
        IrUnknownReason.UnresolvedColumn => "correct the column's name, or qualify it with its table's alias",
        IrUnknownReason.UnnamedColumn => "give the column a name",
        IrUnknownReason.DuplicateColumn => "give each column a name of its own",
        IrUnknownReason.UnresolvedRecursion => "check that the recursion ends",
        IrUnknownReason.CallerTempTable => "create the temporary table before it is read",
        IrUnknownReason.VaryingResults => "return the same result sets on every path",
        IrUnknownReason.TriggerResults => "make the trigger return nothing",
        IrUnknownReason.HiddenColumn => "fetch INTO variables, and select those",
        IrUnknownReason.SqlcmdVariable => "write the value in place of the variable, if every deployment gives the same",
        IrUnknownReason.UndecidedParameter => "declare the parameter's type in the query file (-- @param)",
        IrUnknownReason.Refused => "change the SQL, or the declared compatibility level, as the unknown's detail says",
        IrUnknownReason.JsonShapeUnknown or IrUnknownReason.ExternalCode or IrUnknownReason.DynamicSql or IrUnknownReason.ProcedureVariable
            or IrUnknownReason.SystemProcedure or IrUnknownReason.MissingProcedure or IrUnknownReason.AmbiguousProcedure
            or IrUnknownReason.EncryptedDefinition => null,
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
    };

    /// <summary>Whether no declaration helps where <paramref name="reason"/> makes a procedure's results unknown.</summary>
    public static bool NotDeclared(IrUnknownReason reason) => reason is IrUnknownReason.Refused or IrUnknownReason.VaryingResults;

    /// <summary>What a null's rule asks for: a change to the SQL or the declared session, or, where only the data can rule the null out, the claim that it does.</summary>
    private static IReadOnlyList<IrWayOut> OfNull(IrNullRule rule, Reached? place) => rule switch
    {
        IrNullRule.CountOverflow => [new("use COUNT_BIG, or declare the callers' ANSI_WARNINGS or ARITHABORT on in the config file's \"session\"")],
        IrNullRule.ArithmeticOverflow or IrNullRule.DomainError =>
            [new("declare the callers' ANSI_WARNINGS or ARITHABORT on in the config file's \"session\", or wrap it in COALESCE or ISNULL")],
        IrNullRule.PrecisionLoss => [new("declare the callers' NUMERIC_ROUNDABORT off in the config file's \"session\"")],
        IrNullRule.NoBranchMatched => [new("give the CASE an ELSE")],
        IrNullRule.WindowEdge => [new("give LAG or LEAD a default")],
        IrNullRule.UnmatchedRow or IrNullRule.UnmatchedLateralRow or IrNullRule.EmptySubquery or IrNullRule.EmptyAggregate
            or IrNullRule.NullableColumn or IrNullRule.FunctionResult or IrNullRule.Variable when place is { Whole: false } =>
            [new("if the data rules it out, declare it in the config file with \"nullable\": false and why", place.Entry(IrOverrideSetting.NotNull))],
        _ => [],
    };

    /// <summary>What an unknown value's reason asks for, then the type the config file may give at its place.</summary>
    private static List<IrWayOut> OfValue(IrUnknownReason reason, Reached? place)
    {
        List<IrWayOut> ways = [];
        if (SqlChange(reason) is { } change)
            ways.Add(new IrWayOut(change));

        // A name is the SQL's to give, a parameter's type the query file's, and no type makes a refused call return.
        if (place is not null && reason is not (IrUnknownReason.UnnamedColumn or IrUnknownReason.DuplicateColumn or IrUnknownReason.UndecidedParameter or IrUnknownReason.Refused))
        {
            ways.Add(new IrWayOut(
                $"override {(place.Whole ? "the type of the whole value that holds it" : "its type")} under \"paths\" in the config file, with \"type\" and \"import\"",
                place.Entry(IrOverrideSetting.Type)));
        }

        return ways;
    }

    /// <summary>A value the config file's <c>paths</c> can name.</summary>
    /// <param name="Procedure">The procedure's id.</param>
    /// <param name="Path">Its path there.</param>
    /// <param name="Whole">Whether it is a value that holds the one asked about, which no path of its own reaches.</param>
    private sealed record Reached(string Procedure, string Path, bool Whole)
    {
        public IrConfigEntry Entry(IrOverrideSetting setting) => new(Procedure, Path, setting);
    }

    /// <summary>The value a path reaches for a field of <paramref name="type"/>; null for a type no procedure owns alone.</summary>
    private static Reached? Place(IrDocument document, IrObjectType type, IrField field) =>
        type.Identity is { Owner: IrTypeOwner.Procedure } identity
        && document.Objects.FirstOrDefault(o => o.Id == identity.Object) is { } obj
        && IrPath.TryParse(identity.Path + IrPath.Key(field, IrFieldPlaces.PositionOf(type, field)), out var path, out _)
            ? Place(document, obj, path)
            : null;

    /// <summary>
    /// The value a path of <paramref name="obj"/>'s results reaches, or the nearest around it that the config file can name; null
    /// where it can name none.
    /// </summary>
    private static Reached? Place(IrDocument document, IrObject obj, IReadOnlyList<IrPathSegment> path)
    {
        if (obj.Kind != IrObjectKind.Procedure || obj.Results is not { } results || Declared(document, obj)
            || path is not [IrPathKey { Key: "results" }, IrPathIndex { Index: var index }, ..] || index >= results.Count)
        {
            return null;
        }

        var type = results[index].Type;
        for (var i = 2; i < path.Count; i++)
        {
            switch (path[i], type)
            {
                case (IrPathItems, IrArray array):
                    type = array.Items;
                    break;
                case (IrPathValues, IrRecord record):
                    type = record.Values;
                    break;
                case (IrPathJson, IrJsonText { Content: { } content }):
                    type = content;
                    break;
                case (IrPathIndex { Index: var item }, IrTuple tuple) when item < tuple.Items.Count:
                    type = tuple.Items[item].Type;
                    break;
                case (IrPathKey { Key: var key }, IrRef reference)
                    when document.Types.TryGetValue(reference.Name, out var row) && row.Identity is not { Owner: IrTypeOwner.Function }
                        && row.Fields.FirstOrDefault(f => f.Name == key) is { } field:
                    type = field.Type;
                    break;
                case (_, IrUnion):
                case (_, IrRef { Name: var name }) when document.Types.TryGetValue(name, out var shared) && shared.Identity is { Owner: IrTypeOwner.Function }:
                    return Named(obj, results.Count, path, i, whole: true);
                default:
                    return null;
            }
        }

        return Named(obj, results.Count, path, path.Count, whole: false);
    }

    /// <summary>
    /// The first <paramref name="length"/> segments as a path of <c>paths</c>, which leaves out the result set where the procedure
    /// returns one, unless it names the whole result.
    /// </summary>
    private static Reached Named(IrObject obj, int results, IReadOnlyList<IrPathSegment> path, int length, bool whole) =>
        new(obj.Id, IrPath.Render(path.Take(length).Skip(results == 1 && length > 2 ? 2 : 0)), whole);

    /// <summary>Whether the config file or the SQL declares what the object itself returns, which <c>paths</c> can't be used with (HAR3014).</summary>
    private static bool Declared(IrDocument document, IrObject obj) =>
        document.Overrides.Any(o => o.Object == obj.Id && o.Path == "results" && o.Setting == IrOverrideSetting.Results && o.Via is null);

    /// <summary>
    /// The first value of a procedure that holds a function's recursive type through which <paramref name="typeName"/> is reached:
    /// the type is every such procedure's, so what can be typed is the value there. Null for a type no function owns.
    /// </summary>
    private static Reached? Holder(IrDocument document, string typeName)
    {
        if (document.Types[typeName].Identity is not { Owner: IrTypeOwner.Function })
            return null;
        foreach (var obj in document.Objects)
        {
            if (obj is not { Kind: IrObjectKind.Procedure, Results: { } results } || Declared(document, obj))
                continue;
            for (var i = 0; i < results.Count; i++)
            {
                if (Held(results[i].Type, [new IrPathKey("results"), new IrPathIndex(i)], []) is { } path)
                    return Named(obj, results.Count, path, path.Count, whole: true);
            }
        }

        return null;

        // The path to the function's type inside a value, never through a value of several types, which can only be typed whole.
        IReadOnlyList<IrPathSegment>? Held(IrType type, IReadOnlyList<IrPathSegment> at, HashSet<string> seen)
        {
            switch (type)
            {
                case IrArray array:
                    return Held(array.Items, [.. at, new IrPathItems()], seen);
                case IrRecord record:
                    return Held(record.Values, [.. at, new IrPathValues()], seen);
                case IrJsonText { Content: { } content }:
                    return Held(content, [.. at, new IrPathJson()], seen);
                case IrTuple tuple:
                    return tuple.Items.Select((item, i) => Held(item.Type, [.. at, new IrPathIndex(i)], seen)).FirstOrDefault(p => p is not null);
                case IrUnion union:
                    return union.Variants.Any(v => Reaches(v, [])) ? at : null;
                case IrRef reference when document.Types.TryGetValue(reference.Name, out var row):
                    if (row.Identity is { Owner: IrTypeOwner.Function })
                        return Reaches(type, []) ? at : null;
                    return seen.Add(reference.Name)
                        ? row.Fields.Select(f => !f.Unnamed && f.Name is { } key ? Held(f.Type, [.. at, new IrPathKey(key)], seen) : null).FirstOrDefault(p => p is not null)
                        : null;
                default:
                    return null;
            }
        }

        bool Reaches(IrType type, HashSet<string> seen) => type switch
        {
            IrArray array => Reaches(array.Items, seen),
            IrRecord record => Reaches(record.Values, seen),
            IrJsonText { Content: { } content } => Reaches(content, seen),
            IrTuple tuple => tuple.Items.Any(i => Reaches(i.Type, seen)),
            IrUnion union => union.Variants.Any(v => Reaches(v, seen)),
            IrRef reference => reference.Name == typeName
                || (seen.Add(reference.Name) && document.Types.TryGetValue(reference.Name, out var row) && row.Fields.Any(f => Reaches(f.Type, seen))),
            _ => false,
        };
    }
}
