using System.Globalization;

namespace Haruspex.DifferentialTests.QueryMaker;

// The built-in functions' calls, and the query forms the first generator had none of.
internal sealed partial class Generator
{
    private sealed partial class Build
    {
        /// <summary>A call of <see cref="Functions"/> that gives the family, each hole an expression.</summary>
        private Node? Call(Context context, Family family, int depth)
        {
            var templates = Functions.For(family);
            if (templates.Count == 0)
                return null;
            Use("function:called");
            var template = Pick(templates);
            var pieces = new List<object>();
            for (var at = 0; at < template.Length;)
            {
                var hole = template.IndexOf('{', at);
                if (hole < 0)
                {
                    pieces.Add(template[at..]);
                    break;
                }

                pieces.Add(template[at..hole]);
                pieces.Add(template[hole + 1] == 'K' ? JsonText(context) : Expression(context, Pick(Functions.Holes(template[hole + 1], family)), depth + 1));
                at = hole + 3;
            }

            return Node.Expr(family, [.. pieces]);
        }

        /// <summary>JSON kept as text, and what the JSON functions make of it: text still, whose content haruspex may not know.</summary>
        private Node JsonText(Context context)
        {
            var columns = context.Mode == Mode.Row ? context.Scope.Columns.Where(c => c.Family == Family.Json && c.Origin is { } o && o.Column.Type != "json").ToList() : [];
            var text = columns.Count > 0 ? Pick(columns).Reference : Node.Expr(Family.Json, Pick(["N'[1,null]'", "N'{\"a\":1}'", "CAST(NULL AS nvarchar(max))"]));
            return Next(3) == 0 ? text : Node.Expr(Family.Json, "JSON_QUERY(", text, ")");
        }

        /// <summary>A table of one of the rowset functions.</summary>
        private (Node Node, IReadOnlyList<Scoped> Columns) RowsetFunction(Context context)
        {
            var alias = Alias("f");
            Node E(Family family) => Leaf(context, family);
            switch (Next(4))
            {
                case 0:
                    Use("rowset:string-split");
                    return Roll() < 0.5
                        ? (Node.Of(Role.Source, null, "STRING_SPLIT(", E(Family.String), $", N'a') AS {alias}"), [new(alias, "value", Family.String)])
                        : (Node.Of(Role.Source, null, "STRING_SPLIT(", E(Family.String), $", N'a', 1) AS {alias}"), [new(alias, "value", Family.String), new(alias, "ordinal", Family.Int)]);
                case 1:
                    Use("rowset:generate-series");
                    // Bounded, since a series runs from its first value to its second.
                    return (Node.Of(Role.Source, null, "GENERATE_SERIES(1, CAST(", E(Family.Int), $" % 5 AS int)) AS {alias}"), [new(alias, "value", Family.Int)]);
                case 2:
                    Use("rowset:regexp-split");
                    return (Node.Of(Role.Source, null, "REGEXP_SPLIT_TO_TABLE(", E(Family.String), $", N'a') AS {alias}"), [new(alias, "value", Family.String), new(alias, "ordinal", Family.Int)]);
                default:
                    Use("rowset:regexp-matches");
                    return (Node.Of(Role.Source, null, "REGEXP_MATCHES(", E(Family.String), $", N'[a-c]') AS {alias}"),
                        [new(alias, "match_id", Family.Int), new(alias, "start_position", Family.Int), new(alias, "end_position", Family.Int), new(alias, "match_value", Family.String)]);
            }
        }

