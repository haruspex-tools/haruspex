using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Semantics.Collations;

namespace Haruspex.SqlServer.Inference;

/// <summary>Maps SQL Server types to the IR's logical types, keeping the SQL type as written.</summary>
/// <remarks>
/// The model says what a type is (<see cref="SqlType"/>), and Semantics what it and the column's constraints
/// guarantee (<see cref="ColumnFacts"/>); what they become in the IR is inference's choice, so the mapping lives here.
/// </remarks>
internal static class SqlTypes
{
    /// <summary>
    /// A CLR scalar function's value: its declared return type with that type's facts, since SQL Server converts what the .NET
    /// method returns to it or fails the call. A decimal is rounded and an <c>nchar</c> or <c>binary</c> padded, and a string or
    /// bytes too long, or a number or date out of range, is an error, whatever the caller's <c>ANSI_WARNINGS</c>: nothing is cut
    /// (observed: A_clr_functions_value_is_converted_to_its_declared_type_or_fails_the_call). A type no CLR function can be
    /// declared to return is unknown (<see cref="ClrRefuses"/>).
    /// </summary>
    public static Shape ToClrShape(DatabaseModel model, SqlType? type, SourceLocation at) =>
        ClrRefuses(model, type, column: false, at) ?? ToConvertedShape(model, type, at);

    /// <summary>
    /// The built-in types a CLR function's value was observed under, as a return type and as a table function's column
    /// (A_clr_functions_value_is_converted_to_its_declared_type_or_fails_the_call). A .NET type maps to few SQL types, and SQL
    /// Server refuses any other when the function is created: <c>varchar</c>, <c>json</c> and <c>rowversion</c> among them
    /// (6551, 6514, 6258, observed: A_clr_function_takes_only_the_declared_type_its_net_type_maps_to).
    /// </summary>
    private static readonly HashSet<BuiltInType> ClrValues =
    [
        BuiltInType.TinyInt, BuiltInType.SmallInt, BuiltInType.Int, BuiltInType.BigInt, BuiltInType.Decimal, BuiltInType.Numeric, BuiltInType.Money,
        BuiltInType.Float, BuiltInType.Real, BuiltInType.Bit, BuiltInType.NChar, BuiltInType.NVarChar, BuiltInType.Date, BuiltInType.Time,
        BuiltInType.DateTime, BuiltInType.DateTime2, BuiltInType.DateTimeOffset, BuiltInType.UniqueIdentifier, BuiltInType.Binary,
        BuiltInType.VarBinary, BuiltInType.Xml,
    ];

    /// <summary>The types a CLR table function's column was observed under that a scalar function's return type can't be (6551).</summary>
    private static readonly HashSet<BuiltInType> ClrColumnValues = [BuiltInType.SmallMoney, BuiltInType.SmallDateTime];

    /// <summary>
    /// Why a CLR function's value of <paramref name="type"/> is unknown; null when the type is one its values were observed
    /// under, or isn't a built-in type or an alias of one, which the mapping of types says itself.
    /// </summary>
    /// <param name="model">The project, whose alias types are resolved.</param>
    /// <param name="type">The declared type.</param>
    /// <param name="column">Whether it is a table function's column, rather than a scalar function's return type.</param>
    /// <param name="at">Where it is declared.</param>
    public static UnknownShape? ClrRefuses(DatabaseModel model, SqlType? type, bool column, SourceLocation at) =>
        SchemaRules.ResolveType(model, type)?.Type is { } resolved && !ClrValues.Contains(resolved) && !(column && ClrColumnValues.Contains(resolved))
            ? new UnknownShape(IrUnknownReason.UnsupportedSqlType, $"SQL Server was not observed to take {type} as {(column ? "a CLR table function's column" : "a CLR scalar function's return type")}.", at)
            : null;

    /// <summary>
    /// A value read inside a body after SQL Server converted it to <paramref name="type"/>, such as a function's parameter or a
    /// T-SQL function's value:
    /// the type's facts hold, because the conversion cuts a string short and rounds a decimal (observed; an overflow is an
    /// error, not a value). No collation is known, so a <c>varchar</c>'s byte length has no encoding.
    /// </summary>
    public static Shape ToConvertedShape(DatabaseModel model, SqlType? type, SourceLocation at) =>
        SchemaRules.ResolveType(model, type) is { } resolved
            ? Converted(ToShape(SchemaRules.TypeFacts(resolved, collation: null), resolved, at, withFacets: true))
            : Unsupported(model, type, at);

