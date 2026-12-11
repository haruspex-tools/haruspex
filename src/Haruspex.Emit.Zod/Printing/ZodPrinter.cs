using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Haruspex.Emit.TypeScript;
using Haruspex.Emit.Zod.Model;
using Haruspex.Ir;

namespace Haruspex.Emit.Zod.Printing;

/// <summary>
/// Writes a <see cref="ZodModule"/> as TypeScript: the only stage of the emitter that knows TypeScript's syntax, its
/// quoting, escaping and layout. It decides nothing about what the module says.
/// </summary>
/// <remarks>
/// The layout is fixed, two spaces of indent and LF line endings, and needs no formatter, so the output is deterministic. It
/// is not the layout a formatter (Prettier, Biome) would write: one would rewrite the file, and <c>haruspex check</c>, which
/// compares the text, would then report it (HAR6015), so the documentation tells users to keep the output folder out of
/// their formatter.
/// </remarks>
internal static class ZodPrinter
{
    /// <summary>
    /// JSON text with every UTF-16 code unit past U+007F in a string value written as a JSON escape, and keys as written: a path never
    /// finds a key written as an escape (observed by ann3-review), so a key the code page holds must arrive as itself, and one it
    /// lacks folds, which the reads allow for (<c>CodePageText</c>). Every string token is matched from the left, so each match starts at a real
    /// opening quote, and in <c>JSON.stringify</c>'s output one followed by <c>:</c> is a key and any other a value. It leaves no unit below U+0020, so the class of every unit but U+0020 to U+007F is
    /// those past U+007F, and a regular expression without the <c>u</c> flag matches each unit: a character outside the Basic
    /// Multilingual Plane becomes the escapes of its two surrogates, which the server reads back as the character (observed:
    /// <c>CodePageObservationTests</c>, <c>MssqlFunctionTests</c>).
    /// </summary>
    private const string EscapedJson = "JSON.stringify(value).replace(/\"(?:[^\"\\\\]|\\\\.)*\"(:?)/g, (s: string, key: string) => key === \":\" ? s : s.replace(/[^ -\\x7f]/g, (c) => \"\\\\u\" + c.charCodeAt(0).toString(16).padStart(4, \"0\")))";

    /// <summary>
    /// JSON text whose content the IR knows: a string that must parse to a value of the content's schema. The type stays
    /// <c>string</c>, since that is what arrives (the consumer parses it); the check only rejects text that does not hold
    /// what the IR claims. The content is a function so that it may name a schema written later, such as a recursive one.
    /// </summary>
    /// <remarks>
    /// The content's schema is built on the first value checked, by which time the module has finished loading, and kept: a
    /// content of more than a name (<c>z.array(RowSchema).min(1)</c>, a union of objects that <c>.extend</c> each other) costs
    /// a hundred times or more to build than to check a value against, so a list of rows would pay it once a row. Observed:
    /// <c>EmitCheckTests.The_json_text_helper_builds_its_content_s_schema_once_however_many_values_it_checks</c>.
    /// </remarks>
    private const string JsonTextHelper = $$"""

        // JSON text: a string that must parse to a value of its content's schema. Its type stays string. The content's schema is
        // built once, when the first value is checked, so it may name a schema declared later in the module.
        const {{ZodModule.JsonTextHelperName}} = (content: () => {{ZodModule.ZodName}}.ZodType): {{ZodModule.ZodName}}.ZodString => {
          let schema: {{ZodModule.ZodName}}.ZodType | undefined
          return {{ZodModule.ZodName}}.string().refine((text) => {
            try {
              schema ??= content()
              return schema.safeParse(JSON.parse(text)).success
            } catch {
              return false
            }
          }, { error: 'Expected JSON text holding a value of its content type' })
        }

        """;

