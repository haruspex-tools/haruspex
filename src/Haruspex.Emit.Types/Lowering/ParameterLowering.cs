using System.Globalization;
using Haruspex.Emit.Types.Model;
using Haruspex.Emit.TypeScript;
using Haruspex.Ir;
using static Haruspex.Emit.Types.Model.TypeExpression;

namespace Haruspex.Emit.Types.Lowering;

/// <summary>
/// A procedure's parameters as the type of what a caller passes, which is the Zod module's: its schema takes a value to be sent as
/// JSON and turns it into the text, and its type is that of the value (<c>z.input</c>). Nothing here makes the text, so the note
/// above such a property says to. Each scalar's note says what its declared type holds (<see cref="ScalarNotes.Sent"/>).
/// </summary>
internal static class ParameterLowering
{
    /// <summary>The declaration of <paramref name="obj"/>'s parameters, or null when it has none.</summary>
    public static TypeDeclaration? Declaration(IrObject obj, TypeLowering types, IReadOnlyDictionary<string, IrObjectType> named) => obj.Parameters.Count == 0
        ? null
        : new TypeDeclaration(
            TypeScriptModuleNames.ParametersOf(obj.Name),
            $"{obj.Id}: its parameters. Nothing here checks them.",
            new ObjectOf([.. obj.Parameters.Select(p => Property(p, types, named))]))
        {
            Description = obj.Description,
        };

    /// <summary>The declaration of what <paramref name="obj"/>'s <c>OUTPUT</c> parameters hold when it ends, or null when it has none.</summary>
    public static TypeDeclaration? OutputDeclaration(IrObject obj, TypeLowering types)
    {
        var outputs = obj.Parameters.Where(p => p.IsOutput).ToList();
        return outputs.Count == 0
            ? null
            : new TypeDeclaration(
                TypeScriptModuleNames.OutputOf(obj.Name),
                $"{obj.Id}: what its OUTPUT parameters hold when it ends.",
                new ObjectOf([.. outputs.Select(p => new TypeProperty(TypeScriptModuleNames.Key(p), Unions.Nullable(types.Type(p.Type, IrEncoding.Rowset), true).With(ScalarNotes.Output(p.Type)), p.HasDefault) { Description = p.Description })]));
    }

    /// <summary>
    /// A table type's row: every column, in the type's order, each a required key, null only where the column takes it
    /// (<c>docs/decisions/0076-a-table-valued-parameter-is-an-array-of-strict-rows-of-its-type.md</c>).
    /// </summary>
    public static TypeDeclaration TableRow(string name, IrObjectType row, TypeLowering types) =>
        new(
            name,
            row.Identity is { Object: var tableType } ? $"A row of the table type {tableType}, as a table-valued parameter sends it." : null,
            new ObjectOf([.. row.Fields.Select(f => new TypeProperty(
                f.Name ?? throw new InvalidOperationException("A table type's column has a name."),
                Unions.Nullable(Vector(f.Type) is { } vector ? SentVector(vector, types) : Value(f.Type, types, SentPlace.Column, jsonType: true), f.Nullable)))]));

    /// <summary>
    /// A parameter's property: null unless the IR says a NULL fails every call
    /// (<c>docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md</c>), and optional where the call may leave it out.
    /// </summary>
    private static TypeProperty Property(IrParameter parameter, TypeLowering types, IReadOnlyDictionary<string, IrObjectType> named)
    {
        var key = TypeScriptModuleNames.Key(parameter);
        if (parameter is { TableType: { } tableType, Type: IrArray { Items: IrRef row } })
        {
            return new TypeProperty(
                key,
                new Noted(new ArrayOf(types.Type(row, IrEncoding.Json)), $"Rows of the table type {tableType}, sent as a table-valued parameter, the driver's sql.Table: left out, it is no rows; it can't be null."),
                Optional: true)
            {
                Description = parameter.Description,
            };
        }

        var value = parameter.JsonContent is { } content ? Sent(content, parameter, types, named)
            : Vector(parameter.Type) is { } vector ? SentVector(vector, types)
            : Value(parameter.Type, types, SentPlace.Parameter, parameter.IsJsonType);
        return new TypeProperty(
            key,
            Unions.Nullable(value, !parameter.RefusesNull).With(parameter.IsOutput ? OutputParameterNotes.Of(parameter, ScalarNotes.Output(parameter.Type) is null ? "" : ", as text if it is bound as text") : null),
            parameter.MayBeLeftOut || parameter.IsOutput)
        {
            Description = parameter.Description,
        };
    }