        /// <summary>
        /// Two sources joined inside parentheses, on the side of an outer join or an APPLY that may be missing. An APPLY's inner ON
        /// may read the sources outside it, and says nothing of the rows it keeps for them.
        /// </summary>
        private Node Nested(Node left, ref IReadOnlyList<Scoped> leftColumns, Scope? outer, int queryDepth)
        {
            var (one, oneColumns) = Read();
            var (two, twoColumns) = Read();
            IReadOnlyList<Scoped> inside = [.. oneColumns, .. twoColumns];
            var inner = Pick(["INNER JOIN", "INNER JOIN", "LEFT JOIN"]);
            var before = leftColumns;
            leftColumns = [.. leftColumns, .. inside];
            if (Roll() < 0.5)
            {
                Use("join:applied-join");
                var reads = new Context(new Scope([.. before, .. inside], outer), Mode.Row, [], false, false, false, queryDepth);
                var on = On(Roll() < 0.7 ? before : oneColumns, twoColumns, reads);
                return Node.Of(Role.Source, null, left, "\nOUTER APPLY (", one, $"\n{inner} ", two, " ON ", on, ")");
            }

            Use("join:nested");
            var within = new Context(new Scope(inside, outer), Mode.Row, [], false, false, false, queryDepth);
            var whole = new Context(new Scope(leftColumns, outer), Mode.Row, [], false, false, false, queryDepth);
            var join = Pick(["LEFT JOIN", "LEFT JOIN", "FULL JOIN", "RIGHT JOIN"]);
            // An outer query's column in the inner ON, where the query is correlated: it limits this join, never the outer row.
            var innerOn = On(outer is not null && Roll() < 0.5 ? outer.Columns : oneColumns, twoColumns, within);
            return Node.Of(Role.Source, null, left, $"\n{join} (", one, $"\n{inner} ", two, " ON ", innerOn, ") ON ", On(before, inside, whole));

            // ScriptDom can't read a key and its value (k : v) inside such parentheses, so a source that holds one is drawn again.
            (Node Node, IReadOnlyList<Scoped> Columns) Read()
            {
                while (true)
                {
                    var source = Single(queryDepth);
                    if (!source.Node.ToString().Contains("JSON_OBJECTAGG(", StringComparison.Ordinal))
                        return source;
                }
            }
        }

        /// <summary>A table turned with PIVOT, one column for each value named, or with UNPIVOT, one row for each column.</summary>
        private (Node Node, IReadOnlyList<Scoped> Columns)? Pivot()
        {
            var table = Pick(schema.Tables);
            // The key a PIVOT spreads is compared with names, so a number or a short string.
            var spread = table.Columns.Where(c => c.Family == Family.Int || (c.Family == Family.String && !c.Type.Contains("max", StringComparison.Ordinal))).ToList();
            var summed = table.Columns.Where(c => c.Family.IsOrderedForAggregates()).ToList();
            if (spread.Count == 0 || summed.Count < 2)
                return null;
            var alias = Alias("p");
            if (Roll() < 0.5)
            {
                Use("pivot");
                var key = Pick(spread);
                var value = Pick(summed.Where(c => c != key).ToList());
                var keep = Pick(table.Columns.Where(c => c != key && c != value && c.Family != Family.Json).DefaultIfEmpty(value).ToList());
                var names = key.Family == Family.Int ? new[] { "[1]", "[2]", "[7]" } : ["[a]", "[north]", "[B]"];
                var kept = keep == value ? "" : $", s.{keep.Name} AS k";
                var function = Pick(["MIN", "MAX", "COUNT"]);
                var family = function == "COUNT" ? Family.Int : value.Family;
                return (Node.Of(Role.Source, null, $"(SELECT s.{key.Name} AS x, s.{value.Name} AS y{kept} FROM {table.Name} AS s) AS s{alias} PIVOT ({function}(y) FOR x IN ({string.Join(", ", names)})) AS {alias}"),
                    [.. names.Select(n => new Scoped(alias, n, family)), .. keep == value ? Array.Empty<Scoped>() : [new Scoped(alias, "k", keep.Family)]]);
            }

            if (Roll() < 0.6 && Unpivot(table, alias) is { } own)
                return own;

            Use("unpivot");
            var turned = table.Columns.Where(c => c.Family != Family.Json).Take(3).Select((c, i) => $"CAST(s.{c.Name} AS nvarchar(400)) AS u{(i + 1).ToString(CultureInfo.InvariantCulture)}").ToList();
            return (Node.Of(Role.Source, null, $"(SELECT {string.Join(", ", turned)} FROM {table.Name} AS s) AS s{alias} UNPIVOT (v FOR w IN ({string.Join(", ", turned.Select((_, i) => $"u{(i + 1).ToString(CultureInfo.InvariantCulture)}"))})) AS {alias}"),
                [new(alias, "v", Family.String), new(alias, "w", Family.String)]);
        }

