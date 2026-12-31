using System.Text.RegularExpressions;

namespace Haruspex.DifferentialTests.QueryMaker;

// Grouping sets inside one another, set operations of three queries and of two types, columns turned as they are, values drawn by
// chance, and names in another case.
internal sealed partial class Generator
{
    /// <summary>What draws a value by chance: a procedure that holds it may answer one call otherwise than the next.</summary>
    public const string Drawn = "NEWID()";

    // The column of a derived table that is NULL by chance, computed again wherever the server reads it a second time.
    private const string ByChance = "by_chance";

    private sealed partial class Build
    {
        // Whether the list being written is of a query with subtotals, where the server runs no ordered or string aggregate (8710).
        private bool subtotalled;

        // ---- grouping -----------------------------------------------------------------------------

        /// <summary>A grouping key: a column, or now and then an expression over it, which a select list repeats as it is written.</summary>
        private Scoped Key(Scoped column)
        {
            if (Roll() >= 0.2)
                return column;
            Use("group:by-expression");
            var read = $"{column.Alias}.{column.Name}";
            // Never NULL in a group of its own, and NULL in a subtotal that leaves it out.
            var filled = column.Family switch
            {
                Family.Int or Family.Decimal or Family.Float or Family.Money or Family.Bit => "0",
                Family.String => "N''",
                Family.Date or Family.DateTime2 => "'2024-02-29'",
                _ => null,
            };
            return Next(3) switch
            {
                0 when filled is not null => column with { Origin = null, Written = $"ISNULL({read}, {filled})" },
                1 when column.Family == Family.String => column with { Origin = null, Written = $"LEFT({read}, 1)" },
                _ => new Scoped(column.Alias, column.Name, Family.Int) { Written = $"CASE WHEN {read} IS NULL THEN 1 ELSE 0 END" },
            };
        }

        /// <summary>A <c>GROUP BY</c> whose sets hold several keys, or sets of their own, or stand beside a key every group has.</summary>
        private Node Mixed(List<Scoped> keys)
        {
            var (first, rest) = (keys[0].Reference, keys.Skip(1).Select(k => k.Reference).ToList());
            static Node Within(string kind, IEnumerable<Node> of) => Node.List(kind + " (", ", ", ")", of);
            var kind = Pick(["ROLLUP", "CUBE"]);
            switch (Next(4))
            {
                case 0:
                    Use("group:composite");
                    return Node.List("\nGROUP BY ", ", ", "", [Within(Pick(["ROLLUP", "CUBE", "GROUPING SETS"]), [Node.List("(", ", ", ")", [first, rest[0]]), .. rest.Count > 1 ? rest.Skip(1) : [first]])]);
                case 1:
                    Use("group:beside");
                    return Node.List("\nGROUP BY ", ", ", "", [first, Within(kind, rest)]);
                case 2:
                    Use("group:two");
                    return Node.List("\nGROUP BY ", ", ", "", [Within(kind, [first]), Within(Pick(["ROLLUP", "CUBE"]), rest)]);
                default:
                    Use("group:sets-of-sets");
                    return Node.List("\nGROUP BY ", ", ", "", [Within("GROUPING SETS", [Within(kind, [first]), .. rest, .. Roll() < 0.4 ? [Node.Text("()")] : Array.Empty<Node>()])]);
            }
        }

        /// <summary>Whether a row is a subtotal over a key, as a number.</summary>
        private Node Grouping(List<Scoped> keys)
        {
            Use("group:grouping");
            return keys.Count > 1 && Roll() < 0.4
                ? Node.Expr(Family.Int, $"GROUPING_ID({string.Join(", ", keys.Select(k => k.Reference))})")
                : Node.Expr(Family.Int, $"GROUPING({Pick(keys).Reference})");
        }

        // ---- set operations -----------------------------------------------------------------------

