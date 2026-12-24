using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Cli.Output;

/// <summary>
/// What <c>haruspex explain</c> prints: text for a person, or (<c>--json</c>) one JSON document for tools, an editor's extension
/// or a review bot. The JSON's shape is specified by schemas/haruspex.explain.schema.json, which each document names, and is
/// versioned there: a field may be added, but one is removed or changes meaning only with a new version. Each document is
/// checked against it before it is written (docs/decisions/0164-every-file-haruspex-writes-is-checked-against-its-schema.md).
/// It uses the IR's vocabulary, its codes and its path syntax, so a tool that reads the IR reads it too. Written with
/// <see cref="Utf8JsonWriter"/>, which needs no reflection, so Native AOT compiles it as it is.
/// </summary>
/// <param name="document">The IR explained.</param>
/// <param name="sources">The SQL each reference points at, when it is at hand.</param>
/// <param name="json">Whether to write JSON rather than text.</param>
/// <param name="schema">The address of the schema each JSON document names, the build's (<see cref="SchemaAddress"/>).</param>
/// <param name="schemas">The schemas a JSON document is checked against before it is written (<see cref="OwnSchemas"/>).</param>
internal sealed class ExplainWriter(IrDocument document, ExplainSources sources, bool json, string schema, OwnSchemas schemas)
{
    /// <summary>The JSON's version, which a tool checks.</summary>
    public const int Version = 1;

    /// <summary>
    /// Why a JSON document wasn't written, since it would break its schema (<see cref="CliCodes.NotConformant"/>); null while every
    /// one has been. Once one is refused, no other is written.
    /// </summary>
    public Diagnostic? Refusal { get; private set; }

    private static readonly JsonWriterOptions Options = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>One field in full: its value, the columns it is read from, each reason with where it applied, and what changes it.</summary>
    public void Field(string target, IrFieldPlace place, TextWriter output)
    {
        if (json)
        {
            Json(output, w =>
            {
                w.WriteString("object", target);
                w.WriteStartArray("fields");
                FieldJson(w, place, full: true);
                w.WriteEndArray();
            });
            return;
        }

        var field = place.Field;
        Say(output, $"{target} {place.Path}: {IrClaimText.Value(field.Type, field.Nullable)}{Presence(field)}");
        if (field.Unnamed && IrKeyedRow.Unnamed(document.Types[place.TypeName]) is { } columns)
            Say(output, "  no name: " + IrKeyedRow.Explanation(columns));
        Steps(output, field.From, field.NullableBecause, baseline: false, "  ");
        if (IrSurprises.TypeDiffers(field) && field.Type is IrScalar { Sql: { } own })
            Say(output, $"  type {own}: what it is computed with makes it another type than its column's");
        if (field.Type is IrUnknownType unknown)
        {
            Say(output, $"  unknown {IrWireNames.Of(unknown.Reason)}: {IrReasons.Text(unknown.Reason)}");
            foreach (var found in Unknowns(place))
            {
                Say(output, $"    at {found.At}: {found.Detail}");
                Shown(output, found.At, baseline: false, "    ");
            }
        }
        else
        {
            // A known type whose nullability rests on an unknown given to a variable or column it reads (decision 0223).
            foreach (var found in Unknowns(place))
            {
                Say(output, $"  may be null for an unknown ({IrWireNames.Of(found.Reason)}): {IrReasons.Text(found.Reason)}");
                Say(output, $"    at {found.At}: {found.Detail}");
                Shown(output, found.At, baseline: false, "    ");
            }
        }

        if (field.Presence == IrPresence.Optional)
            Say(output, "  absent: " + IrFieldText.LeftOutWhateverItsValue(document, field));
        else if (IrSurprises.AbsentWhenNull(field))
            Say(output, "  absent when null: " + IrFieldText.KeyLeftOutWhenNull);

        if (Override(place) is { } claim)
            Say(output, $"  declared {IrWireNames.Of(claim.Setting)} in the config file{(claim.Why is { } why ? $": {why}" : "")}");
        if (field.Sides is { } sides)
        {
            var (fromBaseline, fromCandidate) = Each(sides);
            Side(output, fromBaseline, baseline: true);
            Side(output, fromCandidate, baseline: false);
            Say(output, $"  combined: {Combined(field)}");
        }
        else if (document.Source.Baseline is not null)
        {
            Say(output, $"  both databases ({sources.SourceOf(baseline: true)} and {sources.SourceOf(baseline: false)}) give it exactly as it is");
        }

        foreach (var way in IrWaysOut.Of(document, place.TypeName, field))
            WayOut(output, way, "  ");
        foreach (var code in Codes(field))
            Say(output, $"  page {code}: {IrReasons.Page(code)}");
    }

