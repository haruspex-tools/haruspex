namespace Haruspex.DifferentialTests.QueryMaker;

internal sealed partial class Generator
{
    /// <summary>The share of procedures given a statement chosen for what the server does with its <c>CREATE</c>.</summary>
    public const double CreationShare = 0.17;

    private sealed partial class Build
    {
        // A form the server was seen to refuse, and the nearest one it takes. The generator says only which it wrote: whether a
        // procedure is refused is always the server's answer, never this table's.
        private static readonly string[] CreationForms =
        [
            "derived-unnamed", "derived-twice", "derived-columns", "values-uneven", "cte-twice", "cte-unread", "json-unnamed", "json-twice", "json-empty-part",
            "json-auto-no-table", "xml-auto-no-table", "xml-after-union", "browse-inside", "set-twice", "variable-beside-column", "signed-text", "union-uneven", "ungrouped",
        ];

        /// <summary>
        /// A statement whose creation is in question: two fifths a form the server refuses, a fifth its neighbour, and two fifths a pair of
        /// types met by an operator, a conversion, a function or a set operation, which the server takes or refuses by its own chart.
        /// </summary>
        private Node Creation()
        {
            ctes.Clear();
            var roll = Roll();
            if (roll >= 0.6)
                return Pair();
            var form = Pick(schema.Writable ? CreationForms : [.. CreationForms.Where(f => f is not ("set-twice" or "variable-beside-column"))]);
            var table = Pick(schema.Tables);
            var grouped = table.Columns.Where(c => c.Family != Family.Json).Take(2).Select(c => c.Name).ToList();
            var (one, two) = (grouped[0], grouped[1]);
            var refused = roll < 0.4;
            Use((refused ? "refused:" : "neighbour:") + form);

            var budget = 1;
            var (source, columns) = Source(null, MaxQueryDepth, ref budget);
            var row = new Context(new Scope(columns, null), Mode.Row, [], false, false, false, MaxQueryDepth);
            Node E() => Expression(row, PickFamily(), MaxDepth - 1);
            Node Statement(params object[] pieces) => Node.Of(Role.Statement, null, [.. pieces, ";"]);
            return form switch
            {
                "derived-unnamed" => Statement("SELECT 1 AS c1 FROM (SELECT ", E(), " AS n, ", E(), refused ? "" : " AS m", " FROM ", source, ") AS d"),
                "derived-twice" => Statement("SELECT 1 AS c1 FROM (SELECT ", E(), " AS n, ", E(), refused ? " AS n" : " AS m", " FROM ", source, ") AS d"),
                "derived-columns" => Statement("SELECT d.n AS c1 FROM (SELECT ", E(), " AS x, ", E(), " AS y FROM ", source, refused ? ") AS d (n)" : ") AS d (n, m)"),
                "values-uneven" => Statement("SELECT d.n AS c1 FROM (VALUES (", Literal(Family.Int), ", 1), (", Literal(Family.Int), refused ? ")) AS d (n, m)" : ", 2)) AS d (n, m)"),
                "cte-twice" => Statement("WITH k1 AS (SELECT ", E(), " AS n FROM ", source, refused ? "), k1 AS (SELECT 2 AS n) SELECT r.n AS c1 FROM k1 AS r" : "), k2 AS (SELECT 2 AS n) SELECT r.n AS c1 FROM k1 AS r CROSS JOIN k2 AS s"),
                "cte-unread" => Statement("WITH k1 AS (SELECT ", E(), " AS n FROM ", source, ") SELECT ", Literal(PickFamily()), refused ? " AS c1" : " AS c1 WHERE 1 = 1"),
                "json-unnamed" => Statement("SELECT (SELECT CONCAT(", E(), ", N'')", refused ? "" : " AS n", " FROM ", source, " FOR JSON PATH) AS c1"),
                "json-twice" => Statement("SELECT (SELECT ", E(), " AS n, ", E(), refused ? " AS n" : " AS [o.n]", " FROM ", source, " FOR JSON PATH) AS c1"),
                "json-empty-part" => Statement("SELECT (SELECT ", E(), refused ? " AS [a..b]" : " AS [a.b]", " FROM ", source, " FOR JSON PATH) AS c1"),
                "json-auto-no-table" => Statement("SELECT (SELECT ", Literal(PickFamily()), " AS n", refused ? "" : $" FROM {table.Name} AS s", " FOR JSON AUTO) AS c1"),
                "xml-auto-no-table" => Statement("SELECT (SELECT ", Literal(Family.Int), " AS n", refused ? "" : $" FROM {table.Name} AS s", " FOR XML AUTO) AS c1"),
                "xml-after-union" => Statement(refused
                    ? "SELECT d.n AS c1 FROM (SELECT 1 AS a UNION ALL SELECT 2 FOR XML PATH) AS d (n)"
                    : "SELECT d.n AS c1 FROM (SELECT u.a FROM (SELECT 1 AS a UNION ALL SELECT 2) AS u FOR XML PATH) AS d (n)"),
                "browse-inside" => Statement("SELECT d.n AS c1 FROM (SELECT ", E(), " AS n FROM ", source, refused ? " FOR BROWSE) AS d" : ") AS d"),
                "set-twice" => Use("write:update", Statement("UPDATE qm.reading SET batch = ", "1", refused ? ", batch = 2" : ", cost = 2", " OUTPUT inserted.batch AS c1")),
                "variable-beside-column" => Use("write:update", Statement("DECLARE @w ", refused ? "date" : "smallint", "; UPDATE qm.reading SET @w = batch = 1 OUTPUT inserted.batch AS c1")),
                "signed-text" => Statement("SELECT -", refused ? "'5'" : "5", " AS c1 FROM ", source),
                "union-uneven" => Statement("SELECT ", Literal(Family.Int), " AS c1 UNION ALL SELECT ", Literal(Family.Int), refused ? ", 1" : ""),
                "ungrouped" => Statement($"SELECT s.{one} AS c1, COUNT(*) AS c2 FROM {table.Name} AS s GROUP BY s.{two}", refused ? "" : $", s.{one}"),
                _ => throw new InvalidOperationException(form),
            };
        }

