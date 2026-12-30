using Haruspex.Collections;

namespace Haruspex.Emit.Valibot.Model;

/// <summary>
/// A Valibot schema expression, as the lowering stage builds it and the printer writes it: a call of one of Valibot's functions, a
/// schema with the actions piped after it, an object schema, a union, a reference to a schema defined elsewhere, JSON text, a note
/// for the reader, or a literal argument. The set is closed (the constructor is private), so the printer and anything else that
/// reads an expression handle every case.
/// </summary>
/// <remarks>
/// The model is Valibot's vocabulary rather than TypeScript's syntax tree: it holds what the generated code says, and leaves how
/// it is written (quotes, escapes, commas, line breaks) to the printer, the only stage that knows them. Records compare by
/// value, so two expressions that would print the same are equal. Valibot builds a schema from functions rather than methods:
/// a check is an action in a pipe, <c>v.pipe(v.string(), v.maxLength(10))</c>, and null and absence wrap the schema,
/// <c>v.nullable(…)</c>, <c>v.optional(…)</c>. Why a model at all is argued in <c>docs/internals/11-emitting-code.md</c>.
/// </remarks>
internal abstract record ValibotExpression
{
    private ValibotExpression()
    {
    }

    /// <summary>A call of one of Valibot's functions: <c>v.string()</c>, <c>v.array(…)</c>, an action such as <c>v.maxLength(10)</c>.</summary>
    public static Call V(string function, params ValibotExpression[] arguments) => new(function, [.. arguments]);

    /// <summary>
    /// This schema with an action piped after it, <c>v.pipe(this, v.action(…))</c>: one pipe however many actions follow, the
    /// action after those already there.
    /// </summary>
    public ValibotExpression Then(string action, params ValibotExpression[] arguments) => Then(V(action, arguments));

    /// <summary>This schema with <paramref name="step"/> piped after it: an action, or a schema the output must pass too.</summary>
    public ValibotExpression Then(ValibotExpression step) =>
        this is Pipe pipe ? pipe with { Steps = [.. pipe.Steps, step] } : new Pipe(this, [step]);

    /// <summary><c>v.nullable(this)</c>: null, or a value this schema accepts.</summary>
    public Call Nullable() => V("nullable", this);

    /// <summary><c>v.optional(this)</c>: a key that may be absent, or a value this schema accepts.</summary>
    public Call Optional() => V("optional", this);

    /// <summary>
    /// This schema with the database's description, <c>v.description("…")</c>, last, so that it describes the whole value, null and
    /// optional included, as an editor and a JSON Schema converter read it; this schema as it is for none. An object still reads a
    /// key whose schema is a pipe from <c>v.optional</c> as optional (observed: <c>ValibotObservationTests</c>).
    /// Why: docs/decisions/0128-a-column-s-description-reaches-the-fields-that-are-that-column.md.
    /// </summary>
    public ValibotExpression Described(string? description) => description is null ? this : Then("description", new Text(description));

    /// <summary>
    /// A name in scope, written as it is: <c>OrderSchema</c>, a schema the config file imports, or <c>Buffer</c>. A reference to a
    /// schema defined elsewhere is one.
    /// </summary>
    /// <param name="Path">The name.</param>
    public sealed record Name(string Path) : ValibotExpression;

    /// <summary>A call of one of Valibot's functions, a schema or an action: <c>v.number()</c>, <c>v.minValue(0)</c>.</summary>
    /// <param name="Function">The function's name.</param>
    /// <param name="Arguments">The arguments, in order.</param>
    public sealed record Call(string Function, EquatableArray<ValibotExpression> Arguments) : ValibotExpression;

    /// <summary>
    /// <c>v.pipe(schema, …steps)</c>: the value checked by <paramref name="Schema"/>, then by each step in turn, an action or a
    /// schema. Valibot runs every check of a pipe after a failed one, as Zod does, so a check after a pattern guards itself.
    /// </summary>
    /// <param name="Schema">The schema the pipe starts from.</param>
    /// <param name="Steps">The actions and schemas after it, in order.</param>
    public sealed record Pipe(ValibotExpression Schema, EquatableArray<ValibotExpression> Steps) : ValibotExpression;

    /// <summary><c>v.union([…])</c>: a value that matches the first of its variants that accepts it.</summary>
    /// <param name="Variants">The variants, in the order they are tried.</param>
    public sealed record Union(EquatableArray<ValibotExpression> Variants) : ValibotExpression;

