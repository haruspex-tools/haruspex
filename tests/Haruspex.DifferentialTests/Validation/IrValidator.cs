using System.Data.SqlTypes;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests.Validation;

/// <summary>
/// Checks a procedure's real output against the IR inferred for it, claim by claim.
/// </summary>
/// <remarks>
/// It reads the IR directly and never goes through an emitter, so it cannot share an emitter's mistakes: a
/// wrong Zod mapping would otherwise pass its own test. It checks only what the IR claims: that a non-null
/// field is never null, that each key present is one the type has and each key that must be there is, that a
/// result said always to be present is, that each scalar has the form its kind claims, and that each scalar keeps
/// its facets (lengths, digits, bounds and value sets; see <see cref="FacetProblem"/>). It does not check what
/// the IR leaves open, such as fractional-second precision.
/// </remarks>
public static partial class IrValidator
{
    public static ValidationReport Validate(IrDocument document, string procedure, IReadOnlyList<ObservedResultSet> results)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(results);
        var target = document.Objects.SingleOrDefault(o => o.Id == procedure)
            ?? throw new ArgumentException($"The IR has no object {procedure}.", nameof(procedure));

        var run = new Run(document, procedure);

        // Results that cannot be listed claim nothing, so any output is consistent with them.
        if (target.Results is not { } claimed)
            return run.Report();

        // A result whose statement may not run (not-run) may be missing altogether, and only results after which every one
        // may be missing too have the reason, so the sets that arrive are the first ones listed (IR 0.6).
        var fewest = claimed.TakeWhile(r => !r.MissingBecause.Any(a => a.Rule == IrNullRule.NotRun)).Count();
        if (results.Count > claimed.Count || results.Count < fewest)
        {
            var expected = fewest == claimed.Count ? $"{claimed.Count}" : $"{fewest} to {claimed.Count}";
            run.Violation("results", $"{expected} result set(s)", results.Count.ToString(CultureInfo.InvariantCulture));
            return run.Report();
        }

        for (var i = 0; i < claimed.Count; i++)
        {
            var path = $"results[{i}]";
            if (i >= results.Count)
                run.Missing(path);
            else if (claimed[i].Encoding == IrEncoding.Json)
                run.JsonResult(claimed[i], results[i], path);
            else
                run.RowsetResult(claimed[i], results[i], path);
        }

