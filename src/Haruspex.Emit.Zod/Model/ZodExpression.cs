using Haruspex.Collections;

namespace Haruspex.Emit.Zod.Model;

/// <summary>
/// A Zod schema expression, as the lowering stage builds it and the printer writes it: a call chain on <c>z</c>, an object
/// schema, a union, a reference to a schema defined elsewhere, JSON text, a note for the reader, or a literal argument. The set
/// is closed (the constructor is private), so the printer and anything else that reads an expression handle every case.
/// </summary>
/// <remarks>
/// The model is Zod's vocabulary rather than TypeScript's syntax tree: it holds what the generated code says, and leaves how
/// it is written (quotes, escapes, commas, line breaks) to the printer, the only stage that knows them. Records compare by
/// value, so two expressions that would print the same are equal. Why a model at all, rather than strings or a full TypeScript
/// AST, is argued in <c>docs/internals/11-emitting-code.md</c>.
/// </remarks>
internal abstract record ZodExpression
{
    private ZodExpression()
    {
    }

    /// <summary>A call of one of <c>z</c>'s schema builders: <c>z.string()</c>, <c>z.array(…)</c>.</summary>
    public static ZodExpression Z(string builder, params ZodExpression[] arguments) => new Call(new Name(ZodModule.ZodName), builder, [.. arguments]);

    /// <summary>This expression with a method called on it: <c>.max(10)</c>, <c>.nullable()</c>.</summary>
    public ZodExpression Then(string method, params ZodExpression[] arguments) => new Call(this, method, [.. arguments]);

    /// <summary>
    /// This schema with the database's description, <c>.describe("…")</c>, last, so that it describes the whole value, null and
    /// optional included, as <c>z.toJSONSchema</c> and an editor read it; this schema as it is for none.
    /// Why: docs/decisions/0128-a-column-s-description-reaches-the-fields-that-are-that-column.md.
    /// </summary>
    public ZodExpression Described(string? description) => description is null ? this : Then("describe", new Text(description));

    /// <summary>
    /// A name in scope, or a property path from one, written as it is: <c>z</c>, <c>z.iso</c>, <c>OrderSchema</c>, or a schema
    /// the config file imports. A reference to a schema defined elsewhere is one.
    /// </summary>
    /// <param name="Path">The name or path.</param>
    public sealed record Name(string Path) : ZodExpression;

    /// <summary>A method called on a target: one link of a call chain such as <c>z.int().min(0)</c>.</summary>
    /// <param name="Target">What the method is called on.</param>
    /// <param name="Method">The method's name.</param>
    /// <param name="Arguments">The arguments, in order.</param>
    public sealed record Call(ZodExpression Target, string Method, EquatableArray<ZodExpression> Arguments) : ZodExpression;

    /// <summary><c>z.union([…])</c>: a value that matches the first of its variants that accepts it.</summary>
    /// <param name="Variants">The variants, in the order they are tried.</param>
    public sealed record Union(EquatableArray<ZodExpression> Variants) : ZodExpression;

    /// <summary>
    /// <c>z.object({…})</c>, <c>z.strictObject({…})</c> or <c>z.looseObject({…})</c>: a named object type's schema, one property per
    /// field.
    /// </summary>
    /// <param name="Properties">The fields, in order.</param>
    /// <param name="Strict">Whether a key the type does not list fails parsing, rather than being removed.</param>
    public sealed record ObjectSchema(EquatableArray<ZodProperty> Properties, bool Strict) : ZodExpression
    {
        /// <summary>
        /// Whether a key the type does not list is kept, of any value, rather than removed: an open object's (JSON a column is
        /// declared to hold), whose other keys are its writer's, and so part of the value. Never with <see cref="Strict"/>.
        /// </summary>
        public bool Loose { get; init; }
    }

    /// <summary>
    /// A schema whose output type is branded (<c>.brand&lt;"Xml"&gt;()</c>): the value is checked as <paramref name="Target"/> checks
    /// it, and its type is no longer interchangeable with the plain type, since TypeScript reads the brand as a property no plain
    /// value has.
    /// </summary>
    /// <param name="Target">The schema that checks the value.</param>
    /// <param name="Brand">The brand's name.</param>
    public sealed record Branded(ZodExpression Target, string Brand) : ZodExpression;