    /// <summary>
    /// A derivation's steps: each column the value is read from, then each rule with where it applied, the line of SQL under each
    /// when it is at hand. A <c>nullable-column</c> reason names its column, which is shown where the column is declared.
    /// </summary>
    private void Steps(TextWriter output, EquatableArray<IrSourceColumn> from, EquatableArray<IrNullReason> because, bool baseline, string indent)
    {
        foreach (var column in from)
        {
            Say(output, $"{indent}from {column.Column}{(column.Sql is { } sql ? $" ({sql})" : "")}, declared at {column.At}");
            Shown(output, column.At, baseline, indent + "  ");
        }

        foreach (var reason in because)
        {
            // What made it so there, where the reason says (a JSON path's steps, IR 0.29).
            Say(output, $"{indent}null {IrWireNames.Of(reason.Rule)} at {reason.At}: {IrReasons.Text(reason.Rule)}{(reason.Detail is { } detail ? ": " + detail : "")}");
            Shown(output, Located(reason, from), baseline, indent + "  ");
        }
    }

    /// <summary>The line a reference points at, under it, when it is at hand; nothing otherwise.</summary>
    private void Shown(TextWriter output, string at, bool baseline, string indent)
    {
        if (sources.Line(at, baseline) is { } line)
            Say(output, $"{indent}| {line.Trim().Replace('\t', ' ')}");
    }

    /// <summary>Where a reason applied: its own location, or for a column it names, where that column is declared.</summary>
    private static string Located(IrNullReason reason, EquatableArray<IrSourceColumn> from) =>
        from.FirstOrDefault(c => c.Column == reason.At)?.At ?? reason.At;

    /// <summary>One database's side of a combined field, labelled with its source, and its own derivation.</summary>
    private void Side(TextWriter output, IrFieldSide? side, bool baseline)
    {
        var name = baseline ? "baseline" : "candidate";
        var source = sources.SourceOf(baseline);
        if (side is null)
        {
            Say(output, $"  {name} ({source}): doesn't return the key");
            return;
        }

        Say(output, $"  {name} ({source}): {side.Sql ?? "no one SQL type recorded"}, {IrWireNames.Of(side.Presence)}, {(side.NullableBecause.Count == 0 ? "never null" : "may be null")}");
        if (baseline && BaselineSaysNoSources)
            Say(output, "    the baseline was read from an IR that doesn't say where its fields came from");
        Steps(output, side.From, side.NullableBecause, baseline, "    ");
    }

    /// <summary>
    /// Whether the baseline says nothing of where any field came from while the candidate does: it was given as an IR file that
    /// records no field's source columns, so it has no derivations to show.
    /// </summary>
    private bool BaselineSaysNoSources
    {
        get
        {
            var sides = document.Types.Values.SelectMany(t => t.Fields).Select(f => f.Sides).OfType<IrFieldSides>().Select(Each).ToList();
            return sides.Any(s => s.Candidate is { From.Count: > 0 }) && !sides.Any(s => s.Baseline is { From.Count: > 0 });
        }
    }

    /// <summary>A combined field's two sides, null for the one whose database doesn't return the key, which <c>explain</c> says.</summary>
    private static (IrFieldSide? Baseline, IrFieldSide? Candidate) Each(IrFieldSides sides) => sides switch
    {
        IrBaselineOnly only => (only.Baseline, null),
        IrCandidateOnly only => (null, only.Candidate),
        IrBothSides both => (both.Baseline, both.Candidate),
    };

    /// <summary>The unknowns at the field's place, with their detail and where.</summary>
    private IEnumerable<IrUnknown> Unknowns(IrFieldPlace place)
    {
        var type = document.Types[place.TypeName];
        if (type.Identity is not { } identity)
            return [];
        var path = identity.Path + KeyOf(type, place.Field);
        return document.Unknowns.Where(u => u.Object == identity.Object && u.Path == path);
    }

