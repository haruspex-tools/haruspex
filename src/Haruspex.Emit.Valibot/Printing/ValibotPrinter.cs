using System.Globalization;
using System.Text;
using Haruspex.Emit.TypeScript;
using Haruspex.Emit.TypeScript.Printing;
using Haruspex.Emit.Valibot.Model;
using static Haruspex.Emit.TypeScript.Printing.TypeScriptText;

namespace Haruspex.Emit.Valibot.Printing;

/// <summary>
/// Writes a <see cref="ValibotModule"/> as TypeScript: the only stage of the emitter that knows TypeScript's syntax, its
/// quoting, escaping and layout. <see cref="TypeScriptText"/> writes its comments, keys and strings, as it does every
/// TypeScript module's. It decides nothing about what the module says.
/// </summary>
/// <remarks>
/// The layout is fixed, two spaces of indent and LF line endings, and needs no formatter, so the output is deterministic. It
/// is not the layout a formatter (Prettier, Biome) would write: one would rewrite the file, and <c>haruspex check</c>, which
/// compares the text, would then report it (HAR6015), so the documentation tells users to keep the output folder out of
/// their formatter.
/// </remarks>
internal static class ValibotPrinter
{
    /// <summary>
    /// JSON text whose content the IR knows: a string that must parse to a value of the content's schema. The type stays
    /// <c>string</c>, since that is what arrives (the consumer parses it); the check only rejects text that does not hold
    /// what the IR claims. The content is a function so that it may name a schema written later, such as a recursive one.
    /// </summary>
    /// <remarks>
    /// The content's schema is built on the first value checked, by which time the module has finished loading, and kept: a
    /// content of more than a name (<c>v.pipe(v.array(RowSchema), v.minLength(1))</c>, a union of objects that spread each other) costs
    /// a hundred times or more to build than to check a value against, so a list of rows would pay it once a row. Observed:
    /// <c>EmitCheckTests.The_json_text_helper_builds_its_content_s_schema_once_however_many_values_it_checks</c>.
    /// </remarks>
    private const string JsonTextHelper = $$"""

        // JSON text: a string that must parse to a value of its content's schema. Its type stays string. The content's schema is
        // built once, when the first value is checked, so it may name a schema declared later in the module.
        const {{ValibotModule.JsonTextHelperName}} = (content: () => {{V}}.GenericSchema): {{V}}.GenericSchema<string> => {
          let schema: {{V}}.GenericSchema | undefined
          return {{V}}.pipe(
            {{V}}.string(),
            {{V}}.check((text) => {
              try {
                schema ??= content()
                return {{V}}.safeParse(schema, JSON.parse(text)).success
              } catch {
                return false
              }
            }, 'Expected JSON text holding a value of its content type'),
          )
        }

        """;

    /// <summary>
    /// An object written against arrays (<see cref="ValibotExpression.ObjectSchema.RefusesArrays"/>). The check is the first of a pipe, so it
    /// sees the value before the object's schema reads it as an object, and a value it refuses goes no further. A pipe has no entries,
    /// which an object spread from this one, and a caller who reads one key's schema, take from here, so they are put back.
    /// Alternatives are in docs/decisions/0215-a-valibot-object-refuses-an-array.md.
    /// </summary>
    private const string NoArrayHelper = $$"""

        // An object schema that takes no array: Valibot's own takes one that has every key it requires, and drops or keeps its items
        // as an object's. It has the object's entries, and isn't one that v.pick, v.omit and v.partial take.
        const {{ValibotModule.NoArrayHelperName}} = /* @__NO_SIDE_EFFECTS__ */ <T extends {{V}}.GenericSchema & { readonly entries: {{V}}.ObjectEntries }>(
          schema: T,
        ): {{V}}.GenericSchema<{{V}}.InferInput<T>, {{V}}.InferOutput<T>> & { readonly entries: T['entries'] } =>
          Object.assign(
            {{V}}.pipe({{V}}.custom<{{V}}.InferInput<T>>((value) => !Array.isArray(value), 'Invalid type: Expected Object but received Array'), schema),
            { entries: schema.entries },
          )

        """;

