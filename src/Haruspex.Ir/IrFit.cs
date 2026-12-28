using System.Text.RegularExpressions;
using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// Whether one document's values fit within another's: what an application built against one document (its schemas and
/// functions) does when it meets a database described by another. <c>haruspex check --baseline</c> asks it with the baseline as
/// the application and the database being checked as the database: the application already running meeting the database
/// being deployed. Asked the other way round, it is the new application meeting the old database.
/// </summary>
/// <remarks>
/// <para>
/// The two directions of flow are judged apart. <b>Results</b> flow from the database to the application, so they fit when
/// every value the database can return is one the application's schemas accept: a value proved never null may not become
/// nullable, a length, a range, a value set or a number of rows may narrow but not widen, a key or a result set may not go. A
/// key or a trailing result set the application doesn't know is set aside by default, and refused under
/// <see cref="IrFitOptions.StrictObjects"/>, as the generated code does (decisions 0008 and 0063). <b>Parameters</b> flow the
/// other way, so they fit when everything the application may send is something the database's procedure takes: a parameter it
/// doesn't send must have a default, one it may send must still be there, one it may leave out must keep its default, and a
/// type may widen but not narrow. A procedure the application calls must still be there; one it doesn't know is no concern of
/// it.
/// </para>
/// <para>
/// The claims compared are the IR's, as <see cref="IrComparison"/> compares them, whatever an emitter makes of each: a claim
/// one target can't check is still one the application, or another emitter, relies on. Where a claim can't be shown to fit
/// (a value that became unknown, a value set compared under another fold), it doesn't: fit is a soundness claim, so it errs
/// towards refusing. Why each rule is as it is: docs/decisions/0068-a-baseline-fits-when-the-running-application-accepts-every-value.md.
/// </para>
/// <para>
/// Objects are matched by id, parameters and fields by name, result sets by position; a reference is followed into the type
/// it names on each side, and each pair of names once per object, so a recursive type ends the walk. Findings are in a stable
/// order: each object's by id, each in the order its walk meets them.
/// </para>
/// </remarks>
public static partial class IrFit
{
    /// <summary>
    /// Every difference that matters to an application built against <paramref name="application"/> meeting a database
    /// described by <paramref name="database"/>, each refused or ignored; empty when everything fits and nothing is set aside.
    /// </summary>
    public static EquatableArray<IrFitFinding> Of(IrDocument application, IrDocument database, IrFitOptions options)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(database);