        // The families whose values another takes in a set operation, without an error any value could cause: money is left out,
        // whose range a bigint may pass (8115).
        private static readonly Dictionary<Family, Family[]> Beneath = new()
        {
            [Family.Int] = [Family.Bit],
            [Family.Decimal] = [Family.Int, Family.Bit],
            [Family.Float] = [Family.Int, Family.Decimal, Family.Bit],
            [Family.DateTime2] = [Family.Date],
            [Family.DateTimeOffset] = [Family.Date, Family.DateTime2],
        };

        /// <summary>
        /// Two queries or three, whose columns are of one family each, or of two of which the server takes the higher; three with parentheses
        /// around two of them or without, where INTERSECT goes first.
        /// </summary>
        private Query SetOperation(Context outer, IReadOnlyList<Family>? want, int queryDepth, bool ordered)
        {
            var left = Select(outer, want, queryDepth, ordered: false, setOperand: true);
            // A column keeps the family of the first query, unless a later one's is above it and nobody asked for the first's.
            var families = left.Columns.Select(c => c.Family).ToList();
            Query Another() => Select(outer, Sides(), queryDepth, ordered: false, setOperand: true);
            string Op()
            {
                var op = Pick(["UNION ALL", "UNION", "EXCEPT", "INTERSECT"]);
                Use("set:" + op);
                return $"\n{op}\n";
            }

            var (one, right) = (Op(), Another());
            Node whole;
            if (Roll() >= 0.3)
            {
                whole = Node.Of(Role.Query, null, left.Node, one, right.Node);
            }
            else
            {
                Use("set:three");
                var (two, third) = (Op(), Another());
                if (Roll() < 0.5)
                {
                    whole = Node.Of(Role.Query, null, left.Node, one, right.Node, two, third.Node);
                }
                else
                {
                    Use("set:parentheses");
                    whole = Roll() < 0.5
                        ? Node.Of(Role.Query, null, Node.Of(Role.Query, null, "(", left.Node, one, right.Node, ")"), two, third.Node)
                        : Node.Of(Role.Query, null, left.Node, one, Node.Of(Role.Query, null, "(", right.Node, two, third.Node, ")"));
                }
            }

            IReadOnlyList<(string Name, Family Family)> columns = [.. left.Columns.Select((c, i) => (c.Name, families[i]))];
            return new Query(Node.Of(Role.Query, null, whole, ordered ? OrderBy(columns, required: false) : Node.Empty), columns);

            List<Family> Sides()
            {
                var sides = families.ToList();
                for (var i = 0; i < sides.Count; i++)
                {
                    if (Roll() >= 0.2)
                        continue;
                    var above = want is null ? Beneath.Where(b => b.Value.Contains(families[i])).Select(b => b.Key).ToList() : [];
                    if (above.Count > 0 && Roll() < 0.5)
                        sides[i] = families[i] = Pick(above);
                    else if (Beneath.TryGetValue(families[i], out var beneath))
                        sides[i] = Pick(beneath);
                    else
                        continue;
                    Use("set:two-families");
                }

                return sides;
            }
        }

        // ---- sources ------------------------------------------------------------------------------