    /// <summary>
    /// Whether a value is a plain object, decided as Zod 4.6.7 decides it for <c>z.record</c> and <c>z.json</c>: by what made it, so one
    /// with no prototype, or of another realm (a test runner's, a worker's), is one, and an array, a <c>Date</c> or a <c>Map</c> isn't.
    /// </summary>
    private const string PlainObjectHelper = $$"""

        // Whether a value is a plain object, as JSON.parse makes one: no array, Date or Map, which v.record takes as an object.
        const {{ValibotModule.PlainObjectHelperName}} = (value: unknown): boolean => {
          if (typeof value !== 'object' || value === null) return false
          const made: unknown = value.constructor
          return typeof made !== 'function' || Object.prototype.hasOwnProperty.call(Object(made.prototype), 'isPrototypeOf')
        }

        """;

    /// <summary>
    /// Whether an object has a key of its own, for the two helpers below. Valibot 1.6.0 never reads or gives back an own key named
    /// <c>constructor</c>, <c>prototype</c> or <c>__proto__</c> that a schema's entries don't list: <c>v.record</c>, <c>v.looseObject</c> and
    /// <c>v.objectWithRest</c> all skip it, unchecked (observed: <c>ValibotObservationTests</c>). The first two are ordinary keys of JSON. The
    /// third is dropped by Zod too, and stays so (docs/decisions/0092-a-key-named-proto-is-refused-by-the-typescript-emitters.md).
    /// </summary>
    private const string OwnKeyHelper = $$"""

        // Whether a value has a key of its own. Valibot drops an object's constructor and prototype keys, unchecked, unless its schema
        // lists them, so the helpers below list the ones a value has.
        const {{ValibotModule.OwnKeyHelperName}} = (value: unknown, key: string): boolean =>
          typeof value === 'object' && value !== null && Object.prototype.hasOwnProperty.call(value, key)

        """;

    /// <summary>
    /// A record (<see cref="ValibotExpression.PlainRecord"/>). <c>v.lazy</c> gives the value to a function that picks its schema, and hands on the
    /// caller's config and each issue's path, so a value with neither key costs only the look, and one with either is checked by a
    /// schema that lists it. Each is listed only where the value has it, since every object inherits a <c>constructor</c>. The schemas are
    /// built once. The types are the record's own, since naming <c>Record</c> would name a global type, which a declaration may shadow
    /// (<c>EmitCheckTests</c> compiles a module that declares it), and typescript-eslint's <c>consistent-indexed-object-style</c>
    /// refuses an index signature outside a recursive type.
    /// </summary>
    private const string PlainRecordHelper = $$"""

        // A record schema of the values' schema, which takes a plain object only and keeps every key but __proto__.
        const {{ValibotModule.PlainRecordHelperName}} = /* @__NO_SIDE_EFFECTS__ */ <T extends {{V}}.GenericSchema>(
          values: T,
        ): {{V}}.GenericSchema<{{V}}.InferInput<{{V}}.RecordSchema<{{V}}.StringSchema<undefined>, T, undefined>>, {{V}}.InferOutput<{{V}}.RecordSchema<{{V}}.StringSchema<undefined>, T, undefined>>> => {
          const record = {{V}}.record({{V}}.string(), values)
          const withPrototype = {{V}}.objectWithRest({ prototype: values }, values) as {{V}}.GenericSchema as typeof record
          const withConstructor = {{V}}.objectWithRest({ constructor: values, prototype: {{V}}.exactOptional(values) }, values) as {{V}}.GenericSchema as typeof record
          return {{V}}.pipe(
            {{V}}.custom<{{V}}.InferInput<typeof record>>({{ValibotModule.PlainObjectHelperName}}, (issue) => `Invalid type: Expected Object but received ${issue.received}`),
            {{V}}.lazy((input) => ({{ValibotModule.OwnKeyHelperName}}(input, 'constructor') ? withConstructor : {{ValibotModule.OwnKeyHelperName}}(input, 'prototype') ? withPrototype : record)),
          )
        }

        """;

