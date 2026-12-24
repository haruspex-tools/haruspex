namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// The literals the generator writes for each family: ordinary values and the edges of each type, since a claim that holds for
/// 42 may not hold for <c>2147483647</c>. Each is a constant SQL Server accepts, so none can fail at run time.
/// </summary>
internal static class Literals
{
    private static readonly Dictionary<Family, IReadOnlyList<string>> ByFamily = new()
    {
        // -2147483648 is a numeric(10, 0), the negation of a literal too large for int: an edge of the literal rules too.
        [Family.Int] = ["0", "1", "-1", "7", "42", "2147483647", "-2147483648", "CAST(255 AS tinyint)", "CAST(-32768 AS smallint)",
            "CAST(9223372036854775807 AS bigint)", "CAST(-9223372036854775808 AS bigint)"],
        [Family.Decimal] = ["0.0", "1.5", "-2.25", "99999.9999", "0.0001", "9999999999999999999999999999.9999999999",
            "-0.00000000000000000000000000000000000001", "CAST(0 AS decimal(9, 4))"],
        [Family.Float] = ["0e0", "1.5e0", "-0e0", "1.79E+308", "-1.79E+308", "2.2250738585072014E-308", "CAST(3.4E+38 AS real)",
            "CAST(1.18E-38 AS real)"],
        [Family.Money] = ["$1.25", "CAST(0 AS money)", "CAST(922337203685477.5807 AS money)", "CAST(-922337203685477.5808 AS money)",
            "CAST(214748.3647 AS smallmoney)"],
        [Family.Bit] = ["CAST(1 AS bit)", "CAST(0 AS bit)"],
        [Family.String] = ["N''", "''", "N' '", "'north'", "N'a'", "'A'", "N'\U0001D11E'", "'a '", "N'%'",
            "N'" + new string('x', 40) + "'", "'" + new string('y', 20) + "'", "N'crème café'"],
        [Family.Date] = ["CAST('0001-01-01' AS date)", "CAST('9999-12-31' AS date)", "CAST('2024-02-29' AS date)"],
        [Family.DateTime2] = ["CAST('0001-01-01T00:00:00' AS datetime2(3))", "CAST('9999-12-31T23:59:59.9999999' AS datetime2(7))",
            "CAST('2024-06-01T12:30:00.123' AS datetime2(3))"],
        [Family.DateTimeOffset] = ["CAST('2024-06-01T12:00:00+14:00' AS datetimeoffset(2))", "CAST('9999-12-31T23:59:59.99+00:00' AS datetimeoffset(2))",
            "CAST('0001-01-01T00:00:00-00:00' AS datetimeoffset(0))", "CAST('2000-01-01T00:00:00.1234567-14:00' AS datetimeoffset(7))"],
        [Family.Time] = ["CAST('00:00:00' AS time(0))", "CAST('23:59:59.9999999' AS time(7))", "CAST('12:34:56' AS time(0))"],
        [Family.Guid] = ["CAST('00000000-0000-0000-0000-000000000000' AS uniqueidentifier)", "CAST('FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF' AS uniqueidentifier)"],
        [Family.Binary] = ["0x", "0x00", "0xFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF", "0x41"],
        // JSON_QUERY of a literal is JSON; the literal alone is text, which FOR JSON and the constructors write as a string.
        [Family.Json] = ["JSON_QUERY(N'{}')", "JSON_QUERY(N'[]')", "JSON_QUERY(N'{\"a\":1,\"s\":\"x\"}')", "JSON_QUERY(N'[1,null,\"two\"]')",
            "N'{\"a\":1}'", "CAST(N'{\"o\":{\"b\":true},\"arr\":[1,2]}' AS json)", "JSON_OBJECT()", "JSON_ARRAY()"],
    };

    /// <summary>Values the data gives a key's columns often and a lookup by the key asks for, so that a lookup finds rows.</summary>
    public static IReadOnlyList<string> Sought(Family family) => family switch
    {
        Family.Int => ["1", "2", "7"],
        Family.String => ["'a'", "'b'"],
        Family.Date => ["'2024-02-29'", "'2000-01-01'"],
        _ => For(family),
    };

    public static IReadOnlyList<string> For(Family family) => ByFamily[family];
}
