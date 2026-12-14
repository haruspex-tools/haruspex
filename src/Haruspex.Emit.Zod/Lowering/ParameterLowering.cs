using System.Globalization;
using Haruspex.Emit.TypeScript;
using Haruspex.Emit.Zod.Model;
using Haruspex.Ir;
using static Haruspex.Emit.Zod.Model.ZodExpression;

namespace Haruspex.Emit.Zod.Lowering;

/// <summary>
/// A procedure's parameters as the schema of what a caller may send: a strict object, one property per parameter, each value
/// checked against its declared type's facts. Results are read as they arrive; parameters are the other way round, a rule for
/// what may be sent, so this is apart from <see cref="TypeLowering"/>, sharing its numbers' checks (<see cref="Facets"/>).
/// </summary>
/// <remarks>
/// <para>
/// Why check at all: SQL Server converts what a caller sends to the parameter's type, cutting a longer string short and
/// rounding a decimal of more places, without an error, so for those the client's check is the only one there is
/// (<c>docs/decisions/0054-a-parameter-is-checked-against-its-declared-type.md</c>). The object is strict, so a misspelt name is
/// an error rather than a parameter silently left at its default (<c>docs/decisions/0009-parameters-are-strict.md</c>).
/// </para>
/// <para>
/// A property's key is the parameter's name without its <c>@</c>, as declared: a result's keys are its columns' names as SQL
/// Server sends them, and the parameters' keys follow the same rule. Renaming them belongs to naming rules for keys, which the
/// config file doesn't have yet.
/// </para>
/// </remarks>
internal static class ParameterLowering
{
    /// <summary>The declaration of <paramref name="obj"/>'s parameters' schema, or null when it has none.</summary>
    /// <param name="obj">The procedure or query.</param>
    /// <param name="types">How a type the parameter doesn't check itself is checked.</param>
    /// <param name="named">The document's named types, where a table-valued parameter's row is.</param>
    public static ZodDeclaration? Declaration(IrObject obj, TypeLowering types, IReadOnlyDictionary<string, IrObjectType> named)
    {
        if (obj.Parameters.Count == 0)
            return null;
        var properties = obj.Parameters.Select(p => new ZodProperty(Key(p), Property(p, types, named).Described(p.Description)) { Description = p.Description });
        return new ZodDeclaration(ZodModule.ParametersOf(obj.Name), $"{obj.Id}: its parameters, checked before anything is sent.", new ObjectSchema([.. properties], Strict: true))
        {
            Description = obj.Description,
            // What the caller passes isn't what the schema gives where a value is sent as its JSON text: a parameter's, or a
            // vector column's in a table-valued parameter's rows (docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md).
            Input = obj.Parameters.Any(p => p.JsonContent is not null || Vector(p) is not null
                || (p is { TableType: not null, Type: IrArray { Items: IrRef row } } && named.TryGetValue(row.Name, out var rows) && TakesVectors(rows))),
        };
    }

    /// <summary>
    /// The declaration of what <paramref name="obj"/>'s <c>OUTPUT</c> parameters hold when it ends, or null when it has none: each
    /// as the mssql driver hands it over, which is as it hands a column of a row over (a <c>bigint</c> as the text of its digits,
    /// observed: <c>MssqlDriverObservationTests.An_output_bigint_arrives_as_the_text_of_its_digits_as_a_rowset_s_does</c>; a date as
    /// a <c>Date</c>), and NULL whatever the procedure does, since nothing proves it assigns one. One with a default may
    /// be left unbound by the caller, and then it doesn't come back.
    /// </summary>
    public static ZodDeclaration? OutputDeclaration(IrObject obj, TypeLowering types)
    {
        var outputs = obj.Parameters.Where(p => p.IsOutput).ToList();
        if (outputs.Count == 0)
            return null;
        var properties = outputs.Select(p =>
        {
            var value = types.Type(p.Type, IrEncoding.Rowset);
            value = p.Type is IrUnknownType ? value : value.Then("nullable");
            return new ZodProperty(Key(p), (p.HasDefault ? value.Then("optional") : value).Described(p.Description)) { Description = p.Description };
        });
        return new ZodDeclaration(ZodModule.OutputOf(obj.Name), $"{obj.Id}: what its OUTPUT parameters hold when it ends.", new ObjectSchema([.. properties], Strict: false));
    }

    /// <inheritdoc cref="TypeScriptModuleNames.Key"/>
    public static string Key(IrParameter parameter) => TypeScriptModuleNames.Key(parameter);