    /// <summary>A field's segment in its type's paths: its key, or its place for a column without a name (<c>[#2]</c>).</summary>
    private static string KeyOf(IrObjectType type, IrField field) =>
        IrPath.Key(field, type.Fields.Select((f, i) => (f, i)).FirstOrDefault(p => ReferenceEquals(p.f, field)).i);

    /// <summary>
    /// The key <c>""</c> of a row, as a reader by name receives it (<see cref="IrKeyedRow"/>): what it holds and why, then each column
    /// without a name in full; as JSON, one document whose fields are those columns.
    /// </summary>
    public void Keyed(string target, string path, IReadOnlyList<IrFieldPlace> columns, TextWriter output)
    {
        // One document, whose fields are the columns in full, as one field's is: several documents in a row would not be one
        // JSON text, and a tool reading standard output as one would fail.
        if (json)
        {
            Json(output, w =>
            {
                w.WriteString("object", target);
                w.WriteStartArray("fields");
                foreach (var column in columns)
                    FieldJson(w, column, full: true);
                w.WriteEndArray();
            });
            return;
        }

        var keyed = IrKeyedRow.Unnamed(document.Types[columns[0].TypeName]);
        if (keyed is { } columnsKeyed)
        {
            var key = IrKeyedRow.Field(columnsKeyed);
            Say(output, $"{target} {path}: {IrClaimText.Value(key.Type, key.Nullable)}");
            Say(output, "  " + IrKeyedRow.Explanation(columnsKeyed));
        }

        foreach (var column in columns)
            Field(target, column, output);
    }

    /// <summary>A field of a type that belongs to no one object, named by the type; every field that is a surprise when none is named.</summary>
    public void Type(string name, IrField? field, TextWriter output)
    {
        var places = document.Types[name].Fields.Select((f, i) => new IrFieldPlace(name, f, IrPath.Render([IrPath.Field(f, i)]))).ToList();
        if (field is not null)
            Field(name, places.First(p => p.Field == field), output);
        else
            Surprises(name, places, [], null, output);
    }

    /// <summary>Every field of an object that is a surprise, a line each, and its unknowns.</summary>
    public void Object(IrObject obj, TextWriter output) =>
        Surprises(obj.Id, IrFieldPlaces.Fields(document, obj), [.. document.Unknowns.Where(u => u.Object == obj.Id)], Results(obj), output);

    /// <summary>
    /// What is said of an object whose results no column gives, or not all of them: that they are unknown, that they are declared, or
    /// that they include a callee's declared ones, and where the declaration is; and whether that is all of them. Null where they
    /// are inferred.
    /// </summary>
    private (string Text, bool All)? Results(IrObject obj)
    {
        if (obj.Results is null)
            return ("its result sets are unknown.", true);
        var claims = document.Overrides.Where(o => o.Object == obj.Id && o is { Path: "results", Setting: IrOverrideSetting.Results }).ToList();
        if (claims.Count == 0)
            return null;
        if (claims.FirstOrDefault(c => c.Via is null) is { } own)
            return ($"its results are declared, not inferred, {Declared([obj.Id])}{(own.Why is { } why ? $": {why}" : ".")}", true);
        List<string> callees = [.. claims.Select(c => c.Via).OfType<string>().Distinct(StringComparer.Ordinal)];
        return ($"its results include those of {EnglishList.Of(callees)}, declared, not inferred, {Declared(callees)}.", false);

        static string Declared(List<string> ids) =>
            $"under {EnglishList.Of([.. ids.Select(id => new IrConfigEntry(id, null, IrOverrideSetting.Results).Place)])} in the config file, or in the SQL (haruspex.results)";
    }

