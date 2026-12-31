using System.Globalization;

namespace Haruspex.DifferentialTests;

#pragma warning disable CA5394 // The same seed gives the same queries, which is the point; nothing here is secret.

/// <summary>
/// Views and inline functions made at random of the forms haruspex reads: joins, <c>APPLY</c>, derived tables, CTEs, grouping, set operations and subqueries over
/// two tables, a view and a function. Now and then one breaks a rule, by a column that isn't grouped, an alias used twice, a name left out or a value of
/// another kind, so that the server refuses many.
/// </summary>
/// <param name="random">Where the choices come from.</param>
internal sealed class RandomQueries(Random random)
{
    private const string Number = "number";
    private const string Text = "text";
    private const string Date = "date";
    private const string Other = "other";

    private static readonly Named[] First = [new("k", Number), new("n", Number), new("s", Text), new("d", Date), new("m", Number), new("u", Other), new("x", Other), new("f", Number), new("b", Number), new("w", Text), new("h", Other), new("t", Other)];
    private static readonly Named[] Second = [new("k", Number), new("p", Number), new("s", Text), new("e", Date), new("c", Text), new("v", Other)];
    private static readonly Named[] View = [new("k", Number), new("total", Number), new("last", Date)];
    private static readonly Named[] Function = [new("k", Number), new("label", Text)];

    private int made;
    private int aliases;
    private bool isBound;
    private bool hasParameters;
    private List<(string Name, Named[] Columns)> ctes = [];

    /// <summary>A column a query may read, and the kind of its values.</summary>
    private sealed record Named(string Name, string Kind);

    /// <summary>A source of a query.</summary>
    private sealed record Source(string Alias, Named[] Columns);

    /// <summary>What the queries are over.</summary>
    public static IReadOnlyList<string> Before { get; } =
    [
        "CREATE TABLE dbo.first (k int NOT NULL PRIMARY KEY, n smallint NULL, s varchar(20) NULL, d date NULL, m decimal(9,2) NULL, u uniqueidentifier NULL, x xml NULL, f float NULL, b bit NULL, w nvarchar(max) NULL, h varbinary(8) NULL, t text NULL)",
        "CREATE TABLE dbo.second (k bigint NOT NULL, p money NULL, s nvarchar(30) NULL, e datetime2(3) NULL, c varchar(20) COLLATE Latin1_General_100_BIN2 NULL, v sql_variant NULL)",
        "CREATE VIEW dbo.totals WITH SCHEMABINDING AS SELECT f.k, SUM(f.m) AS total, MAX(f.d) AS last FROM dbo.first AS f GROUP BY f.k",
        "CREATE FUNCTION dbo.labels(@a int, @b nvarchar(20)) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT f.k, f.s AS label FROM dbo.first AS f WHERE f.k = @a OR f.s = @b",
    ];

    /// <summary>The next view or function, <c>dbo.q0</c> first.</summary>
    public string Next()
    {
        ctes = [];
        aliases = 0;
        isBound = Chance(15);
        hasParameters = Chance(25);
        var name = string.Create(CultureInfo.InvariantCulture, $"dbo.q{made++}");
        var with = "";
        for (var i = 0; i < 2 && Chance(20); i++)
        {
            var (written, columns) = Query(2, [], named: true);
            var cte = Chance(3) ? "c0" : string.Create(CultureInfo.InvariantCulture, $"c{i}");
            with += $"{(i == 0 ? "WITH " : ", ")}{cte} AS ({written})";
            ctes.Add((cte, columns));
        }

        var (body, _) = Query(3, [], named: true);
        var bound = isBound ? " WITH SCHEMABINDING" : "";
        var space = with.Length > 0 ? " " : "";
        return hasParameters ? $"CREATE FUNCTION {name}(@a int, @b nvarchar(20)) RETURNS TABLE{bound} AS RETURN {with}{space}{body}"
            : $"CREATE VIEW {name}{bound} AS {with}{space}{body}{(Chance(15) ? " WITH CHECK OPTION" : "")}";
    }

    // ---- queries -----------------------------------------------------------------------------------------------------------

