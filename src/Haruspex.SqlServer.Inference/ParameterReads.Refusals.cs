using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haruspex.Collections;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// A declared JSON parameter whose declaration allows a value the procedure is certain to fail on (6n-c, HAR2107): a witness, a value
/// the declared schema itself allows (<see cref="DeclaredParameter.Allows"/> says yes) that a read certain to run fails on. Why:
/// docs/decisions/0183-a-declared-parameter-the-procedure-refuses-is-warned-of.md.
/// </summary>
/// <remarks>
/// <para>
/// The failures are the tree's, by 0181's rules unchanged: a read certain to run (rule 3), and a callee's read only where its call is
/// certain (rule 6). What certain to run means is what makes a witness reach its read. A read certain to run is in a statement of
/// the body's own list, with nothing before it that may end the call without an error (<c>RETURN</c>, <c>GOTO</c>, <c>BREAK</c>,
/// <c>WAITFOR</c>, <c>SET ROWCOUNT</c>, and any statement holding one, such as <c>IF JSON_VALUE(@p, '$.x') = 1 RETURN</c>), so every
/// call runs it, or fails before it, which refuses the witness too. In that statement, <c>OPENJSON</c> is the only source, with no
/// <c>WHERE</c>, <c>HAVING</c>, <c>TOP</c> or <c>OFFSET</c>, so every row of the witness is read (observed: a strict column the
/// query never selects fails); or the read is the whole value of a <c>SET</c> or <c>DECLARE</c>, evaluated once. The witness is
/// built so the read finds its value: each key on the way an object, each row an item of a one-item array (or the object itself,
/// where it has a key, since <c>{}</c> gives no row). A parameter with any use that stops inference (an assignment, another use)
/// isn't checked: a read after an assignment doesn't see what the caller sent.
/// </para>
/// <para>
/// A witness is never a guess at what the server does with a value: each failing value is one observed to fail
/// (<c>ParameterReadObservationTests</c>), whatever the session's <c>ANSI_WARNINGS</c> and <c>ARITHABORT</c>. Where the schema
/// can't say whether it allows a witness (a <c>pattern</c>, a format it doesn't check), or no witness is found, nothing is said.
/// </para>
/// </remarks>
internal static partial class ParameterReads
{
    /// <summary>
    /// One warning's worth: a read certain to run, a place in the parameter's JSON, and the witnesses the declaration allows that it
    /// fails on, the first of which the message quotes.
    /// </summary>
    /// <param name="By">The read, or the call that runs it.</param>
    /// <param name="Path">The place, as the message writes it.</param>
    /// <param name="Witnesses">Each witness, as the JSON text sent.</param>
    /// <param name="Message">The warning's text.</param>
    internal sealed record Refusal(Cause By, string Path, EquatableArray<string> Witnesses, string Message);

    /// <summary>What can't be said for a declared parameter: the places where the schema can't say whether it allows a witness.</summary>
    internal sealed record Refused(EquatableArray<Refusal> Refusals, int Unsaid);

    /// <summary>
    /// The refusals of <paramref name="declared"/>, a declared parameter of <paramref name="procedure"/>: every place where the
    /// declaration allows a value a read certain to run fails on.
    /// </summary>
    public static Refused Refusals(Contents contents, Procedure procedure, DeclaredParameter declared)
    {
        if (declared.Allows is not { } allows || contents.Tree(procedure, declared.Parameter) is not { } root)
            return new Refused([], 0);
        var search = new Search(declared, allows, contents.ParameterType(procedure, declared.Parameter), $"{procedure.Name}'s {declared.Parameter}");
        search.Walk(root, []);
        return new Refused([.. search.Found], search.Unsaid);
    }

    // ---- the places, and what fails there ----------------------------------------------------------------------------------

    /// <summary>A step from a node to the next: a key of an object, or the row <c>OPENJSON … WITH</c> reads there.</summary>
    private abstract record Step;

    private sealed record KeyStep(string Name) : Step;

    private sealed record RowStep : Step;

    /// <summary>What a warning is about: a key left out, a kind a strict read fails on, a value a column can't convert, or a scalar top.</summary>
    private enum Category
    {
        Missing,
        Strict,
        Conversion,
        Root,
    }

    /// <summary>A failing value to try: what it is called, and its JSON text, or null for a key left out.</summary>
    private sealed record Candidate(string Description, string? Json);