    /// <summary>A parameter: its declared type, and that a caller may pass it as null.</summary>
    public void Parameter(IrObject obj, IrParameter parameter, TextWriter output)
    {
        if (json)
        {
            Json(output, w =>
            {
                w.WriteString("object", obj.Id);
                w.WriteStartObject("parameter");
                w.WriteString("name", parameter.Name);
                w.WriteString("value", IrClaimText.Value(parameter.Type, nullable: !parameter.RefusesNull));
                if (parameter.Type is IrScalar { Sql: { } sql })
                    w.WriteString("sql", sql);
                w.WriteBoolean("hasDefault", parameter.HasDefault);
                w.WriteBoolean("output", parameter.IsOutput);

                // A default that is a NULL it refuses (IR 0.45), so a caller may not leave it out.
                if (parameter.DefaultRefused)
                    w.WriteBoolean("defaultRefused", true);

                // What a NULL argument does (IR 0.43): each error that refuses it, or why it isn't refused where the body tests it.
                w.WriteBoolean("refusesNull", parameter.RefusesNull);
                if (parameter.RefusesNull)
                {
                    w.WriteStartArray("refusedBy");
                    foreach (var refusal in parameter.RefusedBy)
                    {
                        w.WriteStartObject();
                        w.WriteString("at", refusal.At);
                        w.WriteString("error", refusal.Error);
                        Line(w, refusal.At, baseline: false);
                        w.WriteEndObject();
                    }

                    w.WriteEndArray();
                }

                if (parameter.AcceptedBecause.Count > 0)
                    Reasons(w, "acceptedBecause", parameter.AcceptedBecause, [], baseline: false);

                // Its JSON (IR 0.49): inferred from what the body reads, or the use that stops that.
                if (parameter.InferredContent is { } inferred)
                    w.WriteString("inferredContent", IrClaimText.Type(inferred));
                if (parameter.ContentNotInferred is { } stopped)
                {
                    w.WriteStartObject("contentNotInferred");
                    w.WriteString("because", IrWireNames.Of(stopped.Because));
                    w.WriteString("detail", stopped.Detail);
                    w.WriteString("at", stopped.At);
                    Line(w, stopped.At, baseline: false);
                    w.WriteEndObject();
                }

                w.WriteEndObject();
            });
            return;
        }

        Say(output, $"{obj.Id} {parameter.Name}: {IrClaimText.Value(parameter.Type, nullable: !parameter.RefusesNull)}");
        var leftOut = parameter.MayBeLeftOut ? ", or leave it out for its default"
            : parameter.HasDefault ? ", nor leave it out: its default is NULL, which fails the call as a NULL sent does"
            : "";
        if (!parameter.RefusesNull)
        {
            Say(output, $"  a parameter of {obj.Id}, which is defined at {obj.At}; a caller may pass it as null{leftOut}");
        }
        else
        {
            Say(output, $"  a parameter of {obj.Id}, which is defined at {obj.At}; a null argument fails every call, so a caller may not pass one{leftOut}");
            foreach (var refusal in parameter.RefusedBy)
            {
                Say(output, $"  refused by {refusal.Error} at {refusal.At}");
                Shown(output, refusal.At, baseline: false, "    ");
            }
        }

        Steps(output, [], parameter.AcceptedBecause, baseline: false, "  ");
        if (parameter.IsOutput)
            Say(output, "  an OUTPUT parameter: the procedure may set it, and its function returns the value it ends with, which may be null");
        if (parameter.Type is IrUnknownType unknown)
            Say(output, $"  unknown {IrWireNames.Of(unknown.Reason)}: {IrReasons.Text(unknown.Reason)}");
        if (parameter.InferredContent is { } content)
            Say(output, $"  holds JSON inferred from what the body reads, and what the procedures and functions it passes it to whole read: {IrClaimText.Type(content)}; a value is refused only where a read certain to run fails on it, or no read keeps it");
        if (parameter.ContentNotInferred is { } why)
        {
            Say(output, $"  the body reads it as JSON, but its JSON isn't inferred ({IrWireNames.Of(why.Because)}) at {why.At}: {why.Detail}");
            Shown(output, why.At, baseline: false, "    ");
            Say(output, why.Because switch
            {
                IrNotInferredBecause.OtherUse => "  to have it inferred, make every use of it a JSON read (OPENJSON, JSON_VALUE or JSON_QUERY with a literal path of keys), or declare its schema under \"parameters\" in the config file",
                // The note names the callee and its own reason; a callee outside the project, or SQL Server's own, can't be changed.
                IrNotInferredBecause.Callee => "  to have it inferred, change the call or the callee where the note says what stops it (the callee, its parameter's type, OUTPUT, a cycle), or declare its schema under \"parameters\" in the config file",
                IrNotInferredBecause.IsJsonTest => "  to have it inferred, remove the ISJSON test, since OPENJSON, JSON_VALUE and JSON_QUERY fail on text that isn't JSON themselves (13609), or declare its schema under \"parameters\" in the config file",
                _ => "  to have it inferred, give each path into it as a literal of keys alone, or declare its schema under \"parameters\" in the config file",
            });
        }

        foreach (var code in parameter.AcceptedBecause.Select(r => IrWireNames.Of(r.Rule)).Distinct())
            Say(output, $"  page {code}: {IrReasons.Page(code)}");
    }