    /// <summary>
    /// An object that keeps the keys it doesn't list (<see cref="ValibotExpression.ObjectSchema.Loose"/>), made as
    /// <see cref="PlainRecordHelper"/> is. The entries are put back for the reason <see cref="NoArrayHelper"/> gives, and come last in each
    /// schema, so that a key the object lists itself keeps its own.
    /// </summary>
    private const string OpenObjectHelper = $$"""

        // A loose object schema that keeps every key but __proto__. It has the object's entries.
        const {{ValibotModule.OpenObjectHelperName}} = /* @__NO_SIDE_EFFECTS__ */ <T extends {{V}}.GenericSchema & { readonly entries: {{V}}.ObjectEntries }>(
          schema: T,
        ): {{V}}.GenericSchema<{{V}}.InferInput<T>, {{V}}.InferOutput<T>> & { readonly entries: T['entries'] } => {
          const withPrototype = {{V}}.looseObject({ prototype: {{V}}.unknown(), ...schema.entries }) as {{V}}.GenericSchema as T
          const withConstructor = {{V}}.looseObject({ constructor: {{V}}.unknown(), prototype: {{V}}.exactOptional({{V}}.unknown()), ...schema.entries }) as {{V}}.GenericSchema as T
          return Object.assign(
            {{V}}.lazy((input) => ({{ValibotModule.OwnKeyHelperName}}(input, 'constructor') ? withConstructor : {{ValibotModule.OwnKeyHelperName}}(input, 'prototype') ? withPrototype : schema)),
            { entries: schema.entries },
          )
        }

        """;

    /// <summary>
    /// The schema of any JSON value (<see cref="ValibotModule.JsonValue"/>), named <paramref name="name"/>, and its type: what
    /// <c>JSON.parse</c> gives, and nothing else, as Zod's <c>z.json()</c> is (observed: <c>ValibotObservationTests</c>). A number is
    /// finite, since <c>JSON.parse("1e400")</c> is an infinity, which JSON can't hold. An object is a
    /// record of a plain object only (<see cref="PlainRecordHelper"/>), and the schema is built once, naming itself only through <c>v.lazy</c>. The type is written with an index signature, which a recursive type alias may hold where <c>Record</c> can't (TS2456), and
    /// which typescript-eslint's <c>consistent-indexed-object-style</c> allows for that reason.
    /// </summary>
    private static string JsonValueHelper(string name) => $$"""

        // Any JSON value, as JSON.parse gives it: Valibot has no schema of its own for one.
        type {{name}} = string | number | boolean | null | {{name}}[] | { [key: string]: {{name}} }
        const {{name}}: {{V}}.GenericSchema<{{name}}> = {{V}}.union([
          {{V}}.string(),
          {{V}}.pipe({{V}}.number(), {{V}}.finite()),
          {{V}}.boolean(),
          {{V}}.null(),
          {{V}}.array({{V}}.lazy(() => {{name}})),
          {{ValibotModule.PlainRecordHelperName}}({{V}}.lazy(() => {{name}})),
        ])

        """;

    /// <summary>The name Valibot is imported under, for the helpers' text.</summary>
    private const string V = ValibotModule.ValibotName;