    /// <summary>
    /// <c>v.object({…})</c>, <c>v.strictObject({…})</c> or <c>v.looseObject({…})</c>: a named object type's schema, one property per
    /// field.
    /// </summary>
    /// <param name="Properties">The fields, in order.</param>
    /// <param name="Strict">Whether a key the type does not list fails parsing, rather than being removed.</param>
    public sealed record ObjectSchema(EquatableArray<ValibotProperty> Properties, bool Strict) : ValibotExpression
    {
        /// <summary>
        /// Whether a key the type does not list is kept, of any value, rather than removed: an open object's (JSON a column is
        /// declared to hold), whose other keys are its writer's, and so part of the value. Written through the module's helper,
        /// <c>openObject(v.looseObject({…}))</c>, since <c>v.looseObject</c> alone drops two such keys. Never with <see cref="Strict"/>.
        /// </summary>
        public bool Loose { get; init; }

        /// <summary>
        /// Whether it is written against arrays, through the module's helper: <c>noArray(v.object({…}))</c>. Valibot's check of an
        /// object takes an array that has every key it requires, as an object of the array's indexes, and Zod's takes none.
        /// </summary>
        public bool RefusesArrays { get; init; }

        /// <summary>
        /// The binding of an object whose keys this one starts with, written <c>...Target.entries</c> before the properties: a
        /// variant of a union refusing its siblings' keys is its own type's object with those keys added, as
        /// <c>v.optional(v.never())</c>. Null for an object of its properties alone.
        /// </summary>
        public string? Spread { get; init; }
    }

    /// <summary>
    /// A schema defined after the place that names it, <c>v.lazy(() =&gt; Target)</c>: a reference back into a recursive type's own
    /// cycle, which the module may not have declared yet where the reference is written.
    /// </summary>
    /// <param name="Target">The schema, a name.</param>
    public sealed record Lazy(Name Target) : ValibotExpression;

    /// <summary>
    /// A recursive property's schema as its own type's object has it, <c>v.lazy(() =&gt; NodeSchema.entries.next)</c>: what a copy of that
    /// object puts at the key (<see cref="ValibotProperty.Entry"/>).
    /// </summary>
    /// <param name="Schema">The type's schema.</param>
    /// <param name="Type">The type, whose property's type this is.</param>
    /// <param name="Key">The property's key.</param>
    public sealed record LazyEntry(Name Schema, string Type, string Key) : ValibotExpression;

    /// <summary>
    /// An object of any keys, every value of <paramref name="Values"/>, through the module's helper: <c>plainRecord(Values)</c>.
    /// <c>v.record</c> alone takes any object, a <c>Date</c> among them, where Zod's <c>z.record</c> and <c>z.json()</c> take only a plain
    /// one, and drops the keys <c>constructor</c> and <c>prototype</c>, which Zod's keep (observed: <c>ValibotObservationTests</c>).
    /// </summary>
    /// <param name="Values">The schema of each value.</param>
    public sealed record PlainRecord(ValibotExpression Values) : ValibotExpression;

    /// <summary>A string that must parse as JSON to a value of <paramref name="Content"/>, through the module's helper.</summary>
    /// <param name="Content">The schema of what the text holds.</param>
    public sealed record JsonText(ValibotExpression Content) : ValibotExpression;

    /// <summary>
    /// JSON a parameter is declared to hold, as a caller sends it: the value, checked by <paramref name="Content"/>, then serialised
    /// with <c>JSON.stringify</c> and the text checked by <paramref name="Fits"/>, the parameter's own type, which is what the
    /// driver sends: <c>v.pipe(Content, v.rawTransform(({ dataset, addIssue }) =&gt; sentJson(dataset.value, …)), Fits)</c>, where the
    /// helper reports as an issue a value whose text wouldn't be the value checked (<c>TypeScriptHelpers.SentJsonHelper</c>). Its input
    /// type is the content's, its output a string (docs/decisions/0143-a-parameter-s-json-may-be-declared.md).
    /// </summary>
    /// <param name="Content">The schema of the JSON the parameter is declared to hold.</param>
    /// <param name="Fits">The schema of the parameter's own type, which the serialised text must fit.</param>
    /// <param name="Escaped">
    /// Whether every UTF-16 code unit past U+007F in a string value is written as a JSON escape, keys as written: for a <c>char</c> or
    /// <c>varchar</c> parameter, whose code page would change a character it lacks, where an escape is kept and read as the character;
    /// a path never finds an escaped key (docs/decisions/0145-varchar-json-is-read-through-its-code-page.md). <paramref name="Fits"/>
    /// checks the escaped text.
    /// </param>
    public sealed record JsonSent(ValibotExpression Content, ValibotExpression Fits, bool Escaped = false) : ValibotExpression;