        var findings = new List<IrFitFinding>();
        if (options.Content)
            DatabaseCollation(application, database, options, findings);
        Assumed(application, database, findings);
        var met = database.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal);
        foreach (var known in application.Objects.OrderBy(o => o.Id, StringComparer.Ordinal))
        {
            if (met.TryGetValue(known.Id, out var now))
                new ObjectWalk(application, database, known.Id, options, findings).Object(known, now);
            else
                findings.Add(new IrFitFinding(new IrChange(IrChangeKind.ObjectRemoved, known.Id, ""), IrFitVerdict.Refused, "the application calls it"));
        }

        return [.. findings];
    }

    /// <summary>
    /// The walk over one object both documents have: its parameters, then its results. It holds the findings and the pairs of
    /// type names it has followed, which is what ends the walk at a recursive type; both live only as long as the walk.
    /// </summary>
    private sealed partial class ObjectWalk(IrDocument application, IrDocument database, string id, IrFitOptions options, List<IrFitFinding> findings)
    {
        /// <summary>The document the application was built against.</summary>
        public IrDocument Application { get; } = application;

        /// <summary>The document of the database it meets.</summary>
        public IrDocument Database { get; } = database;

        /// <summary>How the application reacts to what it doesn't know.</summary>
        public IrFitOptions Options { get; } = options;

        public void Object(IrObject known, IrObject met)
        {
            if (known.Kind != met.Kind)
            {
                Add(findings, IrChangeKind.ObjectKindChanged, [], IrFitVerdict.Refused, $"the application calls it as a {IrWireNames.Of(known.Kind)}", IrWireNames.Of(known.Kind), IrWireNames.Of(met.Kind));
                return;
            }

            Parameters(known.Parameters, met.Parameters);
            Results(known.Results, met.Results);
        }

        /// <summary>
        /// The parameters, which the application sends: matched by name, since the functions bind each by its name, so an order
        /// that changed doesn't matter. Each type is walked with the procedure's as the one that accepts, and the application's
        /// as what is sent.
        /// </summary>
        private void Parameters(EquatableArray<IrParameter> known, EquatableArray<IrParameter> met)
        {
            IrPathSegment[] parameters = [new IrPathKey("parameters")];
            var taken = met.ToDictionary(p => p.Name, StringComparer.Ordinal);
            var sent = known.ToDictionary(p => p.Name, StringComparer.Ordinal);
            foreach (var parameter in known.Where(p => !taken.ContainsKey(p.Name)))
            {
                Add(findings, IrChangeKind.ParameterRemoved, [.. parameters, new IrPathKey(parameter.Name)], IrFitVerdict.Refused,
                    "the application may send it, and the procedure no longer takes it", before: IrClaimText.Value(parameter.Type, nullable: false));
            }

            // SQL Server refuses a call that leaves out a parameter without a default (error 201), and fills in one with, which fails
            // the call when it is a NULL the procedure refuses (0.45).
            foreach (var parameter in met.Where(p => !sent.ContainsKey(p.Name)))
            {
                Add(findings, IrChangeKind.ParameterAdded, [.. parameters, new IrPathKey(parameter.Name)],
                    parameter.MayBeLeftOut ? IrFitVerdict.Ignored : IrFitVerdict.Refused,
                    parameter.MayBeLeftOut ? "the application doesn't send it, and it has a default"
                    : parameter.HasDefault ? "the application doesn't send it, and its default is a NULL that fails the call"
                    : "the application doesn't send it, and it has no default",
                    after: IrClaimText.Value(parameter.Type, nullable: false));
            }

            foreach (var parameter in known.Where(p => taken.ContainsKey(p.Name)))
            {
                var now = taken[parameter.Name];
                IrPathSegment[] path = [.. parameters, new IrPathKey(parameter.Name)];
                if (parameter.HasDefault && !now.HasDefault)
                    Add(findings, IrChangeKind.ParameterDefaultChanged, path, IrFitVerdict.Refused, "the application may leave it out", "true", "false");

                // Sent as OUTPUT to a parameter not declared so, a call fails (error 8162); the reverse is a plain argument.
                if (parameter.IsOutput && !now.IsOutput)
                    Add(findings, IrChangeKind.ParameterDirectionChanged, path, IrFitVerdict.Refused, "the application sends it as an output parameter", "true", "false");

                // A NULL the application may send now fails every call (0.43); one it may no longer send is still accepted.
                if (!parameter.RefusesNull && now.RefusesNull)
                    Add(findings, IrChangeKind.ParameterRefusesNullChanged, path, IrFitVerdict.Refused, "the application may send it NULL, which now fails the call", "false", "true");

                // Left out, a parameter whose default is now a NULL it refuses fails the call (0.45).
                if (parameter.MayBeLeftOut && now.HasDefault && !now.MayBeLeftOut)
                    Add(findings, IrChangeKind.ParameterLeftOutChanged, path, IrFitVerdict.Refused, "the application may leave it out, which now sends a NULL that fails the call", "true", "false");

                if (parameter.TableType is not null || now.TableType is not null)
                {
                    TableValued(path, parameter, now);
                    continue;
                }

                if (parameter.Type is IrUnknownType && now.Type is IrUnknownType)
                {
                    if (!ClrTyped(path, parameter.ClrType, now.ClrType))
                        BothUnknown(path, $"parameters.{parameter.Name}", parameter.Type, now.Type);
                    continue;
                }

                if (!TypedXml(path, now.Type, now.XmlSchemaCollection, parameter.Type, parameter.XmlSchemaCollection))
                    new Values(this, Flow.Parameters, findings).Type(path, now.Type, parameter.Type);

                // An OUTPUT parameter's value comes back too, declared as the application's type: the server converts the
                // procedure's value to it, failing on one past its range (8114) and cutting a longer string short without an error.
                if (parameter.IsOutput && now.IsOutput)
                    new Values(this, Flow.Outputs, findings).Type(path, parameter.Type, now.Type);

                if (Options.Content)
                    Content(path, parameter, now);
            }
        }

        /// <summary>
        /// A parameter whose type neither document models. It fits only when both name the same built-in type whose name is all
        /// there is to it (<see cref="WholeByName"/>): whatever the application sent before, the procedure still takes. Any other
        /// type may have changed under its name, which the IR can't show.
        /// </summary>
        /// <remarks>
        /// A CLR type whose definition both documents hold is judged by it first (<see cref="ClrTyped"/>). Otherwise the IR names such
        /// a type only in the detail of its unknown, as <c>SqlTypes</c> in inference writes it ("The type
        /// hierarchyid is not modelled yet."), with a user's type qualified by its schema. Observed: a table type that gains a
        /// column fails the old call (error 500), and an <c>xml</c> schema collection that narrows an element fails it (6926), each
        /// under the same name; and the IR spells <c>xml</c> alike with a collection and without.
        /// </remarks>
        private void BothUnknown(IrPathSegment[] path, string at, IrType known, IrType met)
        {
            const string Why = "the procedure's type of it isn't modelled, so it can't be shown to take what the application may send";
            switch (Named(Application, at), Named(Database, at))
            {
                // A built-in type's name is the same in any case, as SQL Server reads it; a user's type is named as written.
                case ({ } was, { } now) when WholeByName(was) && string.Equals(was, now, StringComparison.OrdinalIgnoreCase):
                    return;
                case ({ } was, { } now) when was == now:
                    Add(findings, IrChangeKind.TypeUnproven, path, IrFitVerdict.Refused,
                        "the IR doesn't hold its definition (an xml schema collection, a user type's columns or class), which may have changed under its name", was, now);
                    return;
                case ({ } was, { } now):
                    Add(findings, IrChangeKind.SqlTypeChanged, path, IrFitVerdict.Refused, Why, was, now);
                    return;
                default:
                    Add(findings, IrChangeKind.TypeChanged, path, IrFitVerdict.Refused, Why, IrClaimText.Type(known), IrClaimText.Type(met));
                    return;
            }
        }

        /// <summary>The SQL type the unknown at <paramref name="at"/> names, when it is the one unknown there and is a type not modelled.</summary>
        private string? Named(IrDocument document, string at) =>
            document.Unknowns.Where(u => u.Object == id && u.Path == at).ToList() is [{ Reason: IrUnknownReason.UnsupportedSqlType } unknown]
                && NotModelled().Match(unknown.Detail) is { Success: true } match
                ? match.Groups["type"].Value
                : null;

        /// <summary>
        /// The result sets, which the database returns: matched by position, as the functions read them. Results the application
        /// couldn't list are handed over as they arrive, whatever they are, so anything fits them.
        /// </summary>
        /// <remarks>
        /// The application's function counts the sets every call returns, and fails a call that returns fewer
        /// (docs/decisions/0063-a-function-ignores-result-sets-after-those-it-knows.md): those before the first that may be missing,
        /// where a <c>FOR JSON</c> set absent only because no rows matched still arrives, and so counts. Each set it counts must be
        /// one the database still sends on every call. The count is the one <c>MssqlFunction.SetsAlwaysReturned</c> makes.
        /// </remarks>
        private void Results(EquatableArray<IrResult>? known, EquatableArray<IrResult>? met)
        {
            IrPathSegment[] results = [new IrPathKey("results")];
            switch (known, met)
            {
                case (null, _):
                    return;
                case (not null, null):
                    Add(findings, IrChangeKind.ResultsBecameUnknown, results, IrFitVerdict.Refused, "the application's schemas expect the result sets it knew");
                    return;
                case ({ } before, { } after):
                    var counted = before.TakeWhile(AlwaysSent).Count();
                    for (var i = 0; i < Math.Max(before.Count, after.Count); i++)
                    {
                        IrPathSegment[] path = [.. results, new IrPathIndex(i)];
                        if (i >= after.Count)
                        {
                            // A set the function doesn't count on is read as missing when it doesn't arrive, which a set that may
                            // be missing accepts: [] for rows, null for JSON.
                            if (i >= counted && before[i].MayBeAbsentOrMissing)
                                Add(findings, IrChangeKind.ResultRemoved, path, IrFitVerdict.Ignored, "the application's function doesn't count on it arriving, and reads it as missing");
                            else
                                Add(findings, IrChangeKind.ResultRemoved, path, IrFitVerdict.Refused, "the application expects it");
                        }
                        else if (i >= before.Count)
                        {
                            Add(findings, IrChangeKind.ResultAdded, path, Options.StrictObjects ? IrFitVerdict.Refused : IrFitVerdict.Ignored, Options.StrictObjects
                                ? "the application, with \"objects\": \"strict\", refuses a result set after those it knows"
                                : "the application ignores a result set after those it knows");
                        }
                        else
                        {
                            Result(path, before[i], after[i], i < counted);
                        }
                    }

                    return;
            }
        }

        /// <summary>Whether a set arrives on every call: it is never missing, though it may be absent, as a <c>FOR JSON</c> set over no rows still arrives.</summary>
        private static bool AlwaysSent(IrResult result) => !result.MayBeMissing;

        private void Result(IrPathSegment[] path, IrResult known, IrResult met, bool counted)
        {
            if (known.Encoding != met.Encoding)
            {
                Add(findings, IrChangeKind.EncodingChanged, path, IrFitVerdict.Refused, "the application reads it as it was", IrWireNames.Of(known.Encoding), IrWireNames.Of(met.Encoding));
                return;
            }

            // An application's schema reads an absent and a missing set alike (null, or []), so either refuses only what it requires.
            if (met.MayBeAbsentOrMissing && !known.MayBeAbsentOrMissing)
                Add(findings, met.MayBeMissing ? IrChangeKind.BecameMayBeMissing : IrChangeKind.BecameMayBeAbsent, path, IrFitVerdict.Refused, "the application's schema requires it");
            else if (counted && !AlwaysSent(met))
                Add(findings, IrChangeKind.BecameMayBeMissing, path, IrFitVerdict.Refused, "the application's function counts on it arriving on every call");

            // How many rows a result has is its array's bounds and its cardinality together, which is how the schemas bound it. The
            // application's union of arrays is read as its schemas write it, with no bound of the result's. The database's is bounded
            // in each array, since the result's bounds hold whichever branch runs (a FOR JSON query over no rows returns no row in
            // any): an application that counts on a row then meets branches that each return one.
            new Values(this, Flow.Results, findings, json: known.Encoding == IrEncoding.Json).Type(path, Bounded(known, known.Type), Sent(met));

            static IrType Bounded(IrResult result, IrType type) => type is IrArray array ? array with { MinItems = result.Fewest(array), MaxItems = result.Most(array) } : type;

            static IrType Sent(IrResult result) => result.Type is IrUnion union
                ? union with { Variants = [.. union.Variants.Select(v => Bounded(result, v))] }
                : Bounded(result, result.Type);
        }

        /// <summary>A finding at <paramref name="path"/> in this object, the application's claim before and the database's after.</summary>
        private void Add(List<IrFitFinding> to, IrChangeKind kind, IrPathSegment[] path, IrFitVerdict verdict, string why, string? before = null, string? after = null) =>
            to.Add(new IrFitFinding(new IrChange(kind, id, IrPath.Render(path), before, after), verdict, why));
    }

    /// <summary>
    /// Whether a type the IR doesn't model is defined by its name alone: a built-in type, with a binary type's length, rather
    /// than one the database defines (a table type, a CLR type, an alias) or <c>xml</c>, which may name a schema collection the
    /// IR doesn't spell. A binary type is a scalar from IR 0.27 on, so only two documents written before it leave one unknown.
    /// </summary>
    /// <summary>
    /// The step every value of a number is a multiple of, as exact decimal text, or null for none: its own step (0.49), 1 for a whole
    /// number, an integer format or a decimal of no places, and a decimal's place otherwise; the least multiple of both where it has
    /// two.
    /// </summary>
    private static string? StepOf(IrScalar scalar)
    {
        var facets = scalar.Facets ?? new IrFacets();
        var place = IrIntegers.IsInteger(scalar.Format) || facets.Whole is not null ? "1"
            : facets.Digits is { } digits ? (digits.Scale == 0 ? "1" : "0." + new string('0', digits.Scale - 1) + "1")
            : null;
        return (facets.Step?.Value, place) switch
        {
            ({ } step, { } at) => IrNumbers.LeastCommonStep(step, at),
            var (step, at) => step ?? at,
        };
    }

    private static bool WholeByName(string type) =>
        type.ToUpperInvariant() is "HIERARCHYID" or "GEOGRAPHY" or "GEOMETRY" or "SQL_VARIANT" || BinaryType().IsMatch(type);

    [GeneratedRegex(@"^The type (?<type>.+) is not modelled yet\.$", RegexOptions.CultureInvariant)]
    private static partial Regex NotModelled();

    [GeneratedRegex(@"^(var)?binary\((\d+|max)\)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex BinaryType();

    /// <summary>Which way values flow, which decides which document's type accepts and which gives.</summary>
    private enum Flow
    {
        /// <summary>From the database to the application: the application's type accepts what the database's gives.</summary>
        Results,

        /// <summary>
        /// From the database to the application as an <c>OUTPUT</c> parameter's value: as <see cref="Results"/>, and the server converts it to the type the
        /// application declares.
        /// </summary>
        Outputs,

        /// <summary>From the application to the database: the procedure's type accepts what the application's gives.</summary>
        Parameters,
    }
}