    /// <summary>A string that must parse as JSON to a value of <paramref name="Content"/>, through the module's helper.</summary>
    /// <param name="Content">The schema of what the text holds.</param>
    /// <param name="Recursive">
    /// Whether the content reaches a recursive type. Its function is then written with its return type, <c>(): z.ZodType =&gt;</c>, the
    /// type the helper takes it as, so it changes no type: without it TypeScript infers the function's body while it infers the schema
    /// the body names, and gives up (TS7023) on a getter whose cycle runs through the text.
    /// </param>
    public sealed record JsonText(ZodExpression Content, bool Recursive = false) : ZodExpression;

    /// <summary>
    /// JSON a parameter is declared to hold, as a caller sends it: the value, checked by <paramref name="Content"/>, then serialised
    /// with <c>JSON.stringify</c> and the text checked by <paramref name="Fits"/>, the parameter's own type, which is what the
    /// driver sends: <c>Content.transform((value, ctx) =&gt; sentJson(value, …)).pipe(Fits)</c>, where the helper reports as an issue a
    /// value whose text wouldn't be the value checked (<c>TypeScriptHelpers.SentJsonHelper</c>). Its input type is the content's,
    /// its output a string (docs/decisions/0143-a-parameter-s-json-may-be-declared.md).
    /// </summary>
    /// <param name="Content">The schema of the JSON the parameter is declared to hold.</param>
    /// <param name="Fits">The schema of the parameter's own type, which the serialised text must fit.</param>
    /// <param name="Escaped">
    /// Whether every UTF-16 code unit past U+007F in a string value is written as a JSON escape, keys as written: for a <c>char</c> or
    /// <c>varchar</c> parameter, whose code page would change a character it lacks, where an escape is kept and read as the character;
    /// a path never finds an escaped key (docs/decisions/0145-varchar-json-is-read-through-its-code-page.md). <paramref name="Fits"/>
    /// checks the escaped text.
    /// </param>
    public sealed record JsonSent(ZodExpression Content, ZodExpression Fits, bool Escaped = false) : ZodExpression;

    /// <summary>
    /// An expression with a note for the reader of the generated file, such as why a check the IR states was left out. The
    /// note is not code: the printer writes it above the property that holds the expression.
    /// </summary>
    /// <param name="Expression">The expression the note is about.</param>
    /// <param name="Note">The note.</param>
    public sealed record Noted(ZodExpression Expression, ZodNote Note) : ZodExpression;

    /// <summary>A number argument, as decimal text written as it is: <c>0</c>, <c>-32768</c>, <c>99.99</c>, <c>1e-2</c>.</summary>
    /// <param name="Value">The number.</param>
    public sealed record Number(string Value) : ZodExpression;

    /// <summary>A string argument: a value of an enum, say. The printer quotes and escapes it.</summary>
    /// <param name="Value">The string.</param>
    public sealed record Text(string Value) : ZodExpression;

    /// <summary>A boolean argument, as in <c>{ local: true }</c>.</summary>
    /// <param name="Value">The value.</param>
    public sealed record Boolean(bool Value) : ZodExpression;

    /// <summary>
    /// A regular expression argument matching exactly one of <paramref name="Values"/> followed by any number of spaces, as a
    /// value of a padded type compares equal to its value set. The printer writes the pattern and escapes each value.
    /// </summary>
    /// <param name="Values">The values, as they are, without their trailing spaces.</param>
    public sealed record PaddedValues(EquatableArray<string> Values) : ZodExpression;

    /// <summary>
    /// One of <paramref name="Items"/>, a value mapped first to the item whose canonical form it has under the fold
    /// <paramref name="Fold"/> (<see cref="ZodModule.Folds"/>): <c>z.preprocess(canonicalOf(…), z.enum([…]))</c>. A value with
    /// no item's canonical form is left as it is, and the enum refuses it.
    /// </summary>
    /// <param name="Fold">The fold's name in the IR.</param>
    /// <param name="Items">The items, in the IR's (ordinal) order.</param>
    public sealed record Canonical(string Fold, EquatableArray<string> Items) : ZodExpression;