    /// <summary>
    /// An expression with a note for the reader of the generated file, such as why a check the IR states was left out. The
    /// note is not code: the printer writes it above the property that holds the expression.
    /// </summary>
    /// <param name="Expression">The expression the note is about.</param>
    /// <param name="Note">The note.</param>
    public sealed record Noted(ValibotExpression Expression, ValibotNote Note) : ValibotExpression;

    /// <summary>A number argument, as decimal text written as it is: <c>0</c>, <c>-32768</c>, <c>99.99</c>, <c>1e-2</c>.</summary>
    /// <param name="Value">The number.</param>
    public sealed record Number(string Value) : ValibotExpression;

    /// <summary>A boolean argument: the one value of a <c>v.literal</c>.</summary>
    /// <param name="Value">The boolean.</param>
    public sealed record Boolean(bool Value) : ValibotExpression;

    /// <summary>A string argument: a value of a picklist, say, or a message. The printer quotes and escapes it.</summary>
    /// <param name="Value">The string.</param>
    public sealed record Text(string Value) : ValibotExpression;

    /// <summary>
    /// A regular expression argument matching exactly one of <paramref name="Values"/> followed by any number of spaces, as a
    /// value of a padded type compares equal to its value set. The printer writes the pattern and escapes each value.
    /// </summary>
    /// <param name="Values">The values, as they are, without their trailing spaces.</param>
    public sealed record PaddedValues(EquatableArray<string> Values) : ValibotExpression;

    /// <summary>
    /// One of <paramref name="Items"/>, a value mapped first to the item whose canonical form it has under the fold
    /// <paramref name="Fold"/> (<see cref="ValibotModule.Folds"/>):
    /// <c>v.pipe(v.unknown(), v.transform(canonicalOf(…)), v.picklist([…]))</c>. A value with no item's canonical form is left as it
    /// is, and the picklist refuses it.
    /// </summary>
    /// <param name="Fold">The fold's name in the IR.</param>
    /// <param name="Items">The items, in the IR's (ordinal) order.</param>
    public sealed record Canonical(string Fold, EquatableArray<string> Items) : ValibotExpression;

    /// <summary>A JavaScript <c>bigint</c> argument, written with its <c>n</c>: <c>9223372036854775807n</c>.</summary>
    /// <param name="Value">The integer, as decimal text.</param>
    public sealed record BigIntLiteral(string Value) : ValibotExpression;

    /// <summary>
    /// A regular expression argument matching the whole of a string: <c>/^…$/</c>. The emitter writes its patterns itself, from
    /// a closed set; nothing from the IR is put in one unescaped.
    /// </summary>
    /// <param name="Source">The pattern between <c>^</c> and <c>$</c>, as a regular expression literal writes it.</param>
    public sealed record Pattern(string Source) : ValibotExpression;

    /// <summary>
    /// A predicate on a string, <c>(value) =&gt; value &gt;= "…" &amp;&amp; value &lt;= "…"</c>, for <c>v.check</c>: the string lies between
    /// two others in code-unit order, which for ISO 8601 strings of one form is the order in time.
    /// </summary>
    /// <param name="Least">The least value, or null for none.</param>
    /// <param name="Greatest">The greatest value, or null for none.</param>
    public sealed record TextRange(string? Least, string? Greatest) : ValibotExpression;

    /// <summary>
    /// A predicate on a string, for <c>v.check</c>: a date and time with an offset is within the years 1 to 9999 in UTC, as a
    /// <c>datetimeoffset</c> must be. The seconds are left out, since each end of the range is a whole minute, so the text read is of the
    /// one form ECMA-262 fixes. False, never an error, for text that isn't such a date, which another check has refused.
    /// </summary>
    public sealed record InstantInRange : ValibotExpression;

    /// <summary>
    /// A predicate on a string, <c>(value) =&gt; [...value].length &lt;= n</c> or <c>&gt;= n</c>, for <c>v.check</c>: a length in code points,
    /// as a JSON Schema's <c>maxLength</c> and <c>minLength</c> count them, a lone surrogate being one. Valibot's own length actions
    /// count UTF-16 code units, and its grapheme actions clusters.
    /// </summary>
    /// <param name="Count">The length.</param>
    /// <param name="Most">Whether it is a maximum, rather than a minimum.</param>
    public sealed record CodePoints(int Count, bool Most) : ValibotExpression;