    /// <summary>A query, and the columns it gives; <paramref name="kinds"/> are theirs where a set operation's first query has them.</summary>
    private (string Sql, Named[] Columns) Query(int depth, IReadOnlyList<Source> outer, bool named, string[]? kinds = null)
    {
        if (depth > 0 && kinds is null && Chance(15))
        {
            var (one, columns) = Specification(depth - 1, outer, named, null, isSorted: false);
            var text = one;
            for (var i = 0; i < 1 + random.Next(2); i++)
                text += $" {Pick(["UNION ALL", "UNION", "UNION", "INTERSECT", "EXCEPT"])} {Specification(depth - 1, outer, named, [.. columns.Select(c => c.Kind)], isSorted: false).Sql}";
            return (text, columns);
        }

        return Specification(depth, outer, named, kinds, isSorted: Chance(8));
    }

    private (string Sql, Named[] Columns) Specification(int depth, IReadOnlyList<Source> outer, bool named, string[]? kinds, bool isSorted)
    {
        var own = new List<Source>();
        var from = Chance(4) ? "" : " FROM " + From(depth, own, outer);
        List<Source> all = [.. own, .. outer];
        var where = Chance(50) ? $" WHERE {Condition(depth, all)}" : "";
        List<(string Sql, string Kind)> groups = [];
        var isGrouped = own.Count > 0 && Chance(25);
        if (isGrouped)
        {
            for (var i = 0; i < 1 + random.Next(2); i++)
            {
                if (Column(Chance(5) ? Other : Pick([Number, Text, Date]), own) is { } by)
                    groups.Add(by);
            }
        }

        var group = groups.Count > 0 ? $" GROUP BY {string.Join(", ", groups.Select(g => g.Sql))}" : "";
        isGrouped = groups.Count > 0 || Chance(6);
        var having = isGrouped && Chance(25) ? $" HAVING {Aggregate(Number, depth, all)} > {Value(Number, 0, [])}" : "";
        var isDistinct = Chance(10);

        var columns = new List<Named>();
        var select = new List<string>();
        var sorted = new List<string>();
        var count = kinds?.Length ?? (Chance(3) ? 2 : 1 + random.Next(4));
        if (Chance(1))
            count++;
        if (kinds is null && named && !isGrouped && own.Count == 1 && Chance(8))
        {
            select.Add(Chance(50) ? "*" : own[0].Alias + ".*");
            columns.AddRange(own[0].Columns);
        }
        else
        {
            for (var i = 0; i < count; i++)
            {
                var kind = kinds is not null && i < kinds.Length ? kinds[i] : Chance(isDistinct ? 2 : 8) ? Other : Pick([Number, Number, Text, Date]);
                var value = isGrouped && !Chance(3) ? Grouped(kind, depth, groups, all)
                    : kind == Number && !isGrouped && own.Count > 0 && Chance(6) ? $"{Pick(["ROW_NUMBER", "RANK", "DENSE_RANK"])}() OVER ({(Chance(40) ? $"PARTITION BY {Column(Text, own)?.Sql ?? "1"} " : "")}ORDER BY {Column(Number, own)?.Sql ?? "1"}{Pick(["", " DESC"])})"
                    : Value(kind, 1 + random.Next(2), all, depth);
                var name = Chance(1) ? "z0" : string.Create(CultureInfo.InvariantCulture, $"z{i}");
                select.Add(named && Chance(1) ? value : $"{value} AS {name}");
                columns.Add(new(name, kind));
            }
        }

        var page = isSorted && Chance(50) ? $" OFFSET {Pick(["0", "(5)", "2147483647"])} ROWS{Pick(["", " FETCH NEXT 10 ROWS ONLY", " FETCH FIRST (1) ROW ONLY"])}" : "";
        var top = page.Length > 0 ? Chance(3) ? "TOP 3 " : "" : isSorted ? $"TOP {Pick(["5", "(10)", "0"])} " : Chance(3) ? "TOP 3 " : "";
        var order = isSorted ? groups.Count > 0 ? groups[0].Sql : columns.Count > 0 && Chance(40) ? columns[0].Name : Column(Number, own)?.Sql ?? "1" : "";
        return ($"SELECT {(isDistinct ? "DISTINCT " : "")}{top}{string.Join(", ", select)}{from}{where}{group}{having}{(isSorted ? " ORDER BY " + order : "")}{page}", [.. columns]);
    }

