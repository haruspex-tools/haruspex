using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Haruspex.Emit.TypeScript;
using Haruspex.Emit.TypeScript.Printing;
using Haruspex.Emit.Valibot.Model;
using Haruspex.Ir;

namespace Haruspex.Emit.Valibot.Printing;

/// <summary>
/// Writes a <see cref="ValibotModule"/> as TypeScript: the only stage of the emitter that knows TypeScript's syntax, its
/// quoting, escaping and layout. It decides nothing about what the module says.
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
    /// The schema of any JSON value (<see cref="ValibotModule.JsonValue"/>), named <paramref name="name"/>, and its type: what
    /// <c>JSON.parse</c> gives, and nothing else, as Zod's <c>z.json()</c> is (observed: <c>ValibotObservationTests</c>). A number is
    /// finite, since <c>JSON.parse("1e400")</c> is an infinity, which JSON can't hold. An array is tried before an object, a record
    /// of a plain object only (<see cref="ValibotExpression.JsonObject"/>), which takes an array too. The type is written with an index signature, which a recursive type alias may hold where <c>Record</c> can't (TS2456), and
    /// which typescript-eslint's <c>consistent-indexed-object-style</c> allows for that reason.
    /// </summary>
    private static string JsonValueHelper(string name) => $$"""

        // Any JSON value, as JSON.parse gives it: Valibot has no schema of its own for one. An array is tried before an object, whose
        // record takes an array too; an object is a plain one, as JSON.parse makes, since a record takes any object.
        type {{name}} = string | number | boolean | null | {{name}}[] | { [key: string]: {{name}} }
        const {{name}}: {{V}}.GenericSchema<{{name}}> = {{V}}.lazy(() =>
          {{V}}.union([
            {{V}}.string(),
            {{V}}.pipe({{V}}.number(), {{V}}.finite()),
            {{V}}.boolean(),
            {{V}}.null(),
            {{V}}.array({{name}}),
            {{JsonObject(name)}},
          ]),
        )

        """;

    /// <summary>
    /// A JSON object whose values are of <paramref name="values"/>, the module's schema of any JSON value
    /// (<see cref="ValibotExpression.JsonObject"/>). The check is typed as a JSON value that is an object, so that beside the array
    /// that is always with it, the input type is exactly an array or an object of JSON values, as Zod's is; and it names no global type,
    /// which a declaration may shadow (<c>EmitCheckTests</c> compiles a module that declares <c>Record</c>), and has no index
    /// signature, which typescript-eslint's <c>consistent-indexed-object-style</c> refuses outside a recursive type.
    /// </summary>
    private static string JsonObject(string values) =>
        $"{V}.pipe({V}.custom<{values} & object>((value) => typeof value === 'object' && value !== null && Object.getPrototypeOf(value) === Object.prototype), {V}.record({V}.string(), {values}))";

    /// <summary>The name Valibot is imported under, for the helpers' text.</summary>
    private const string V = ValibotModule.ValibotName;

    /// <summary>
    /// The TSDoc tag on a binding exported only for the modules beside it: TypeScript's <c>stripInternal</c> and API tools
    /// leave such a name out of what a package offers.
    /// </summary>
    private const string InternalTag = "@internal";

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

        foreach (var declaration in module.Declarations)
        {
            output.Append('\n');
            // A declaration's own schema may carry notes too (a result that is unknown, or JSON text): they follow its summary.
            output.Append(Documentation(
                [
                    .. DescriptionLines(declaration.Description),
                    .. declaration.Summary is { } summary ? [summary] : Array.Empty<string>(),
                    .. ValibotNotes.Of(declaration.Schema).Select(n => n.Text),
                    .. declaration.Explanation,
                    .. declaration.Internal ? [InternalTag] : Array.Empty<string>(),
                ],
                ""));
            if (!declaration.Exported)
            {
                output.Append(declaration.Internal ? "export const " : "const ").Append(declaration.Name).Append(" = ").Append(Expression(declaration.Schema)).Append('\n');
                continue;
            }

            var schema = ValibotModule.SchemaOf(declaration.Name);
            var infer = ValibotModule.ValibotName + (declaration.Input ? ".InferInput" : ".InferOutput");
            if (declaration is { Recursive: true, Schema: ValibotExpression.ObjectSchema obj })
            {
                Recursive(output, declaration.Name, obj);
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
    /// the one the schema checks. Its input type is <c>unknown</c>.
    /// </summary>
    private static void Recursive(StringBuilder output, string name, ValibotExpression.ObjectSchema obj)
    {
        var fields = ValibotModule.FieldsOf(name);
        var schema = ValibotModule.SchemaOf(name);
        var plain = obj with { Properties = [.. obj.Properties.Where(p => !p.Recursive)], Strict = false, Loose = false };
        output.Append("const ").Append(fields).Append(" = ").Append(ObjectSchema(plain)).Append('\n')
            .Append("export type ").Append(name).Append(" = " + ValibotModule.ValibotName + ".InferOutput<typeof ").Append(fields).Append("> & {\n");
        foreach (var property in obj.Properties.Where(p => p.Recursive))
        {
            var (type, optional) = TypeOf(property.Value);
            output.Append("  ").Append(Key(property.Key)).Append(optional ? "?: " : ": ").Append(type).Append('\n');
        }

        output.Append("}\n")
            .Append("export const ").Append(schema).Append(": " + ValibotModule.ValibotName + ".GenericSchema<unknown, ").Append(name).Append("> = ")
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
        ValibotExpression.Noted noted => Type(noted.Expression),
        // Its type with an array's, as it always is (any JSON value, or any object or array), is exactly an array or an object of it.
        ValibotExpression.JsonObject obj => "(" + obj.Values.Path + " & object)",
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
            { Function: "record", Arguments: [_, var values] } => "Record<string, " + Type(values) + ">",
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
            ValibotExpression.JsonObject obj => JsonObject(obj.Values.Path),
            ValibotExpression.JsonText text => ValibotModule.JsonTextHelperName + "(() => " + Expression(text.Content) + ")",
            ValibotExpression.JsonSent sent => ValibotModule.ValibotName + ".pipe(" + Expression(sent.Content) + ", " + ValibotModule.ValibotName + ".transform((value) => "
                + (sent.Escaped ? TypeScriptHelpers.EscapedJson : "JSON.stringify(value)") + "), " + Expression(sent.Fits) + ")",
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
            ValibotExpression.IntegerTextRange integers => "(value) => /^-?\\d+$/.test(value) && BigInt(value) >= " + integers.Least + "n && BigInt(value) <= " + integers.Greatest + "n",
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
        var text = new StringBuilder(ValibotModule.ValibotName).Append(obj.Strict ? ".strictObject({\n" : obj.Loose ? ".looseObject({\n" : ".object({\n");
        if (obj.Spread is { } spread)
            text.Append("  ...").Append(spread).Append(".entries,\n");
        foreach (var property in obj.Properties)
        {
            text.Append(Documentation([.. DescriptionLines(property.Description), .. ValibotNotes.Of(property.Value).Select(n => n.Text), .. property.Explanation], "  "));
            text.Append("  ").Append(Key(property.Key)).Append(": ").Append(Expression(property.Value)).Append(",\n");
        }

        return text.Append("})").ToString();
    }

    /// <summary>A documentation comment of <paramref name="lines"/>: one line for one, a line each for more, none for none.</summary>
    private static string Documentation(IReadOnlyList<string> lines, string indent) => lines switch
    {
        [] => "",
        [var line] => indent + "/** " + Comment(line) + " */\n",
        _ => indent + "/**\n" + string.Concat(lines.Select(line => indent + " * " + Comment(line) + "\n")) + indent + " */\n",
    };

    /// <summary>
    /// A description from the database as lines of a documentation comment: a line each of its own, blank ones and trailing space
    /// left out, and each <c>@</c> written <c>\@</c>, since TypeScript reads one after a space as a tag (observed: <c>@deprecated</c>
    /// in a description would strike the field out in an editor). <see cref="Comment"/> makes the rest safe. None for none.
    /// </summary>
    private static IEnumerable<string> DescriptionLines(string? description) => description is null
        ? []
        : description.Split('\n').Select(line => line.TrimEnd().Replace("@", "\\@", StringComparison.Ordinal)).Where(line => line.Length > 0);

    /// <summary>
    /// A header line broken between words to fit 120 columns with its <c>// </c>; a list item's continuation lines are
    /// indented under its text.
    /// </summary>
    private static IEnumerable<string> Wrapped(string line)
    {
        const int width = 120 - 3;
        var indent = line.StartsWith("- ", StringComparison.Ordinal) ? "  " : "";
        var current = new StringBuilder();
        foreach (var word in line.Split(' '))
        {
            if (current.Length > 0 && current.Length + 1 + word.Length > width)
            {
                yield return current.ToString();
                current.Clear().Append(indent);
            }

            if (current.Length > 0 && current.ToString() != indent)
                current.Append(' ');
            current.Append(word);
        }

        yield return current.ToString();
    }

    /// <summary>
    /// Text that matches itself in a regular expression literal: anything but a letter, digit or underscore as a
    /// <c>\uXXXX</c> escape, which can't be a metacharacter, close the literal or break the line. Without the
    /// <c>u</c> flag, a character outside the BMP is two such escapes, which match its UTF-16 code units in turn.
    /// </summary>
    private static string RegexEscape(string text) =>
        string.Concat(text.Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c.ToString() : $"\\u{(int)c:x4}"));

    private static string List(IEnumerable<ValibotExpression> items) => string.Join(", ", items.Select(Expression));

    /// <summary>A property key: as it is when it is an identifier, otherwise a quoted string. A reserved word is a valid key.</summary>
    private static string Key(string name) => IrIdentifiers.IsIdentifier(name) ? name : DoubleQuoted(name);

    private static string DoubleQuoted(string text) => "\"" + Escaped(text) + "\"";

    private static string Items(IEnumerable<string> items) => "[" + string.Join(", ", items.Select(DoubleQuoted)) + "]";

    /// <summary>
    /// A fold's characters as a string literal, each outside printable ASCII escaped (<c>\u00ad</c>), so that one that prints as
    /// nothing, such as the soft hyphen, can still be read.
    /// </summary>
    private static string Units(string units) =>
        "\"" + string.Concat(units.Select(c => c is >= ' ' and <= '~' and not '"' and not '\\' ? c.ToString() : "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture))) + "\"";

    private static string SingleQuoted(string text) => "'" + Escaped(text).Replace("'", "\\'", StringComparison.Ordinal) + "'";

    /// <summary>A string's characters escaped as in JSON, which is valid inside a TypeScript string literal of either quote.</summary>
    private static string Escaped(string text) => JsonEncodedText.Encode(text, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString();

    /// <summary>
    /// Text made safe inside a comment. Names come from the IR, which comes from SQL where a bracketed identifier may hold
    /// anything, so a <c>*/</c> or a line break must not end the comment early.
    /// </summary>
    private static string Comment(string text) =>
        text.Replace("*/", "*\\/", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\u2028", " ", StringComparison.Ordinal)
            .Replace("\u2029", " ", StringComparison.Ordinal);
}