    private void Surprises(string target, IReadOnlyList<IrFieldPlace> places, IReadOnlyList<IrUnknown> unknowns, (string Text, bool All)? results, TextWriter output)
    {
        var surprises = places.Where(p => IrSurprises.Of(p.Field)).ToList();
        if (json)
        {
            Json(output, w =>
            {
                w.WriteString("object", target);
                w.WriteStartArray("fields");
                foreach (var place in surprises)
                    FieldJson(w, place, full: false);
                w.WriteEndArray();
                w.WriteStartArray("unknowns");
                foreach (var unknown in unknowns)
                {
                    w.WriteStartObject();
                    w.WriteString("path", unknown.Path);
                    Code(w, "reason", IrWireNames.Of(unknown.Reason), IrReasons.Text(unknown.Reason));
                    w.WriteString("detail", unknown.Detail);
                    w.WriteString("at", unknown.At);
                    var ways = IrWaysOut.Of(document, unknown);
                    w.WriteStartArray("waysOut");
                    foreach (var way in ways)
                        w.WriteStringValue(way.Text);
                    w.WriteEndArray();
                    ConfigPath(w, ways);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
            });
            return;
        }

        if (results is null && surprises.Count == 0 && unknowns.Count == 0)
        {
            Say(output, $"{target}: every field is what its columns declare.");
            return;
        }

        if (results is { } said)
            Say(output, $"{target}: {said.Text}");
        if (results is null || (!results.Value.All && surprises.Count > 0))
        {
            Say(output, surprises.Count switch
            {
                0 => $"{target}: no field differs from what its columns declare.",
                1 => $"{target}: 1 field differs from what its columns declare.",
                var n => $"{target}: {n} fields differ from what their columns declare.",
            });
        }

        var width = surprises.Count == 0 ? 0 : surprises.Max(p => p.Path.Length);
        foreach (var place in surprises)
            Say(output, $"  {place.Path.PadRight(width)}  {Summary(place.Field)}");
        foreach (var unknown in unknowns)
        {
            Say(output, $"  unknown {unknown.Path} ({IrWireNames.Of(unknown.Reason)}) at {unknown.At}: {unknown.Detail}");

            // A field's ways out are said with the field; what the object returns, and a value no field is, has no other place.
            if (IsField(places, unknown))
                continue;
            foreach (var way in IrWaysOut.Of(document, unknown))
                WayOut(output, way, "    ");
        }

        if (surprises.Count > 0)
            Say(output, $"Run haruspex explain {IrFieldPlaces.ShellWord(target)} <field> for a field in full.");
    }

    /// <summary>
    /// A line of text, with every control character in it written as an escape (<see cref="Visible"/>): a SQL line, a name or an
    /// unknown's detail may hold one, and printed raw an escape character would drive the terminal.
    /// </summary>
    private static void Say(TextWriter output, string line) => output.WriteLine(Visible.Of(line));

    /// <summary>A field's surprises on one line: <c>may be null: unmatched-row, empty-aggregate</c>.</summary>
    private static string Summary(IrField field)
    {
        var parts = new List<string>();
        if (field.Type is IrUnknownType unknown)
            parts.Add("unknown: " + IrWireNames.Of(unknown.Reason));
        if (IrSurprises.TypeDiffers(field) && field.Type is IrScalar { Sql: { } sql })
            parts.Add($"{sql}, not its column's type");
        if (IrSurprises.Reasons(field) is { Count: > 0 } reasons)
            parts.Add("may be null: " + string.Join(", ", reasons.Select(r => IrWireNames.Of(r.Rule)).Distinct()));
        if (field.Presence == IrPresence.Optional)
            parts.Add("may be left out");
        else if (IrSurprises.AbsentWhenNull(field))
            parts.Add("left out when null");
        return string.Join("; ", parts);
    }

    private void FieldJson(Utf8JsonWriter w, IrFieldPlace place, bool full)
    {
        var field = place.Field;
        w.WriteStartObject();
        w.WriteString("path", place.Path);
        w.WriteString("type", place.TypeName);
        if (field.Unnamed)
            w.WriteBoolean("unnamed", true);
        w.WriteString("value", IrClaimText.Value(field.Type, field.Nullable));
        if (field.Type is IrScalar { Sql: { } sql })
            w.WriteString("sql", sql);
        w.WriteBoolean("nullable", field.Nullable);
        w.WriteString("presence", IrWireNames.Of(field.Presence));
        w.WriteBoolean("surprise", IrSurprises.Of(field));
        w.WriteBoolean("typeDiffers", IrSurprises.TypeDiffers(field));
        From(w, "from", field.From, baseline: false);
        Reasons(w, "nullableBecause", field.NullableBecause, field.From, baseline: false);
        if (field.Type is IrUnknownType unknown)
            Code(w, "unknown", IrWireNames.Of(unknown.Reason), IrReasons.Text(unknown.Reason));
        // Why a key that may be left out whatever its value may be, as the text's "absent" says it.
        if (field.Presence == IrPresence.Optional)
            w.WriteString("absent", IrFieldText.LeftOutWhateverItsValue(document, field));
        if (full)
        {
            if (Override(place) is { } claim)
            {
                w.WriteStartObject("override");
                w.WriteString("setting", IrWireNames.Of(claim.Setting));
                if (claim.Why is { } why)
                    w.WriteString("why", why);
                w.WriteEndObject();
            }

            if (field.Sides is { } sides)
            {
                w.WriteStartObject("sides");
                var (fromBaseline, fromCandidate) = Each(sides);
                SideJson(w, "baseline", fromBaseline, baseline: true);
                SideJson(w, "candidate", fromCandidate, baseline: false);
                w.WriteEndObject();
            }
            else if (document.Source.Baseline is not null)
            {
                w.WriteBoolean("sameInBoth", true);
            }

            w.WriteStartArray("waysOut");
            var ways = IrWaysOut.Of(document, place.TypeName, field);
            foreach (var way in ways)
                w.WriteStringValue(way.Text);
            w.WriteEndArray();
            ConfigPath(w, ways);
        }

        w.WriteString("explain", IrFieldPlaces.Command(document, place.TypeName, field));
        w.WriteEndObject();
    }

    private void SideJson(Utf8JsonWriter w, string name, IrFieldSide? side, bool baseline)
    {
        if (side is null)
        {
            w.WriteNull(name);
            return;
        }

        w.WriteStartObject(name);
        w.WriteString("source", sources.SourceOf(baseline));
        if (side.Sql is { } sql)
            w.WriteString("sql", sql);
        w.WriteString("presence", IrWireNames.Of(side.Presence));
        w.WriteBoolean("nullable", side.NullableBecause.Count > 0);
        if (baseline)
            w.WriteBoolean("derived", !BaselineSaysNoSources);
        From(w, "from", side.From, baseline);
        Reasons(w, "nullableBecause", side.NullableBecause, side.From, baseline);
        w.WriteEndObject();
    }

    private void From(Utf8JsonWriter w, string name, IEnumerable<IrSourceColumn> from, bool baseline)
    {
        w.WriteStartArray(name);
        foreach (var column in from)
        {
            w.WriteStartObject();
            w.WriteString("column", column.Column);
            if (column.Sql is { } sql)
                w.WriteString("sql", sql);
            w.WriteString("at", column.At);
            Line(w, column.At, baseline);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    private void Reasons(Utf8JsonWriter w, string name, IEnumerable<IrNullReason> reasons, EquatableArray<IrSourceColumn> from, bool baseline)
    {
        w.WriteStartArray(name);
        foreach (var reason in reasons)
        {
            w.WriteStartObject();
            Code(w, "rule", IrWireNames.Of(reason.Rule), IrReasons.Text(reason.Rule), inline: true);
            w.WriteString("at", reason.At);
            if (reason.Detail is { } detail)
                w.WriteString("detail", detail);
            Line(w, Located(reason, from), baseline);
            w.WriteBoolean("declared", IrSurprises.IsDeclared(reason.Rule));
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>The line of SQL a reference points at, as <c>line</c>, when it is at hand; left out otherwise.</summary>
    private void Line(Utf8JsonWriter w, string at, bool baseline)
    {
        if (sources.Line(at, baseline) is { } line)
            w.WriteString("line", line.Trim());
    }

    /// <summary>A code, with its text and its page: as an object of its own, or <paramref name="inline"/> in the one being written.</summary>
    private static void Code(Utf8JsonWriter w, string name, string code, string text, bool inline = false)
    {
        if (!inline)
            w.WriteStartObject(name);
        w.WriteString(inline ? name : "code", code);
        w.WriteString("text", text);
        w.WriteString("page", IrReasons.Page(code));
        if (!inline)
            w.WriteEndObject();
    }

    /// <summary>
    /// One JSON document, written to <paramref name="output"/> once it is shown to conform to its schema; when it isn't, nothing
    /// is, and <see cref="Refusal"/> says why.
    /// </summary>
    private void Json(TextWriter output, Action<Utf8JsonWriter> body)
    {
        if (Refusal is not null)
            return;
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, Options))
        {
            w.WriteStartObject();
            w.WriteString("$schema", schema);
            w.WriteNumber("version", Version);
            // Every IR this haruspex reads can say where a field came from; the key stays for the report's readers.
            w.WriteBoolean("derived", true);
            body(w);
            w.WriteEndObject();
        }

        var text = Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
        Refusal = OwnSchemas.Refusal(schemas.Explain, "explain's JSON", text, "Nothing is written to standard output.");
        if (Refusal is null)
            output.Write(text);
    }

    private IrOverride? Override(IrFieldPlace place)
    {
        var type = document.Types[place.TypeName];
        if (type.Identity is not { } identity)
            return null;
        var path = identity.Path + KeyOf(type, place.Field);
        return document.Overrides.FirstOrDefault(o => o.Object == identity.Object && o.Path == path);
    }

    private static string Presence(IrField field) => field.Presence switch
    {
        IrPresence.OmittedWhenNull when field.Nullable => ", left out when null",
        IrPresence.Optional => ", may be left out",
        _ => "",
    };

    /// <summary>
    /// How a combined field was made from the two: as wide as both, so the application accepts what either returns. A side left
    /// out when null may be null and the combined key never is: the reading says why, or the two lines would seem to disagree.
    /// </summary>
    private static string Combined(IrField field) =>
        $"{field.Type switch { IrScalar { Sql: { } sql } => sql, var other => IrClaimText.Type(other) }}, {IrWireNames.Of(field.Presence)}, "
        + (field.Nullable ? "null where either may be" : "never null in either")
        + (!field.Nullable && LeftOutWhenNull(field.Sides) ? ", since SQL Server leaves the key out where its value is null" : "")
        + ": as wide as both, so the application accepts what either database returns";

    /// <summary>Whether a side's key may be null and is left out when it is, so that side never sends it as null.</summary>
    private static bool LeftOutWhenNull(IrFieldSides? sides) =>
        sides is not null
        && Each(sides) is var (baseline, candidate)
        && new[] { baseline, candidate }.Any(s => s is { Presence: IrPresence.OmittedWhenNull, NullableBecause.Count: > 0 });

    /// <summary>A way out, and under it the config file's entry that it is, with the file's name.</summary>
    private void WayOut(TextWriter output, IrWayOut way, string indent)
    {
        Say(output, $"{indent}to change it: {way.Text}");
        if (way.Entry is { } entry)
            Say(output, $"{indent}  in {sources.ConfigFile}: {entry.Place}");
    }

    /// <summary>The config file's entry the ways out name, which is one place whatever is set there; left out where they name none.</summary>
    private static void ConfigPath(Utf8JsonWriter w, IEnumerable<IrWayOut> ways)
    {
        if (ways.Select(way => way.Entry).OfType<IrConfigEntry>().FirstOrDefault() is { } entry)
            w.WriteString("configPath", entry.Place);
    }

    /// <summary>Whether an unknown is one of the object's fields, which explain gives in full by its name.</summary>
    private bool IsField(IEnumerable<IrFieldPlace> places, IrUnknown unknown) =>
        places.Any(p => document.Types[p.TypeName] is { Identity: { } identity } type && identity.Path + KeyOf(type, p.Field) == unknown.Path);

    private static IEnumerable<string> Codes(IrField field) =>
        field.NullableBecause.Select(r => IrWireNames.Of(r.Rule))
            .Concat(field.Type is IrUnknownType unknown ? [IrWireNames.Of(unknown.Reason)] : [])
            .Distinct(StringComparer.Ordinal);
}