    /// <summary>
    /// A parameter's property: its value, which may be null, and may be left out when the parameter has a default it may be left
    /// out for or is an
    /// <c>OUTPUT</c> one (the procedure is then sent NULL for it, as <c>EXEC</c> with an unset variable would send).
    /// </summary>
    /// <remarks>
    /// A parameter accepts NULL unless the IR says a NULL argument fails every call (<see cref="IrParameter.RefusesNull"/>): an
    /// interpreted procedure can't declare one <c>NOT NULL</c>, so NULL is a value it may be sent, and only a guard that ends every
    /// path a NULL takes in an error proves sending one never succeeds. This is the one place the schema follows it, and the
    /// generated function binds what the schema accepts, so its argument's type follows too
    /// (<c>docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md</c>). One refused that has a default stays optional,
    /// since the server accepts a call that leaves it out, unless that default is NULL, which fails the call as a NULL sent does
    /// (<see cref="IrParameter.MayBeLeftOut"/>, <c>docs/decisions/0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md</c>).
    /// <c>z.unknown()</c> accepts NULL already.
    /// </remarks>
    private static ZodExpression Property(IrParameter parameter, TypeLowering types, IReadOnlyDictionary<string, IrObjectType> named)
    {
        if (parameter is { TableType: { } tableType, Type: IrArray { Items: IrRef row } })
            return TableValued(tableType, row);
        var value = parameter.JsonContent is { } content ? Sent(content, parameter.Type, parameter.IsJsonType, types, named, inferred: parameter.Content is null)
            : Vector(parameter) is (var vector, var dimensions) ? SentVector(vector, dimensions, types)
            : Value(parameter.Type, types, jsonType: parameter.IsJsonType);
        if (parameter.Type is not IrUnknownType && !parameter.RefusesNull)
            value = value.Then("nullable");
        if (parameter.MayBeLeftOut || parameter.IsOutput)
            value = value.Then("optional");
        return parameter.IsOutput
            ? new Noted(value, new ZodNote(OutputParameterNotes.Of(parameter)))
            : value;
    }

