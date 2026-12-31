using Haruspex.Collections;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What <c>JSON_MODIFY</c> makes of JSON whose shape is known: the shape with a value written at a path, or appended there. It is
/// the write beside <see cref="JsonPathWalk"/>'s read, a walk of the type along the path, the abstract counterpart of the server's
/// change to a document; docs/built-in-functions.md, "JSON paths and UNISTR", gives the rules, and
/// docs/decisions/0160-json-a-function-writes-is-typed-where-its-input-s-shape-is-known.md why.
/// </summary>
/// <remarks>
/// Observed (FunctionObservationTests.JsonModify.cs): a key that is there is replaced in its place, and one that isn't is added at
/// its object's end, spelled as the path spells it; under a lax path a NULL value removes the key, and in an array writes
/// <c>null</c>; a step that finds no place (a missing key on the way, an index past the end, a step into a scalar or <c>null</c>,
/// a key of an array) changes nothing under a lax path and is an error under a strict one, which also
/// writes <c>null</c> for NULL. An index of an object does the same on SQL Server 2025, but 2022 wrote a key called <c>$</c>, so what it
/// makes is not known (docs/decisions/0293-a-claim-is-made-only-if-it-holds-on-sql-server-2022-and-2025.md). <c>append</c> adds an item to an array, makes an array of the value at a missing key whose object
/// is there, and under a lax path leaves anything else as it was. A document that is a scalar is an error.
/// </remarks>
internal static class JsonPathWrite
{
    /// <summary>The value written: its JSON's shape, why it may be NULL, and whether it is the NULL literal.</summary>
    internal sealed record Written(Shape Shape, EquatableArray<IrNullReason> NullableBecause, bool IsNullLiteral);

    /// <summary>
    /// What a write makes: the document's shape after it (<see cref="Shape"/>); or why that is not known (<see cref="NotKnown"/>);
    /// or, when neither is set, that every call is an error, and <see cref="Fails"/> says why.
    /// </summary>
    internal sealed record Outcome(Shape? Shape, string? NotKnown = null, string? Fails = null);

    /// <summary>
    /// What writing <paramref name="value"/> at <paramref name="path"/> into JSON of <paramref name="document"/> makes, or appending
    /// it there when <paramref name="append"/>. A path of no steps is only read with append (the server refuses <c>$</c> alone, 13619).
    /// </summary>
    public static Outcome Write(Shape document, JsonPath path, bool append, Written value)
    {
        // A document that is a scalar is an error (13609), under either mode; any JSON is then an object or an array.
        var roots = Variants(document).Where(v => v is not (ScalarShape or JsonTextShape or AnyJsonShape)).ToList();
        if (Variants(document).Any(v => v is AnyJsonShape))
            roots.Add(new AnyJsonShape(ObjectOrArray: true));
        if (roots.Count == 0)
            return new Outcome(null, Fails: "the document is never an object or an array, which SQL Server refuses (13609)");
        var step = new Step(path, append, value);
        return Each(roots, root => path.Steps.Count == 0 ? step.Appended(root) : step.At(root, 0));
    }

    /// <summary>The outcome over each of <paramref name="variants"/>, joined: unknown where any is, failing where all do.</summary>
    private static Outcome Each(IEnumerable<Shape> variants, Func<Shape, Outcome> write)
    {
        Shape? joined = null;
        string? fails = null;
        foreach (var variant in variants)
        {
            var outcome = write(variant);
            if (outcome.NotKnown is not null)
                return outcome;
            if (outcome.Shape is { } shape)
                joined = joined is null ? shape : JsonShapes.Join(joined, shape);
            else
                fails ??= outcome.Fails;
        }

        return joined is null ? new Outcome(null, Fails: fails) : new Outcome(joined);
    }

    private static EquatableArray<Shape> Variants(Shape shape) => shape is UnionShape union ? union.Variants : [shape];

    /// <summary>One write: its path, whether it appends, and its value.</summary>
    private sealed record Step(JsonPath Path, bool Append, Written Value)
    {
        private bool Strict => Path.Strict;

        /// <summary>The value as an element of an array: <c>null</c> where it is NULL, under either mode.</summary>
        private ElementShape Element => new(Value.Shape, Value.NullableBecause);