    /// <summary>
    /// A procedure's parameter: its declared type, with that type's facts, in the database's default collation, which a parameter
    /// takes as a column without <c>COLLATE</c> does; or in <paramref name="collation"/>, which a <c>WITH</c> column may write.
    /// </summary>
    /// <remarks>
    /// The facts are what SQL Server keeps of a value sent to the parameter: a string longer than <c>nvarchar(20)</c> is cut
    /// short and a decimal of more places is rounded, without an error (<c>ParameterObservationTests</c>). So they are true of the
    /// value inside the body, and they are the rule a client checks a value against before sending it, which the generated
    /// database module states (<c>docs/decisions/0054-a-parameter-is-checked-against-its-declared-type.md</c>). A guard in the
    /// body proves nothing about what a caller may send, so nothing narrower is claimed here. A <c>vector(n)</c> parameter takes
    /// the text of n numbers (<see cref="Typer.VectorParameterShape"/>).
    /// </remarks>
    public static Shape ToParameterShape(DatabaseModel model, SqlType? type, SourceLocation at, string? collation = null) =>
        SchemaRules.ResolveType(model, type) is { } resolved
            ? Typer.VectorParameterShape(resolved.Scalar, model.CompatibilityLevel, at) ?? ToShape(SchemaRules.TypeFacts(resolved, collation ?? model.DefaultCollation), resolved, at, withFacets: true)
            : Unsupported(model, type, at);

    /// <summary>
    /// A column's type, with every fact Semantics proved about its values as the column holds them: a set under a binary collation is
    /// exact where the column is of a fixed length (<see cref="AsStored"/>).
    /// </summary>
    public static Shape ToShape(DatabaseModel model, ColumnFacts facts, SqlType? declared, SourceLocation at) =>
        facts.Type is { } resolved ? ToShape(facts, resolved, at, withFacets: true) : Unsupported(model, declared, at);

    /// <summary>A value of a type the server's rules computed: the type's facts, with no collation known.</summary>
    public static Shape ToConvertedShape(ScalarType type, SourceLocation at)
    {
        var resolved = ResolvedType.Of(type);
        return Converted(ToShape(SchemaRules.TypeFacts(resolved, collation: null), resolved, at, withFacets: true));
    }

    /// <summary>What a type itself says of its values, such as an <c>int</c>'s range; null when it says nothing.</summary>
    public static IrFacets? OwnFacets(ScalarType type) => Facets(SchemaRules.TypeFacts(ResolvedType.Of(type), collation: null));

    /// <summary>
    /// A value converted to a type the server's rules computed, with what else is proved of it (<paramref name="facts"/>, whose type
    /// is that one): XML's <c>value()</c> of a node whose schema gives facets that survive the conversion.
    /// </summary>
    public static Shape ToConvertedShape(ColumnFacts facts, SourceLocation at) =>
        facts.Type is { } resolved ? Converted(ToShape(facts, resolved, at, withFacets: true)) : Unsupported(null, null, at);

    /// <summary>
    /// A value converted to <c>nchar(n)</c> rather than stored as one: at most n UTF-16 code units and at least n - 1, not exactly n.
    /// Under a supplementary-character (<c>_SC</c>) collation, the value's or the database's, a conversion cuts a value before a
    /// surrogate pair that doesn't fit and doesn't pad it, so <c>nchar(3)</c> of two emoji is one, and <c>nchar(1)</c> of one is
    /// empty; a stored <c>nchar(n)</c> is always n (observed:
    /// <c>A_string_s_length_is_counted_by_the_server_in_code_units_or_bytes_and_by_zod_in_code_points</c>). A procedure's
    /// parameter keeps its fixed length (<see cref="ToParameterShape"/>), which is what a client sends and binds; a read of it in
    /// the body is converted. A <c>char(n)</c> conversion is cut between characters and padded, so it stays fixed. Why:
    /// docs/decisions/0095-a-length-is-the-server-s-and-a-target-claims-the-fewest-code-points-it-can-hold.md.
    /// </summary>
    private static Shape Converted(Shape shape) =>
        shape is ScalarShape { Type.Facets: { Length: { IsFixed: true, Unit: IrLengthUnit.Utf16 } length } facets } scalar
            ? scalar.WithFacets(facets with
            {
                Length = length with { IsFixed = false },
                MinLength = length.Value > 1 && (facets.MinLength is null || !facets.MinLength.Implies(new IrMinLength(length.Value - 1, length.From)))
                    ? new IrMinLength(length.Value - 1, length.From)
                    : facets.MinLength,
            })
            : shape;