    /// <summary>The module as text.</summary>
    public static string Print(ValibotModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        var output = new StringBuilder();
        foreach (var line in module.Header.SelectMany(Wrapped))
            output.Append(line.Length == 0 ? "//" : "// " + Comment(line)).Append('\n');
        output.Append("import * as " + ValibotModule.ValibotName + " from 'valibot'\n");
        foreach (var import in module.Imports)
            output.Append("import { ").Append(string.Join(", ", import.Names)).Append(" } from ").Append(SingleQuoted(import.From)).Append('\n');
        if (module.JsonTextHelper)
            output.Append(JsonTextHelper);
        if (module.MultipleOfHelper)
            output.Append(TypeScriptHelpers.MultipleOfHelper);
        if (module.JsonTypeHelper)
            output.Append(TypeScriptHelpers.JsonTypeHelper);
        if (module.JsonTypeRefusalHelper)
            output.Append(TypeScriptHelpers.JsonTypeRefusalHelper);
        if (module.SentJsonHelper)
            output.Append(TypeScriptHelpers.SentJsonHelper);
        if (module.EscapedJsonHelper)
            output.Append(TypeScriptHelpers.EscapedJsonHelper);
        if (module.NoArrayHelper)
            output.Append(NoArrayHelper);
        if (module.PlainRecordHelper || module.OpenObjectHelper)
            output.Append(OwnKeyHelper);
        if (module.PlainRecordHelper)
            output.Append(PlainObjectHelper).Append(PlainRecordHelper);
        if (module.OpenObjectHelper)
            output.Append(OpenObjectHelper);
        if (module.JsonValue is { } jsonValue)
            output.Append(JsonValueHelper(jsonValue));
        if (module.Folds is { Count: > 0 } folds)
        {
            output.Append(TypeScriptHelpers.CanonicalHelper).Append("const folds = {\n");
            foreach (var (name, fold) in folds.OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                output.Append("  ").Append(DoubleQuoted(name)).Append(": {\n")
                    .Append("    ignored: ").Append(Units(fold.Ignored)).Append(",\n")
                    .Append("    classes: [")
                    .Append(string.Join(", ", fold.Classes.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => "[" + DoubleQuoted(c.Key) + ", " + Units(c.Value) + "]")))
                    .Append("],\n  },\n");
            }

            output.Append("} as const\n");
        }

        // The schemas of a cycle's types, kept until the other properties of each are written, which any of them may spread.
        var waiting = new StringBuilder();
        foreach (var (declaration, next) in module.Declarations.Zip(module.Declarations.Skip(1).Append(null)))
        {
            output.Append('\n');
            // A declaration's own schema may carry notes too (a result that is unknown, or JSON text): they follow its summary.
            output.Append(Documentation(
                [
                    .. DescriptionLines(declaration.Description),
                    .. declaration.Summary is { } summary ? [summary] : Array.Empty<string>(),
                    .. ValibotNotes.Of(declaration.Schema).Select(n => n.Text),
                    .. declaration.Explanation,
                ],
                "",
                declaration.Internal ? InternalTag : null));
            if (!declaration.Exported)
            {
                output.Append(declaration.Internal ? "export const " : "const ").Append(declaration.Name).Append(" = ").Append(Expression(declaration.Schema)).Append('\n');
                continue;
            }

            var schema = ValibotModule.SchemaOf(declaration.Name);
            var infer = ValibotModule.ValibotName + (declaration.Input ? ".InferInput" : ".InferOutput");
            if (declaration is { Recursive: true, Schema: ValibotExpression.ObjectSchema obj })
            {
                var schemas = declaration.Cycle is null ? output : waiting;
                Recursive(output, schemas, declaration.Name, obj);
                if (declaration.Cycle is not null && next?.Cycle != declaration.Cycle)
                {
                    output.Append('\n').Append(waiting);
                    waiting.Clear();
                }

                continue;
            }

            output.Append("export const ").Append(schema).Append(" = ").Append(Expression(declaration.Schema)).Append('\n')
                .Append("export type ").Append(declaration.Name).Append(" = " + infer + "<typeof ").Append(schema).Append(">\n");
        }

