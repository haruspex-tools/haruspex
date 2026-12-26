namespace Haruspex.Ir;

/// <summary>
/// Why a field is what it is, in sentences for the reader of generated code: each emitter writes the same lines in its own
/// place (a Zod or TypeScript comment, a JSON Schema <c>description</c>), so that every emitter says the same of the same
/// field. Each line is a sentence; the last names the <c>haruspex explain</c> command that says more, with where each rule
/// applied, which a comment leaves out so that it changes only when the reason does
/// (<c>docs/decisions/0079-a-surprise-is-explained-where-it-is-written.md</c>).
/// </summary>
public static class IrFieldText
{
    /// <summary>
    /// Why a key may be left out when its value is null, in the words every emitter and <c>haruspex explain</c> use. It names both
    /// constructs that do it, since the IR doesn't record which of them built an object: <c>FOR JSON</c> (without
    /// <c>INCLUDE_NULL_VALUES</c>) and <c>JSON_OBJECT</c> with <c>ABSENT ON NULL</c>.
    /// </summary>
    public const string KeyLeftOutWhenNull = "FOR JSON, and JSON_OBJECT with ABSENT ON NULL, leave out a key whose value is null";

    /// <summary>
    /// Why a key of a number, or a key after it, is left out of JSON of SQL Server's type <c>json</c>, which writes a <c>float</c> as a decimal: the key then has the
    /// reason <c>arithmetic-overflow</c>, and may be null as well where a NULL is written.
    /// </summary>
    public const string JsonLeavesOutANumber = "SQL Server's type json leaves out a number past its range, and the keys after it, where the caller's ANSI_WARNINGS and ARITHABORT are off";

    /// <summary>
    /// Why JSON in a parameter's inferred content (0.49) is any JSON, and what gives it a type. The IR doesn't record which read left it
    /// so, and it is true of each: one that keeps the value whole, one of an array's elements themselves, and one of what holds it.
    /// </summary>
    public const string NotSaidByTheReads = "The procedure's reads don't say what it holds: declare the parameter's JSON to give it a type.";

    /// <summary>
    /// The note on <paramref name="json"/>: which JSON it takes, and, in a parameter's inferred content (<paramref name="inferred"/>), why it
    /// has no more of a type than that (<see cref="NotSaidByTheReads"/>).
    /// </summary>
    public static string AnyJson(IrAnyJson json, bool inferred)
    {
        ArgumentNullException.ThrowIfNull(json);
        return (json.ObjectOrArray ? "Any JSON object or array." : "Any JSON value.") + (inferred ? " " + NotSaidByTheReads : "");
    }

    /// <summary>
    /// Why <paramref name="field"/>, a key that may be left out whatever its value (<see cref="IrPresence.Optional"/>), may be, in
    /// the words every emitter and <c>haruspex explain</c> use. In a document of one database, or for a combined field both
    /// databases give exactly as it is, it is a cause of that database's own: (0.28) the schema a column is declared with doesn't
    /// require it; (0.36) a REST endpoint's reply had no body, or the schema its response is declared with doesn't require it;
    /// (0.37) the schema a parameter is declared with doesn't require it; (0.40) the schema a CLR function is declared to return
    /// doesn't; each the document declares, since the IR doesn't say which declaration a key came from. For a combined field it is
    /// what its sides show (<see cref="Combined"/>), so that a reason is never one the sides beside it contradict, as one reason for the
    /// whole document did where both sides always send the key. Why: docs/decisions/0166-a-side-may-say-optional.md.
    /// </summary>
    /// <param name="document">The document the field is in.</param>
    /// <param name="field">The field, whose presence is optional.</param>
    public static string LeftOutWhateverItsValue(IrDocument document, IrField field)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(field);
        return document.Source.Baseline is not null && field.Sides is { } sides ? Combined(document, sides) : string.Join("; or ", Causes());