    private sealed class Search(DeclaredParameter declared, Func<string, bool?> allows, ScalarType? type, string subject)
    {
        public List<Refusal> Found { get; } = [];

        public int Unsaid { get; private set; }

        /// <summary>The parameter's whole tree, which a witness is built down.</summary>
        private Node root = new();

        public void Walk(Node node, List<Step> steps)
        {
            if (steps.Count == 0)
                root = node;
            var groups = new List<(Category Category, Cause By, string? Type, List<Candidate> Candidates)>();
            void Add(Category category, Cause by, string? type, Candidate candidate)
            {
                var group = groups.FirstOrDefault(g => g.Category == category && g.By == by && g.Type == type);
                if (group.Candidates is null)
                    groups.Add(group = (category, by, type, []));
                group.Candidates.Add(candidate);
            }

            foreach (var kind in Node.Single.Where(k => (node.Fails & k) != 0))
            {
                if (!node.Causes.TryGetValue(kind, out var by))
                    continue;
                var conversion = node.Converts.FirstOrDefault(c => c.By == by && (ConversionFails(c.Type) & kind) != 0);
                if (kind == Kinds.Missing)
                {
                    if (steps is [.., KeyStep])
                        Add(Category.Missing, by, null, new Candidate("", null));
                }
                else if (conversion is not null)
                {
                    Add(Category.Conversion, by, conversion.Type.BuiltIn.ToString(), Of(kind));
                }
                else
                {
                    Add(steps.Count == 0 && kind is not Kinds.Array ? Category.Root : Category.Strict, by, null, Of(kind));
                }
            }

            // A value only some of whose kind fails: a string that isn't a number, a date or a GUID, at any length, and a number with a
            // fraction at an integer type (observed under either session: A_value_a_with_column_can_t_convert_fails_whatever_the_session_s_options).
            foreach (var conversion in node.Converts)
            {
                var name = conversion.Type.BuiltIn.ToString();
                if (conversion.Type.Type?.Family is TypeFamily.Integer or TypeFamily.Decimal or TypeFamily.Money or TypeFamily.Approximate or TypeFamily.Bit or TypeFamily.DateAndTime or TypeFamily.Uuid)
                    Add(Category.Conversion, conversion.By, name, new Candidate($"a string that doesn't convert to {name}", "\"x\""));
                if (conversion.Type.Type?.Family is TypeFamily.Integer)
                    Add(Category.Conversion, conversion.By, name, new Candidate("a number with a fraction", "0.5"));
            }

            foreach (var (category, by, type, candidates) in groups)
                Report(category, by, type, candidates, steps, node);

            foreach (var (key, child) in node.Fields)
                Walk(child, [.. steps, new KeyStep(key)]);
            if (node.Row is { } row)
                Walk(row, [.. steps, new RowStep()]);
        }

        /// <summary>
        /// Whether <paramref name="witness"/> reaches the body as written, whichever way a caller sends it. A <c>char</c> or
        /// <c>varchar</c> parameter's code page may turn a character past ASCII into another, by best fit (<c>ŭ</c> into <c>u</c>), unless
        /// it is sent as a JSON escape, and a caller may send either (0143), so such a witness may reach the read as another value; and a
        /// witness longer than the parameter is cut short, failing as text that isn't JSON rather than at the read. Each is passed over
        /// as one the schema can't say of (observed in <c>DeclaredContradictionObservationTests</c>).
        /// </summary>
        private bool Sent(string witness) =>
            type is null
            || ((type.IsNational || !type.IsString || witness.All(char.IsAscii))
                && (type.IsMax || !type.IsString || witness.Length <= type.Length));

        /// <summary>The value a kind fails as: the simplest of it.</summary>
        private static Candidate Of(Kinds kind) => kind switch
        {
            Kinds.Null => new Candidate("null", "null"),
            Kinds.Boolean => new Candidate("a boolean", "true"),
            Kinds.Number => new Candidate("a number", "1"),
            Kinds.String => new Candidate("a string", "\"x\""),
            Kinds.Object => new Candidate("an object", "{}"),
            _ => new Candidate("an array", "[]"),
        };

