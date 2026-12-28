using System.Globalization;
using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// Claims in words, for the <see cref="IrChange.Before"/> and <see cref="IrChange.After"/> of a change: a type as
/// <c>number (int32)</c>, a length as <c>at most 50</c>, a value set's items as <c>"open", "held"</c>. Short, and in the IR's own
/// vocabulary (<see cref="IrWireNames"/>), so a change reads the same as the file it came from.
/// </summary>
public static class IrClaimText
{
    /// <summary>The most items of a value set listed; a set past it is cut short, saying how many more there are.</summary>
    private const int ItemsListed = 10;

    /// <summary>
    /// A table type's definition in one line: <c>[sales].[line_list] (product_id int not null, note nvarchar(200); key (product_id);
    /// check (quantity &gt; 0))</c>.
    /// </summary>
    public static string TableType(IrTableType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var columns = type.Columns.Select(c => $"{c.Name} {(c.Generated is { } generated ? IrWireNames.Of(generated) : c.Sql)}{(c.Nullable ? "" : " not null")}{(c.Collation is { } collation ? " collate " + collation : "")}");
        var keys = type.Keys.Select(k => $"{(k.IgnoresDuplicates ? "key ignoring duplicates" : "key")} ({string.Join(", ", k.Columns)})");
        var checks = type.Checks.Select(c => $"check ({c})");
        return $"{type.Bracketed} ({string.Join("; ", new[] { string.Join(", ", columns) }.Concat(keys).Concat(checks))})";
    }

    /// <summary>Whether an object type's values may hold keys it doesn't list (<see cref="IrObjectType.Open"/>).</summary>
    public static string Openness(IrObjectType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Open ? "an object that may hold other keys" : "an object of its keys alone";
    }

    /// <summary>
    /// An <c>xml</c> schema collection's definition in one line (0.48): each schema document's target namespace and digest,
    /// abridged, in order: <c>[shop].[order_schema] (urn:orders 3a31af6d089e, no namespace 9c0e2b7d41aa)</c>.
    /// </summary>
    public static string XmlSchemaCollection(IrXmlSchemaCollection collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        return $"{collection.Bracketed} ({string.Join(", ", collection.Schemas.Select(s => $"{(s.TargetNamespace.Length == 0 ? "no namespace" : s.TargetNamespace)} {s.Sha256[..Math.Min(12, s.Sha256.Length)]}"))})";
    }

