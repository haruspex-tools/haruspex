using System.Globalization;
using Haruspex.Ir;

namespace Haruspex.Emit.TypeScript;

/// <summary>What a string's schema can't check of a value the caller sends: what a <c>char</c> or <c>varchar</c> loses, and what more bytes than it holds meet.</summary>
/// <remarks>
/// A character is lost to more than one code page in a table-valued parameter's row. The function sends a column of a declared length as a <c>varchar</c>, which the
/// driver writes in the database's code page, and the server converts it to the column's, so a column with a collation of its own, a UTF-8 one too, loses what
/// either lacks. A column of <c>max</c> is sent as an <c>nvarchar</c>, and loses only what its own lacks (observed:
/// <c>A_table_row_s_varchar_loses_what_the_database_s_code_page_lacks_unless_it_is_max</c>). A parameter's own collation is always the database's.
/// </remarks>
internal static class SentTextNotes
{
    /// <summary>What the comment of <paramref name="scalar"/> says; null when its schema's check is all there is to say.</summary>
    /// <param name="scalar">The string.</param>
    /// <param name="inTable">Whether it is a column of a table-valued parameter's row.</param>
    /// <param name="escaped">Whether what is sent is JSON text whose string values are escaped, so that only a key can lose a character, which <see cref="OfKeys"/> says.</param>
    public static string? Of(IrScalar scalar, bool inTable, bool escaped)
    {
        if (scalar.Facets?.Length is not { } length)
        {
            // varchar(max), or a char or varchar whose length isn't known, has no fact of its encoding either.
            return !escaped && scalar.Sql is { } declared && (declared.StartsWith("varchar", StringComparison.OrdinalIgnoreCase) || declared.StartsWith("char", StringComparison.OrdinalIgnoreCase))
                ? $"{declared} holds only its collation's code page, and replaces any other character without an error, unless the collation is a UTF-8 one."
                : null;
        }

        var sql = scalar.Sql ?? "the string";
        var n = length.Value.ToString(CultureInfo.InvariantCulture);
        var longer = inTable
            ? "its function sends it in a column of " + sql + ", and the server refuses it (error 8037)."
            : $"its function sends it as {sql}, and the server refuses it (error 8016), where sent otherwise it is cut short.";
        var lost = (escaped, inTable) switch
        {
            (true, _) => "",
            (_, true) => " It is sent in the database's code page, so a character which that or its collation's code page lacks is replaced without an error.",
            _ when length.Encoding == IrByteEncoding.DoubleByte => " A character the code page lacks is replaced.",
            _ => " A character its code page lacks is replaced.",
        };
        return (length.Unit, length.Encoding) switch
        {
            (IrLengthUnit.Utf16 or IrLengthUnit.CodePoints, _) => null,
            (_, IrByteEncoding.Utf8) => inTable ? $"{sql} is sent in the database's code page, not UTF-8, so a character that code page lacks is replaced without an error, unless the database's collation is a UTF-8 one too." : null,
            (_, IrByteEncoding.SingleByte) when escaped => null,
            (_, IrByteEncoding.SingleByte) => inTable
                ? $"{sql} is sent in the database's code page, so a character which that or its collation's code page lacks is replaced without an error."
                : $"{sql} holds only its collation's code page, and replaces any other character without an error.",
            (_, IrByteEncoding.DoubleByte) => $"{sql} counts bytes of a double-byte code page, so a value of {n} characters or fewer may take more; {longer}{lost}",
            _ => $"{sql} counts bytes and its collation isn't declared, so a value of {n} characters or fewer may take more; {longer}{lost}",
        };
    }

    /// <summary>
    /// What the comment of JSON sent to a <c>char</c> or <c>varchar</c> says of its keys, which are sent as written while its string values are escaped
    /// (docs/decisions/0145-varchar-json-is-read-through-its-code-page.md); null where every key its schema lets through is ASCII, which every code page keeps.
    /// </summary>
    /// <param name="content">What the JSON holds, declared or inferred.</param>
    /// <param name="types">The document's named types.</param>
    public static string? OfKeys(IrType content, IReadOnlyDictionary<string, IrObjectType> types) =>
        HasOnlyAsciiKeys(content, types, new HashSet<string>(StringComparer.Ordinal))
            ? null
            : "A key is sent as written, so a character of one that the code page lacks is replaced without an error, unless the collation is a UTF-8 one.";

    /// <summary>
    /// Whether every key of a value of <paramref name="type"/> is ASCII. It answers yes only for a kind of type named here, whose keys the schema lists,
    /// since a key wrongly said to be safe is lost without a word (as <see cref="JsonTypeLimits"/> does).
    /// </summary>
    /// <param name="type">The type.</param>
    /// <param name="types">The document's named types.</param>
    /// <param name="met">Each named type met, so that one that reaches itself is read once.</param>
    private static bool HasOnlyAsciiKeys(IrType type, IReadOnlyDictionary<string, IrObjectType> types, HashSet<string> met) => type switch
    {
        // JSON text inside the value is a string there, whose keys are escaped with the rest of it.
        IrScalar or IrJsonText => true,
        IrArray array => HasOnlyAsciiKeys(array.Items, types, met),
        IrTuple tuple => tuple.Items.All(item => HasOnlyAsciiKeys(item.Type, types, met)),
        IrUnion union => union.Variants.All(variant => HasOnlyAsciiKeys(variant, types, met)),
        IrRef reference => !met.Add(reference.Name) || (types.TryGetValue(reference.Name, out var target) && !target.Open
            && target.Fields.All(field => field.Name is { } name && name.All(char.IsAscii) && HasOnlyAsciiKeys(field.Type, types, met))),

        // A map's keys are the caller's; any JSON, a value not known and one an application's own schema gives may have any.
        _ => false,
    };
}