        private void Report(Category category, Cause by, string? type, List<Candidate> candidates, List<Step> steps, Node node)
        {
            var witnesses = new List<string>();
            var described = new List<string>();
            var unsaid = false;
            foreach (var candidate in candidates.DistinctBy(c => c.Json))
            {
                // The first witness the schema allows; one it can't say of is passed over, and counted where none is allowed.
                foreach (var witness in Witnesses(root, steps, candidate.Json))
                {
                    var verdict = Sent(witness) ? allows(witness) : null;
                    unsaid |= verdict is null;
                    if (verdict == true)
                    {
                        witnesses.Add(witness);
                        described.Add(candidate.Description);
                        break;
                    }
                }
            }

            if (witnesses.Count == 0)
            {
                if (unsaid)
                    Unsaid++;
                return;
            }

            var path = PathText(steps, witnesses[0]);
            var message = category switch
            {
                Category.Missing => $"{by.Text} reads {path} strict, and the declaration leaves \"{((KeyStep)steps[^1]).Name}\" optional there. Add \"{((KeyStep)steps[^1]).Name}\" to \"required\" in the declaration, or make that read lax if the procedure can do without it.",
                Category.Conversion => $"{by.Text} converts {path} to {type}, which fails on {Listed(described)}, and the declaration allows them there. Declare {path} as {Suggestion(node, type)}, or read it as a string type and convert it with TRY_CONVERT.",
                Category.Root => $"{by.Text} fails on any value that isn't an object or an array (13609), and the declaration allows {Listed(described)} at its top. Declare an object or an array there.",
                _ => $"{by.Text} reads {path} strict, which fails on {Listed(described)}, and the declaration allows them there. Narrow what the declaration allows at {path}, or make that read lax.",
            };
            Found.Add(new Refusal(by, path, [.. witnesses], $"{subject} is declared to allow {witnesses[0]}, which the procedure fails on: {message}"));
        }