        /// <summary>What the step at <paramref name="from"/> and those after it make of JSON of <paramref name="shape"/>.</summary>
        public Outcome At(Shape shape, int from)
        {
            var here = Path.Prefix(from + 1);
            var last = from + 1 == Path.Steps.Count;
            switch (shape, Path.Steps[from])
            {
                case (UnionShape union, _):
                    return Each(union.Variants, v => At(v, from));
                case (UnknownShape or AnyJsonShape, _):
                    // What a write makes of JSON not known, or of any JSON, is as little known.
                    return new Outcome(shape);
                case (ObjectShape obj, JsonPath.Key(var key)):
                    return InObject(obj, key, from, here, last);
                case (RecordShape record, JsonPath.Key):
                    return InRecord(record, from, last);
                case (TupleShape tuple, JsonPath.Index(var index)):
                    if (index >= tuple.Items.Count)
                        return NoPlace(shape, $"`{here}` is past the end of an array of {JsonPathWalk.Items(tuple.Items.Count)}");
                    var item = tuple.Items[index];
                    var changed = last && !Append ? new Outcome(Value.Shape) : last ? Appended(item.Type) : At(item.Type, from + 1);
                    if (changed.Shape is not { } type)
                        return changed;
                    var element = last && !Append ? Element : item with { Type = type };
                    return new Outcome(new TupleShape([.. tuple.Items.Select((e, i) => i == index ? element : e)]));
                case (ArrayShape array, JsonPath.Index(var position)):
                    if (array.MaxItems is { } most && position >= most)
                        return NoPlace(shape, $"`{here}` is past the end of an array of at most {JsonPathWalk.Items(most)}");
                    if (last && !Append)
                        return new Outcome(array with { Items = JsonShapes.Join(array.Items, Value.Shape), ItemsNullableBecause = NullReasons.Join(array.ItemsNullableBecause, Value.NullableBecause) });

                    // One item changes, perhaps none: the items are either.
                    var inner = last ? Appended(array.Items) : At(array.Items, from + 1);
                    return inner.Shape is { } items ? new Outcome(array with { Items = JsonShapes.Join(array.Items, items) }) : inner;
                case (ObjectShape or RecordShape, JsonPath.Index):
                    return new Outcome(null, NotKnown: $"`{here}` is an index of an object, and what SQL Server writes there differs between its versions");
                case (ObjectShape or RecordShape or TupleShape or ArrayShape or ScalarShape or JsonTextShape, _):
                    return NoPlace(shape, $"`{here}` is a step `{Path.Prefix(from)}` never has");
                default:
                    return new Outcome(null, NotKnown: $"`{Path.Prefix(from)}` is JSON whose shape refers to itself, which a write is not followed into");
            }
        }

        /// <summary>
        /// The step's key <paramref name="key"/> of an object: replaced, or added at its end, at the last step; followed below it
        /// otherwise.
        /// </summary>
        private Outcome InObject(ObjectShape obj, string key, int from, string here, bool last)
        {
            // A key spelled otherwise than the path spells it isn't found, so the write would add the key a second time, which
            // parsers read differently (observed: Json_modify_finds_a_key_only_as_it_is_spelled_and_otherwise_writes_it_a_second_time).
            // A closed object that doesn't list the key never has it, however a writer spells it.
            var index = obj.Fields.Select(f => f.Name).ToList().IndexOf(key);
            var field = index < 0 ? null : obj.Fields[index];
            var (verdict, misspelled) = KeySpelling.Finds(obj.Writers, key);
            if (verdict != KeySpelling.Verdict.Found && (field is not null || obj.Open))
                return new Outcome(null, NotKnown: $"{misspelled}, so the key `{here}` may be written twice");
            if (!last)
            {
                // A key an open object doesn't list holds any JSON, which stays any JSON.
                if (field is null)
                    return obj.Open ? new Outcome(obj) : NoPlace(obj, $"the object never has the key `{here}`");
                var below = At(field.Type, from + 1);
                return below.Shape is { } type ? new Outcome(Replaced(obj, index, field with { Type = type })) : below;
            }

            if (Append)
                return AppendedAt(obj, index, field, key, here);

            // Under a lax path NULL removes the key: the NULL literal always, a value that may be NULL when it is.
            if (field is null && Strict && !obj.Open)
                return new Outcome(null, Fails: $"the object never has the key `{here}`, and the path is strict");
            if (!Strict && Value.IsNullLiteral)
                return new Outcome(index < 0 ? obj : obj with { Fields = [.. obj.Fields.Where((_, i) => i != index)] });
            var presence = !Strict && Value.NullableBecause.Count > 0 ? IrPresence.OmittedWhenNull : IrPresence.Always;
            var written = new FieldShape(key, Value.Shape, presence, Value.NullableBecause);
            return new Outcome(index < 0 ? Added(obj, written) : Replaced(obj, index, written));
        }