    /// <summary>
    /// A canonical value set's mapping (<see cref="ZodExpression.Canonical"/>), by a fold as the IR README defines its canonical
    /// form: a value becomes the item whose canonical form it has, the first (the ordinally least, as the items are written) where
    /// two share one; any other is left as it is, for the enum to refuse. Each UTF-16 code unit is looked at alone, as the IR's fold
    /// is.
    /// </summary>
    /// <remarks>
    /// It names no type: a fold's shape is written out, its classes as pairs of a name and its characters, so neither a name of its
    /// own (<c>Fold</c>) nor a global generic (<c>Record</c>, <c>Map</c>) can be taken from it by a procedure or type the module
    /// declares under that name, which a type alias of the same name would shadow (<c>EmitCheckTests</c> compiles such a module). Its values, <c>canonicalOf</c>
    /// and <c>folds</c>, can't clash with a declaration's names, which are types and <c>…Schema</c> constants.
    /// </remarks>
    private const string CanonicalHelper = $$"""

        // A value set's canonical form, by a fold the IR gives for a column's collation: drop the characters it ignores, put each
        // class's name for its characters, keep the rest, then drop trailing spaces. A value maps to the first item whose canonical
        // form it has; any other value is left as it is, for the enum to refuse.
        const canonicalOf = (
          fold: { readonly ignored: string; readonly classes: readonly (readonly [string, string])[] },
          items: readonly string[],
        ): ((value: unknown) => unknown) => {
          const formOf = (value: string): string => {
            let form = ''
            for (let i = 0; i < value.length; i++) {
              const unit = value.charAt(i)
              if (fold.ignored.includes(unit)) continue
              form += fold.classes.find(([, units]) => units.includes(unit))?.[0] ?? unit
            }
            return form.replace(/ +$/, '')
          }
          const forms = items.map(formOf)
          return (value: unknown) => (typeof value === 'string' ? (items[forms.indexOf(formOf(value))] ?? value) : value)
        }

        """;

    /// <summary>
    /// The step check's helper (<see cref="ZodExpression.MultipleOfStep"/>): whether the text <c>JSON.stringify</c> writes of a number,
    /// which <c>String</c> writes alike, is a multiple of a step, exactly. The text is read as a whole number and a power of ten, and
    /// both it and the step are scaled to the lesser power, so the question is whether one whole number divides another, which a
    /// <c>bigint</c> answers exactly. Why: docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md.
    /// </summary>
    private const string MultipleOfHelper = $$"""

        // Whether the number JSON.stringify writes for a value is a multiple of digits * 10 ** exponent, exactly: the text's digits and
        // exponent are read as whole numbers, so nothing is rounded.
        const {{ZodModule.MultipleOfHelperName}} = (value: number, digits: bigint, exponent: number): boolean => {
          const parts = /^-?(\d+)(?:\.(\d+))?(?:e([+-]\d+))?$/.exec(String(value))
          if (parts === null) return false
          const fraction = parts[2] ?? ''
          const units = BigInt((parts[1] ?? '') + fraction)
          const power = Number(parts[3] ?? '0') - fraction.length
          return power >= exponent
            ? (units * 10n ** BigInt(power - exponent)) % digits === 0n
            : units % (digits * 10n ** BigInt(exponent - power)) === 0n
        }

        """;