    /// <summary>
    /// A predicate on a string, <c>(value) =&gt; /^-?\d+$/.test(value) &amp;&amp; BigInt(value) &gt;= …n &amp;&amp; BigInt(value) &lt;= …n</c>, for
    /// <c>v.check</c>: the string is an integer between two others, compared exactly. It tests the digits itself, although a
    /// <c>v.regex</c> before it has too, because Valibot runs a check after a failed one, and <c>BigInt("1.5")</c> throws where a
    /// schema must refuse.
    /// </summary>
    /// <param name="Least">The least value, as decimal text.</param>
    /// <param name="Greatest">The greatest value, as decimal text.</param>
    public sealed record IntegerTextRange(string Least, string Greatest) : ValibotExpression;

    /// <summary>
    /// A predicate on a number, <c>(value) =&gt; String(value).length &lt;= n</c>, for <c>v.check</c>: the text <c>JSON.stringify</c> writes
    /// of it is at most <paramref name="Most"/> characters, where the procedure reads it as text of that length (<see cref="Ir.IrTextLimit"/>).
    /// </summary>
    /// <param name="Most">The most characters.</param>
    public sealed record TextAtMost(int Most) : ValibotExpression;

    /// <summary>
    /// A predicate on a number, <c>(value) =&gt; isMultipleOf(value, 1n, -2)</c>, for <c>v.check</c>: the text <c>JSON.stringify</c>
    /// writes of the number is a multiple of <paramref name="Digits"/> × 10^<paramref name="Exponent"/>, exactly, where Valibot's own
    /// <c>v.multipleOf</c> divides the doubles with <c>%</c>, which refuses most multiples of a fraction. Why:
    /// docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md and
    /// docs/decisions/0197-a-valibot-module-beside-the-zod-one.md.
    /// </summary>
    /// <param name="Digits">The step's significant digits, as decimal text with no trailing zero.</param>
    /// <param name="Exponent">The power of ten they are multiplied by.</param>
    public sealed record MultipleOfStep(string Digits, int Exponent) : ValibotExpression;

    /// <summary>
    /// A predicate on JSON text, <c>(text) =&gt; jsonTypeChanges(text) === undefined</c>, for <c>v.check</c>: SQL Server's <c>json</c>
    /// type keeps the value of every number in the text, as <c>JSON.stringify</c> writes it. Paired with <see cref="JsonTypeChange"/>,
    /// the refusal's message. Why: docs/decisions/0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md.
    /// </summary>
    /// <param name="Limits">
    /// Whether the text may pass a limit of the type's too (<see cref="TypeScript.JsonTypeLimits"/>): the predicate is then
    /// <c>(text) =&gt; (jsonTypeChanges(text) ?? jsonTypeRefuses(text)) === undefined</c>, one check, so that a number both refuse is one issue. Why:
    /// docs/decisions/0210-json-a-function-writes-is-checked-for-the-json-type-s-limits.md.
    /// </param>
    public sealed record JsonTypeKeeps(bool Limits) : ValibotExpression;

    /// <summary>
    /// The message of a refusal by <see cref="JsonTypeKeeps"/>, <c>(issue) =&gt; jsonTypeChanges(String(issue.input)) ?? ''</c>: which
    /// number the <c>json</c> type would change or refuse, and how.
    /// </summary>
    /// <param name="Limits">Whether the text may pass a limit of the type's too: then, of text with no such number, which limit.</param>
    public sealed record JsonTypeChange(bool Limits) : ValibotExpression;

    /// <summary>
    /// A predicate on JSON text a caller writes, <c>(text) =&gt; jsonTypeRefuses(text) === undefined</c>, for <c>v.check</c>: it holds
    /// nothing SQL Server's <c>json</c> type was observed to refuse. Paired with <see cref="JsonTypeRefusal"/>, the refusal's message.
    /// Why: docs/decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md.
    /// </summary>
    public sealed record JsonTypeRefusesNothing : ValibotExpression;

    /// <summary>The message of a refusal by <see cref="JsonTypeRefusesNothing"/>: what the <c>json</c> type would refuse, and its limit.</summary>
    public sealed record JsonTypeRefusal : ValibotExpression;

    /// <summary>An array argument: <c>[a, b]</c>, as <c>v.strictTuple</c>, <c>v.union</c> and <c>v.picklist</c> take.</summary>
    /// <param name="Items">The items, in order.</param>
    public sealed record ArrayLiteral(EquatableArray<ValibotExpression> Items) : ValibotExpression;
}