    /// <summary>
    /// A shape of a <c>char(n)</c>, <c>nchar(n)</c> or <c>binary(n)</c> without the length its type pads a value to: at most n. The length is
    /// a fact of the value, which a value of the type has only where something padded it. Any other shape is as it is.
    /// Why: docs/decisions/0285-an-exact-length-is-a-fact-of-the-value.md.
    /// </summary>
    public static Shape AtMostItsLength(Shape shape) => shape switch
    {
        ScalarShape { BuiltIn.IsFixedLength: true, Type.Facets: { } facets } scalar when facets.Length is { IsFixed: true } || IsOfTheType(facets.MinLength) =>
            scalar.WithFacets(facets with { Length = facets.Length is { } length ? length with { IsFixed = false } : null, MinLength = IsOfTheType(facets.MinLength) ? null : facets.MinLength }),
        JsonTextShape { Text: { } text } json => json with { Text = (ScalarShape)AtMostItsLength(text) },
        _ => shape,
    };

    /// <summary>
    /// As <see cref="AtMostItsLength"/>, but a <c>char(n)</c> as it is: where a short value of the type's own is given without being padded. One of <c>char(n)</c>
    /// is padded there (observed: A_fixed_length_value_is_as_long_as_the_value_it_comes_from_and_no_claim_says_more).
    /// </summary>
    public static Shape AtMostWherePassedShort(Shape shape) => shape switch
    {
        ScalarShape { BuiltIn: { IsFixedLength: true } type } when type.IsBinary || type.IsNational => AtMostItsLength(shape),
        JsonTextShape { Text: { BuiltIn.IsFixedLength: true, BuiltIn.IsNational: true } } => AtMostItsLength(shape),
        _ => shape,
    };

    /// <summary>
    /// Whether a variable of this type takes every <c>int</c> a procedure returns, as <c>EXEC @r = …</c> assigns it. Each of them was run with the least <c>int</c> and the
    /// greatest (observed: These_types_hold_every_return_code); a type that wasn't is taken not to.
    /// </summary>
    public static bool HoldsEveryInt(Shape shape) => shape is ScalarShape { BuiltIn: { } type }
        && (type.Type.IsAnyOf(BuiltInType.Bit, BuiltInType.Int, BuiltInType.BigInt, BuiltInType.Real, BuiltInType.Float, BuiltInType.Money, BuiltInType.SqlVariant,
                BuiltInType.Char, BuiltInType.VarChar, BuiltInType.Binary, BuiltInType.VarBinary)
            || (type.Type.IsAnyOf(BuiltInType.Decimal, BuiltInType.Numeric) && BuiltInType.Int.Digits is var (digits, _) && type.Precision - type.Scale >= digits)
            || (type.Type.IsAnyOf(BuiltInType.NChar, BuiltInType.NVarChar) && (type.IsMax || type.Length >= BuiltInType.Int.LongestText)));

    private static bool IsOfTheType(IrMinLength? length) => length is { From.Kind: IrFactSourceKind.Type };