    /// <summary>A JavaScript <c>bigint</c> argument, written with its <c>n</c>: <c>9223372036854775807n</c>.</summary>
    /// <param name="Value">The integer, as decimal text.</param>
    public sealed record BigIntLiteral(string Value) : ZodExpression;

    /// <summary>
    /// A regular expression argument matching the whole of a string: <c>/^…$/</c>. The emitter writes its patterns itself, from
    /// a closed set; nothing from the IR is put in one unescaped.
    /// </summary>
    /// <param name="Source">The pattern between <c>^</c> and <c>$</c>, as a regular expression literal writes it.</param>
    public sealed record Pattern(string Source) : ZodExpression;

    /// <summary>
    /// A predicate on a string, <c>(value) =&gt; value &gt;= "…" &amp;&amp; value &lt;= "…"</c>, for <c>.refine</c>: the string lies between
    /// two others in code-unit order, which for ISO 8601 strings of one form is the order in time.
    /// </summary>
    /// <param name="Least">The least value, or null for none.</param>
    /// <param name="Greatest">The greatest value, or null for none.</param>
    public sealed record TextRange(string? Least, string? Greatest) : ZodExpression;

    /// <summary>
    /// A predicate on a string, for <c>.refine</c>: a date and time with an offset is within the years 1 to 9999 in UTC, as a
    /// <c>datetimeoffset</c> must be. The seconds are left out, since each end of the range is a whole minute, so the text read is of the
    /// one form ECMA-262 fixes. False, never an error, for text that isn't such a date, which another check has refused.
    /// </summary>
    public sealed record InstantInRange : ZodExpression;

    /// <summary>
    /// A predicate on a string, <c>(value) =&gt; value.length &lt;= n</c>, for <c>.refine</c>: at most <paramref name="Units"/> UTF-16
    /// code units, as JavaScript's <c>length</c> and SQL Server's <c>nvarchar</c> count them. Zod's own <c>.max</c> counts code points
    /// (4.6.7), so a character outside the Basic Multilingual Plane counts once there and twice here.
    /// </summary>
    /// <param name="Units">The most code units.</param>
    public sealed record UnitsAtMost(int Units) : ZodExpression;

    /// <summary>
    /// A predicate on a string, <c>(value) =&gt; /^-?\d+$/.test(value) &amp;&amp; BigInt(value) &gt;= …n &amp;&amp; BigInt(value) &lt;= …n</c>, for
    /// <c>.refine</c>: the string is an integer between two others, compared exactly. It tests the digits itself, although a
    /// <c>.regex</c> before it has too, because Zod 4.6.7 runs a refinement after a failed check, and <c>BigInt("1.5")</c> throws
    /// where a schema must refuse.
    /// </summary>
    /// <param name="Least">The least value, as decimal text.</param>
    /// <param name="Greatest">The greatest value, as decimal text.</param>
    public sealed record IntegerTextRange(string Least, string Greatest) : ZodExpression;

    /// <summary>
    /// A predicate on a number, <c>(value) =&gt; Number.isInteger(value)</c>, for <c>.refine</c>: the number is whole, of any size,
    /// where <c>.int()</c> takes only safe integers. Why:
    /// docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md.
    /// </summary>
    public sealed record WholeNumber : ZodExpression;

    /// <summary>
    /// A predicate on a number, <c>(value) =&gt; String(value).length &lt;= n</c>, for <c>.refine</c>: the text <c>JSON.stringify</c> writes
    /// of it is at most <paramref name="Most"/> characters, where the procedure reads it as text of that length (<see cref="Ir.IrTextLimit"/>).
    /// </summary>
    /// <param name="Most">The most characters.</param>
    public sealed record TextAtMost(int Most) : ZodExpression;