        return output.ToString();
    }

    /// <summary>
    /// A type whose schema refers to itself (<see cref="ValibotDeclaration.Recursive"/>): its other properties as an unexported
    /// object, <c>NodeFields</c>; its type as the type Valibot infers for that object with the recursive properties' types written
    /// out; and its schema, annotated with that type, spreading the object's entries before the recursive properties. TypeScript
    /// can't infer a type from a schema that names itself (TS7022), so the annotation is what lets it refer to itself, and a type
    /// written out wider than its schema would go unnoticed by the compiler: <c>EmitCheckTests</c> compares each such type with
    /// the one the schema checks. Its input type is <c>unknown</c>. The annotation also names the entries a copy of the object reads
    /// from it (<see cref="ValibotProperty.Entry"/>), which <c>GenericSchema</c> alone would hide.
    /// </summary>
    /// <param name="output">Where its other properties and its type are written.</param>
    /// <param name="schemas">Where its schema is: the same, unless the types of its cycle are written together (<see cref="ValibotDeclaration.Cycle"/>).</param>
    /// <param name="name">The type's name.</param>
    /// <param name="obj">Its object.</param>
    private static void Recursive(StringBuilder output, StringBuilder schemas, string name, ValibotExpression.ObjectSchema obj)
    {
        var fields = ValibotModule.FieldsOf(name);
        var schema = ValibotModule.SchemaOf(name);
        var plain = obj with { Properties = [.. obj.Properties.Where(p => !p.Recursive)], Strict = false, Loose = false, RefusesArrays = false };
        output.Append("const ").Append(fields).Append(" = ").Append(ObjectSchema(plain)).Append('\n')
            .Append("export type ").Append(name).Append(" = " + ValibotModule.ValibotName + ".InferOutput<typeof ").Append(fields).Append("> & {\n");
        foreach (var property in obj.Properties.Where(p => p.Recursive))
        {
            var (type, optional) = TypeOf(property.Value);
            output.Append("  ").Append(Key(property.Key)).Append(optional ? "?: " : ": ").Append(type).Append('\n');
        }

        output.Append("}\n");
        schemas.Append("export const ").Append(schema).Append(": " + ValibotModule.ValibotName + ".GenericSchema<unknown, ").Append(name).Append('>');
        var entries = obj.Properties.Where(p => p.Entry).Select(p => $"readonly {Key(p.Key)}: {V}.GenericSchema<unknown, {name}[{DoubleQuoted(p.Key)}]>").ToList();
        if (entries.Count > 0)
            schemas.Append(" & { readonly entries: { ").Append(string.Join("; ", entries)).Append(" } }");
        schemas.Append(" = ")
            .Append(ObjectSchema(obj with { Properties = [.. obj.Properties.Where(p => p.Recursive)], Spread = fields })).Append('\n');
    }

    /// <summary>
    /// The TypeScript type of what <paramref name="expression"/> gives, as Valibot infers it, and whether it may be absent from an
    /// object: for a recursive property, whose type is written out. A reference into the cycle is its type's name, and any other
    /// schema the module names is the type Valibot infers for it.
    /// </summary>
    internal static (string Type, bool Optional) TypeOf(ValibotExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return expression switch
        {
            ValibotExpression.Call { Function: "optional", Arguments: [var inner] } => (Grouped(TypeOf(inner).Type) + " | undefined", true),
            ValibotExpression.Pipe pipe when pipe.Schema is ValibotExpression.Call { Function: "optional" } =>
                pipe.Steps.All(s => s is ValibotExpression.Call { Function: "description" }) ? TypeOf(pipe.Schema) : throw Unwritable(expression),
            _ => (Type(expression), false),
        };
    }

    /// <summary>The type of what <paramref name="expression"/> gives, a value present.</summary>
    private static string Type(ValibotExpression expression) => expression switch
    {
        ValibotExpression.Name name => ValibotModule.ValibotName + ".InferOutput<typeof " + name.Path + ">",
        ValibotExpression.Lazy lazy when lazy.Target.Path.EndsWith(TypeScriptModuleNames.SchemaSuffix, StringComparison.Ordinal) =>
            lazy.Target.Path[..^TypeScriptModuleNames.SchemaSuffix.Length],
        ValibotExpression.LazyEntry entry => entry.Type + "[" + DoubleQuoted(entry.Key) + "]",
        ValibotExpression.Noted noted => Type(noted.Expression),
        // Named through globalThis, since a type the module declares may be named Record.
        ValibotExpression.PlainRecord record => "globalThis.Record<string, " + Type(record.Values) + ">",
        ValibotExpression.JsonText => "string",
        ValibotExpression.Canonical canonical => string.Join(" | ", canonical.Items.Select(DoubleQuoted)),
        ValibotExpression.Union union => string.Join(" | ", union.Variants.Select(v => Grouped(Type(v)))),
        ValibotExpression.Pipe pipe => pipe.Steps.Aggregate(Type(pipe.Schema), (type, step) => step switch
        {
            ValibotExpression.Call { Function: "brand", Arguments: [ValibotExpression.Text brand] } =>
                Grouped(type) + " & " + ValibotModule.ValibotName + ".Brand<" + DoubleQuoted(brand.Value) + ">",
            ValibotExpression.Call { Function: "transform" or "rawTransform" } => throw Unwritable(expression),
            ValibotExpression.Call => type,
            _ => throw Unwritable(expression),
        }),
        ValibotExpression.ObjectSchema obj => ObjectType(obj),
        ValibotExpression.Call call => call switch
        {
            { Function: "string" or "number" or "boolean" or "bigint" or "unknown" or "never" or "null", Arguments: [] } => call.Function,
            { Function: "date", Arguments: [] } => "Date",
            { Function: "instance", Arguments: [ValibotExpression.Name type] } => type.Path,
            { Function: "picklist", Arguments: [ValibotExpression.ArrayLiteral items] } => string.Join(" | ", items.Items.Select(Expression)),
            { Function: "array", Arguments: [var items] } => Grouped(Type(items)) + "[]",
            { Function: "strictTuple", Arguments: [ValibotExpression.ArrayLiteral items] } => "[" + string.Join(", ", items.Items.Select(Type)) + "]",
            { Function: "nullable", Arguments: [var inner] } => Grouped(Type(inner)) + " | null",
            { Function: "optional", Arguments: [var inner] } => Grouped(Type(inner)) + " | undefined",
            _ => throw Unwritable(expression),
        },
        _ => throw Unwritable(expression),
    };

    /// <summary>An object's type, a property to a line's worth, with its spread's type first and a loose one's other keys.</summary>
    private static string ObjectType(ValibotExpression.ObjectSchema obj)
    {
        var properties = obj.Properties.Select(p => TypeOf(p.Value) is var (type, optional) ? Key(p.Key) + (optional ? "?: " : ": ") + type : "").ToList();
        if (obj.Loose)
            properties.Add("[key: string]: unknown");
        var own = "{ " + string.Join("; ", properties) + " }";
        return obj.Spread is { } spread ? ValibotModule.ValibotName + ".InferOutput<typeof " + spread + "> & " + own : own;
    }

    /// <summary>A type in parentheses when it is a union or an intersection, so that it can be an array's items or a union's part.</summary>
    private static string Grouped(string type) =>
        type.Contains(" | ", StringComparison.Ordinal) || type.Contains(" & ", StringComparison.Ordinal) ? "(" + type + ")" : type;

    private static InvalidOperationException Unwritable(ValibotExpression expression) =>
        new($"A recursive property's schema the type printer can't write: {Expression(expression)}.");

    /// <summary>A property of an object read by its key: <c>.next</c>, or <c>["next link"]</c> where the key isn't an identifier.</summary>
    private static string Member(string key) => Key(key) == key ? "." + key : "[" + DoubleQuoted(key) + "]";

    /// <summary>An expression as TypeScript, on one line but for an object schema, which puts each property on its own.</summary>
    public static string Expression(ValibotExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return expression switch
        {
            ValibotExpression.Name name => name.Path,
            ValibotExpression.Call call => ValibotModule.ValibotName + "." + call.Function + "(" + List(call.Arguments) + ")",
            ValibotExpression.Pipe pipe => ValibotModule.ValibotName + ".pipe(" + List([pipe.Schema, .. pipe.Steps]) + ")",
            ValibotExpression.Union union => ValibotModule.ValibotName + ".union([" + List(union.Variants) + "])",
            ValibotExpression.ObjectSchema obj => ObjectSchema(obj),
            ValibotExpression.Lazy lazy => ValibotModule.ValibotName + ".lazy(() => " + lazy.Target.Path + ")",
            ValibotExpression.LazyEntry entry => ValibotModule.ValibotName + ".lazy(() => " + entry.Schema.Path + ".entries" + Member(entry.Key) + ")",
            ValibotExpression.PlainRecord record => ValibotModule.PlainRecordHelperName + "(" + Expression(record.Values) + ")",
            ValibotExpression.JsonText text => ValibotModule.JsonTextHelperName + "(() => " + Expression(text.Content) + ")",
            ValibotExpression.JsonSent sent => ValibotModule.ValibotName + ".pipe(" + Expression(sent.Content) + ", " + ValibotModule.ValibotName + ".rawTransform(({ dataset, addIssue }) => "
                + Escaped(sent.Escaped, ValibotModule.SentJsonHelperName + "(dataset.value, (message) => { addIssue({ message }) })") + "), " + Expression(sent.Fits) + ")",
            ValibotExpression.Noted noted => Expression(noted.Expression),
            ValibotExpression.Number number => JavaScriptNumbers.Literal(number.Value),
            ValibotExpression.Text text => DoubleQuoted(text.Value),
            ValibotExpression.Canonical canonical => ValibotModule.ValibotName + ".pipe(" + ValibotModule.ValibotName + ".unknown(), " + ValibotModule.ValibotName
                + ".transform(canonicalOf(folds[" + DoubleQuoted(canonical.Fold) + "], " + Items(canonical.Items) + ")), " + ValibotModule.ValibotName + ".picklist(" + Items(canonical.Items) + "))",
            ValibotExpression.PaddedValues padded => "/^(?:" + string.Join("|", padded.Values.Select(RegexEscape)) + ")\\u0020*$/",
            ValibotExpression.BigIntLiteral big => big.Value + "n",
            ValibotExpression.Pattern pattern => "/^" + pattern.Source + "$/",
            ValibotExpression.TextRange range => "(value) => " + string.Join(" && ", new[]
            {
                range.Least is { } least ? "value >= " + DoubleQuoted(least) : null,
                range.Greatest is { } greatest ? "value <= " + DoubleQuoted(greatest) : null,
            }.OfType<string>()),
            ValibotExpression.CodePoints points => "(value) => [...value].length " + (points.Most ? "<= " : ">= ") + points.Count.ToString(CultureInfo.InvariantCulture),
            ValibotExpression.InstantInRange => "(value) => { const instant = Date.parse(value.replace(/^(.{16}):\\d{2}(\\.\\d+)?/, '$1')); return instant >= -62135596800000 && instant < 253402300800000 }",
            ValibotExpression.IntegerTextRange integers => "(value) => /^-?\\d+$/.test(value) && BigInt(value) >= " + integers.Least + "n && BigInt(value) <= " + integers.Greatest + "n",
            ValibotExpression.TextAtMost text => "(value) => String(value).length <= " + text.Most.ToString(CultureInfo.InvariantCulture),
            ValibotExpression.Boolean boolean => boolean.Value ? "true" : "false",
            ValibotExpression.MultipleOfStep step => "(value) => " + ValibotModule.MultipleOfHelperName + "(value, " + step.Digits + "n, " + step.Exponent.ToString(CultureInfo.InvariantCulture) + ")",
            ValibotExpression.JsonTypeKeeps { Limits: true } => "(text) => (" + ValibotModule.JsonTypeHelperName + "(text) ?? " + ValibotModule.JsonTypeRefusalHelperName + "(text)) === undefined",
            ValibotExpression.JsonTypeKeeps => "(text) => " + ValibotModule.JsonTypeHelperName + "(text) === undefined",
            ValibotExpression.JsonTypeChange { Limits: true } => "(issue) => " + ValibotModule.JsonTypeHelperName + "(issue.input) ?? " + ValibotModule.JsonTypeRefusalHelperName + "(issue.input) ?? ''",
            ValibotExpression.JsonTypeChange => "(issue) => " + ValibotModule.JsonTypeHelperName + "(issue.input) ?? ''",
            ValibotExpression.JsonTypeRefusesNothing => "(text) => " + ValibotModule.JsonTypeRefusalHelperName + "(text) === undefined",
            ValibotExpression.JsonTypeRefusal => "(issue) => " + ValibotModule.JsonTypeRefusalHelperName + "(issue.input) ?? ''",
            ValibotExpression.ArrayLiteral array => "[" + List(array.Items) + "]",
        };
    }

    /// <summary>
    /// An object schema, a property to a line. A property's notes are a documentation comment above it, one line for one
    /// note and a line each for more, so that an editor shows them with the property, and a formatter keeps them with it.
    /// </summary>
    private static string ObjectSchema(ValibotExpression.ObjectSchema obj)
    {
        var text = new StringBuilder((obj.RefusesArrays ? ValibotModule.NoArrayHelperName + "(" : "") + (obj.Loose ? ValibotModule.OpenObjectHelperName + "(" : "") + V)
            .Append(obj.Strict ? ".strictObject({\n" : obj.Loose ? ".looseObject({\n" : ".object({\n");
        if (obj.Spread is { } spread)
            text.Append("  ...").Append(spread).Append(".entries,\n");
        foreach (var property in obj.Properties)
        {
            text.Append(Documentation([.. DescriptionLines(property.Description), .. ValibotNotes.Of(property.Value).Select(n => n.Text), .. property.Explanation], "  "));
            text.Append("  ").Append(Key(property.Key)).Append(": ").Append(Expression(property.Value)).Append(",\n");
        }

        return text.Append("})" + (obj.Loose ? ")" : "") + (obj.RefusesArrays ? ")" : "")).ToString();
    }

    /// <summary>
    /// Text that matches itself in a regular expression literal: anything but a letter, digit or underscore as a
    /// <c>\uXXXX</c> escape, which can't be a metacharacter, close the literal or break the line. Without the
    /// <c>u</c> flag, a character outside the BMP is two such escapes, which match its UTF-16 code units in turn.
    /// </summary>
    private static string RegexEscape(string text) =>
        string.Concat(text.Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c.ToString() : $"\\u{(int)c:x4}"));

    private static string List(IEnumerable<ValibotExpression> items) => string.Join(", ", items.Select(Expression));

    /// <summary>The text <paramref name="sent"/> writes, through the escape for a <c>char</c> or <c>varchar</c> parameter where <paramref name="escaped"/>.</summary>
    private static string Escaped(bool escaped, string sent) => escaped ? ValibotModule.EscapedJsonHelperName + "(" + sent + ")" : sent;

    private static string Items(IEnumerable<string> items) => "[" + string.Join(", ", items.Select(DoubleQuoted)) + "]";

    /// <summary>
    /// A fold's characters as a string literal, each outside printable ASCII escaped (<c>\u00ad</c>), so that one that prints as
    /// nothing, such as the soft hyphen, can still be read.
    /// </summary>
    private static string Units(string units) =>
        "\"" + string.Concat(units.Select(c => c is >= ' ' and <= '~' and not '"' and not '\\' ? c.ToString() : "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture))) + "\"";
}