        /// <summary>Columns of one type turned as they are, which must be the same type exactly (8167), perhaps one of them always NULL, beside a column that stays.</summary>
        private (Node Node, IReadOnlyList<Scoped> Columns)? Unpivot(Table table, string alias)
        {
            var types = table.Columns.Where(c => !c.Computed && c.Family != Family.Json).GroupBy(c => c.Type, StringComparer.Ordinal).ToList();
            if (types.Count == 0)
                return null;
            var same = types.Where(t => t.Count() > 1).ToList();
            var turned = Pick(same.Count > 0 && Roll() < 0.8 ? same : types).Take(3).ToList();
            Use("unpivot:own-type");
            var given = turned.Select(c => $"s.{c.Name}").ToList();
            if (given.Count == 1 || Roll() < 0.3)
            {
                Use("unpivot:always-null");
                given.Insert(Next(given.Count + 1), $"CAST(NULL AS {turned[0].Type})");
            }

            var names = given.Select((_, i) => $"u{i + 1}").ToList();
            var kept = table.Columns.Where(c => !turned.Contains(c) && c.Family != Family.Json).ToList();
            var side = kept.Count > 0 && Roll() < 0.7 ? Pick(kept) : null;
            if (side is not null)
                Use("unpivot:side-column");
            return (Node.Of(Role.Source, null,
                    $"(SELECT {string.Join(", ", given.Select((g, i) => $"{g} AS {names[i]}"))}{(side is null ? "" : $", s.{side.Name} AS k")} FROM {table.Name} AS s) AS s{alias} UNPIVOT (v FOR w IN ({string.Join(", ", names)})) AS {alias}"),
                [new(alias, "v", turned[0].Family), new(alias, "w", Family.String), .. side is null ? Array.Empty<Scoped>() : [new Scoped(alias, "k", side.Family)]]);
        }

        /// <summary>
        /// A derived table with a column that is NULL by chance, beside one of its table's. The server may compute it again for each place that
        /// reads it, so a row a condition kept may return NULL.
        /// </summary>
        private (Node Node, IReadOnlyList<Scoped> Columns)? Chance()
        {
            Use("chance");
            var family = Pick([Family.Decimal, Family.String, Family.Date, Family.Guid]);
            var alias = Alias("d");
            var value = Node.Expr(family, $"CASE WHEN CHECKSUM({Drawn}) % 2 = 0 THEN ", Literal(family), " END");
            if (Roll() < 0.3)
            {
                Use("chance:values");
                return (Node.Of(Role.Source, null, "(VALUES (1, ", value, $"), (2, ", Null(family), $")) AS {alias} (c1, {ByChance})"), [new(alias, "c1", Family.Int), new(alias, ByChance, family)]);
            }

            var table = Pick(schema.Tables);
            var beside = Pick(table.Columns);
            return (Node.Of(Role.Source, null, $"(SELECT s.{beside.Name} AS c1, ", value, $" AS {ByChance} FROM {table.Name} AS s) AS {alias}"),
                [new(alias, "c1", beside.Family), new(alias, ByChance, family)]);
        }

        /// <summary>A condition that a value drawn by chance passes only where it isn't NULL.</summary>
        private Node Chanced(Scoped column) => Next(3) switch
        {
            0 => Node.Condition(column.Reference, " = ", Literal(column.Family)),
            1 => Node.Condition(column.Reference, " = ", column.Reference),
            _ => Node.Condition(column.Reference, " IS NOT NULL"),
        };

        // ---- names --------------------------------------------------------------------------------

        /// <summary>The tree with some references written in capitals: names are found whatever their case, in a database whose collation ignores it.</summary>
        private Node InAnotherCase(Node node)
        {
            if (!node.Kids.IsEmpty)
                return node with { Kids = [.. node.Kids.Select(InAnotherCase)] };
            if (node.Parts.Length != 1)
                return node;
            var text = node.Parts[0];
            if (node.Role == Role.Expression && Reference().IsMatch(text) && Roll() < 0.4)
                return Written(text.ToUpperInvariant());
            return node.Role == Role.Source && Table().Match(text) is { Success: true } table && Roll() < 0.4
                ? Written(string.Concat("qm.", table.Groups[1].Value.ToUpperInvariant(), text[table.Length..]))
                : node;

            Node Written(string other)
            {
                Use("name:another-case");
                return node with { Parts = [other] };
            }
        }
    }

    [GeneratedRegex(@"\A(?:[a-z]\d+\.[a-z_]\w*|@a\d+)\z")]
    private static partial Regex Reference();

    [GeneratedRegex(@"\Aqm\.(\w+)(?= AS )")]
    private static partial Regex Table();
}