    private string From(int depth, List<Source> own, IReadOnlyList<Source> outer)
    {
        var text = OneSource(depth, own, outer);
        for (var i = 0; i < 3 && Chance(35); i++)
        {
            switch (random.Next(6))
            {
                case 0:
                    text += ", " + OneSource(depth, own, outer);
                    break;
                case 1:
                    text += " CROSS JOIN " + OneSource(depth, own, outer);
                    break;
                case 2:
                    text += $" {Pick(["CROSS", "OUTER"])} APPLY {OneSource(depth, own, [.. own, .. outer])}";
                    break;
                default:
                    // One after a comma may not read what stands before the comma, as many of these then do.
                    var joined = OneSource(depth, own, outer);
                    text += $" {Pick(["JOIN", "LEFT JOIN", "RIGHT JOIN", "FULL JOIN"])} {joined} ON {(Chance(70) ? $"{own[^2].Alias}.k = {own[^1].Alias}.k" : Condition(depth - 1, [.. own, .. outer]))}";
                    break;
            }
        }

        return text;
    }

    private string OneSource(int depth, List<Source> own, IReadOnlyList<Source> read)
    {
        var alias = Chance(1) ? "r0" : string.Create(CultureInfo.InvariantCulture, $"r{aliases++}");
        var hint = Chance(6) ? " WITH (NOLOCK)" : "";
        if (ctes.Count > 0 && Chance(35))
            return Add(Pick([.. ctes]) is var cte ? cte.Name + $" AS {alias}" : "", cte.Columns);
        switch (random.Next(depth > 0 ? 9 : 6))
        {
            case 0 or 1 or 2:
                return Add($"dbo.first AS {alias}{hint}", First);
            case 3:
                return Add($"dbo.second AS {alias}{hint}", Second);
            case 4:
                return Add($"dbo.totals AS {alias}{hint}", View);
            case 5:
                return Add($"dbo.labels({Value(Number, 1, read, depth)}, {Value(Text, 1, read, depth)}) AS {alias}", Function);
            default:
                var (sql, columns) = Query(depth - 1, read, named: true);
                return Add($"({sql}) AS {alias}", columns);
        }

        string Add(string text, Named[] columns)
        {
            own.Add(new(alias, columns));
            return text;
        }
    }

    // ---- values ------------------------------------------------------------------------------------------------------------

    /// <summary>A value of a grouped query: a column it is grouped by, an aggregate, or one made of either.</summary>
    private string Grouped(string kind, int depth, List<(string Sql, string Kind)> groups, IReadOnlyList<Source> all)
    {
        var by = groups.Where(g => g.Kind == kind).ToList();
        if (by.Count > 0 && Chance(60))
            return by[random.Next(by.Count)].Sql;
        var aggregate = Aggregate(kind, depth, all);
        return Chance(20) && kind == Number ? $"{aggregate} + {Value(Number, 0, [])}" : Chance(15) ? $"ISNULL({aggregate}, {Value(kind, 0, [])})" : aggregate;
    }

    private string Aggregate(string kind, int depth, IReadOnlyList<Source> all) => kind switch
    {
        Number => random.Next(4) switch
        {
            0 => Pick(["COUNT(*)", "COUNT_BIG(*)"]),
            1 => $"COUNT({(Chance(30) ? "DISTINCT " : "")}{Value(Pick([Number, Text, Date]), 1, all, 0)})",
            2 => $"{Pick(["SUM", "AVG"])}({(Chance(10) ? "DISTINCT " : "")}{Value(Number, 1, all, 0)})",
            _ => $"{Pick(["MIN", "MAX"])}({Value(Number, 1, all, Chance(2) ? depth : 0)})",
        },
        _ => $"{Pick(["MIN", "MAX"])}({Value(kind, 1, all, 0)})",
    };