        // The IR doesn't say which cause a key has, so each that the document allows is given; an overflow is the field's own reason.
        IEnumerable<string> Causes() =>
            field.NullableBecause.Any(r => r.Rule == IrNullRule.ArithmeticOverflow) ? [JsonLeavesOutANumber, .. Declared(document, fallback: false)] : Declared(document, fallback: true);
    }

    /// <summary>
    /// Why a combined field may be left out, from its sides: where a side is missing, that database's types joined into this one
    /// don't return the key; a side that
    /// says optional may leave it out; a side that leaves it out when null beside one that sends null can only be combined as
    /// optional. Where none of these holds, the sides alone combine to a key always there or left out only when null, so the
    /// combined key is optional because a type of one database at this place doesn't return the key. The candidate's side is
    /// always its own type's one field, so that database is the baseline, whose side stands for each of its types that does
    /// (docs/decisions/0078-the-ir-says-where-each-field-came-from.md, amended; IrCombination's <c>OneSided</c>). Each cause
    /// that holds is said.
    /// </summary>
    private static string Combined(IrDocument document, IrFieldSides sides) => sides switch
    {
        // Only the types joined at this place are shown: another of the same database's, paired with another type of a union,
        // may return the key there, so neither cause claims the whole database.
        IrBaselineOnly => "the candidate's type here doesn't return the key",
        IrCandidateOnly => "the baseline's types this one accepts don't return the key",
        IrBothSides both => Both(document, both.Baseline, both.Candidate),
    };

    /// <summary>Why a combined field both databases return may be left out: each cause <see cref="Combined"/> lists that holds.</summary>
    private static string Both(IrDocument document, IrFieldSide baseline, IrFieldSide candidate)
    {
        var causes = new List<string>();
        if (baseline.Presence == IrPresence.Optional)
        {
            // A side that stands for several of the baseline's types says optional where one sends the key as null and another
            // leaves it out when null; the IR doesn't say whether that, or a declaration, made it so.
            const string TwoWays = "its types here send it as null in one and leave it out when null in another";
            causes.Add("the baseline may leave the key out whatever its value, since " + string.Join(", or ", [.. Declared(document, fallback: false), TwoWays]));
        }

        // The candidate's side is one field of its own, so it says optional only for a cause of its own.
        if (candidate.Presence == IrPresence.Optional)
            causes.Add("the candidate may leave the key out whatever its value, since " + string.Join(", or ", Declared(document, fallback: true)));
        if (SentNull(candidate) && baseline.Presence == IrPresence.OmittedWhenNull)
            causes.Add("the baseline leaves the key out when null where the candidate sends null");
        if (SentNull(baseline) && candidate.Presence == IrPresence.OmittedWhenNull)
            causes.Add("the candidate leaves the key out when null where the baseline sends null");
        // Deduced, not recorded: combining makes a key optional only by IrCombination's OneSided (a type of one database at
        // this place lacks the key, as when 0167's last step joins a second of the baseline's types to one of the candidate's) or
        // by its Field (the presences above). The candidate's side is one field of its own type, so with neither of the above the
        // type that lacks it is the baseline's. A new way to make a key optional must add its cause here: IrLeftOutCauseTests
        // fails until it does.
        if (causes.Count == 0)
            causes.Add("another of the baseline's types at this place doesn't return the key");
        return string.Join("; and ", causes);

        static bool SentNull(IrFieldSide side) => side.Presence == IrPresence.Always && side.NullableBecause.Count > 0;
    }

    /// <summary>
    /// The causes of a database's own that may leave a key out whatever its value, each that <paramref name="document"/> declares;
    /// with <paramref name="fallback"/>, a REST endpoint's where it declares none, since its envelope leaves the result out when the
    /// reply has no body, declared or not (0.36).
    /// </summary>
    private static List<string> Declared(IrDocument document, bool fallback)
    {
        const string Columns = "the schema a column is declared to hold doesn't require the key";
        const string Rest = "the reply of a REST endpoint had no body, or the schema its response is declared with doesn't require the key";
        // A parameter's declared JSON (0.37) is a value a caller sends, which may leave out a key its schema doesn't require.
        const string Parameters = "the schema a parameter is declared to hold doesn't require the key";
        // A CLR function's declared JSON (0.40) is what its .NET code returns, which may leave out a key its schema doesn't require.
        const string Functions = "the schema a CLR function is declared to return doesn't require the key";
        // A parameter's inferred JSON (0.49) is a value a caller sends, which may leave out a key no read certain to run requires.
        const string Inferred = "no read of a parameter's JSON certain to run requires the key";
        var declarations = document.Declarations;
        List<string> why =
        [
            .. declarations.Columns.Count > 0 ? [Columns] : (string[])[],
            .. declarations.Parameters.Count > 0 ? [Parameters] : (string[])[],
            .. declarations.Functions.Count > 0 ? [Functions] : (string[])[],
            .. document.Objects.Any(o => o.Parameters.Any(p => p.InferredContent is not null)) ? [Inferred] : (string[])[],
        ];
        if (declarations.Endpoints.Count > 0 || (fallback && why.Count == 0))
            why.Add(Rest);
        return why;
    }

    /// <summary>
    /// The lines that explain a field of <paramref name="typeName"/> at the level <paramref name="comments"/> asks for: none for a
    /// field that is no surprise unless every field is explained, and none at all under <see cref="IrComments.None"/>.
    /// </summary>
    public static IReadOnlyList<string> Of(IrDocument document, string typeName, IrField field, IrComments comments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(field);
        var surprise = IrSurprises.Of(field);
        if (comments == IrComments.None || (comments == IrComments.Surprises && !surprise))
            return [];

        var lines = new List<string>();
        var ways = new List<string>();
        // An unknown's code is already in the note every emitter writes on it; its ways out are this comment's to give, on one line.
        if (IrWaysOut.OfType(document, typeName, field) is { Count: > 0 } typed)
            ways.Add(IrWaysOut.Sentence(typed));

        if (IrSurprises.TypeDiffers(field) && field.Type is IrScalar { Sql: { } sql })
        {
            var columns = List([.. field.From.Where(c => c.Sql is not null).Select(c => $"{c.Column} is {c.Sql}")]);
            lines.Add($"Its type is {sql}, where {columns}: what it is computed with makes it another type.");
        }
        else if (comments == IrComments.All && field.From.Count > 0)
        {
            lines.Add($"Read from {List([.. field.From.Select(c => c.Column)])}.");
        }

        var reasons = comments == IrComments.All ? [.. field.NullableBecause] : IrSurprises.Reasons(field);
        // An unknown's own null reason says what its line above already has.
        foreach (var rule in reasons.Select(r => r.Rule).Where(r => r != IrNullRule.Unknown || field.Type is not IrUnknownType).Distinct())
        {
            // What made it so, where a reason says (a JSON path's steps, 0.29), once each.
            var details = reasons.Where(r => r.Rule == rule && r.Detail is not null).Select(r => r.Detail).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            lines.Add($"May be null: {IrReasons.Text(rule)} ({IrWireNames.Of(rule)}){(details.Count > 0 ? ": " + string.Join("; ", details) : "")}.");
            ways.AddRange(IrWaysOut.OfNull(document, typeName, field, rule).Select(w => IrWaysOut.Sentence([w])));
        }

        if (field.Presence == IrPresence.Optional)
            lines.Add($"May be left out: {LeftOutWhateverItsValue(document, field)}.");
        else if (IrSurprises.AbsentWhenNull(field))
            lines.Add($"Left out when null, as {KeyLeftOutWhenNull}.");

        lines.AddRange(ways.Distinct(StringComparer.Ordinal).Select(w => "To change it: " + w));
        lines.Add("Why: " + IrFieldPlaces.Command(document, typeName, field));
        return lines;
    }

    /// <summary>
    /// The lines that explain a field of a row as a reader by name receives it (<see cref="IrKeyedRow.Fields"/>): a field with a name as
    /// <see cref="Of(IrDocument, string, IrField, IrComments)"/> explains it, and the key <c>""</c> at every level but
    /// <see cref="IrComments.None"/>, since it is always a surprise: which columns it holds and what to do to name them, then, for one
    /// column, why that column is what it is. Why: docs/decisions/0159-an-unnamed-column-is-typed-in-its-place.md.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="typeName">The row's type.</param>
    /// <param name="keyed">A field <see cref="IrKeyedRow.Fields"/> gave of that type.</param>
    /// <param name="comments">The level of comments asked for.</param>
    public static IReadOnlyList<string> Keyed(IrDocument document, string typeName, IrField keyed, IrComments comments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(keyed);
        if (keyed.Name is not { Length: 0 } || IrKeyedRow.Unnamed(document.Types[typeName]) is not { } columns)
            return Of(document, typeName, keyed, comments);
        if (comments == IrComments.None)
            return [];
        var column = columns.Fold == IrKeyedFold.One ? Of(document, typeName, columns.Fields[0], comments) : [];
        return column.Count > 0
            ? [IrKeyedRow.Explanation(columns), .. column]
            : [IrKeyedRow.Explanation(columns), "Why: " + IrFieldPlaces.Command(document, typeName, keyed)];
    }

    /// <summary>
    /// The lines that explain an object's results, for the comment on its function: why a result set may be missing, or why they
    /// can't be listed, and under <see cref="IrComments.All"/> how many rows each returns. None when there is nothing to say.
    /// </summary>
    public static IReadOnlyList<string> Of(IrDocument document, IrObject obj, IrComments comments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(obj);
        if (comments == IrComments.None)
            return [];

        var lines = new List<string>();
        if (obj.Results is not { } results)
        {
            foreach (var unknown in document.Unknowns.Where(u => u.Object == obj.Id && u.Path == "results").DistinctBy(u => u.Reason))
            {
                var ways = IrWaysOut.Of(document, unknown);
                lines.Add($"Its result sets can't be listed: {IrReasons.Text(unknown.Reason)} ({IrWireNames.Of(unknown.Reason)}).{(ways.Count > 0 ? " To change it: " + IrWaysOut.Sentence(ways) : "")}");
            }
        }
        else
        {
            foreach (var (result, i) in results.Select((r, i) => (r, i)))
            {
                var set = results.Count == 1 ? "Its result" : $"The result set {result.Name ?? ("#" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture))}";
                foreach (var rule in result.AbsentBecause.Select(r => r.Rule).Distinct())
                    lines.Add($"{set} may be absent: {IrReasons.Text(rule)} ({IrWireNames.Of(rule)}).");
                foreach (var rule in result.MissingBecause.Select(r => r.Rule).Distinct())
                    lines.Add($"{set} may be missing: {IrReasons.Text(rule)} ({IrWireNames.Of(rule)}).");
                if (comments == IrComments.All)
                    lines.Add($"{set} has {IrReasons.Text(result.Cardinality)} ({IrWireNames.Of(result.Cardinality)}).");
            }
        }

        if (lines.Count > 0)
            lines.Add("Why: " + IrFieldPlaces.Command(obj));
        return lines;
    }

    /// <summary>Items as English lists them: <c>a</c>, <c>a and b</c>, <c>a, b and c</c>.</summary>
    private static string List(IReadOnlyList<string> items) =>
        items.Count <= 1 ? string.Concat(items) : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1];
}
