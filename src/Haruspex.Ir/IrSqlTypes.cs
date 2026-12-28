using System.Text.RegularExpressions;

namespace Haruspex.Ir;

/// <summary>
/// Whether one SQL type takes every value of another where the IR's kind, format and facets are alike for both, so that only the SQL type
/// a scalar keeps (<see cref="IrScalar.Sql"/>) tells them apart: <c>real</c> and <c>float</c> are both a floating-point number, and
/// <c>varchar(max)</c> and <c>nvarchar(max)</c> both a string without a length. <see cref="IrFit"/> asks it of a value the server converts,
/// a parameter's or one an <c>OUTPUT</c> parameter gives back, and <see cref="IrCombination"/> which of two types both procedures take. Every
/// pair is observed (<c>SqlTypeFitTests</c>). Why: docs/decisions/0241-a-type-fits-only-where-the-server-keeps-every-value.md.
/// </summary>
internal static partial class IrSqlTypes
{
    /// <summary>
    /// Why a value of the type <paramref name="given"/> may not be kept by the type <paramref name="accepting"/>, as words that follow
    /// "a type that"; null where every one is. Their kind and format are alike, and what their facets say is the caller's to compare.
    /// </summary>
    /// <remarks>
    /// Any other number, a boolean, bytes and a GUID are the same whatever their type is called, by their format and facets. A
    /// scalar doesn't say whether a <c>varchar</c>'s code page is UTF-8, which holds every character, so none is taken to be.
    /// </remarks>
    public static string? Loss(IrScalar accepting, IrScalar given)
    {
        if (string.Equals(accepting.Sql, given.Sql, StringComparison.OrdinalIgnoreCase))
            return null;
        return accepting.Kind switch
        {
            IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime => IrDateTimes.Takes(accepting.Sql, given.Sql) ? null
                : "holds a narrower range or a coarser fraction, so a value is refused or rounded without an error",
            IrScalarKind.Number when accepting.Format == IrFormat.Float => (Name(accepting), Name(given)) switch
            {
                ("FLOAT", "FLOAT" or "REAL") or ("REAL", "REAL") => null,
                ("REAL", "FLOAT") => "rounds most numbers without an error, and fails on one past its range (error 8114)",
                _ => CantSay,
            },
            IrScalarKind.String => (InCodePage(accepting), InCodePage(given)) switch
            {
                (false, false or true) or (true, true) => null,
                (true, false) => "holds text in a code page, so a character outside it is changed without an error",
                _ => CantSay,
            },
            _ => null,
        };
    }

    /// <summary>Whether a string type holds its text in a code page; null for a type that isn't one of the server's string types.</summary>
    public static bool? InCodePage(IrScalar scalar) => Name(scalar) switch
    {
        "CHAR" or "VARCHAR" => true,
        "NCHAR" or "NVARCHAR" => false,
        _ => null,
    };

    /// <summary>A Unicode string type as the one of its length that holds text in a code page: <c>nvarchar(5)</c> as <c>varchar(5)</c>.</summary>
    public static IrScalar WithoutUnicode(IrScalar scalar) => InCodePage(scalar) == false ? scalar with { Sql = scalar.Sql?[1..] } : scalar;

    private const string CantSay = "can't be shown to keep every value";

    /// <summary>A SQL type's name without its length or scale, in capitals; null for none.</summary>
    private static string? Name(IrScalar scalar) => scalar.Sql is { } sql && TypeName().Match(sql) is { Success: true } name ? name.Value.ToUpperInvariant() : null;

    [GeneratedRegex("^[A-Za-z]+", RegexOptions.CultureInvariant)]
    private static partial Regex TypeName();
}