        return run.Report();
    }

    /// <summary>
    /// A field's key in the paths the validator and its coverage write: its name as it is, or its place (<c>[#2]</c>) for a column
    /// without a name (decision 0159).
    /// </summary>
    internal static string KeyOf(IrField field, int position) => field.Name ?? IrPath.Render([new IrPathColumn(position + 1)]);

    private sealed class Run(IrDocument document, string procedure)
    {
        private readonly List<Violation> violations = [];
        private readonly HashSet<(string, Seen)> seen = [];
        private readonly HashSet<(string, string)> edges = [];

        public ValidationReport Report() => new(violations, seen, edges);

        /// <summary>Checks a non-null scalar's facets, recording a violation and the edges it reaches.</summary>
        private void Facets(IrScalar scalar, ScalarValue value, string path, string general)
        {
            if (FacetProblem(scalar, value, e => edges.Add((general, e))) is { } claim)
                Violation(path, claim, value.Describe());
        }

        public void Violation(string path, string claim, string value, string? text = null) => violations.Add(new Violation(procedure, path, claim, value) { Text = text });

        /// <summary>A result set that did not arrive, which only a result that may not run may do: absent, for the coverage.</summary>
        public void Missing(string path) => seen.Add((path, Seen.Absent));

        // ---- JSON -----------------------------------------------------------------------------------

        public void JsonResult(IrResult result, ObservedResultSet set, string path)
        {
            // FOR JSON returns one column, and splits long output over several rows, which the caller joins.
            if (set.Columns.Count != 1)
            {
                Violation(path, "a FOR JSON result of one column", $"{set.Columns.Count} columns");
                return;
            }

            if (set.Rows.Count == 0)
            {
                seen.Add((path, Seen.Absent));
                if (!result.AbsentBecause.Any(a => a.Rule == IrNullRule.NoRows))
                    Violation(path, "a result that has a row whenever it runs", "(absent: no rows)");
                return;
            }

            var text = new StringBuilder();
            foreach (var row in set.Rows)
                text.Append(row[0] as string);

            JsonDocument json;
            try
            {
                json = JsonDocument.Parse(text.ToString());
            }
            catch (JsonException e)
            {
                Violation(path, "valid JSON", $"{Shorten(text.ToString())} ({e.Message})");
                return;
            }

            using (json)
            {
                seen.Add((path, Seen.Value));

                // Its objects are the query's rows: the items of its array, or one object without the array wrapper (IR 0.8).
                if (result.Type is not IrUnknownType)
                    Cardinality(result, json.RootElement.ValueKind == JsonValueKind.Array ? json.RootElement.GetArrayLength() : 1, path);
                Json(result.Type, json.RootElement, path, path);
            }
        }

        /// <summary>
        /// Checks the number of rows a result returned against its cardinality (IR 0.8), and records reaching one row, the
        /// bound, for the coverage. A JSON result with no row is checked as absent, before this.
        /// </summary>
        private void Cardinality(IrResult result, int rows, string path)
        {
            if (result.Cardinality == IrCardinality.Many)
                return;
            if (rows == 1)
                edges.Add((path, "one row"));
            if (rows > 1 || (result.Cardinality == IrCardinality.One && rows != 1))
                Violation(path, result.Cardinality == IrCardinality.One ? "exactly one row" : "at most one row", $"{rows.ToString(CultureInfo.InvariantCulture)} rows");
        }

        /// <param name="path">The path with array indexes, for messages.</param>
        /// <param name="general">The path with <c>[]</c> for array items, for <see cref="Seen"/>.</param>
        private void Json(IrType type, JsonElement value, string path, string general)
        {
            switch (type)
            {
                case IrUnknownType:
                    return;
                case IrRef reference:
                    // A recursive type's cases are counted by its name, whatever the depth (Coverage does the same).
                    var objectType = document.Types[reference.Name];
                    JsonObject(objectType, value, path, objectType.Recursive ? $"<{reference.Name}>" : general);
                    return;
                case IrArray array:
                    JsonArray(array, value, path, general);
                    return;
                case IrTuple tuple:
                    JsonTuple(tuple, value, path, general);
                    return;
                case IrRecord record:
                    JsonRecord(record, value, path, general);
                    return;
                case IrUnion union:
                    JsonUnion(union, value, path, general);
                    return;
                case IrJsonText text:
                    if (value.ValueKind != JsonValueKind.String || !ParsesAsJson(value.GetString()!))
                        Violation(path, HoldingJson, Shorten(value.GetRawText()), value.ValueKind is JsonValueKind.String ? value.GetString() : null);
                    else if (text.Content is { } content)
                        Content(content, value.GetString()!, path, general);
                    return;
                case IrAnyJson any:
                    // Any JSON value is one, and narrowed, an object or an array.
                    if (any.ObjectOrArray && value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                        Violation(path, "a JSON object or array", Shorten(value.GetRawText()));
                    return;
                case IrScalar scalar:
                    if (JsonScalarProblem(scalar, value) is { } claim)
                        Violation(path, claim, value.GetRawText());
                    else if (ScalarValue.FromJson(scalar, value) is { } facetValue)
                        Facets(scalar, facetValue, path, general);
                    return;
                default:
                    throw new InvalidOperationException($"Unknown IR type {type}.");
            }
        }

        /// <summary>JSON text whose content the IR claims: parsed, and checked against it at <c>path&lt;json&gt;</c>.</summary>
        private void Content(IrType content, string text, string path, string general)
        {
            using var parsed = JsonDocument.Parse(text);
            Json(content, parsed.RootElement, path + "<json>", general + "<json>");
        }

        private void JsonArray(IrArray array, JsonElement value, string path, string general)
        {
            if (value.ValueKind != JsonValueKind.Array)
            {
                Violation(path, "an array", Shorten(value.GetRawText()));
                return;
            }

            var index = 0;
            foreach (var item in value.EnumerateArray())
            {
                var itemPath = $"{path}[{index}]";
                if (item.ValueKind == JsonValueKind.Null)
                {
                    if (!array.ItemsNullable)
                        Violation(itemPath, "array items that are never null", "null");
                    else if (array.Items is not IrUnknownType)
                        SeenNull(array.Items, $"{general}[]");
                }
                else
                {
                    // Recorded only where Coverage asks for it: items that may be null must be seen both ways.
                    if (array.ItemsNullable && array.Items is not IrUnknownType)
                        seen.Add(($"{general}[]", Seen.Value));
                    Json(array.Items, item, itemPath, $"{general}[]");
                }

                index++;
            }

            var count = value.GetArrayLength();
            if (array.MinItems is { } min)
            {
                if (count < min)
                    Violation(path, $"at least {min} item(s)", Shorten(value.GetRawText()));
                else if (count == min)
                    edges.Add((general, $"min items {min}"));
            }

            if (array.MaxItems is { } max)
            {
                if (count > max)
                    Violation(path, $"at most {max} items", Shorten(value.GetRawText()));
                else if (count == max)
                    edges.Add((general, $"max items {max}"));
            }
        }

        /// <summary>A tuple's positions are general paths of their own (<c>[0]</c>, <c>[1]</c>), as each has its own type.</summary>
        private void JsonTuple(IrTuple tuple, JsonElement value, string path, string general)
        {
            if (value.ValueKind != JsonValueKind.Array)
            {
                Violation(path, "an array", Shorten(value.GetRawText()));
                return;
            }

            if (value.GetArrayLength() != tuple.Items.Count)
            {
                Violation(path, $"a tuple of {tuple.Items.Count} elements", Shorten(value.GetRawText()));
                return;
            }

            var index = 0;
            foreach (var item in value.EnumerateArray())
            {
                var element = tuple.Items[index];
                Element(element.Type, element.Nullable, item, $"{path}[{index}]", $"{general}[{index}]");
                index++;
            }
        }

        /// <summary>
        /// A record's keys are data: any key is allowed, and a repeated one too, since json_objectagg writes each
        /// (observed). Its values share the general path <c>{}</c>.
        /// </summary>
        private void JsonRecord(IrRecord record, JsonElement value, string path, string general)
        {
            if (value.ValueKind != JsonValueKind.Object)
            {
                Violation(path, "an object", Shorten(value.GetRawText()));
                return;
            }

            foreach (var property in value.EnumerateObject())
                Element(record.Values, record.ValuesNullable, property.Value, $"{path}.{property.Name}", $"{general}{{}}");
        }

        /// <summary>A value that may be null, at a path where it is always present (a tuple's position, a record's value).</summary>
        private void Element(IrType type, bool nullable, JsonElement value, string path, string general)
        {
            var known = type is not IrUnknownType;
            if (value.ValueKind == JsonValueKind.Null)
            {
                if (!nullable)
                    Violation(path, "a non-null value", "null");
                else if (known)
                    SeenNull(type, general);
                return;
            }

            if (known)
                seen.Add((general, Seen.Value));
            Json(type, value, path, general);
        }

        /// <summary>
        /// A union holds when one variant does. Each is tried in a run of its own, and every variant that holds records
        /// what it saw: the value really is a value of each of them (an ISBN of 13 characters reaches both
        /// <c>nvarchar(60)</c> and <c>char(13)</c>), while a variant it breaks is not counted as seen.
        /// </summary>
        private void JsonUnion(IrUnion union, JsonElement value, string path, string general)
        {
            var held = false;
            foreach (var variant in union.Variants)
            {
                var trial = new Run(document, procedure);
                trial.Json(variant, value, path, general);
                if (trial.violations.Count > 0)
                    continue;
                held = true;
                seen.UnionWith(trial.seen);
                edges.UnionWith(trial.edges);
            }

            if (!held)
                Violation(path, $"one of {union.Variants.Count} types", Shorten(value.GetRawText()));
        }

        private void JsonObject(IrObjectType type, JsonElement value, string path, string general)
        {
            if (value.ValueKind != JsonValueKind.Object)
            {
                Violation(path, "an object", Shorten(value.GetRawText()));
                return;
            }

            var present = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                // FOR JSON keys are compared by case, as JavaScript compares them.
                if (!present.TryAdd(property.Name, property.Value))
                    Violation($"{path}.{property.Name}", "each key at most once", Shorten(property.Value.GetRawText()));
                // An open object (a column's declared JSON) may hold keys it doesn't list, of any value.
                else if (!type.Open && !type.Fields.Any(f => property.Name.Equals(f.Name, StringComparison.Ordinal)))
                    Violation($"{path}.{property.Name}", $"no key {property.Name}: the keys are {string.Join(", ", type.Fields.Select(f => f.Name))}", Shorten(property.Value.GetRawText()));
            }

            // A JSON object's keys all have names: only a rowset's row has a column without one.
            foreach (var (field, name) in type.Fields.Select(f => (f, f.Name ?? throw new InvalidOperationException("A JSON key has a name."))))
            {
                var fieldPath = $"{path}.{name}";
                var fieldGeneral = $"{general}.{name}";
                var known = field.Type is not IrUnknownType;

                if (!present.TryGetValue(name, out var fieldValue))
                {
                    if (field.Presence == IrPresence.Always)
                        Violation(fieldPath, "a key that is always present", "(absent)");
                    else if (known)
                        SeenNull(field.Type, fieldGeneral);
                    continue;
                }

                if (fieldValue.ValueKind == JsonValueKind.Null)
                {
                    if (!field.Nullable)
                        Violation(fieldPath, "a non-null value", "null");
                    else if (field.Presence == IrPresence.OmittedWhenNull)
                        Violation(fieldPath, "a key omitted when null, so never null when present", "null");
                    else if (known)
                        SeenNull(field.Type, fieldGeneral);
                    continue;
                }

                if (known)
                    seen.Add((fieldGeneral, Seen.Value));
                Json(field.Type, fieldValue, fieldPath, fieldGeneral);
            }
        }

        /// <summary>
        /// Records a null at <paramref name="general"/> and, for a nested object, at each field inside it. FOR
        /// JSON leaves an object out when its values are all null (the columns of a left join, say), so a field in
        /// it is never seen null on its own; the object's absence is the data making each of them null.
        /// </summary>
        private void SeenNull(IrType type, string general, HashSet<string>? expanding = null)
        {
            seen.Add((general, Seen.Null));
            if (type is not IrRef reference)
                return;

            // A recursive type's fields are counted by its name, once: an object that refers to itself directly would
            // otherwise never end.
            var objectType = document.Types[reference.Name];
            expanding ??= [];
            if (!expanding.Add(reference.Name))
                return;
            var inner = objectType.Recursive ? $"<{reference.Name}>" : general;
            foreach (var (field, i) in objectType.Fields.Select((f, i) => (f, i)))
            {
                if (field.Type is not IrUnknownType)
                    SeenNull(field.Type, $"{inner}.{KeyOf(field, i)}", expanding);
            }
        }

        // ---- rowsets --------------------------------------------------------------------------------

        public void RowsetResult(IrResult result, ObservedResultSet set, string path)
        {
            seen.Add((path, Seen.Value));
            Cardinality(result, set.Rows.Count, path);
            switch (result.Type)
            {
                case IrUnknownType:
                    return;
                case IrArray { Items: IrRef row }:
                    Rows(document.Types[row.Name].Fields, set, path);
                    return;
                case IrUnion union when union.Variants.All(v => v is IrArray { Items: IrRef }):
                    // A position several statements may fill (IR 0.6): a union of arrays, every row of one set from one
                    // statement, so the set must fit one variant whole, and the one it fits is the one it is checked against.
                    var before = violations.Count;
                    var others = new List<IReadOnlyList<Violation>>();
                    foreach (var variant in union.Variants.Select(v => (IrRef)((IrArray)v).Items))
                    {
                        if (violations.Count > before)
                            others.Add(violations[before..]);
                        violations.RemoveRange(before, violations.Count - before);
                        Rows(document.Types[variant.Name].Fields, set, path);
                        if (violations.Count == before)
                            return;
                    }

                    for (var i = before; i < violations.Count; i++)
                        violations[i] = violations[i] with { OfOtherTypes = others };
                    return;
                default:
                    throw new InvalidOperationException($"A rowset's type should be an array of rows, not {result.Type}.");
            }
        }

        private void Rows(EquatableArray<IrField> fields, ObservedResultSet set, string path)
        {
            // Once for the set, whose columns are known without a row.
            // A column without a name arrives named "" (UnnamedColumnObservationTests) and is matched by its place.
            for (var c = 0; c < set.Columns.Count; c++)
            {
                var unnamed = set.Columns[c].Length == 0 && c < fields.Count && fields[c].Unnamed;
                if (!unnamed && !fields.Any(f => set.Columns[c].Equals(f.Name, StringComparison.Ordinal)))
                    Violation($"{path}[].{set.Columns[c]}", $"no column {set.Columns[c]}: the columns are {string.Join(", ", fields.Select((f, i) => IrPath.Render([IrPath.Field(f, i)])))}", set.Rows.Count > 0 ? Describe(set.Rows[0][c]) : "(no rows)");
            }

            foreach (var (field, i) in fields.Select((f, i) => (f, i)))
            {
                if (Place(field, i, set) < 0)
                    Violation($"{path}[].{KeyOf(field, i)}", "a column that is always present", "(absent)");
            }

            for (var r = 0; r < set.Rows.Count; r++)
            {
                var rowPath = $"{path}[{r}]";
                foreach (var (field, i) in fields.Select((f, i) => (f, i)))
                {
                    var name = KeyOf(field, i);
                    var fieldPath = $"{rowPath}.{name}";
                    var c = Place(field, i, set);
                    if (c < 0 || field.Type is IrUnknownType)
                        continue;

                    var value = set.Rows[r][c];
                    if (value is null)
                    {
                        if (!field.Nullable)
                            Violation(fieldPath, "a non-null value", "null");
                        else
                            seen.Add(($"{path}[].{name}", Seen.Null));
                        continue;
                    }

                    seen.Add(($"{path}[].{name}", Seen.Value));
                    if (RowsetValueProblem(field.Type, value) is { } claim)
                        Violation(fieldPath, claim, Describe(value), claim == HoldingJson ? value as string : null);
                    else if (field.Type is IrJsonText { Content: { } content })
                        Content(content, (string)value, fieldPath, $"{path}[].{name}");
                    else if (field.Type is IrScalar scalar && ScalarValue.FromRowset(value) is { } facetValue)
                        Facets(scalar, facetValue, fieldPath, $"{path}[].{name}");
                }
            }
        }

        // Where a set has a field's column, or -1.
        private static int Place(IrField field, int i, ObservedResultSet set) =>
            field.Name is { } named ? IndexOf(set.Columns, named) : i < set.Columns.Count && set.Columns[i].Length == 0 ? i : -1;

        private static int IndexOf(IReadOnlyList<string> columns, string name)
        {
            for (var i = 0; i < columns.Count; i++)
            {
                if (columns[i].Equals(name, StringComparison.Ordinal))
                    return i;
            }

            return -1;
        }
    }

    // ---- facets -------------------------------------------------------------------------------------

    /// <summary>
    /// What a facet claims, when <paramref name="value"/> breaks it; otherwise null. Each facet is checked in the
    /// unit it states: a length in UTF-16 code units, or in bytes of UTF-8 when the IR says so (and otherwise, for
    /// bytes, only as the upper bound on UTF-16 code units it always is); bounds and digits exactly, from the decimal
    /// text, never through a double; an exact set by equality, a canonical one by the canonical form the IR README defines
    /// (written here from the README, not taken from the front end, so the two are checked against each other), and a set under
    /// a collation ignoring case and trailing spaces, which is what the fixtures' collations ignore. It also reports, through
    /// <paramref name="edge"/>, each edge the value reaches (<see cref="ValidationReport.Edges"/>).
    /// </summary>
    internal static string? FacetProblem(IrScalar scalar, ScalarValue value, Action<string> edge)
    {
        if (scalar.Facets is not { } facets)
            return null;

        // A binary value's length counts its bytes, exactly.
        if (value.Bytes is { } bytes)
        {
            if (facets.Length is { } length)
            {
                if (length.IsFixed ? bytes.Length != length.Value : bytes.Length > length.Value)
                    return $"{(length.IsFixed ? "exactly" : "at most")} {length.Value} bytes ({scalar.Sql})";
                if (bytes.Length == length.Value)
                    edge($"length {length.Value}");
            }

            return null;
        }

        if (value.Text is { } text)
        {
            if (facets.Length is { } length)
            {
                // Code points (a declaration's maxLength, 0.28): a lone surrogate is one, as EnumerateRunes counts it.
                var measure = length switch
                {
                    { Unit: IrLengthUnit.Bytes, Encoding: IrByteEncoding.Utf8 } => Encoding.UTF8.GetByteCount(text),
                    { Unit: IrLengthUnit.CodePoints } => text.EnumerateRunes().Count(),
                    _ => text.Length,
                };
                var exact = length.Unit is IrLengthUnit.Utf16 or IrLengthUnit.CodePoints || length.Encoding is IrByteEncoding.SingleByte or IrByteEncoding.Utf8;
                var unit = length.Unit switch
                {
                    IrLengthUnit.Utf16 => "UTF-16 code units",
                    IrLengthUnit.CodePoints => "code points",
                    _ => length.Encoding == IrByteEncoding.Utf8 ? "UTF-8 bytes" : "characters",
                };
                if (length.IsFixed && exact ? measure != length.Value : measure > length.Value)
                    return $"{(length.IsFixed && exact ? "exactly" : "at most")} {length.Value} {unit} ({scalar.Sql})";
                if (measure == length.Value)
                    edge($"length {length.Value}");
            }

            if (facets.MinLength is { } minLength)
            {
                // In its unit (0.29): code points as EnumerateRunes counts them, a lone surrogate as one, or UTF-16 code units.
                var (measure, unit) = minLength.Unit == IrLengthUnit.CodePoints ? (text.EnumerateRunes().Count(), "code points") : (text.Length, "UTF-16 code units");
                if (measure < minLength.Value)
                    return $"at least {minLength.Value} {unit} ({scalar.Sql})";
                if (measure == minLength.Value)
                    edge($"min length {minLength.Value}");
            }

            if (facets.Values is { } strings)
            {
                var match = strings.Items.FirstOrDefault(i => i.IsString && strings.Match switch
                {
                    IrExactMatch => i.Text.Equals(text, StringComparison.Ordinal),
                    IrPaddedMatch => text.TrimEnd(' ').Equals(i.Text.TrimEnd(' '), StringComparison.Ordinal),
                    IrCanonicalMatch { Fold: var fold } => Canonical(fold, i.Text) == Canonical(fold, text),
                    IrCollationMatch => Loosely(i.Text, text),
                });
                if (match is null)
                    return $"one of {string.Join(", ", strings.Items.Select(i => JsonSerializer.Serialize(i.Text)))} ({IrWireNames.Of(strings.Match)})";
                edge("value " + match.Text);
            }

            return null;
        }

        var number = value.Number!.Value;
        if (facets.Digits is { } digits && (number.Scale > digits.Scale || number.IntegerDigits > digits.Precision - digits.Scale))
            return $"at most {digits.Precision} digits, {digits.Scale} after the point ({scalar.Sql})";

        // The step to the nearest value inside an exclusive bound: the type's scale, or 1 for an integer format.
        var scale = facets.Digits?.Scale ?? (IntegerRange(scalar.Format) is null ? null : 0);
        if (facets.Min is { } min)
        {
            var bound = Exact.Parse(min.Value);
            if (min.Inclusive ? number.CompareTo(bound) < 0 : number.CompareTo(bound) <= 0)
                return $"{(min.Inclusive ? "at least" : "more than")} {min.Value} ({scalar.Sql}; {IrWireNames.Of(min.From.Kind)} {min.From.Ref})";
            if (min.Inclusive ? number.CompareTo(bound) == 0 : scale is { } s && number.CompareTo(bound.Step(s, 1)) == 0)
                edge("min");
        }

        if (facets.Max is { } max)
        {
            var bound = Exact.Parse(max.Value);
            if (max.Inclusive ? number.CompareTo(bound) > 0 : number.CompareTo(bound) >= 0)
                return $"{(max.Inclusive ? "at most" : "less than")} {max.Value} ({scalar.Sql}; {IrWireNames.Of(max.From.Kind)} {max.From.Ref})";
            if (max.Inclusive ? number.CompareTo(bound) == 0 : scale is { } s && number.CompareTo(bound.Step(s, -1)) == 0)
                edge("max");
        }

        if (facets.Values is { } numbers)
        {
            var match = numbers.Items.FirstOrDefault(i => !i.IsString && Exact.Parse(i.Text).CompareTo(number) == 0);
            if (match is null)
                return $"one of {string.Join(", ", numbers.Items.Select(i => i.Text))}";
            edge("value " + match.Text);
        }

        return null;
    }

    // ---- scalars ------------------------------------------------------------------------------------

    /// <summary>
    /// Whether two strings may compare equal under some collation, as a set under one is checked here: without NUL and trailing
    /// spaces, ignoring case, accents and width, and without characters beyond the Basic Multilingual Plane, to which many collations
    /// give no weight: each of these a collation may ignore (observed: FilterValueObservationTests).
    /// The server's own comparison isn't computed, so this is looser than any collation, but still refuses a value that differs in
    /// a letter.
    /// </summary>
    private static bool Loosely(string a, string b) =>
        CultureInfo.InvariantCulture.CompareInfo.Compare(
            Bare(a),
            Bare(b),
            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType) == 0;

    private static string Bare(string text) =>
        string.Concat(text.Where(c => c != '\0' && !char.IsSurrogate(c))).TrimEnd(' ');

    /// <summary>
    /// A string's canonical form under the set's <paramref name="fold"/>, as the IR README defines it: drop the ignored code units, put
    /// each class's name for its units, keep the rest, then drop trailing spaces.
    /// </summary>
    private static string Canonical(IrFold fold, string text)
    {
        var form = new StringBuilder();
        foreach (var unit in text.Where(u => !fold.Ignored.Contains(u, StringComparison.Ordinal)))
            form.Append(fold.Classes.FirstOrDefault(c => c.Value.Contains(unit, StringComparison.Ordinal)).Key ?? unit.ToString());
        return form.ToString().TrimEnd(' ');
    }

    /// <summary>What the scalar claims, when <paramref name="value"/> breaks it; otherwise null.</summary>
    private static string? JsonScalarProblem(IrScalar scalar, JsonElement value)
    {
        var claim = $"{Name(scalar)} ({scalar.Sql})";
        switch (scalar.Kind)
        {
            case IrScalarKind.String:
                return value.ValueKind == JsonValueKind.String ? null : claim;
            case IrScalarKind.Boolean:
                return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? null : claim;
            case IrScalarKind.Number:
                if (value.ValueKind != JsonValueKind.Number)
                    return claim;
                return IntegerRange(scalar.Format) is not { } range || IsIntegerIn(value.GetRawText(), range) ? null : claim;
            default:
                if (value.ValueKind != JsonValueKind.String)
                    return claim;
                return MatchesFormat(scalar, value.GetString()!) ? null : claim;
        }
    }

    /// <summary>The scalar as the IR names it, for a message: <c>number int32</c>.</summary>
    private static string Name(IrScalar scalar) => scalar.Format is { } format
        ? $"{IrWireNames.Of(scalar.Kind)} {IrWireNames.Of(format)}"
        : IrWireNames.Of(scalar.Kind);

    private static (BigInteger Min, BigInteger Max)? IntegerRange(IrFormat? format) => format switch
    {
        IrFormat.Uint8 => (byte.MinValue, byte.MaxValue),
        IrFormat.Int16 => (short.MinValue, short.MaxValue),
        IrFormat.Int32 => (int.MinValue, int.MaxValue),
        IrFormat.Int64 => (long.MinValue, long.MaxValue),
        _ => null,
    };

    /// <summary>Read from the JSON text, not as a double, so a 64-bit integer is checked exactly.</summary>
    private static bool IsIntegerIn(string raw, (BigInteger Min, BigInteger Max) range) =>
        IntegerLiteral().IsMatch(raw)
        && BigInteger.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
        && n >= range.Min && n <= range.Max;

    /// <summary>
    /// The string forms the IR's kinds claim in JSON (docs/ir-by-construct.md, "Scalars in JSON"). Any number of
    /// fractional digits is accepted, because the IR does not claim a precision; the exact strings SQL Server writes
    /// are pinned by ForJsonObservationTests.
    /// </summary>
    private static bool MatchesFormat(IrScalar scalar, string text)
    {
        return scalar.Kind switch
        {
            IrScalarKind.Date => DateFormat().IsMatch(text) && ValidDate(text),
            IrScalarKind.Time => TimeFormat().Match(text) is { Success: true } time && ValidTime(time),
            IrScalarKind.Datetime when scalar.Format == IrFormat.Local => LocalDatetimeFormat().Match(text) is { Success: true } local && ValidDate(local.Groups["date"].Value) && ValidTime(local),
            IrScalarKind.Datetime when scalar.Format == IrFormat.Offset => OffsetDatetimeFormat().Match(text) is { Success: true } offset && ValidDate(offset.Groups["date"].Value) && ValidTime(offset) && ValidOffset(offset),
            // Without a format the IR does not say whether there is an offset.
            IrScalarKind.Datetime => LocalDatetimeFormat().IsMatch(text) || OffsetDatetimeFormat().IsMatch(text),
            IrScalarKind.Uuid => UuidFormat().IsMatch(text),

            // Padded, on one line, of the standard alphabet: what FOR JSON writes (BinaryObservationTests).
            IrScalarKind.Bytes => Base64Format().IsMatch(text),

            // The text of the instance, which parses as XML content: an empty instance, several elements, comments (decision 0133).
            IrScalarKind.Xml => IsXmlContent(text),
            _ => throw new InvalidOperationException($"Unknown scalar kind {scalar.Kind}."),
        };
    }

    private static bool ValidDate(string text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static bool ValidTime(Match m) =>
        int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture) < 24
        && int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture) < 60
        && int.Parse(m.Groups["s"].Value, CultureInfo.InvariantCulture) < 60;

    /// <summary>SQL Server's offsets run from -14:00 to +14:00; ISO 8601 allows no more.</summary>
    private static bool ValidOffset(Match m) =>
        m.Groups["oh"].Value.Length == 0
        || (int.Parse(m.Groups["om"].Value, CultureInfo.InvariantCulture) < 60
            && (int.Parse(m.Groups["oh"].Value, CultureInfo.InvariantCulture) * 60) + int.Parse(m.Groups["om"].Value, CultureInfo.InvariantCulture) <= 14 * 60);

    /// <summary>Whether <paramref name="text"/> is well-formed XML content, as an <c>xml</c> instance is: any number of elements and text.</summary>
    private static bool IsXmlContent(string text)
    {
        try
        {
            using var reader = System.Xml.XmlReader.Create(new StringReader(text), new System.Xml.XmlReaderSettings { ConformanceLevel = System.Xml.ConformanceLevel.Fragment, DtdProcessing = System.Xml.DtdProcessing.Prohibit });
            while (reader.Read())
            {
            }

            return true;
        }
        catch (System.Xml.XmlException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"^-?(0|[1-9][0-9]*)$")]
    private static partial Regex IntegerLiteral();

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}$")]
    private static partial Regex DateFormat();

    [GeneratedRegex(@"^(?<h>[0-9]{2}):(?<m>[0-9]{2}):(?<s>[0-9]{2})(\.[0-9]+)?$")]
    private static partial Regex TimeFormat();

    [GeneratedRegex(@"^(?<date>[0-9]{4}-[0-9]{2}-[0-9]{2})T(?<h>[0-9]{2}):(?<m>[0-9]{2}):(?<s>[0-9]{2})(\.[0-9]+)?$")]
    private static partial Regex LocalDatetimeFormat();

    [GeneratedRegex(@"^(?<date>[0-9]{4}-[0-9]{2}-[0-9]{2})T(?<h>[0-9]{2}):(?<m>[0-9]{2}):(?<s>[0-9]{2})(\.[0-9]+)?(Z|[+-](?<oh>[0-9]{2}):(?<om>[0-9]{2}))$")]
    private static partial Regex OffsetDatetimeFormat();

    [GeneratedRegex(@"^[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}$")]
    private static partial Regex UuidFormat();

    [GeneratedRegex(@"^(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?$")]
    private static partial Regex Base64Format();

    /// <summary>
    /// What the type claims, when a value read by SqlClient breaks it; otherwise null. In a rowset the driver
    /// types each value, so the check is on the .NET type it chose (SqlClient's documented mapping).
    /// </summary>
    private static string? RowsetValueProblem(IrType type, object value)
    {
        switch (type)
        {
            case IrJsonText:
                return value is string s && ParsesAsJson(s) ? null : HoldingJson;
            case IrScalar scalar:
                var ok = scalar.Kind switch
                {
                    IrScalarKind.String => value is string,
                    IrScalarKind.Boolean => value is bool,
                    IrScalarKind.Number => scalar.Format switch
                    {
                        IrFormat.Uint8 => value is byte,
                        IrFormat.Int16 => value is short,
                        IrFormat.Int32 => value is int,
                        IrFormat.Int64 => value is long,
                        IrFormat.Decimal => value is decimal or SqlDecimal,
                        IrFormat.Float => value is double or float,
                        _ => value is byte or short or int or long or decimal or SqlDecimal or double or float,
                    },
                    IrScalarKind.Date => value is DateTime { TimeOfDay.Ticks: 0 },
                    IrScalarKind.Time => value is TimeSpan,
                    IrScalarKind.Datetime => scalar.Format switch
                    {
                        IrFormat.Local => value is DateTime,
                        IrFormat.Offset => value is DateTimeOffset,
                        _ => value is DateTime or DateTimeOffset,
                    },
                    IrScalarKind.Uuid => value is Guid,
                    IrScalarKind.Bytes => value is byte[],
                    IrScalarKind.Xml => value is string xml && IsXmlContent(xml),
                    _ => throw new InvalidOperationException($"Unknown scalar kind {scalar.Kind}."),
                };
                return ok ? null : $"{Name(scalar)} ({scalar.Sql})";
            default:
                return $"a scalar column, not {type}";
        }
    }

    private static bool ParsesAsJson(string text)
    {
        try
        {
            using var _ = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string Describe(object? value) => value switch
    {
        null => "null",
        byte[] bytes => "0x" + Shorten(Convert.ToHexString(bytes)),
        string s => JsonSerializer.Serialize(Shorten(s)),
        IFormattable f => $"{f.ToString(null, CultureInfo.InvariantCulture)} ({value.GetType().Name})",
        _ => $"{value} ({value.GetType().Name})",
    };

    private const string HoldingJson = "a string holding JSON";

    private static string Shorten(string text) => text.Length <= 200 ? text : text[..197] + "...";
}
