using System.Globalization;

namespace Haruspex.DifferentialTests;

#pragma warning disable CA5394 // The same seed gives the same tables, which is the point; nothing here is secret.

/// <summary>
/// Tables of a column of each type, each with a computed column, a <c>CHECK</c> or a <c>DEFAULT</c> made at random: mostly of values of a
/// kind the place takes, and now and then of any, so that the server refuses many.
/// </summary>
/// <param name="random">Where the choices come from.</param>
internal sealed class RandomExpressions(Random random)
{
    private static readonly string[] Numbers = ["i int", "b bigint", "s smallint", "t tinyint", "o bit", "d decimal(9,2)", "e numeric(38,10)", "m money", "f float", "r real", "am dbo.amount"];
    private static readonly string[] Texts = ["v varchar(20)", "n nvarchar(20)", "c char(5)", "vm varchar(max)", "nm nvarchar(max)", "vc varchar(20) COLLATE Latin1_General_100_BIN2", "sn sysname NULL", "co dbo.code"];
    private static readonly string[] Dates = ["da date", "dt datetime", "sd smalldatetime", "d2 datetime2(3)", "dz datetimeoffset", "ti time"];
    private static readonly string[] Others = ["u uniqueidentifier", "vb varbinary(8)", "bm varbinary(max)", "x xml", "j json", "va sql_variant", "te text", "ve vector(3)", "h hierarchyid", "g geography", "rv rowversion"];
    private static readonly string[] Every = [.. Numbers, .. Texts, .. Dates, .. Others];

    /// <summary>The columns every table has of a type SQL Server 2022 lacks.</summary>
    public static IReadOnlyList<(string Name, string Type)> NewerColumns { get; } = [("j", "json"), ("ve", "vector(3)")];

    private int made;
    private bool reads = true;

    /// <summary>What the tables are over: two alias types, a sequence and functions of the project.</summary>
    public static IReadOnlyList<string> Before { get; } =
    [
        .. RandomTables.Before,
        "CREATE SEQUENCE dbo.numbers AS int",
        "CREATE FUNCTION dbo.twice(@a int) RETURNS int AS BEGIN RETURN @a * 2; END",
        "CREATE FUNCTION dbo.named(@a nvarchar(20), @b date) RETURNS nvarchar(40) AS BEGIN RETURN @a; END",
    ];

    /// <summary>The next table, <c>dbo.t0</c> first.</summary>
    public string Next()
    {
        var name = string.Create(CultureInfo.InvariantCulture, $"dbo.t{made++}");
        var place = random.Next(10);
        reads = place > 2;
        string column;
        if (place <= 2)
        {
            var type = Pick(Every).Split(' ', 2);
            column = $"q {type[1]} DEFAULT {(Chance(3) ? "NEXT VALUE FOR dbo.numbers" : Chance(3) ? "NEWSEQUENTIALID()" : KindOf(type[0]) is { } kind && !Chance(20) ? kind(1 + random.Next(2)) : Any(1))}";
        }
        else
        {
            column = place <= 5 ? $"q AS {Any(1 + random.Next(3))}" : Chance(15) ? $"q int CHECK ({(Chance(80) ? "q" : "i")} > {Number(1)})" : $"CHECK ({Condition(1 + random.Next(2))})";
        }

        return $"CREATE TABLE {name} ({string.Join(", ", Every)}, {column})";
    }

    private Func<int, string>? KindOf(string column) =>
        Numbers.Any(n => n.StartsWith(column + " ", StringComparison.Ordinal)) ? Number
        : Texts.Any(n => n.StartsWith(column + " ", StringComparison.Ordinal)) ? Text
        : Dates.Any(n => n.StartsWith(column + " ", StringComparison.Ordinal)) ? Date : null;

    private string Any(int depth) => Pick([Number, Number, Text, Text, Date, Other])(depth);

    private string Other(int depth) => Chance(20) ? Pick(["NULL", "0x01", "NEWID()", $"NULLIF({Any(depth - 1)}, {Any(depth - 1)})", $"CAST({Any(depth - 1)} AS varbinary(8))"]) : Column(Others) ?? "NEWID()";

    private string Number(int depth) => depth <= 0 || Chance(20)
        ? (Chance(70) ? Column(Numbers) : null) ?? Pick(["1", "0", "-1", "2147483648", "1.5", "1e3", "$2", "99999999999999999999"])
        : random.Next(18) switch
        {
            0 or 1 or 2 => $"{Loose(Number, depth)} {Pick(["+", "-", "*", "/", "%"])} {Loose(Number, depth)}",
            3 => $"({Number(depth - 1)})",
            4 => $"{Pick(["- ", "+ ", "~"])}{Loose(Number, depth)}",
            5 => $"{Loose(Number, depth)} {Pick(["&", "|", "^", "<<", ">>"])} {Loose(Number, depth)}",
            6 => $"LEN({Loose(Text, depth)})",
            7 => $"{Pick(["YEAR", "MONTH", "DAY"])}({Loose(Date, depth)})",
            8 => $"DATEDIFF({Part()}, {Loose(Date, depth)}, {Loose(Date, depth)})",
            9 => $"{Pick(["ABS", "FLOOR", "CEILING"])}({Loose(Number, depth)})",
            10 => $"ROUND({Loose(Number, depth)}, {Loose(Number, depth)})",
            11 => $"dbo.twice({Loose(Number, depth)}{(Chance(3) ? ", 1" : "")})",
            12 => $"CAST({Loose(Any, depth)} AS {Pick(["int", "bigint", "decimal(9,2)", "float", "bit", "money"])})",
            13 => $"DATALENGTH({Loose(Any, depth)})",
            14 => $"DATEPART({Part()}, {Loose(Date, depth)})",
            15 => $"CHARINDEX({Loose(Text, depth)}, {Loose(Text, depth)})",
            16 => $"ISJSON({Loose(Text, depth)})",
            _ => Either(Number, depth),
        };