        /// <summary>Two types met in one place, each from any family.</summary>
        private Node Pair()
        {
            var budget = 1;
            var (source, columns) = Source(null, MaxQueryDepth, ref budget);
            var row = new Context(new Scope(columns, null), Mode.Row, [], false, false, false, MaxQueryDepth);
            var (one, two) = (Pick(Families.All), Pick(Families.All));
            Node E(Family family) => Leaf(row, family);
            var place = Pick(["operator", "operator", "comparison", "comparison", "cast", "assignment", "union", "argument", "aggregate"]);
            Use("pair:" + place);
            Node Select(params object[] pieces) => Node.Of(Role.Statement, null, ["SELECT ", .. pieces, " AS c1 FROM ", source, ";"]);
            return place switch
            {
                "operator" => Select(E(one), Pick([" + ", " - ", " * ", " / ", " % ", " & ", " | ", " ^ "]), E(two)),
                "comparison" => Select("CASE WHEN ", E(one), Pick([" = ", " < ", " IS DISTINCT FROM "]), E(two), " THEN 1 ELSE 0 END"),
                "cast" => Select(Pick(["CAST(", "TRY_CAST("]), E(one), $" AS {two.NullType()})"),
                "assignment" => Node.Of(Role.Statement, null, $"DECLARE @w {two.NullType()} = ", Literal(one), "; SELECT @w AS c1;"),
                "union" => Node.Of(Role.Statement, null, "SELECT ", Literal(one), " AS c1 UNION ALL SELECT ", Literal(two), ";"),
                "argument" => Select(Pick(["ABS(", "LEN(", "YEAR(", "UPPER(", "SQRT(", "EOMONTH(", "ISJSON("]), E(one), ")"),
                _ => Select(Pick(["SUM(", "AVG(", "MIN(", "MAX(", "COUNT(", "STDEV("]), E(one), ")"),
            };
        }
    }
}