        /// <summary>A CTE that reads itself, counting to a few.</summary>
        private Node Recursive(string name)
        {
            Use("cte:recursive");
            var anchor = Pick(["1", "CAST(NULL AS int)", "CAST(0 AS int)"]);
            var last = (2 + Next(3)).ToString(CultureInfo.InvariantCulture);
            var text = Pick(["CAST(r.c2 + N'x' AS nvarchar(9))", "CAST(NULL AS nvarchar(9))", "r.c2"]);
            return Node.Of(Role.Fixed, null, $"{name} AS (SELECT {anchor} AS c1, CAST(N'a' AS nvarchar(9)) AS c2 UNION ALL SELECT r.c1 + 1, {text} FROM {name} AS r WHERE r.c1 < {last})");
        }

        /// <summary>A frame for a window that is ordered: rows before or after this one, of which there may be none.</summary>
        private string Frame()
        {
            if (Roll() < 0.35)
                return "";
            Use("window:frame");
            return Pick([
                " ROWS BETWEEN 2 PRECEDING AND 1 PRECEDING", " ROWS BETWEEN 1 FOLLOWING AND 2 FOLLOWING", " ROWS BETWEEN 1 PRECEDING AND CURRENT ROW",
                " ROWS UNBOUNDED PRECEDING", " ROWS BETWEEN CURRENT ROW AND UNBOUNDED FOLLOWING", " RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW",
            ]);
        }

        /// <summary>The rest of the window functions, which take an order and perhaps a frame.</summary>
        private Node? OtherWindow(Context rows, Family family, Func<string, Node> over, Func<Node> partition)
        {
            Node E(Family f) => Expression(rows, f, MaxDepth - 1);
            // A percentile orders by a column for the reason a window does (5309).
            var numbers = rows.Scope.Columns.Where(c => c.Family is Family.Int or Family.Float or Family.Decimal).ToList();
            var own = rows.Scope.Columns.Where(c => c.Family == family).ToList();
            return family switch
            {
                Family.Float when Roll() < 0.6 => Next(4) switch
                {
                    1 => Node.Expr(family, Pick(["CUME_DIST()", "PERCENT_RANK()"]), over("")),
                    0 when numbers.Count > 0 => Node.Expr(family, "PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY ", Pick(numbers).Reference, ")", partition()),
                    _ => Node.Expr(family, Pick(["STDEV(", "STDEVP(", "VAR(", "VARP("]), E(Family.Int), ")", over(Frame())),
                },
                Family.Int when Roll() < 0.3 => Roll() < 0.4
                    ? Node.Expr(family, "COUNT(*)", over(Frame()))
                    : Node.Expr(family, Pick(["COUNT_BIG(", "COUNT("]), E(PickFamily()), ")", over(Frame())),
                _ when family.IsNumeric() && Roll() < 0.6 => own.Count > 0 && Roll() < 0.5
                    ? Node.Expr(family, "PERCENTILE_DISC(0.3) WITHIN GROUP (ORDER BY ", Pick(own).Reference, ")", partition())
                    : Node.Expr(family, Pick(["AVG(", "SUM("]), E(family), ")", over(Frame())),
                Family.Json or Family.Bit => Node.Expr(family, Pick(["LAST_VALUE(", "FIRST_VALUE("]), E(family), ")", over(Frame())),
                _ => Roll() switch
                {
                    < 0.4 => Node.Expr(family, Pick(["LAST_VALUE(", "FIRST_VALUE("]), E(family), ")", Roll() < 0.3 ? " IGNORE NULLS" : "", over(Frame())),
                    < 0.7 => Node.Expr(family, Pick(["MIN(", "MAX("]), E(family), ")", over(Frame())),
                    _ => Node.Expr(family, Pick(["LAG(", "LEAD("]), E(family), $", {Next(3).ToString(CultureInfo.InvariantCulture)}, ", E(family), ")", over("")),
                },
            };
        }
    }
}