    /// <summary>
    /// The built-in types inference gives a value of, and what each is in the IR. A type not listed reaches the IR as unknown
    /// (<see cref="IrUnknownReason.UnsupportedSqlType"/>); <c>json</c> is text (<see cref="JsonTextShape"/>), not a scalar.
    /// </summary>
    private static readonly Dictionary<BuiltInType, (IrScalarKind Kind, IrFormat? Format)> Scalars = new()
    {
        [BuiltInType.TinyInt] = (IrScalarKind.Number, IrFormat.Uint8),
        [BuiltInType.SmallInt] = (IrScalarKind.Number, IrFormat.Int16),
        [BuiltInType.Int] = (IrScalarKind.Number, IrFormat.Int32),
        [BuiltInType.BigInt] = (IrScalarKind.Number, IrFormat.Int64),
        [BuiltInType.Decimal] = (IrScalarKind.Number, IrFormat.Decimal),
        [BuiltInType.Numeric] = (IrScalarKind.Number, IrFormat.Decimal),
        [BuiltInType.Money] = (IrScalarKind.Number, IrFormat.Decimal),
        [BuiltInType.SmallMoney] = (IrScalarKind.Number, IrFormat.Decimal),
        [BuiltInType.Float] = (IrScalarKind.Number, IrFormat.Float),
        [BuiltInType.Real] = (IrScalarKind.Number, IrFormat.Float),
        [BuiltInType.Bit] = (IrScalarKind.Boolean, null),
        [BuiltInType.Char] = (IrScalarKind.String, null),
        [BuiltInType.VarChar] = (IrScalarKind.String, null),
        [BuiltInType.NChar] = (IrScalarKind.String, null),
        [BuiltInType.NVarChar] = (IrScalarKind.String, null),
        [BuiltInType.Date] = (IrScalarKind.Date, null),
        [BuiltInType.Time] = (IrScalarKind.Time, null),
        [BuiltInType.DateTime] = (IrScalarKind.Datetime, IrFormat.Local),
        [BuiltInType.DateTime2] = (IrScalarKind.Datetime, IrFormat.Local),
        [BuiltInType.SmallDateTime] = (IrScalarKind.Datetime, IrFormat.Local),
        [BuiltInType.DateTimeOffset] = (IrScalarKind.Datetime, IrFormat.Offset),
        [BuiltInType.UniqueIdentifier] = (IrScalarKind.Uuid, null),

        // Bytes, counted in bytes: docs/decisions/0081-binary-values-are-a-kind-of-their-own-counted-in-bytes.md. An image is
        // a varbinary(max) as it arrives (observed: An_image_value_arrives_as_varbinary_max_s_does), but no expression rule
        // that makes a binary value takes one, so an expression over it stays unknown.
        [BuiltInType.Binary] = (IrScalarKind.Bytes, null),
        [BuiltInType.VarBinary] = (IrScalarKind.Bytes, null),
        [BuiltInType.Timestamp] = (IrScalarKind.Bytes, null),
        [BuiltInType.Image] = (IrScalarKind.Bytes, null),

        // XML text, typed by a schema collection or not, with no facets:
        // docs/decisions/0133-an-xml-value-is-a-kind-of-its-own-a-branded-string.md.
        [BuiltInType.Xml] = (IrScalarKind.Xml, null),
    };

    /// <summary>Whether inference gives a value of this type as a scalar.</summary>
    public static bool IsModelled(BuiltInType type) => Scalars.ContainsKey(type);

    /// <summary>The type, when inference gives a value of it as a scalar; otherwise null, which the caller makes unknown.</summary>
    public static ScalarType? Modelled(ScalarType? type) => type is not null && IsModelled(type.Type) ? type : null;

    /// <summary>Whether a scalar is <c>nvarchar(max)</c>, which holds any JSON text unchanged.</summary>
    public static bool IsNVarCharMax(ScalarShape scalar) => scalar.BuiltIn is { IsMax: true } type && type.Type == BuiltInType.NVarChar;

    /// <summary>The type an IR scalar's SQL text names, when inference models it: <c>decimal(19,2)</c>.</summary>
    public static ScalarType? Parse(string? sql) => Modelled(ScalarType.Parse(sql));

    /// <summary>
    /// A column's type for a value a caller sends rather than one the column holds: a string shorter than a fixed length is sent as it
    /// is, and the server pads it, so a set under a binary collation stays padded.
    /// </summary>
    public static Shape ToSentShape(DatabaseModel model, ColumnFacts facts, SqlType? declared, SourceLocation at) =>
        ToShape(model, facts, declared, at) is not ScalarShape { Type.Facets: { } facets } scalar || facts.Values is not { } values
            ? ToShape(model, facts, declared, at)
            : scalar.WithFacets(facets with { Values = ValueSet(values) });