    /// <summary>
    /// A CLR type's definition in one line (0.48): its class, and each assembly its values come from, its own first, with its
    /// version, permission set and digest, abridged: <c>[geo].[point] (Geo.Point in GeoClr 1.2.0.0 safe 3a31af6d089e; GeoCore
    /// 1.0.0.0 safe 9c0e2b7d41aa)</c>.
    /// </summary>
    public static string ClrType(IrClrType type, IrDocument document)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(document);
        var assemblies = (IrClrTypes.Closure(document, type.Assembly) ?? [])
            .OrderBy(a => string.Equals(a.Key, type.Assembly, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(a => a.Key, StringComparer.Ordinal)
            .Select(a => $"{a.Key} {a.Value.Version} {IrWireNames.Of(a.Value.PermissionSet)} {a.Value.Sha256[..Math.Min(12, a.Value.Sha256.Length)]}");
        return $"{type.Bracketed} ({type.Class} in {string.Join("; ", assemblies)})";
    }

    /// <summary>
    /// A column's declared JSON (0.28): its schema, with the pointer, and the hash of each file it read, abridged; or <c>none</c>.
    /// </summary>
    public static string Declaration(IrColumnDeclaration? declaration) => declaration is null
        ? "none"
        : $"{declaration.Schema}{(declaration.Pointer is { } pointer ? "#" + pointer : "")} ({string.Join(", ", declaration.Files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{f.Key} {f.Value[..Math.Min(12, f.Value.Length)]}"))})";

    /// <summary>
    /// An endpoint's declared response (0.36): its schema, with the pointer, and the hash of each file it read, abridged; or
    /// <c>none</c>.
    /// </summary>
    public static string Declaration(IrEndpointDeclaration? declaration) => declaration is null
        ? "none"
        : Declaration(new IrColumnDeclaration(declaration.Endpoint, declaration.Schema, declaration.Pointer, declaration.Files))
            + (declaration.Document is { } service ? $", an operation of the service at {service.Address}" : "");

    /// <summary>A parameter's declared JSON (0.37): its schema, with the pointer, and the hash of each file it read, abridged; or <c>none</c>.</summary>
    public static string Declaration(IrParameterDeclaration? declaration) => declaration is null
        ? "none"
        : Declaration(new IrColumnDeclaration(declaration.Parameter, declaration.Schema, declaration.Pointer, declaration.Files));

    /// <summary>
    /// A CLR function's declared JSON (0.40), its value's or a column's: its schema, with the pointer, and the hash of each file it
    /// read, abridged; or <c>none</c>.
    /// </summary>
    public static string Declaration(IrFunctionDeclaration? declaration) => declaration is null
        ? "none"
        : Declaration(new IrColumnDeclaration(declaration.Declared, declaration.Schema, declaration.Pointer, declaration.Files));

    /// <summary>A type node, without what lies behind a reference: <c>string</c>, <c>number (int32)</c>, <c>an array of the object OrderRow</c>.</summary>
    public static string Type(IrType type) => type switch
    {
        IrScalar scalar => scalar.Format is { } format ? $"{IrWireNames.Of(scalar.Kind)} ({IrWireNames.Of(format)})" : IrWireNames.Of(scalar.Kind),
        IrArray array => $"an array of {Type(array.Items)}",
        IrTuple tuple => $"a tuple of {Count(tuple.Items.Count)}",
        IrRecord record => $"a record of {Type(record.Values)}",
        IrUnion union => $"one of {string.Join(", ", union.Variants.Select(Type))}",
        IrRef reference => $"the object {reference.Name}",
        IrJsonText text => text.Content is { } content ? $"JSON text of {Type(content)}" : "JSON text",
        IrAnyJson any => any.ObjectOrArray ? "any JSON object or array" : "any JSON",
        IrImport import => $"{import.Name} from {import.From}",
        IrUnknownType unknown => $"unknown ({IrWireNames.Of(unknown.Reason)})",
    };

    /// <summary>A value as a field or a parameter holds it: its type, its SQL type when it has one, and whether it may be null.</summary>
    public static string Value(IrType type, bool nullable)
    {
        var sql = type is IrScalar { Sql: { } written } ? ", " + written : "";
        return Type(type) + sql + (nullable ? ", nullable" : "");
    }

    /// <summary>
    /// How a key of a parameter's JSON is read: <c>varchar(3) by a WITH column (certain to run) or part of an object kept whole</c>, or
    /// <c>not said</c> where the document doesn't give its reads.
    /// </summary>
    public static string Reads(EquatableArray<IrKeyRead> reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return reads.Count == 0 ? "not said" : string.Join(" or ", reads.Select(One));

        static string One(IrKeyRead read) => read.By switch
        {
            IrKeyReadBy.WithColumn => $"{(read.Type is { } type ? As(type) : "an unknown type")}{(read.Collation is { } collation ? " collated " + collation : "")} by a WITH column",
            IrKeyReadBy.JsonValue => $"{(read.Type is { } type ? As(type) : "text")} by JSON_VALUE",
            IrKeyReadBy.Object => "part of an object kept whole",
        } + (read.Certain ? " (certain to run)" : "");

        // The SQL type says all of it but the encoding a length in bytes is counted in, which the collation decides.
        static string As(IrScalar type) => (type.Sql ?? Type(type)) + (type.Facets?.Length is { Encoding: not IrByteEncoding.Unknown } length ? $", {Length(length)}" : "");
    }

    /// <summary>
    /// A length: <c>at most 50</c>, <c>exactly 10</c>, with the unit when it is bytes and their encoding when it is known
    /// (<c>at most 20 bytes (utf8)</c>); <c>none</c> when there is none.
    /// </summary>
    public static string Length(IrLength? length) => length is null
        ? "none"
        : (length.IsFixed ? "exactly " : "at most ") + Count(length.Value) + Unit(length);

    private static string Unit(IrLength length) => (length.Unit, length.Encoding) switch
    {
        (IrLengthUnit.Utf16, _) => "",
        (IrLengthUnit.CodePoints, _) => " code points",
        (IrLengthUnit.Bytes, IrByteEncoding.Unknown) => " bytes",
        (IrLengthUnit.Bytes, var encoding) => $" bytes ({IrWireNames.Of(encoding)})",
    };

    /// <summary>A minimum length: <c>at least 1</c> (UTF-16 code units), <c>at least 1 code point</c>, or <c>none</c>.</summary>
    public static string MinLength(IrMinLength? length) => length switch
    {
        null => "none",
        { Unit: IrLengthUnit.CodePoints, Value: 1 } => "at least 1 code point",
        { Unit: IrLengthUnit.CodePoints } => $"at least {Count(length.Value)} code points",
        _ => "at least " + Count(length.Value),
    };

    /// <summary>A decimal's digits: <c>precision 10, scale 2</c>, or <c>none</c>.</summary>
    public static string Digits(IrDigits? digits) => digits is null ? "none" : $"precision {Count(digits.Precision)}, scale {Count(digits.Scale)}";

    /// <summary>A lower bound: <c>at least 0</c> or <c>more than 0</c>, or <c>none</c>.</summary>
    public static string Min(IrBound? bound) => bound is null ? "none" : (bound.Inclusive ? "at least " : "more than ") + bound.Value;

    /// <summary>An upper bound: <c>at most 100</c> or <c>less than 100</c>, or <c>none</c>.</summary>
    public static string Max(IrBound? bound) => bound is null ? "none" : (bound.Inclusive ? "at most " : "less than ") + bound.Value;

    /// <summary>Whether a number is whole (0.49): <c>a whole number</c>, or <c>any number</c>.</summary>
    public static string Whole(IrWhole? whole) => whole is null ? "any number" : "a whole number";

    /// <summary>A number's step (0.49): <c>a multiple of 0.01</c>, or <c>any number</c>.</summary>
    public static string Step(IrStep? step) => step is null ? "any number" : "a multiple of " + step.Value;

    /// <summary>How many items an array has: <c>at least 1</c>, <c>at most 3</c>, <c>1 to 3</c>, or <c>any</c>.</summary>
    public static string Items(int? min, int? max) => (min, max) switch
    {
        (null, null) => "any",
        ({ } least, null) => "at least " + Count(least),
        (null, { } most) => "at most " + Count(most),
        ({ } least, { } most) when least == most => "exactly " + Count(least),
        ({ } least, { } most) => $"{Count(least)} to {Count(most)}",
    };

    /// <summary>A value set's items, in the IR's order: a string as JSON (<c>"open"</c>), a number as its exact text, cut short past ten.</summary>
    public static string Items(IEnumerable<IrValue> items)
    {
        var all = items.ToList();
        var listed = string.Join(", ", all.Take(ItemsListed).Select(v => v.IsString ? IrPath.Quote(v.Text) : v.Text));
        return all.Count > ItemsListed ? $"{listed} and {Count(all.Count - ItemsListed)} more" : listed;
    }

    /// <summary>The options the callers' sessions are declared to set: <c>ansiWarnings on</c>, or <c>none declared</c>.</summary>
    public static string Session(IEnumerable<IrSessionOption> options)
    {
        var declared = options.Select(o => $"{o.Name} {(o.On ? "on" : "off")}").ToList();
        return declared.Count == 0 ? "none declared" : string.Join(", ", declared);
    }

    /// <summary>The compatibility level declared: <c>120</c>, or <c>none declared</c>.</summary>
    public static string Level(int? level) => level is { } declared ? Count(declared) : "none declared";

    /// <summary>What is assumed of a database, by name, or <c>none declared</c>.</summary>
    public static string Assumptions(IEnumerable<string> names)
    {
        var assumed = string.Join(", ", names);
        return assumed.Length == 0 ? "none declared" : assumed;
    }

    /// <summary>A database's collation, by its name, or that it isn't known.</summary>
    public static string Collation(string? collation) => collation ?? "one not known";

    /// <summary>A fold: how many characters it ignores and how many classes it has, or <c>none</c>.</summary>
    public static string Fold(IrFold? fold) => fold is null
        ? "none"
        : $"a fold ignoring {Count(fold.Ignored.Length)} characters, with {Count(fold.Classes.Count)} classes";

    /// <summary>How many result sets: <c>1 result set</c>, <c>2 result sets</c>.</summary>
    public static string ResultSets(int count) => $"{Count(count)} result set{(count == 1 ? "" : "s")}";

    private static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);
}