    /// <summary>
    /// A parameter that holds JSON, declared or inferred: the type of the value, with what its text must be. A <c>varchar</c> one's
    /// characters past ASCII must be escapes, or its code page may change them
    /// (<c>docs/decisions/0145-varchar-json-is-read-through-its-code-page.md</c>), and the <c>json</c> type rewrites some numbers
    /// (<c>docs/decisions/0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md</c>)
    /// and refuses text past its limits (<c>docs/decisions/0210-json-a-function-writes-is-checked-for-the-json-type-s-limits.md</c>).
    /// </summary>
    private static Noted Sent(IrType content, IrParameter parameter, TypeLowering types, IReadOnlyDictionary<string, IrObjectType> named)
    {
        var inferred = parameter.Content is null;
        var sql = (parameter.Type as IrScalar)?.Sql;
        var note = (inferred ? "JSON inferred from what the procedure reads" : "JSON the parameter is declared to hold") + ": send the text JSON.stringify writes of this value."
            + (parameter.IsJsonType
                ? " The json type may change or refuse a number below 1e-6 of more than 10 decimal places, or one past 1e28, and stores a few from 1e21 up, such as 3.8e+22, as a slightly different number."
                    + (JsonTypeLimits.MayPass(content, named) ? " It refuses a scalar at the top, more than 128 levels of nesting and a key of more than 7998 bytes." : "")
                : sql is null || ScalarNotes.Sent((IrScalar)parameter.Type, SentPlace.Parameter) is not { } holds ? "" : " " + holds)
            + (sql is not null && (sql.StartsWith("varchar", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("char", StringComparison.OrdinalIgnoreCase))
                ? " Write such a character in a string value as a JSON escape to keep it."
                : "")
            + (inferred && content is IrAnyJson ? " " + IrFieldText.NotSaidByTheReads : "");
        return new Noted(Quiet((inferred ? types.Sending : types).Type(content, IrEncoding.Json)), note);
    }

    /// <summary>A <c>vector(n)</c>: the array, sent as its JSON text (<c>docs/decisions/0188-a-vector-parameter-takes-an-array-of-its-dimensions-reals.md</c>).</summary>
    private static Noted SentVector(IrArray vector, TypeLowering types) =>
        new(
            Quiet(types.Type(vector, IrEncoding.Json)),
            $"A vector of {vector.MinItems?.ToString(CultureInfo.InvariantCulture)} reals: send the text JSON.stringify writes of this array, each number of which the server rounds to the nearest real. A vector a result hands over is that text: JSON.parse gives the array.");

    /// <summary>The type with no notes at its own level: the parameter's one note says what a value inside it can't add to.</summary>
    private static TypeExpression Quiet(TypeExpression type) => type.Bare switch
    {
        ArrayOf array => new ArrayOf(Quiet(array.Items)),
        var bare => bare,
    };

    /// <summary>The array a <c>vector(n)</c> takes, the only JSON text whose content its type gives; null for any other type.</summary>
    private static IrArray? Vector(IrType type) =>
        type is IrJsonText { Content: IrArray { MinItems: { } n, MaxItems: { } m } array } && n == m ? array : null;

    /// <summary>
    /// What the <c>json</c> type refuses of text a caller writes, and what it changes
    /// (<c>docs/decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md</c>), which the Zod module checks.
    /// </summary>
    private const string JsonTypeText = "JSON text: what it should hold isn't typed yet. The json type refuses text that isn't JSON, a scalar at the top, more than 128 levels of nesting, "
        + "a key of more than 7998 bytes, a number of more than 128 characters, and one past 1e28 with an exponent or in more than 38 digits. "
        + "Without an error it rounds a number written with an exponent, or in more than 38 digits, to 10 decimal places, and keeps only the first of two keys written alike.";

    /// <summary>A parameter's value, or a table type's column's, that is sent as it is.</summary>
    /// <param name="type">The type.</param>
    /// <param name="types">How a type with nothing to say of its sending is written.</param>
    /// <param name="place">Where it is sent.</param>
    /// <param name="jsonType">Whether JSON text without content is of the <c>json</c> type, as a table type's column of it always is.</param>
    private static TypeExpression Value(IrType type, TypeLowering types, SentPlace place, bool jsonType = false) => type switch
    {
        IrScalar { Kind: IrScalarKind.Number, Format: IrFormat.Int64 } scalar =>
            Unions.Of(Unions.Numeric, new Keyword("bigint"), Unions.String).With(ScalarNotes.Sent(scalar, place) + (place == SentPlace.Column ? " Send a larger one, and a bigint, as the text of its digits." : " Give a larger one as a bigint or as the text of its digits.")),
        IrScalar { Kind: IrScalarKind.String or IrScalarKind.Xml or IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime } scalar => Unions.String.With(ScalarNotes.Sent(scalar, place)),
        IrScalar { Kind: IrScalarKind.Bytes } scalar => new Global(GlobalType.Buffer, []).With(ScalarNotes.Sent(scalar, place)),
        IrScalar { Kind: IrScalarKind.Number } scalar => types.Type(scalar, IrEncoding.Json).Bare.With(ScalarNotes.Sent(scalar, place)),
        IrJsonText when jsonType => new Noted(Unions.String, JsonTypeText),
        IrJsonText => new Noted(Unions.String, "JSON text: what it should hold isn't typed yet."),
        _ => types.Type(type, IrEncoding.Json),
    };
}