    /// <param name="facts">What is known of the values.</param>
    /// <param name="resolved">Their type, which <paramref name="facts"/> holds too.</param>
    /// <param name="at">Where the value is read.</param>
    /// <param name="withFacets">Whether the type's and the column's facts are kept.</param>
    private static Shape ToShape(ColumnFacts facts, ResolvedType resolved, SourceLocation at, bool withFacets)
    {
        var text = resolved.Spelt;
        var type = resolved.Type;

        // A json parameter is text the caller sends, and a driver returns a json column as text. A json column inside FOR
        // JSON or a constructor is live JSON instead, which the Typer decides before this.
        if (type == BuiltInType.Json)
            return new JsonTextShape();
        if (type is null || !Scalars.TryGetValue(type, out var scalar))
            return new UnknownShape(IrUnknownReason.UnsupportedSqlType, $"The type {text} is not modelled yet.", at);
        // An xml value has no facets: its type declares no length, and text that becomes xml is parsed and serialised again, so
        // what was known of the text is not known of it.
        return new ScalarShape(new IrScalar(scalar.Kind, scalar.Format, text, withFacets && scalar.Kind != IrScalarKind.Xml ? Facets(facts) : null), resolved.Scalar);
    }

    /// <summary>Why what is written <c>json</c>, or <c>vector</c> without a length, isn't known in a project with a type of its own of that name (<see cref="SchemaRules.OwnNamesake"/>); null for any other type.</summary>
    public static string? OwnNamesake(DatabaseModel model, SqlType? type) => SchemaRules.OwnNamesake(model, type) is { } own
        ? $"The project has a type of its own called {own}, so {type} may mean that type, as on SQL Server 2022, or SQL Server's own, which came with 2025. Give the project's type another name, or write it with its schema."
        : null;

    /// <remarks>
    /// A user's type is named with the schema it was written with, so that a table type given a built-in type's name reads apart
    /// from it: <c>IrFit</c> takes an unknown built-in type named alike in two documents as the same type.
    /// </remarks>
    private static UnknownShape Unsupported(DatabaseModel? model, SqlType? type, SourceLocation at) =>
        // CLR types, and alias types that cannot be resolved for certain.
        new(IrUnknownReason.UnsupportedSqlType, model is not null && OwnNamesake(model, type) is { } own ? own : $"The type {(type is { Schema: { } schema } ? $"{schema}.{type}" : type?.ToString() ?? "(none)")} is not modelled yet.", at);

    private static IrFacets? Facets(ColumnFacts facts)
    {
        var irFacets = new IrFacets(
            Length: facts.Length is { } length
                ? new IrLength(length.Value, length.IsFixed, length.Unit == TextUnit.Utf16 ? IrLengthUnit.Utf16 : IrLengthUnit.Bytes, Encoding(length.Encoding), Source(length.From))
                : null,
            MinLength: facts.MinLength is { } minLength ? new IrMinLength(minLength.Value, Source(minLength.From)) { Unit = minLength.InCodePoints ? IrLengthUnit.CodePoints : IrLengthUnit.Utf16 } : null,
            Digits: facts.Digits is { } digits ? new IrDigits(digits.Precision, digits.Scale, Source(digits.From)) : null,
            Min: Bound(facts.Min),
            Max: Bound(facts.Max),
            Values: null);
        if (facts.Values is { } values)
            irFacets = irFacets with { Values = AsStored(ValueSet(values), irFacets.Length) };
        return irFacets.IsEmpty ? null : irFacets;
    }