    /// <summary>
    /// A predicate on a number, <c>(value) =&gt; isMultipleOf(value, 1n, -2)</c>, for <c>.refine</c>: the text <c>JSON.stringify</c>
    /// writes of the number is a multiple of <paramref name="Digits"/> × 10^<paramref name="Exponent"/>, exactly, where Zod's own
    /// <c>.multipleOf</c> tests the doubles with a tolerance. Why: docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md.
    /// </summary>
    /// <param name="Digits">The step's significant digits, as decimal text with no trailing zero.</param>
    /// <param name="Exponent">The power of ten they are multiplied by.</param>
    public sealed record MultipleOfStep(string Digits, int Exponent) : ZodExpression;

    /// <summary>
    /// A predicate on JSON text, <c>(text) =&gt; jsonTypeChanges(text) === undefined</c>, for <c>.refine</c>: SQL Server's <c>json</c> type
    /// keeps the value of every number in the text, as <c>JSON.stringify</c> writes it. Paired with <see cref="JsonTypeChange"/>, the
    /// refusal's message. Why: docs/decisions/0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md.
    /// </summary>
    /// <param name="Limits">
    /// Whether the text may pass a limit of the type's too (<see cref="TypeScript.JsonTypeLimits"/>): the predicate is then
    /// <c>(text) =&gt; (jsonTypeChanges(text) ?? jsonTypeRefuses(text)) === undefined</c>, one check, so that a number both refuse is one issue. Why:
    /// docs/decisions/0210-json-a-function-writes-is-checked-for-the-json-type-s-limits.md.
    /// </param>
    public sealed record JsonTypeKeeps(bool Limits) : ZodExpression;

    /// <summary>
    /// The message of a refusal by <see cref="JsonTypeKeeps"/>, <c>(issue) =&gt; jsonTypeChanges(String(issue.input))</c>: which number
    /// the <c>json</c> type would change or refuse, and how.
    /// </summary>
    /// <param name="Limits">Whether the text may pass a limit of the type's too: then, of text with no such number, which limit.</param>
    public sealed record JsonTypeChange(bool Limits) : ZodExpression;

    /// <summary>
    /// A predicate on JSON text a caller writes, <c>(text) =&gt; jsonTypeRefuses(text) === undefined</c>, for <c>.refine</c>: it holds
    /// nothing SQL Server's <c>json</c> type was observed to refuse. Paired with <see cref="JsonTypeRefusal"/>, the refusal's message.
    /// Why: docs/decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md.
    /// </summary>
    public sealed record JsonTypeRefusesNothing : ZodExpression;

    /// <summary>The message of a refusal by <see cref="JsonTypeRefusesNothing"/>: what the <c>json</c> type would refuse, and its limit.</summary>
    public sealed record JsonTypeRefusal : ZodExpression;

    /// <summary>
    /// A predicate on a string, <c>(value) =&gt; new TextEncoder().encode(value).length &lt;= n</c>, for <c>.refine</c>: at most
    /// <paramref name="Bytes"/> bytes of UTF-8, as a <c>varchar(n)</c> in a UTF-8 collation counts them.
    /// </summary>
    /// <param name="Bytes">The most bytes.</param>
    public sealed record Utf8BytesAtMost(int Bytes) : ZodExpression;

    /// <summary>A number argument that is a power of ten, such as a decimal's step: <c>1</c>, <c>1e-2</c>.</summary>
    /// <param name="Exponent">The power, zero or less for a step.</param>
    public sealed record PowerOfTen(int Exponent) : ZodExpression;

    /// <summary>An array argument: <c>[a, b]</c>, as <c>z.tuple</c>, <c>z.enum</c> and <c>z.literal</c> take.</summary>
    /// <param name="Items">The items, in order.</param>
    public sealed record ArrayLiteral(EquatableArray<ZodExpression> Items) : ZodExpression;

    /// <summary>An object argument written on one line: <c>{ local: true }</c>, or the shape <c>.extend</c> takes.</summary>
    /// <param name="Properties">The properties, in order.</param>
    public sealed record ObjectLiteral(EquatableArray<ZodProperty> Properties) : ZodExpression;
}