        /// <summary>The value appended at the key <paramref name="key"/> of an object, the last step.</summary>
        private Outcome AppendedAt(ObjectShape obj, int index, FieldShape? field, string key, string here)
        {
            if (field is null)
            {
                // An open object may hold the key as any JSON, which stays any JSON; a closed one gets an array of the value.
                if (obj.Open)
                    return new Outcome(obj);
                return Strict
                    ? new Outcome(null, Fails: $"the object never has the key `{here}`, and the path is strict")
                    : new Outcome(Added(obj, new FieldShape(key, Created, IrPresence.Always, [])));
            }

            var appended = Appended(field.Type);
            if (appended.Shape is not { } type)
                return appended;

            // A key left out is made an array of the value; JSON null stays null under a lax path and is an error under a strict one.
            var nullable = field.NullableBecause.Count > 0;
            var missing = field.Presence == IrPresence.Optional || (field.Presence == IrPresence.OmittedWhenNull && nullable);
            var isNull = nullable && field.Presence != IrPresence.OmittedWhenNull;
            var result = Strict
                ? field with { Type = type, Presence = IrPresence.Always, NullableBecause = [] }
                : field with
                {
                    Type = missing ? JsonShapes.Join(type, Created) : type,
                    Presence = IrPresence.Always,
                    NullableBecause = isNull ? field.NullableBecause : [],
                    LeftOutBecause = null,
                };
            return new Outcome(Replaced(obj, index, result));
        }

        /// <summary>A step of a key of an object whose keys are data: any key may be the one written, or none.</summary>
        private Outcome InRecord(RecordShape record, int from, bool last)
        {
            if (!last)
            {
                var below = At(record.Values, from + 1);
                return below.Shape is { } type ? new Outcome(record with { Values = JsonShapes.Join(record.Values, type) }) : below;
            }

            if (Append)
            {
                var appended = Appended(record.Values);
                if (appended.Shape is not { } type)
                    return appended;
                return new Outcome(record with { Values = JsonShapes.Join(record.Values, Strict ? type : JsonShapes.Join(type, Created)) });
            }

            // Under a lax path a NULL removes the key, which adds no value.
            if (!Strict && Value.IsNullLiteral)
                return new Outcome(record);
            return new Outcome(new RecordShape(
                JsonShapes.Join(record.Values, Value.Shape),
                Strict ? NullReasons.Join(record.ValuesNullableBecause, Value.NullableBecause) : record.ValuesNullableBecause));
        }

        /// <summary>
        /// The value appended to JSON of <paramref name="shape"/>: an item added to an array; anything else unchanged under a lax
        /// path and an error under a strict one (13621).
        /// </summary>
        public Outcome Appended(Shape shape) => shape switch
        {
            UnionShape union => Each(union.Variants, Appended),
            UnknownShape or AnyJsonShape => new Outcome(shape),
            TupleShape tuple => new Outcome(new TupleShape([.. tuple.Items, Element])),
            ArrayShape array => new Outcome(new ArrayShape(
                JsonShapes.Join(array.Items, Value.Shape),
                NullReasons.Join(array.ItemsNullableBecause, Value.NullableBecause),
                (array.MinItems ?? 0) + 1,
                array.MaxItems + 1)),
            ObjectShape or RecordShape or ScalarShape or JsonTextShape => NoPlace(shape, "append finds no array there"),
            _ => new Outcome(null, NotKnown: "the JSON there refers to itself, which a write is not followed into"),
        };

        /// <summary>The array append makes at a missing key: of the value alone.</summary>
        private TupleShape Created => new([Element]);

        /// <summary>Where the path finds no place: the JSON unchanged under a lax path, an error under a strict one.</summary>
        private Outcome NoPlace(Shape shape, string why) =>
            Strict ? new Outcome(null, Fails: $"{why}, and the path is strict") : new Outcome(shape);

        /// <summary>The object with the field at <paramref name="index"/> replaced, in its place.</summary>
        private static ObjectShape Replaced(ObjectShape obj, int index, FieldShape field) =>
            obj with { Fields = [.. obj.Fields.Select((f, i) => i == index ? field : f)] };

        /// <summary>
        /// The object with <paramref name="field"/> added at its end, its key spelled as the path spells it, with no escape but
        /// <c>\"</c>, which a path finds (<see cref="KeyWriters.Literal"/>).
        /// </summary>
        private static ObjectShape Added(ObjectShape obj, FieldShape field) =>
            obj with { Fields = [.. obj.Fields, field], Writers = obj.Writers | KeyWriters.Literal };
    }
}
