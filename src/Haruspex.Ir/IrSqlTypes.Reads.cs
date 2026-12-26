using System.Globalization;
using System.Text.RegularExpressions;

namespace Haruspex.Ir;

/// <summary>What one read of a key of a parameter's JSON keeps of what another did, by the SQL type of each.</summary>
internal static partial class IrSqlTypes
{
    /// <summary>
    /// Whether a <c>WITH</c> column of the type <paramref name="accepting"/> keeps every value of a key that one of the type
    /// <paramref name="given"/> keeps, and fails on none of them. Two that hold text in a code page are in one collation, which is the caller's to
    /// ask. Only pairs proved are said to, so false says that nothing proves it, not that a value is lost.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It isn't whether the one type holds the other's values (<see cref="Loss"/>), since the server converts the key's text and not a value: an
    /// <c>int</c> takes <c>""</c> as 0 and a <c>decimal</c> fails on it, and a <c>bit</c> takes <c>true</c> and an <c>int</c> doesn't.
    /// </para>
    /// <para>
    /// Any type but text is taken by <c>nvarchar(max)</c>, which keeps the key's text itself, and by no text of a limited length: a number may be
    /// written with any number of zeros or spaces before it. What a read rounds may be rounded once more in a wider type.
    /// Observed, pair by pair and both ways: <c>KeyReadTypeObservationTests</c>. Why:
    /// docs/decisions/0241-a-type-fits-only-where-the-server-keeps-every-value.md.
    /// </para>
    /// </remarks>
    public static bool ReadTakes(IrScalar accepting, IrScalar given)
    {
        if (Declared(accepting) is not { } wide || Declared(given) is not { } narrow)
            return false;
        if (wide == narrow)
            return true;

        if (IsText(narrow.Name))
            return TextTakes(wide, narrow);
        if (IsText(wide.Name))
            return wide is { Name: "NVARCHAR" or "VARCHAR", Size: Max } && IsRead(narrow.Name) && (wide.Name == "NVARCHAR" || !MayBeOutsideACodePage(narrow.Name));

        return narrow.Name switch
        {
            "TINYINT" or "SMALLINT" or "INT" => Array.IndexOf(Integers, wide.Name) > Array.IndexOf(Integers, narrow.Name)
                || wide.Name == "MONEY" || (wide.Name == "SMALLMONEY" && narrow.Name != "INT"),
            "DECIMAL" => DecimalIsTaken(wide, narrow),
            "SMALLMONEY" => wide.Name == "MONEY",
            "REAL" => wide.Name == "FLOAT",

            // Not by varbinary(max), whose read of "" in a parameter of the type json doesn't end.
            "VARBINARY" => wide.Name == "VARBINARY" && wide.Size > narrow.Size && wide.Size != Max,
            "DATE" => wide.Name is "DATETIME2" or "DATETIMEOFFSET",
            "TIME" => wide.Name == "TIME" && wide.Size > narrow.Size,
            "DATETIME2" => wide.Name is "DATETIME2" or "DATETIMEOFFSET" && wide.Size >= narrow.Size,
            "DATETIMEOFFSET" => wide.Name == "DATETIMEOFFSET" && wide.Size > narrow.Size,

            // Of three places or more: a datetime's fractions are written to three, and a smalldatetime rounds seconds the text may give.
            "DATETIME" => wide.Name is "DATETIME2" or "DATETIMEOFFSET" && wide.Size >= 3,
            "SMALLDATETIME" => wide.Name == "DATETIME" || (wide.Name is "DATETIME2" or "DATETIMEOFFSET" && wide.Size >= 3),
            _ => false,
        };
    }

    private const int Max = int.MaxValue;

    /// <summary>The integers, narrowest first. A <c>bit</c> isn't one: it takes <c>true</c>.</summary>
    private static readonly string[] Integers = ["TINYINT", "SMALLINT", "INT", "BIGINT"];

    private static bool IsText(string name) => name is "CHAR" or "VARCHAR" or "NCHAR" or "NVARCHAR";