    /// <summary>
    /// A padded set as a column of <paramref name="length"/> holds it. A fixed length leaves each item one form, followed by spaces to
    /// that length, so the set is exact; an item too long for the column is in no row, and is left out. The spaces are counted in the
    /// length's own unit: a <c>char(3)</c> in UTF-8 holds <c>é</c> and one space (observed:
    /// A_fixed_length_column_under_a_binary_collation_holds_each_item_padded_in_its_own_unit). In a code page the items of a padded set
    /// are printable ASCII, a byte each. Any other set, a varying length, an unknown encoding or an item with
    /// a character outside the Basic Multilingual Plane leaves the set as it is.
    /// Why: docs/decisions/0273-a-generated-check-holds-every-fact-the-ir-has.md.
    /// </summary>
    /// <param name="set">The set a CHECK or a filter proves.</param>
    /// <param name="length">The column's length; null when it has none.</param>
    public static IrValueSet AsStored(IrValueSet set, IrLength? length)
    {
        if (set.Match is not IrPaddedMatch || length is not { IsFixed: true } || length is { Unit: IrLengthUnit.Bytes, Encoding: IrByteEncoding.Unknown } or { Unit: IrLengthUnit.CodePoints }
            || !set.Items.All(i => i.IsString && !i.Text.Any(char.IsSurrogate)))
        {
            return set;
        }

        var utf8 = length is { Unit: IrLengthUnit.Bytes, Encoding: IrByteEncoding.Utf8 };
        return set with
        {
            Items = [.. set.Items
                .Select(i => i.Text.TrimEnd(' '))
                .Select(t => (Text: t, Units: utf8 ? System.Text.Encoding.UTF8.GetByteCount(t) : t.Length))
                .Where(i => i.Units <= length.Value)
                .Select(i => i.Text + new string(' ', length.Value - i.Units))
                .Distinct(StringComparer.Ordinal)
                .Select(t => new IrValue(t, IsString: true))],
            Match = IrValueMatch.Exact,
        };
    }

    /// <summary>A value set as the IR holds it.</summary>
    public static IrValueSet ValueSet(ValueSetFact values) => new(
        values.Numbers is { } numbers
            ? [.. numbers.Select(n => new IrValue(n.ToString(), IsString: false))]
            // Never null: a value set holds numbers or strings (ValueSetFact).
            : [.. values.Strings!.Select(s => new IrValue(s, IsString: true))],
        values.Comparison switch
        {
            ValueComparison.Exact => IrValueMatch.Exact,
            ValueComparison.Padded => IrValueMatch.Padded,
            // A canonical set's fold is observed from the server (ValueComparison.Canonical), and the match carries it.
            ValueComparison.Canonical => values.Fold is { } fold
                ? new IrCanonicalMatch(fold.Name, Fold(fold))
                : throw new InvalidOperationException("A value set compared by canonical form has no fold."),
            _ => IrValueMatch.Collation,
        },
        [.. values.From.Select(Source)]);

    /// <summary>A fold as the IR holds it.</summary>
    public static IrFold Fold(CollationFold fold) => new(fold.Ignored, fold.Classes);

    private static IrBound? Bound(BoundFact? bound) => bound is null ? null : new IrBound(bound.Value.ToString(), bound.Inclusive, Source(bound.From));

    private static IrByteEncoding Encoding(TextEncoding encoding) => encoding switch
    {
        TextEncoding.SingleByte => IrByteEncoding.SingleByte,
        TextEncoding.Utf8 => IrByteEncoding.Utf8,
        TextEncoding.DoubleByte => IrByteEncoding.DoubleByte,
        _ => IrByteEncoding.Unknown,
    };

    /// <summary>
    /// A type by its name; a check by its schema-qualified name, or its location when it has none; an XML schema collection by its
    /// name and the node's declaration (<c>shop.order_schema {urn:shop}order/@id</c>). A temporary table's or
    /// table variable's check is named by its table (<c>#totals.ck_amount</c>), since it belongs to no schema of the project.
    /// </summary>
    private static IrFactSource Source(FactSource from) => from switch
    {
        TypeSource type => new IrFactSource(IrFactSourceKind.Type, type.Type),
        CheckSource { Check.Name: { } name, Table: DeclaredTable table } => new IrFactSource(IrFactSourceKind.Check, $"{table.Name}.{name}"),
        CheckSource { Check.Name: { } name, Table: Table table } => new IrFactSource(IrFactSourceKind.Check, $"{table.Name.DatabasePrefix}{table.Name.Schema}.{name}"),
        CheckSource check => new IrFactSource(IrFactSourceKind.Check, check.Check.At.ToString()),
        XmlSchemaSource xml => new IrFactSource(IrFactSourceKind.XmlSchema, $"{xml.Collection} {xml.Declaration}"),
        FilterSource filter => new IrFactSource(IrFactSourceKind.Filter, filter.At),
    };
}