    /// <summary>
    /// A parameter declared to hold JSON of a schema: the caller passes the value, which is checked against the declared schema,
    /// serialised with <c>JSON.stringify</c>, and the text checked as the parameter's type checks any text it is sent (its length, and
    /// for <c>varchar</c> the code page), since the server would cut a longer one short, and cut JSON is no JSON
    /// (docs/decisions/0143-a-parameter-s-json-may-be-declared.md). A <c>json</c> parameter's text is checked as any string. A
    /// <c>char</c> or <c>varchar</c> parameter's text escapes every character past ASCII in a string value, which its code page would
    /// otherwise change, keys as written, since a path never finds an escaped key,
    /// and the escaped text is what is checked (the maintainer's choice, 28 Nov 2026; docs/decisions/0145-varchar-json-is-read-through-its-code-page.md).
    /// The IR's <c>Sql</c> is the base type, an alias type's too, so it says which. JSON <paramref name="inferred"/> from the procedure's
    /// reads is sent the same way, its content lowered as it is sent (<see cref="TypeLowering.Sending"/>): its objects strict, and a
    /// number only one <c>JSON.stringify</c> writes as itself (docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md).
    /// </summary>
    private static Noted Sent(IrType content, IrType type, bool jsonType, TypeLowering types, IReadOnlyDictionary<string, IrObjectType> named, bool inferred)
    {
        var what = inferred ? "JSON inferred from what the procedure reads" : "JSON the parameter is declared to hold";
        var text = type is IrScalar { Kind: IrScalarKind.String } scalar ? Text(scalar, inTable: false) : Z("string");
        var escaped = type is IrScalar { Sql: { } sql } && (sql.StartsWith("varchar", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("char", StringComparison.OrdinalIgnoreCase));
        if (jsonType)
        {
            // The json type rewrites a number written with an exponent, so its text is checked for one it would change or refuse.
            // Why: docs/decisions/0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md and
            // docs/decisions/0214-a-json-number-is-judged-by-what-the-type-keeps-of-it.md.
            // JSON that may pass one of the type's limits is checked for them too, and no other, whose output stays as short as it is.
            // Why: docs/decisions/0210-json-a-function-writes-is-checked-for-the-json-type-s-limits.md.
            var limits = JsonTypeLimits.MayPass(content, named);
            return new Noted(
                new JsonSent((inferred ? types.Sending : types.Declaring).Type(content, IrEncoding.Json), text.Then("refine", new JsonTypeKeeps(limits), new ObjectLiteral([new ZodProperty("error", new JsonTypeChange(limits))]))),
                new ZodNote(what + ": the value is checked against its schema, then sent as its JSON text, which is refused where it holds a number the json type would change or refuse: one below 1e-6 of more than 10 decimal places, one past 1e28, and a few from 1e21 up, such as 3.8e+22, that it would store as a slightly different number."
                    + (limits ? " Also refused: a scalar at the top, more than 128 levels of nesting and a key of more than 7998 bytes." : "")));
        }

        return new Noted(
            new JsonSent((inferred ? types.Sending : types.Declaring).Type(content, IrEncoding.Json), text, escaped),
            new ZodNote(escaped
                ? what + ": the value is checked against its schema, then sent as its JSON text, every character past ASCII in a string value escaped so that the code page keeps it, and that text must fit the parameter's type."
                : what + ": the value is checked against its schema, then sent as its JSON text, which must fit the parameter's type."));
    }

    /// <summary>
    /// What a parameter of JSON text whose content its type gives takes, the array of a <c>vector(n)</c> parameter (the only such
    /// parameter inference gives); null for every other, whose JSON text is any string or is declared or inferred
    /// (<see cref="IrParameter.JsonContent"/>).
    /// </summary>
    private static (IrArray Array, int Dimensions)? Vector(IrParameter parameter) => parameter.JsonContent is null ? Vector(parameter.Type) : null;

    /// <summary>
    /// What JSON text whose content its type gives takes, the array of a <c>vector(n)</c> (the only such JSON text inference gives a
    /// parameter or a table type's column); null for any other type.
    /// </summary>
    private static (IrArray Array, int Dimensions)? Vector(IrType type) =>
        type is IrJsonText { Content: IrArray { MinItems: { } n, MaxItems: { } m } array } && n == m ? (array, n) : null;

    /// <summary>Whether a table type's row has a <c>vector(n)</c> column, whose array the schema takes and gives as text.</summary>
    private static bool TakesVectors(IrObjectType row) => row.Fields.Any(f => Vector(f.Type) is not null);

    /// <summary>
    /// A <c>vector(n)</c> parameter: the caller passes the array, which is checked (n numbers, each within what the server keeps),
    /// serialised with <c>JSON.stringify</c> and sent as that text, as declared JSON is. The server takes exactly the text this
    /// accepts, rounding each number to the nearest <c>real</c>; a vector a result hands over is that text, which the caller passes
    /// on with <c>JSON.parse</c> (docs/decisions/0188-a-vector-parameter-takes-an-array-of-its-dimensions-reals.md).
    /// </summary>
    private static Noted SentVector(IrArray vector, int dimensions, TypeLowering types)
    {
        var n = dimensions.ToString(CultureInfo.InvariantCulture);
        return new Noted(
            new JsonSent(types.Sending.Type(vector, IrEncoding.Json), Z("string")),
            new ZodNote($"A vector of {n} reals: the array is checked, then sent as its JSON text, each number rounded to the nearest real by the server. A vector a result hands over is that text: pass it on with JSON.parse."));
    }

    /// <summary>
    /// A table-valued parameter: an array of its type's rows, which may be left out (the procedure then reads no rows) but not
    /// null, which the server refuses (error 206, observed: <c>A_table_valued_parameter_can_be_left_out_or_empty_but_not_null</c>).
    /// </summary>
    private static Noted TableValued(string tableType, IrRef row) =>
        new(
            Z("array", new Name(ZodModule.SchemaOf(row.Name))).Then("optional"),
            new ZodNote($"Rows of the table type {tableType}, sent as a table-valued parameter: left out, it is no rows; it can't be null."));

    /// <summary>
    /// A table type's row (<see cref="IrTypeOwner.TableType"/>): a strict object of every column, in the type's order, each
    /// checked as a parameter of its type is. Every key is required, since every column is sent and a column's default never
    /// applies to a row sent (observed: <c>A_default_never_applies_to_a_row_a_table_valued_parameter_is_sent</c>); a nullable
    /// column takes NULL. Strict, as the parameters are, so a misspelt column is an error rather than a column sent as NULL
    /// (<c>docs/decisions/0076-a-table-valued-parameter-is-an-array-of-strict-rows-of-its-type.md</c>).
    /// </summary>
    /// <remarks>
    /// A <c>vector(n)</c> column takes the array a parameter of the type takes, sent as its JSON text (<see cref="SentVector"/>), so
    /// its row's type is what the schema takes (<c>z.input</c>); a <c>json</c> column is its text, checked as a <c>json</c>
    /// parameter's is: a column of JSON text with no content is always of the <c>json</c> type. The server parses each row's text as it
    /// parses such a parameter, and refuses one it can't with that parameter's error, then 8061, which ends the caller's transaction
    /// (docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md).
    /// </remarks>
    public static ZodDeclaration TableRow(string name, IrObjectType row, TypeLowering types)
    {
        // A table type's columns all have names: only a rowset's row has a column without one, which the IR's reader holds to.
        var properties = row.Fields.Select(f =>
        {
            var value = Vector(f.Type) is (var vector, var dimensions) ? SentVector(vector, dimensions, types) : Value(f.Type, types, inTable: true, jsonType: true);
            return new ZodProperty(f.Name ?? throw new InvalidOperationException("A table type's column has a name."), f.Nullable ? value.Then("nullable") : value);
        });
        var summary = row.Identity is { Object: var tableType } ? $"A row of the table type {tableType}, as a table-valued parameter sends it." : null;
        return new ZodDeclaration(name, summary, new ObjectSchema([.. properties], Strict: true)) { Input = TakesVectors(row) };
    }

    /// <summary>What the schema checks of the <c>json</c> type's text, and what it leaves to the server and the type.</summary>
    private const string JsonTextNote = "JSON text, sent as it is: what it should hold isn't typed yet. Refused before it is sent: text that isn't JSON, a scalar at the top, more than 128 levels of nesting, "
        + "a key of more than 7998 bytes, a number of more than 128 characters, and one past 1e28 with an exponent or in more than 38 digits. The server may refuse text this lets through. "
        + "The json type rounds a number written with an exponent, or in more than 38 digits, to 10 decimal places, and keeps only the first of two keys written alike.";

    /// <param name="type">The parameter's type, or a table type's column's.</param>
    /// <param name="types">How a type the parameter doesn't check itself is checked.</param>
    /// <param name="inTable">Whether it is a column of a table-valued parameter's row, which the server refuses otherwise.</param>
    /// <param name="jsonType">Whether JSON text without content is of the <c>json</c> type, as a table type's column of it always is (<see cref="IrParameter.IsJsonType"/>).</param>
    private static ZodExpression Value(IrType type, TypeLowering types, bool inTable = false, bool jsonType = false) => type switch
    {
        IrScalar { Kind: IrScalarKind.String } scalar => Text(scalar, inTable),
        IrScalar { Kind: IrScalarKind.Number, Format: IrFormat.Int64 } => BigInt(),
        IrScalar { Kind: IrScalarKind.Number } scalar => Number(scalar),
        IrScalar { Kind: IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime } scalar => DateTimes.Of(scalar),
        IrScalar { Kind: IrScalarKind.Bytes } scalar => Facets.SentBytes(scalar),

        // XML is sent as text, which the server parses and refuses (error 9400) when it isn't well formed: plain text is taken,
        // and a value a result branded is a string too.
        IrScalar { Kind: IrScalarKind.Xml } scalar => new Noted(Z("string"), new ZodNote(string.Equals(scalar.Sql, "xml", StringComparison.OrdinalIgnoreCase)
            ? "XML text, which the server refuses when it isn't well formed."
            : $"XML text, which the server refuses when it isn't well formed or its type, {scalar.Sql}, doesn't allow it.")),

        // A boolean and a GUID are checked as a result in JSON is.
        IrScalar scalar => types.Type(scalar, IrEncoding.Json),
        // The caller's own text, sent as it is: refused where it holds what the json type was seen to refuse, its limits said in the note,
        // and what the type changes without an error said there too
        // (docs/decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md).
        IrJsonText when jsonType => new Noted(Z("string").Then("refine", new JsonTypeRefusesNothing(), new ObjectLiteral([new ZodProperty("error", new JsonTypeRefusal())])), new ZodNote(JsonTextNote)),
        IrJsonText => new Noted(Z("string"), new ZodNote("JSON text, sent as it is: what it should hold isn't typed yet.")),

        // A table-valued parameter, or a type not modelled: z.unknown(), with the IR's reason.
        _ => types.Type(type, IrEncoding.Json),
    };

    /// <summary>
    /// A <c>bigint</c>: a safe integer, a JavaScript <c>bigint</c>, or a string of its digits, which is how a rowset result hands
    /// one over, so a value read can be sent back. A number past 2^53 is rounded before the driver sees it, so it can't be
    /// one; the driver sends a <c>bigint</c> or a string exactly.
    /// </summary>
    private static ZodExpression BigInt()
    {
        var least = long.MinValue.ToString(CultureInfo.InvariantCulture);
        var greatest = long.MaxValue.ToString(CultureInfo.InvariantCulture);
        return Z("union", new ArrayLiteral([
            Z("int"),
            Z("bigint").Then("min", new BigIntLiteral(least)).Then("max", new BigIntLiteral(greatest)),
            Facets.BigIntText(long.MinValue, long.MaxValue, received: false),
        ]));
    }

    /// <summary>
    /// A string, at most its length: a longer one is cut short. A fixed length is a maximum too, since a shorter value is padded.
    /// A length in UTF-16 code units is exact, as JavaScript's <c>length</c> counts them, and so is one in bytes of UTF-8, which a
    /// <c>TextEncoder</c> counts. One in bytes of another code page is checked in code units, of which a character takes no more
    /// than it takes bytes: necessary but, outside a single-byte code page, not enough, and the note says what the server does with
    /// a value of more bytes, which the function's binding of the declared length turns from a silent cut into an error.
    /// </summary>
    /// <remarks>
    /// Not <c>.max(n)</c>: Zod 4.6.7 counts a string's length in code points, so a character outside the Basic Multilingual Plane
    /// counts once, where SQL Server counts two code units, and a value of <c>n</c> code points but more code units would pass
    /// and be cut short (<c>ParameterAcceptanceTests</c>).
    /// </remarks>
    /// <remarks>
    /// In a table-valued parameter's row the column's length is declared to the server with the table, which refuses a longer
    /// value (error 8037, observed: <c>A_value_longer_than_its_column_fails_the_call_with_8037</c>), so the note says that.
    /// </remarks>
    private static ZodExpression Text(IrScalar scalar, bool inTable)
    {
        if (scalar.Facets?.Length is not { } length)
            return Z("string");
        var sql = scalar.Sql ?? "the string";
        var n = length.Value.ToString(CultureInfo.InvariantCulture);
        if (length is { Unit: IrLengthUnit.Bytes, Encoding: IrByteEncoding.Utf8 })
            return Z("string").Then("refine", new Utf8BytesAtMost(length.Value), Error($"More than {n} bytes of UTF-8, which {sql} {(inTable ? "doesn't hold" : "would cut short")}"));

        var code = Z("string").Then("refine", new UnitsAtMost(length.Value), Error($"More than {n} UTF-16 code units, which {sql} {(inTable ? "doesn't hold" : "would cut short")}"));
        var sent = inTable
            ? $"its function sends it in a column of {sql}, and the server refuses it (error 8037)."
            : $"its function sends it as {sql}, and the server refuses it (error 8016), where sent otherwise it is cut short.";
        var note = (length.Unit, length.Encoding) switch
        {
            (IrLengthUnit.Utf16 or IrLengthUnit.CodePoints, _) => null,
            (_, IrByteEncoding.SingleByte) => $"{sql} holds only its collation's code page, and replaces any other character without an error.",
            (_, IrByteEncoding.DoubleByte) => $"{sql} counts bytes of a double-byte code page, so a value of {n} characters or fewer may take more; {sent} A character the code page lacks is replaced.",
            _ => $"{sql} counts bytes and its collation isn't declared, so a value of {n} characters or fewer may take more; {sent} A character its code page lacks is replaced.",
        };
        return note is null ? code : new Noted(code, new ZodNote(note));
    }

    private static ObjectLiteral Error(string message) => new([new ZodProperty("error", new Text(message))]);

    /// <summary>
    /// A number, held to its type's range and places as a number in JSON a caller sends is (<see cref="Facets.Number"/>): a value
    /// of more places is rounded and an integer's fraction dropped, without an error, so a decimal's places are checked exactly.
    /// A decimal of more digits than a double keeps can't be sent exactly as a JavaScript number, and a floating-point type
    /// rounds to the nearest value it holds (<c>real</c> to about seven digits), which the notes say: rounding is what floating
    /// point does, so it is said rather than refused.
    /// </summary>
    private static ZodExpression Number(IrScalar scalar)
    {
        var code = Facets.Number(scalar, json: true, sent: true);
        if (scalar.Format == IrFormat.Float)
            return new Noted(code, new ZodNote($"{scalar.Sql ?? "The number"} is binary floating point, so a value is sent as the nearest one it holds."));
        return scalar.Facets?.Digits is { Precision: > 15 } digits
            ? new Noted(code, new ZodNote($"{scalar.Sql ?? "The decimal"} has {digits.Precision.ToString(CultureInfo.InvariantCulture)} digits, more than a JavaScript number keeps: one written with more than 15 may already be another number, and what is sent is the text JavaScript writes it as.", ZodCaveat.Doubles))
            : code;
    }
}