    private static bool IsMoney(string name) => name is "MONEY" or "SMALLMONEY";

    /// <summary>
    /// Whether a value the type reads may be written with a character a code page doesn't hold: a currency's sign, or for bytes any character,
    /// which some reads pass over.
    /// </summary>
    private static bool MayBeOutsideACodePage(string name) => IsMoney(name) || name is "BINARY" or "VARBINARY";

    /// <summary>Whether a <c>WITH</c> column of the type reads the text of a key at all: one of <c>text</c> or <c>sql_variant</c> fails on every value.</summary>
    private static bool IsRead(string name) => Array.IndexOf(Integers, name) >= 0 || IsMoney(name)
        || name is "BIT" or "DECIMAL" or "REAL" or "FLOAT" or "DATE" or "TIME" or "DATETIME" or "SMALLDATETIME" or "DATETIME2" or "DATETIMEOFFSET"
            or "UNIQUEIDENTIFIER" or "VARBINARY" or "BINARY";

    /// <summary>
    /// Whether text is taken: by one as long, outside a code page or in the same one. A fixed length pads what it holds, so only a fixed length
    /// takes a place in one.
    /// </summary>
    private static bool TextTakes(SqlTypeName wide, SqlTypeName narrow) =>
        IsText(wide.Name) && wide.Size >= narrow.Size
        && (wide.Name.StartsWith('N') || !narrow.Name.StartsWith('N'))
        && (wide.Name.EndsWith("VARCHAR", StringComparison.Ordinal) || !narrow.Name.EndsWith("VARCHAR", StringComparison.Ordinal));

    /// <summary>
    /// Whether a <c>decimal</c> is taken: by one with as many digits on either side of the point, or by <c>money</c> or <c>smallmoney</c>, which
    /// hold every number of 14 and of 5 digits before it and four after.
    /// </summary>
    private static bool DecimalIsTaken(SqlTypeName wide, SqlTypeName narrow) => wide.Name switch
    {
        "DECIMAL" => wide.Scale >= narrow.Scale && wide.Size - wide.Scale >= narrow.Size - narrow.Scale,
        "MONEY" => narrow.Scale <= 4 && narrow.Size - narrow.Scale <= 14,
        "SMALLMONEY" => narrow.Scale <= 4 && narrow.Size - narrow.Scale <= 5,
        _ => false,
    };

    /// <summary>
    /// A scalar's SQL type, its name in capitals with its length, precision or fraction's places, and its scale; 0 for one it doesn't have.
    /// Null for one with no name, or that needs a length and gives none.
    /// </summary>
    private static SqlTypeName? Declared(IrScalar scalar)
    {
        if (scalar.Sql is not { } sql || Declaration().Match(sql) is not { Success: true } type)
            return null;
        var name = type.Groups["name"].Value.ToUpperInvariant();
        var size = type.Groups["size"] is { Success: true } written ? Size(written.Value) : (int?)null;
        return name switch
        {
            // A float of 24 bits or fewer is a real, and any other a float.
            "FLOAT" => new SqlTypeName(size <= 24 ? "REAL" : "FLOAT", 0, 0),
            "CHAR" or "VARCHAR" or "NCHAR" or "NVARCHAR" or "BINARY" or "VARBINARY" or "DECIMAL" or "NUMERIC" or "TIME" or "DATETIME2" or "DATETIMEOFFSET" when size is null => null,
            _ => new SqlTypeName(name == "NUMERIC" ? "DECIMAL" : name, size ?? 0, type.Groups["scale"] is { Success: true } scale ? Size(scale.Value) : 0),
        };
    }

    private static int Size(string written) => int.TryParse(written, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : Max;

    [GeneratedRegex(@"^(?<name>[A-Za-z_][A-Za-z_0-9]*)(\((?<size>\d{1,4}|max)(, ?(?<scale>\d{1,2}))?\))?$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex Declaration();

    private readonly record struct SqlTypeName(string Name, int Size, int Scale);
}