    /// <summary>A value of a kind, of at most <paramref name="deep"/> parts in each other, and now and then of another kind; with subqueries where <paramref name="queries"/> is over 0.</summary>
    private string Value(string kind, int deep, IReadOnlyList<Source> from, int queries = 0)
    {
        if (Chance(3))
            kind = Pick([Number, Text, Date, Other]);
        if (deep <= 0 || Chance(45))
            return (Chance(80) ? Column(kind, from)?.Sql : null) ?? Literal(kind);
        string Of(string wanted) => Value(wanted, deep - 1, from, queries);
        if (queries > 0 && Chance(12))
            return $"({Query(queries - 1, from, named: false, [kind]).Sql})";
        if (Chance(20))
        {
            return random.Next(4) switch
            {
                0 => $"ISNULL({Of(kind)}, {Of(kind)})",
                1 => $"COALESCE({Of(kind)}, {Of(kind)})",
                2 => $"NULLIF({Of(kind)}, {Of(kind)})",
                _ => $"CASE WHEN {Condition(0, from)} THEN {Of(kind)} ELSE {Of(kind)} END",
            };
        }

        return kind switch
        {
            Number => random.Next(6) switch
            {
                0 or 1 => $"{Of(Number)} {Pick(["+", "-", "*", "/"])} {Of(Number)}",
                2 => $"LEN({Of(Text)})",
                3 => $"DATEDIFF(day, {Of(Date)}, {Of(Date)})",
                4 => $"ABS({Of(Number)})",
                _ => $"CAST({Of(Pick([Number, Text]))} AS {Pick(["int", "bigint", "decimal(9,2)", "float"])})",
            },
            Text => random.Next(5) switch
            {
                0 or 1 => $"{Of(Text)} + {Of(Text)}",
                2 => $"{Pick(["UPPER", "LOWER", "LTRIM"])}({Of(Text)})",
                3 => $"CONCAT({Of(Text)}, {Of(Number)})",
                _ => $"SUBSTRING({Of(Text)}, 1, 5)",
            },
            Date => random.Next(3) switch
            {
                0 => $"DATEADD({Pick(["day", "month"])}, {Of(Number)}, {Of(Date)})",
                1 => $"CAST({Of(Date)} AS date)",
                _ => Literal(Date),
            },
            _ => Chance(50) ? $"NULLIF({Of(Other)}, {Of(Other)})" : Literal(Other),
        };
    }

    private string Condition(int queries, IReadOnlyList<Source> from)
    {
        var kind = Pick([Number, Number, Text, Date]);
        string Of(string wanted) => Value(wanted, 1, from);
        return random.Next(queries > 0 ? 10 : 7) switch
        {
            0 or 1 or 2 => $"{Of(kind)} {Pick(["=", "<>", "<", ">="])} {Of(kind)}",
            3 => $"{Of(kind)} IS {Pick(["", "NOT "])}NULL",
            4 => $"{Of(kind)} IN ({Of(kind)}, {Of(kind)})",
            5 => $"{Of(Text)} LIKE {Of(Text)}",
            6 => $"({Of(kind)} = {Of(kind)} {Pick(["AND", "OR"])} NOT ({Of(Number)} BETWEEN {Of(Number)} AND {Of(Number)}))",
            7 or 8 => $"{Pick(["", "NOT "])}EXISTS ({Query(queries - 1, from, named: false).Sql})",
            _ => $"{Of(kind)} {Pick(["IN", "NOT IN"])} ({Query(queries - 1, from, named: false, [kind]).Sql})",
        };
    }

    private string Literal(string kind) => kind switch
    {
        Number => hasParameters && Chance(30) ? "@a" : Pick(["1", "0", "2.5", "1e2"]),
        Text => hasParameters && Chance(30) ? "@b" : Pick(["'a'", "N'b'", "''"]),
        Date => Pick(["GETDATE()", "SYSDATETIME()", "CURRENT_TIMESTAMP"]),
        _ => Pick(["NULL", "NEWID()", "0x01"]),
    };

    /// <summary>A column of one of the sources of a kind, by its source or, now and then, alone; null where there is none.</summary>
    private (string Sql, string Kind)? Column(string kind, IReadOnlyList<Source> from)
    {
        List<(Source Source, Named Column)> fitting = [.. from.SelectMany(s => s.Columns.Where(c => c.Kind == kind).Select(c => (s, c)))];
        if (fitting.Count == 0)
            return null;
        var (source, column) = fitting[random.Next(fitting.Count)];

        // One of another collation less often, since a query is refused where the two meet.
        if (column.Name == "c" && !Chance(40))
            return null;
        return (Chance(from.Count == 1 ? 30 : 3) ? column.Name : $"{source.Alias}.{column.Name}", kind);
    }

    private bool Chance(int percent) => random.Next(100) < percent;

    private T Pick<T>(T[] from) => from[random.Next(from.Length)];
}