    /// <summary>
    /// The <c>json</c> type's helper (<see cref="ZodExpression.JsonTypeKeeps"/>): the first number in JSON text whose value SQL Server's
    /// <c>json</c> type would not keep, said, or <c>undefined</c> when it keeps every one. Each string token is matched from the left, so
    /// each match starts at a real opening quote, and a number inside a string or a key is never read as one. The type keeps a number
    /// written without an exponent as written; one written with an exponent it reads as a double and keeps rounded half away from zero
    /// to 10 decimal places, refusing one 10^28 or more in size (error 1007), observed: <c>JsonTypeNumberObservationTests</c>. On the
    /// text <c>JSON.stringify</c> writes, whose exponent is negative only below 1e-6 and positive only from 1e21, that keeps the
    /// double's value exactly where a negative exponent's number has at most 10 decimal places, and a positive one's is at most the
    /// double 1e28 in size, the largest below 10^28. Why: docs/decisions/0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md.
    /// </summary>
    internal const string JsonTypeHelper = $$"""

        // The first number in JSON text that SQL Server's json type would not keep as the double it was written from, or undefined. The type
        // reads a number with an exponent as a double, keeps that double rounded to 10 decimal places and refuses one of 10^28 or more
        // (error 1007); it keeps any other as written. Exact on the text JSON.stringify writes.
        const {{ZodModule.JsonTypeHelperName}} = (text: string): string | undefined => {
          for (const [token, fraction, exponent] of text.matchAll(/"(?:[^"\\]|\\.)*"|-?\d+(?:\.(\d+))?(?:[eE]([+-]?\d+))?/g)) {
            if (exponent === undefined) continue
            const power = Number(exponent)
            if (power < 0 && (fraction ?? '').length - power > 10) return `The json type rounds ${token} to 10 decimal places`
            if (power >= 0 && Math.abs(Number(token)) > 1e28) return `The json type refuses ${token}, past 1e28 (error 1007)`
          }
          return undefined
        }

        """;

    /// <summary>
    /// The TSDoc tag on a binding exported only for the modules beside it: TypeScript's <c>stripInternal</c> and API tools
    /// leave such a name out of what a package offers.
    /// </summary>
    private const string InternalTag = "@internal";