    private string Text(int depth) => depth <= 0 || Chance(20)
        ? (Chance(70) ? Column(Texts) : null) ?? Pick(["'a'", "N'b'", "''", "'2020-01-01'", "SUSER_SNAME()", "CURRENT_USER"])
        : random.Next(11) switch
        {
            0 or 1 or 2 => $"{Loose(Text, depth)} {Pick(["+", "+", "||"])} {Loose(Text, depth)}",
            3 => $"{Pick(["UPPER", "LOWER", "LTRIM", "RTRIM", "REVERSE"])}({Loose(Text, depth)})",
            4 => $"{Pick(["LEFT", "RIGHT"])}({Loose(Text, depth)}, {Loose(Number, depth)})",
            5 => $"SUBSTRING({Loose(Text, depth)}, {Loose(Number, depth)}, {Loose(Number, depth)})",
            6 => $"REPLACE({Loose(Text, depth)}, {Loose(Text, depth)}, {Loose(Text, depth)})",
            7 => $"CONCAT({Loose(Any, depth)}, {Loose(Any, depth)}, {Loose(Any, depth)})",
            8 => $"CONVERT({Pick(["varchar(10)", "nvarchar(max)", "char(3)"])}, {Loose(Any, depth)}{Pick(["", ", 112", ", 1"])})",
            9 => $"dbo.named({Loose(Text, depth)}, {Loose(Date, depth)})",
            _ => Either(Text, depth),
        };

    private string Date(int depth) => depth <= 0 || Chance(30)
        ? (Chance(70) ? Column(Dates) : null) ?? Pick(["GETDATE()", "SYSDATETIME()", "GETUTCDATE()", "SYSDATETIMEOFFSET()", "CURRENT_TIMESTAMP"])
        : random.Next(4) switch
        {
            0 or 1 => $"DATEADD({Part()}, {Loose(Number, depth)}, {Loose(Date, depth)})",
            2 => $"{Pick(["CAST", "TRY_CAST"])}({Loose(Any, depth)} AS {Pick(["date", "datetime", "datetime2(3)", "time"])})",
            _ => Either(Date, depth),
        };

    private string Either(Func<int, string> kind, int depth) => random.Next(5) switch
    {
        0 => $"ISNULL({Loose(kind, depth)}, {Loose(kind, depth)})",
        1 => $"COALESCE({Loose(kind, depth)}, {Loose(kind, depth)}, {Loose(kind, depth)})",
        2 => $"CASE WHEN {Condition(depth - 1)} THEN {Loose(kind, depth)} ELSE {Loose(kind, depth)} END",
        3 => $"CASE {Loose(kind, depth)} WHEN {Loose(kind, depth)} THEN {Loose(Any, depth)} END",
        _ => $"IIF({Condition(depth - 1)}, {Loose(kind, depth)}, {Loose(kind, depth)})",
    };

    private string Condition(int depth)
    {
        var kind = Pick([Number, Text, Date, Any]);
        return random.Next(depth > 0 ? 9 : 6) switch
        {
            0 or 1 => $"{Loose(kind, depth)} {Pick(["=", "<>", "!=", "<", "<=", ">", ">=", "!>", "!<"])} {Loose(kind, depth)}",
            2 => $"{Loose(kind, depth)} {Pick(["IN", "NOT IN"])} ({Loose(kind, depth)}, {Loose(kind, depth)})",
            3 => $"{Loose(kind, depth)} {Pick(["BETWEEN", "NOT BETWEEN"])} {Loose(kind, depth)} AND {Loose(kind, depth)}",
            4 => $"{Loose(Text, depth)} LIKE {Loose(Text, depth)}{Pick(["", "", " ESCAPE '!'"])}",
            5 => $"{Loose(Any, depth)} {Pick(["IS NULL", "IS NOT NULL"])}",
            6 => $"NOT ({Condition(depth - 1)})",
            _ => $"({Condition(depth - 1)}) {Pick(["AND", "OR"])} {Condition(depth - 1)}",
        };
    }

    /// <summary>A smaller value of a kind, or now and then of any.</summary>
    private string Loose(Func<int, string> kind, int depth) => Chance(8) ? Any(depth - 1) : kind(depth - 1);

    private string Part() => Pick(["year", "month", "day", "week", "quarter", "hour", "minute", "second"]);

    /// <summary>One of the columns, now and then by its table's name; seldom one where none may be read.</summary>
    private string? Column(string[] from) => !reads && !Chance(3) ? null : Pick(from).Split(' ')[0] is var column && Chance(4) ? string.Create(CultureInfo.InvariantCulture, $"t{made - 1}.{column}") : column;

    private bool Chance(int percent) => random.Next(100) < percent;

    private T Pick<T>(T[] from) => from[random.Next(from.Length)];
}