        /// <summary>
        /// What to declare where a column converts the value: a type every value of which it converts. A range JSON Schema can state is
        /// stated (an integer type's, a decimal's, money's, <c>real</c>'s and <c>float</c>'s, past which a value fails, 244, 248, 8115); a
        /// date or time type's, which it can't, is named in words (<c>datetime</c> refuses a year before 1753, 242; <c>time</c> a
        /// lower-case <c>z</c>, 241). Observed in
        /// <c>DeclaredContradictionObservationTests</c>.
        /// </summary>
        private static string Suggestion(Node node, string? type)
        {
            var column = node.Converts.FirstOrDefault(c => c.Type.BuiltIn.ToString() == type)?.Type.BuiltIn is { } builtIn ? ScalarType.Of(builtIn) : null;
            return column?.Family switch
            {
                TypeFamily.Integer or TypeFamily.Money when column.Type is { Least: { } least, Greatest: { } greatest } =>
                    $"{(column.Family == TypeFamily.Integer ? "\"integer\"" : "\"number\"")} with \"minimum\": {least} and \"maximum\": {greatest}",
                TypeFamily.Decimal when column.Precision > 0 => Bounded(column.Precision, column.Scale),
                TypeFamily.Approximate when column.Type == BuiltInType.Real => "\"number\" with \"minimum\": -3.4028235e38 and \"maximum\": 3.4028235e38",
                TypeFamily.Approximate => "\"number\" with \"minimum\": -1.7976931348623157e308 and \"maximum\": 1.7976931348623157e308",
                TypeFamily.Bit => "\"boolean\"",
                TypeFamily.DateAndTime when column.Type == BuiltInType.Time => "a string of \"format\": \"time\", with an upper-case Z, an offset within ±14:00, no leap second and at most nine fractional digits",
                TypeFamily.DateAndTime when column.Type == BuiltInType.DateTime => "a string of \"format\": \"date\", from 1753-01-01 on",
                TypeFamily.DateAndTime when column.Type == BuiltInType.SmallDateTime => "a string of \"format\": \"date\", from 1900-01-01 to 2079-06-06",
                TypeFamily.DateAndTime => "a string of \"format\": \"date\", from 0001-01-01 on",
                TypeFamily.Uuid => "a string of \"format\": \"uuid\"",
                _ => "\"number\"",
            };
        }

        /// <summary>A decimal of <paramref name="precision"/> and <paramref name="scale"/>'s range, as a JSON Schema number.</summary>
        private static string Bounded(int precision, int scale)
        {
            var greatest = (precision > scale ? new string('9', precision - scale) : "0") + (scale > 0 ? "." + new string('9', scale) : "");
            return $"\"number\" with \"minimum\": -{greatest} and \"maximum\": {greatest}";
        }

        // ---- building a witness --------------------------------------------------------------------------------------------

        /// <summary>
        /// The values that put <paramref name="leaf"/> where <paramref name="steps"/> lead, or leave the last key out where it is null,
        /// each with what the declaration requires on the way: one for each way the declaration allows and each way a row is read.
        /// </summary>
        private IEnumerable<string> Witnesses(Node tree, List<Step> steps, string? leaf)
        {
            // HAR2102 already says a key a closed declared object can't hold is never found; a key left out there says nothing more.
            if (leaf is null && Closed(steps))
                yield break;

            // First with every key the procedure itself requires on the way, each of a value it takes, so the witness fails where the
            // warning says and nowhere else; then with only what the declaration requires.
            foreach (var value in Build(steps, 0, [declared.Content], leaf, tree).Take(16))
                yield return Write(value);
            foreach (var value in Build(steps, 0, [declared.Content], leaf, null).Take(16))
                yield return Write(value);
        }

        /// <param name="steps">The way to the failing place.</param>
        /// <param name="i">How far along it this part is.</param>
        /// <param name="types">What the declaration allows here.</param>
        /// <param name="leaf">The failing value, or null for a key left out.</param>
        /// <param name="tree">What the procedure reads here, whose required keys are filled; null to fill only the declaration's.</param>
        private IEnumerable<Json> Build(List<Step> steps, int i, List<IrType> types, string? leaf, Node? tree)
        {
            if (i == steps.Count)
            {
                // A string that must not convert, as long as the declaration's least length asks, of a letter that never converts
                // ("-" does: to 0 at an integer type, observed).
                if (leaf == "\"x\"")
                {
                    foreach (var least in Flat(types).OfType<IrScalar>().Select(t => t.Facets?.MinLength?.Value ?? 0).Where(n => n > 1).Distinct())
                        yield return new RawJson("\"" + new string('x', least) + "\"");
                }

                yield return new RawJson(leaf ?? "null");
                yield break;
            }

            switch (steps[i])
            {
                case KeyStep { Name: var key }:
                    foreach (var (fields, fieldType) in Objects(types, key))
                    {
                        var absent = leaf is null && i == steps.Count - 1;
                        var filled = Filled(fields, key, tree);
                        if (filled is null)
                            continue;
                        if (absent)
                        {
                            yield return new ObjectJson([.. filled]);
                            continue;
                        }

                        foreach (var inner in Build(steps, i + 1, fieldType, leaf, tree?.Fields.GetValueOrDefault(key)))
                            yield return new ObjectJson([.. filled, (key, inner)]);
                    }

                    break;
                case RowStep:
                    // An item of a one-item array, then (with a key) the object itself: OPENJSON … WITH reads {} as no row.
                    foreach (var items in Arrays(types))
                    {
                        foreach (var inner in Build(steps, i + 1, [items.Items], leaf, tree?.Row))
                            yield return new ArrayJson([.. Enumerable.Repeat(inner, Math.Clamp(items.MinItems ?? 1, 1, 5))]);
                    }

                    if (i + 1 < steps.Count)
                    {
                        foreach (var inner in Build(steps, i + 1, types, leaf, tree?.Row))
                        {
                            if (inner is ObjectJson { Members.Count: > 0 })
                                yield return inner;
                        }
                    }

                    break;
            }
        }

        /// <summary>
        /// The objects <paramref name="types"/> may be, each with the keys it requires and what <paramref name="key"/> may hold in it;
        /// any JSON may be any object.
        /// </summary>
        private IEnumerable<(List<IrField> Fields, List<IrType> Key)> Objects(List<IrType> types, string key)
        {
            foreach (var type in Flat(types))
            {
                switch (type)
                {
                    case IrRef reference when declared.Types.GetValueOrDefault(reference.Name) is { } obj:
                        if (obj.Fields.FirstOrDefault(f => f.Name == key) is { } field)
                            yield return ([.. obj.Fields], [field.Type]);
                        else if (obj.Open)
                            yield return ([.. obj.Fields], [new IrAnyJson()]);
                        break;
                    case IrRecord record:
                        yield return ([], [record.Values]);
                        break;
                    case IrAnyJson:
                        yield return ([], [new IrAnyJson()]);
                        break;
                    default:
                        // A scalar, a tuple or an unknown holds no key.
                        break;
                }
            }
        }

        private static IEnumerable<IrArray> Arrays(List<IrType> types)
        {
            foreach (var type in Flat(types))
            {
                if (type is IrArray array)
                    yield return array;
                else if (type is IrAnyJson)
                    yield return new IrArray(new IrAnyJson());
            }
        }

        /// <summary>Whether every object the declaration allows at the key's parent is closed and lacks the key.</summary>
        private bool Closed(List<Step> steps)
        {
            List<IrType> types = [declared.Content];
            for (var i = 0; i < steps.Count - 1; i++)
            {
                types = steps[i] switch
                {
                    KeyStep { Name: var key } => [.. Objects(types, key).SelectMany(o => o.Key)],
                    _ => [.. Arrays(types).Select(a => a.Items), .. types],
                };
            }

            var key2 = ((KeyStep)steps[^1]).Name;
            var objects = Flat(types).Where(t => t is IrRef or IrRecord or IrAnyJson).ToList();
            return objects.Count > 0 && objects.All(t => t is IrRef r && declared.Types.GetValueOrDefault(r.Name) is { Open: false } o && o.Fields.All(f => f.Name != key2));
        }

        private static IEnumerable<IrType> Flat(IEnumerable<IrType> types) =>
            types.SelectMany(t => t is IrUnion union ? union.Variants : [t]);

        /// <summary>
        /// The keys an object requires but <paramref name="key"/>, each with its smallest value; null where one has none. With
        /// <paramref name="tree"/>, the keys the procedure's strict reads require too, each of a value those reads take.
        /// </summary>
        private List<(string Key, Json Value)>? Filled(List<IrField> fields, string key, Node? tree)
        {
            var filled = new List<(string Key, Json Value)>();
            foreach (var field in fields.Where(f => f.Presence == IrPresence.Always && f.Name is not null && f.Name != key))
            {
                var node = tree?.Fields.GetValueOrDefault(field.Name ?? "");
                var value = (node is null ? null : Taken(node, field.Type)) ?? Smallest(field.Type, 0);
                if (value is null)
                    return null;
                filled.Add((field.Name ?? "", value));
            }

            if (tree is null)
                return filled;
            foreach (var (name, node) in tree.Fields.Where(f => f.Key != key && (f.Value.Fails & Kinds.Missing) != 0 && filled.All(m => m.Key != f.Key)))
            {
                var type = fields.FirstOrDefault(f => f.Name == name)?.Type ?? new IrAnyJson();
                if (Taken(node, type) is { } value)
                    filled.Add((name, value));
            }

            return filled;
        }

        /// <summary>
        /// A value of <paramref name="type"/> that what the procedure reads at <paramref name="node"/> takes: the smallest, else the first
        /// of a few plain values of each kind; null where none is, or where the procedure reads keys inside it.
        /// </summary>
        private RawJson? Taken(Node node, IrType type)
        {
            if (node.Fields.Count > 0 || node.Row is not null)
                return null;
            IEnumerable<string> tries = [
                .. Smallest(type, 0) is RawJson { Text: var text } ? [text] : Array.Empty<string>(),
                "0", "\"0\"", "\"a\"", "false", "\"2024-01-31\"", "\"00000000-0000-0000-0000-000000000000\"",
            ];
            return tries.Where(t => Survives(node, t)).Select(t => new RawJson(t)).FirstOrDefault();
        }

        /// <summary>
        /// Whether every read at <paramref name="node"/> takes the scalar <paramref name="json"/>: no read fails on its kind, and each
        /// column that converts it converts it (observed in <c>A_with_column_converts_a_value_from_its_json_text</c>).
        /// </summary>
        private static bool Survives(Node node, string json)
        {
            var kind = json[0] switch
            {
                '"' => Kinds.String,
                't' or 'f' => Kinds.Boolean,
                _ => Kinds.Number,
            };
            if ((node.Fails & kind) != 0)
                return false;
            return node.Converts.All(c => c.Type.Type?.Family switch
            {
                TypeFamily.Integer or TypeFamily.Decimal or TypeFamily.Money or TypeFamily.Approximate => json is "0" or "\"0\"",
                TypeFamily.Bit => json is "0" or "\"0\"" or "false",
                TypeFamily.DateAndTime => json is "\"2024-01-31\"",
                TypeFamily.Uuid => json is "\"00000000-0000-0000-0000-000000000000\"",
                _ => true,
            });
        }

        /// <summary>
        /// The smallest value of <paramref name="type"/>, as a filler: a listed value where there are some, else the plainest of its kind.
        /// The schema then says whether it allows the whole witness, so a filler the IR allows and the schema doesn't only means silence.
        /// </summary>
        private Json? Smallest(IrType type, int depth)
        {
            if (depth > 8)
                return null;
            switch (type)
            {
                case IrScalar { Facets.Values.Items: [var first, ..] }:
                    return new RawJson(first.IsString ? Quoted(first.Text) : first.Text);
                case IrScalar scalar:
                    return scalar.Kind switch
                    {
                        IrScalarKind.String => new RawJson(Quoted(new string('a', scalar.Facets?.MinLength?.Value ?? 0))),
                        IrScalarKind.Number => new RawJson("0"),
                        IrScalarKind.Boolean => new RawJson("false"),
                        IrScalarKind.Date => new RawJson("\"2024-01-31\""),
                        IrScalarKind.Uuid => new RawJson("\"00000000-0000-0000-0000-000000000000\""),
                        _ => null,
                    };
                case IrRef reference when declared.Types.GetValueOrDefault(reference.Name) is { } obj:
                    return Filled([.. obj.Fields], "", null) is { } members ? new ObjectJson([.. members]) : null;
                case IrArray array:
                    if ((array.MinItems ?? 0) == 0)
                        return new ArrayJson([]);
                    return Smallest(array.Items, depth + 1) is { } item ? new ArrayJson([.. Enumerable.Repeat(item, Math.Min(array.MinItems ?? 0, 5))]) : null;
                case IrUnion union:
                    return union.Variants.Select(v => Smallest(v, depth + 1)).FirstOrDefault(v => v is not null);
                case IrRecord or IrAnyJson:
                    return new ObjectJson([]);
                default:
                    return null;
            }
        }
    }

    /// <summary>
    /// The kinds every value of which a column of <paramref name="type"/> fails on, as <c>Converted</c> gives them, so a failure of one
    /// of them is told as the column's conversion rather than a strict read's.
    /// </summary>
    private static Kinds ConversionFails(ResolvedType type) => type.Type?.Family switch
    {
        TypeFamily.Integer or TypeFamily.Decimal or TypeFamily.Money or TypeFamily.Approximate or TypeFamily.DateAndTime => Kinds.Boolean,
        TypeFamily.Uuid => Kinds.Number | Kinds.Boolean,
        _ => Kinds.None,
    };

    /// <summary>
    /// A place as the message writes it, along <paramref name="witness"/>: <c>$</c>, each key after a dot (quoted where it isn't a
    /// plain name), and <c>[]</c> for a row read from an array; a row read from an object is the object itself, so it adds nothing.
    /// </summary>
    private static string PathText(List<Step> steps, string witness)
    {
        var text = new StringBuilder("$");
        var at = JsonNode.Parse(witness);
        foreach (var step in steps)
        {
            if (step is KeyStep { Name: var key })
            {
                text.Append('.').Append(key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') && key.Length > 0 && !char.IsAsciiDigit(key[0]) ? key : Quoted(key));
                at = (at as JsonObject)?[key];
            }
            else if (at is JsonArray array)
            {
                text.Append("[]");
                at = array.Count > 0 ? array[0] : null;
            }
        }

        return text.ToString();
    }

    // ---- writing a witness ----------------------------------------------------------------------------------------------------

    /// <summary>A witness being built: JSON text as the test sends it, written without spaces.</summary>
    private abstract record Json;

    private sealed record RawJson(string Text) : Json;

    private sealed record ObjectJson(EquatableArray<(string Key, Json Value)> Members) : Json;

    private sealed record ArrayJson(EquatableArray<Json> Items) : Json;

    private static string Write(Json value) => value switch
    {
        RawJson raw => raw.Text,
        ObjectJson obj => "{" + string.Join(",", obj.Members.Select(m => Quoted(m.Key) + ":" + Write(m.Value))) + "}",
        ArrayJson array => "[" + string.Join(",", array.Items.Select(Write)) + "]",
        _ => "null",
    };

    private static string Quoted(string text) => "\"" + JsonEncodedText.Encode(text, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() + "\"";

    /// <summary>Items joined as a sentence lists them: <c>a</c>, <c>a and b</c>, <c>a, b and c</c>.</summary>
    private static string Listed(List<string> items) =>
        items.Count <= 1 ? string.Concat(items) : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1];
}