    /// <summary>The module as text.</summary>
    public static string Print(ZodModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        var output = new StringBuilder();
        foreach (var line in module.Header.SelectMany(Wrapped))
            output.Append(line.Length == 0 ? "//" : "// " + Comment(line)).Append('\n');
        output.Append("import { " + ZodModule.ZodName + " } from 'zod'\n");
        foreach (var import in module.Imports)
            output.Append("import { ").Append(string.Join(", ", import.Names)).Append(" } from ").Append(SingleQuoted(import.From)).Append('\n');
        if (module.JsonTextHelper)
            output.Append(JsonTextHelper);
        if (module.MultipleOfHelper)
            output.Append(MultipleOfHelper);
        if (module.JsonTypeHelper)
            output.Append(JsonTypeHelper);
        if (module.Folds is { Count: > 0 } folds)
        {
            output.Append(CanonicalHelper).Append("const folds = {\n");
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
                    .. ZodNotes.Of(declaration.Schema).Select(n => n.Text),
                    .. declaration.Explanation,
                    .. declaration.Internal ? [InternalTag] : Array.Empty<string>(),
                ],
                ""));
            if (!declaration.Exported)
            {
                output.Append(declaration.Internal ? "export const " : "const ").Append(declaration.Name).Append(" = ").Append(Expression(declaration.Schema)).Append('\n');
                continue;
            }

            var schema = ZodModule.SchemaOf(declaration.Name);
            output.Append("export const ").Append(schema).Append(" = ").Append(Expression(declaration.Schema)).Append('\n')
                .Append("export type ").Append(declaration.Name).Append(" = " + ZodModule.ZodName + (declaration.Input ? ".input" : ".infer") + "<typeof ").Append(schema).Append(">\n");
        }

        return output.ToString();
    }

    /// <summary>An expression as TypeScript, on one line but for an object schema, which puts each property on its own.</summary>
    public static string Expression(ZodExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return expression switch
        {
            ZodExpression.Name name => name.Path,
            ZodExpression.Call call => Expression(call.Target) + "." + call.Method + "(" + List(call.Arguments) + ")",
            ZodExpression.Branded branded => Expression(branded.Target) + ".brand<" + DoubleQuoted(branded.Brand) + ">()",
            ZodExpression.Union union => ZodModule.ZodName + ".union([" + List(union.Variants) + "])",
            ZodExpression.ObjectSchema obj => ObjectSchema(obj),
            ZodExpression.JsonText text => ZodModule.JsonTextHelperName + "(() => " + Expression(text.Content) + ")",
            ZodExpression.JsonSent sent => Expression(sent.Content) + ".transform((value) => " + (sent.Escaped ? EscapedJson : "JSON.stringify(value)") + ").pipe(" + Expression(sent.Fits) + ")",
            ZodExpression.Noted noted => Expression(noted.Expression),
            ZodExpression.Number number => JavaScriptNumbers.Literal(number.Value),
            ZodExpression.Text text => DoubleQuoted(text.Value),
            ZodExpression.Boolean boolean => boolean.Value ? "true" : "false",
            ZodExpression.Canonical canonical => ZodModule.ZodName + ".preprocess(canonicalOf(folds[" + DoubleQuoted(canonical.Fold) + "], " + Items(canonical.Items) + "), "
                + ZodModule.ZodName + ".enum(" + Items(canonical.Items) + "))",
            ZodExpression.PaddedValues padded => "/^(?:" + string.Join("|", padded.Values.Select(RegexEscape)) + ")\\u0020*$/",
            ZodExpression.BigIntLiteral big => big.Value + "n",
            ZodExpression.Pattern pattern => "/^" + pattern.Source + "$/",
            ZodExpression.TextRange range => "(value) => " + string.Join(" && ", new[]
            {
                range.Least is { } least ? "value >= " + DoubleQuoted(least) : null,
                range.Greatest is { } greatest ? "value <= " + DoubleQuoted(greatest) : null,
            }.OfType<string>()),
            ZodExpression.Utf8BytesAtMost bytes => "(value) => new TextEncoder().encode(value).length <= " + bytes.Bytes.ToString(CultureInfo.InvariantCulture),
            ZodExpression.UnitsAtMost units => "(value) => value.length <= " + units.Units.ToString(CultureInfo.InvariantCulture),
            ZodExpression.IntegerTextRange integers => "(value) => /^-?\\d+$/.test(value) && BigInt(value) >= " + integers.Least + "n && BigInt(value) <= " + integers.Greatest + "n",
            ZodExpression.WholeNumber => "(value) => Number.isInteger(value)",
            ZodExpression.MultipleOfStep step => "(value) => " + ZodModule.MultipleOfHelperName + "(value, " + step.Digits + "n, " + step.Exponent.ToString(CultureInfo.InvariantCulture) + ")",
            ZodExpression.JsonTypeKeeps => "(text) => " + ZodModule.JsonTypeHelperName + "(text) === undefined",
            ZodExpression.JsonTypeChange => "(issue) => " + ZodModule.JsonTypeHelperName + "(String(issue.input))",
            ZodExpression.PowerOfTen power => power.Exponent == 0 ? "1" : "1e" + power.Exponent.ToString(CultureInfo.InvariantCulture),
            ZodExpression.ArrayLiteral array => "[" + List(array.Items) + "]",
            ZodExpression.ObjectLiteral obj => "{ " + string.Join(", ", obj.Properties.Select(p => Key(p.Key) + ": " + Expression(p.Value))) + " }",
        };
    }

    /// <summary>
    /// An object schema, a property to a line. A property's notes are a documentation comment above it, one line for one
    /// note and a line each for more, so that an editor shows them with the property, and a formatter keeps them with it.
    /// </summary>
    private static string ObjectSchema(ZodExpression.ObjectSchema obj)
    {
        var text = new StringBuilder(ZodModule.ZodName).Append(obj.Strict ? ".strictObject({\n" : obj.Loose ? ".looseObject({\n" : ".object({\n");
        foreach (var property in obj.Properties)
        {
            text.Append(Documentation([.. DescriptionLines(property.Description), .. ZodNotes.Of(property.Value).Select(n => n.Text), .. property.Explanation], "  "));

            if (property.Getter)
                text.Append("  get ").Append(Key(property.Key)).Append("() { return ").Append(Expression(property.Value)).Append(" },\n");
            else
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

    private static string List(IEnumerable<ZodExpression> items) => string.Join(", ", items.Select(Expression));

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
