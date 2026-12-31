using System.Globalization;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Writes random procedures over a schema, typed by construction so that nearly all compile and run: every
/// expression is built for a <see cref="Family"/> from columns, literals, parameters and functions of that family, and only
/// expressions of one family are combined. The same seed and index give the same procedure, byte for byte: the generator reads
/// nothing but its <see cref="Random"/>, which, seeded, gives the same sequence on every platform and .NET version (its seeded
/// algorithm is kept for compatibility), and writes numbers with the invariant culture.
/// </summary>
/// <remarks>
/// The choice is weighted towards what haruspex models (docs/coverage.md), with a share of procedures (<see cref="UnmodelledShare"/>)
/// given one form it doesn't, so that the batch's count of unknowns the server describes shows where inference could reach next.
/// The bounds keep a batch quick and its queries small enough to read once shrunk: <see cref="MaxDepth"/>,
/// <see cref="MaxQueryDepth"/>, <see cref="MaxSources"/> and <see cref="MaxItems"/>.
/// </remarks>
internal sealed partial class Generator(int seed, DatabaseSchema schema)
{
    /// <summary>A generator over the schema written by hand.</summary>
    public Generator(int seed) : this(seed, WithCallees(seed, Schema.Whole))
    {
    }

    /// <summary>The schema its procedures read, with those they call.</summary>
    public DatabaseSchema Database => schema;

    public const int MaxDepth = 3;
    public const int MaxQueryDepth = 2;
    public const int MaxSources = 3;
    public const int MaxItems = 6;

    /// <summary>
    /// How deep CASE, IIF and COALESCE (which SQL Server expands to a CASE) may nest, across subqueries too: the server refuses more
    /// than ten (125), and a deeper nest says nothing a shallower one doesn't.
    /// </summary>
    public const int MaxConditionals = 4;

    /// <summary>The share of procedures given one form haruspex doesn't model.</summary>
    public const double UnmodelledShare = 0.15;

    /// <summary>The procedure <paramref name="index"/> of this seed: <c>qm.p0001</c> for 1.</summary>
    public GeneratedProcedure Procedure(int index)
    {
        // Each procedure has a generator of its own, so procedure 7 is the same whether or not procedures 1 to 6 were made.
        var build = new Build(new Random(Mix(seed, index)), schema);
        var procedure = build.Procedure($"qm.p{index.ToString("D4", CultureInfo.InvariantCulture)}");
        Written.Hold($"Seed {seed.ToString(CultureInfo.InvariantCulture)}, {procedure.Name}", schema.Script, procedure.Text);
        return procedure;
    }

    /// <summary>Combines a seed and an index into another seed, the same on every platform (unlike <see cref="HashCode"/>, which is salted per process).</summary>
    public static int Mix(int seed, int index) => unchecked((int)(((uint)seed * 2654435761u) ^ (((uint)index * 40503u) + 0x9E3779B9u)));

    private enum Mode
    {
        /// <summary>Each row of the sources: columns may be read.</summary>
        Row,

        /// <summary>Each group: only the grouping keys may be read bare; aggregates read the rows.</summary>
        Grouped,

        /// <summary>One group of every row, with no GROUP BY: only aggregates read the rows.</summary>
        Aggregate,
    }

    /// <summary>A column a query can read: through <paramref name="Alias"/>, named <paramref name="Name"/>.</summary>
    /// <param name="Origin">The table and column it reads, when it is a table's own column: joins follow foreign keys through it.</param>
    private sealed record Scoped(string Alias, string Name, Family Family, (Table Table, Column Column)? Origin = null)
    {
        /// <summary>What is written to read it, when it is a grouping key that isn't a column but an expression over one.</summary>
        public string? Written { get; init; }

        public Node Reference => Node.Expr(Family, Written ?? $"{Alias}.{Name}");
    }

    /// <summary>The columns a query reads, and those of the queries around it, which a correlated subquery may read too.</summary>
    private sealed record Scope(IReadOnlyList<Scoped> Columns, Scope? Outer);

    /// <summary>Where an expression is: what it may read and what it may hold.</summary>
    private sealed record Context(
        Scope Scope,
        Mode Mode,
        IReadOnlyList<Scoped> Keys,
        bool Aggregates,
        bool Windows,
        bool Subqueries,
        int QueryDepth);

    /// <summary>A query and its columns, in order.</summary>
    private sealed record Query(Node Node, IReadOnlyList<(string Name, Family Family)> Columns);

    /// <summary>A CTE the statement defines, readable as a table.</summary>
    private sealed record Cte(string Name, IReadOnlyList<(string Name, Family Family)> Columns);

    private sealed partial class Build(Random random, DatabaseSchema schema)
    {
        private readonly List<string> forms = [];
        private readonly List<Parameter> parameters = [];
        private readonly List<Cte> ctes = [];
        private int aliases;
        private int conditionals;

        // Whether the query a statement is made of ends with FOR JSON; now and then when null.
        private bool? returnsJson;

        public GeneratedProcedure Procedure(string name)
        {
            Parameterise(Next(3));

            // At most one form haruspex doesn't model, chosen up front so its share is what UnmodelledShare says.
            unmodelled = Roll() < UnmodelledShare ? Pick(UnmodelledForms) : null;

            var statements = new List<Node> { Statement() };
            if (Roll() < 0.2)
                statements.Add(Statement());
            if (unmodelled is { } left)
            {
                // A form whose place never came up goes on the last statement, so the share holds.
                statements[^1] = Node.Of(Role.Statement, null, statements[^1], Node.Optional(Unmodelled(left)));
            }

            // Before or after the rest, since the server finds a refusal wherever it stands.
            if (Roll() < CreationShare)
                statements.Insert(Roll() < 0.5 ? 0 : statements.Count, Creation());

            if (Roll() < FlowShare)
                statements = Flow(statements);

            var body = Node.List("", "\n", "", statements);
            if (Roll() < 0.5)
                body = InAnotherCase(body);
            return new GeneratedProcedure(name, parameters, body, [.. forms.Distinct().Order(StringComparer.Ordinal)]);
        }

        private void Parameterise(int count)
        {
            for (var i = 0; i < count; i++)
            {
                var (type, family) = Pick(ParameterTypes);
                parameters.Add(new Parameter($"@a{i + 1}", type, family));
            }
        }

        private string? unmodelled;

        // The share of procedures given control flow: a branch, an early RETURN or several result sets.
        private const double FlowShare = 0.2;

        /// <summary>
        /// The statements with control flow around them: an <c>IF</c> with or without <c>ELSE</c>, an <c>IF … RETURN</c> between
        /// two statements, or more statements, so more result sets. A condition reads only the parameters and the tables, so
        /// whether a branch runs differs between data sets and arguments, and a result set a branch skips moves the later ones up.
        /// </summary>
        private List<Node> Flow(List<Node> statements)
        {
            var roll = Roll();
            if (roll < 0.4)
            {
                var otherwise = Node.Empty;
                if (Roll() < 0.6)
                {
                    Use("flow:if-else");
                    otherwise = Node.Optional("\nELSE\nBEGIN\n", Statement(), "\nEND");
                }
                else
                {
                    Use("flow:if");
                }

                // A Statement, so the shrinker can put the branch in its place.
                statements[0] = Node.Of(Role.Statement, null, "IF ", Condition(), "\nBEGIN\n", statements[0], "\nEND", otherwise, ";");
                return statements;
            }

            if (roll < 0.7)
            {
                Use("flow:return");
                if (statements.Count == 1)
                    statements.Add(Statement());
                statements.Insert(1, Node.Optional("IF ", Condition(), " RETURN;"));
                return statements;
            }

            Use("flow:several");
            var more = 1 + Next(2);
            for (var i = 0; i < more; i++)
                statements.Add(Statement());
            return statements;
        }

        /// <summary>A condition for a branch, over the parameters and the tables.</summary>
        private Node Condition()
        {
            ctes.Clear();
            return Predicate(Root(), 0);
        }

        private static readonly (string Type, Family Family)[] ParameterTypes =
        [
            ("int", Family.Int), ("bigint", Family.Int), ("smallint", Family.Int), ("nvarchar(40)", Family.String),
            ("varchar(12)", Family.String), ("date", Family.Date), ("datetime2(3)", Family.DateTime2), ("decimal(9,4)", Family.Decimal),
            ("bit", Family.Bit), ("uniqueidentifier", Family.Guid), ("float", Family.Float), ("nvarchar(max)", Family.Json),
        ];

        // Forms haruspex leaves unknown (docs/coverage.md): a clause, a statement's ending or a function.
        private static readonly string[] UnmodelledForms =
            ["group-by-all", "for-xml-raw", "xmlnamespaces", "checksum-over", "sql-variant", "principal-id", "checksum-agg"];

        // ---- statements ---------------------------------------------------------------------------

        private Node Statement()
        {
            ctes.Clear();

            // A write with OUTPUT, now and then (Generator.Writes.cs).
            if (schema.Writable && Roll() < WriteShare)
                return Write();

            // A call (Generator.Calls.cs), whose own query is no place for a form haruspex doesn't model.
            if (schema.Callees.Count > 0 && Roll() < CallShare)
            {
                var kept = unmodelled;
                unmodelled = null;
                var call = Call();
                unmodelled = kept;
                return call;
            }

            return Read(null, json: null).Statement;
        }

        /// <summary>A statement that reads, with the CTEs it defines, and its columns.</summary>
        /// <param name="want">The families its columns have; any when null.</param>
        /// <param name="json">Whether it returns <c>FOR JSON</c>, which a set operation can't; now and then when null.</param>
        private (Node Statement, IReadOnlyList<(string Name, Family Family)> Columns) Read(IReadOnlyList<Family>? want, bool? json)
        {
            ctes.Clear();
            var defined = new List<Node>();
            if (Roll() < 0.25)
            {
                var count = 1 + Next(2);
                for (var i = 0; i < count; i++)
                {
                    if (Roll() < 0.2)
                    {
                        var self = new Cte($"q{ctes.Count + 1}", [("c1", Family.Int), ("c2", Family.String)]);
                        defined.Add(Recursive(self.Name));
                        ctes.Add(self);
                        continue;
                    }

                    var query = AnyQuery(Root(), null, queryDepth: 1, ordered: false);
                    var cte = new Cte($"q{ctes.Count + 1}", query.Columns);
                    defined.Add(Node.Of(Role.Fixed, null, $"{cte.Name} AS (", query.Node, ")"));
                    ctes.Add(cte);
                }
            }

            returnsJson = json;
            var body = AnyQuery(Root(), want, queryDepth: 0, ordered: true);
            returnsJson = null;

            // A CTE no later part reads is refused (422), so only those read are kept: the last first, since an earlier one may be
            // read only by a later one.
            var reads = body.Node.ToString();
            var kept = new List<Node>();
            for (var i = defined.Count - 1; i >= 0; i--)
            {
                if (!reads.Contains($"{ctes[i].Name} AS r", StringComparison.Ordinal))
                    continue;
                kept.Insert(0, defined[i]);
                reads += defined[i].ToString();
            }

            var with = Node.Empty;
            if (kept.Count > 0)
            {
                Use("cte");
                with = Node.List("WITH ", ",\n", "\n", kept);
            }

            if (unmodelled == "xmlnamespaces")
            {
                // WITH XMLNAMESPACES goes before the CTEs, as one WITH.
                Use("unmodelled:xmlnamespaces");
                unmodelled = null;
                with = with.IsEmpty
                    ? Node.Optional("WITH XMLNAMESPACES ('urn:qm' AS q)\n")
                    : Node.Of(Role.Optional, null, "WITH XMLNAMESPACES ('urn:qm' AS q), ", with with { Parts = with.Parts.SetItem(0, "") });
            }

            return (Node.Of(Role.Statement, null, with, body.Node, ";"), body.Columns);
        }

        private static Context Root() => new(new Scope([], null), Mode.Row, [], false, false, true, 0);

        /// <summary>The text that ends a statement with an unmodelled form placed late, or nothing.</summary>
        private Node Unmodelled(string form)
        {
            Use("unmodelled:" + form);
            unmodelled = null;
            var first = schema.Tables[0];
            var value = $"CASE WHEN s.{first.Columns[0].Name} IS NULL THEN 0 ELSE 1 END";
            return form switch
            {
                // FOR XML must end the statement, before its semicolon: the body list's last statement ends with ";", so this
                // reads as a second statement; it is written so instead.
                "for-xml-raw" or "group-by-all" or "xmlnamespaces" => Node.Text("\nSELECT 1 AS c1 FOR XML RAW;"),
                "checksum-over" => Node.Text($"\nSELECT CHECKSUM_AGG({value}) OVER () AS c1 FROM {first.Name} AS s;"),
                "sql-variant" => Node.Text($"\nSELECT CAST(SQL_VARIANT_PROPERTY({value}, 'Precision') AS int) AS c1 FROM {first.Name} AS s;"),
                "principal-id" => Node.Text($"\nSELECT DATABASE_PRINCIPAL_ID() AS c1 FROM {first.Name} AS s;"),
                "checksum-agg" => Node.Text($"\nSELECT CHECKSUM_AGG({value}) AS c1 FROM {first.Name} AS s;"),
                _ => throw new InvalidOperationException(form),
            };
        }

        // ---- queries ------------------------------------------------------------------------------

        /// <summary>A query, perhaps a set operation, whose columns have the families <paramref name="want"/> when it is given.</summary>
        private Query AnyQuery(Context outer, IReadOnlyList<Family>? want, int queryDepth, bool ordered)
        {
            // JSON can't be compared, so a query asked for a column of it is never one.
            if (queryDepth < MaxQueryDepth && want?.Contains(Family.Json) != true && Roll() < 0.15)
            {
                return SetOperation(outer, want, queryDepth, ordered);
            }

            return Select(outer, want, queryDepth, ordered, setOperand: false);
        }

        /// <param name="scalar">Whether the query must return at most one row, as a scalar subquery must (512).</param>
        /// <param name="forJson">Whether the query ends with FOR JSON, as a subquery that gives JSON must.</param>
        /// <param name="first">The source the FROM starts with; any when null.</param>
        private Query Select(Context outer, IReadOnlyList<Family>? want, int queryDepth, bool ordered, bool setOperand, bool scalar = false, bool forJson = false,
            (Node Node, IReadOnlyList<Scoped> Columns)? first = null)
        {
            // FROM: a source of one to MaxSources tables, or none.
            var outerScope = outer.Mode == Mode.Row && queryDepth > 0 ? outer.Scope : null;
            var from = Node.Empty;
            var scoped = new List<Scoped>();
            if (first is not null || Roll() < 0.93)
            {
                var budget = 1 + Next(MaxSources);
                var (source, columns) = Source(outerScope, queryDepth, ref budget, first);
                from = Node.Of(Role.Optional, null, "\nFROM ", source);
                scoped.AddRange(columns);
            }

            var scope = new Scope(scoped, outerScope);
            var row = new Context(scope, Mode.Row, [], false, false, queryDepth < MaxQueryDepth, queryDepth);

            // WHERE.
            var where = Node.Empty;
            var byChance = scoped.Where(c => c.Name == ByChance).ToList();
            if (byChance.Count > 0 && Roll() < 0.7)
                where = Node.Optional("\nWHERE ", Chanced(Pick(byChance)));
            else if (scoped.Count > 0 && Roll() < 0.5)
                where = Node.Optional("\nWHERE ", Roll() < (queryDepth == 0 ? 0.3 : 0.2) ? Lookup(row) : Predicate(row, 0));

            // GROUP BY, or one group of every row, or each row.
            // JSON is never a key: the json type can't be grouped (13636).
            var keyColumns = scoped.Where(c => c.Family != Family.Json).ToList();
            var mode = keyColumns.Count == 0 ? Mode.Row
                : scalar ? (Roll() < 0.5 ? Mode.Aggregate : Mode.Row)
                : Roll() switch { < 0.2 => Mode.Grouped, < 0.3 => Mode.Aggregate, _ => Mode.Row };
            var groupBy = Node.Empty;
            var having = Node.Empty;
            var keys = new List<Scoped>();
            var subtotals = false;
            if (mode == Mode.Grouped)
            {
                keys.AddRange(Distinct(Enumerable.Range(0, 1 + Next(3)).Select(_ => Key(Pick(keyColumns)))));
                var keyNodes = keys.Select(k => k.Reference);
                var all = unmodelled == "group-by-all" && Roll() < 0.5;
                if (all)
                {
                    Use("unmodelled:group-by-all");
                    unmodelled = null;
                }

                if (!all && keys.Count > 1 && Roll() < 0.5)
                {
                    subtotals = true;
                    if (Roll() < 0.5)
                    {
                        groupBy = Node.Optional(Mixed(keys));
                    }
                    else
                    {
                        var (kind, form) = Pick([("ROLLUP (", "group:rollup"), ("CUBE (", "group:cube"), ("GROUPING SETS (", "group:grouping-sets")]);
                        Use(form);
                        if (kind[0] == 'G' && Roll() < 0.6)
                            keyNodes = keyNodes.Append(Node.Text("()"));
                        groupBy = Node.Optional(Node.List("\nGROUP BY " + kind, ", ", ")", keyNodes));
                    }
                }
                else
                {
                    Use("group:by");
                    groupBy = Node.Optional(Node.List(all ? "\nGROUP BY ALL " : "\nGROUP BY ", ", ", "", keyNodes));
                }
            }
            else if (mode == Mode.Aggregate)
            {
                Use("group:aggregate");
            }

            var outside = subtotalled;
            subtotalled = subtotals;
            var items = new Context(scope, mode, keys, mode != Mode.Row, mode == Mode.Row && scoped.Count > 0 && queryDepth == 0 && !setOperand,
                queryDepth < MaxQueryDepth, queryDepth);
            if (mode != Mode.Row && Roll() < (subtotals ? 0.5 : 0.3))
            {
                Use("having");
                // Half the time, what a group's key is: it may be NULL for a subtotal and not for its rows.
                having = Node.Optional("\nHAVING ", subtotals && Roll() < 0.3 ? Node.Condition(Grouping(keys), Pick([" = 0", " = 1", " > 0"]))
                    : keys.Count > 0 && Roll() < (subtotals ? 0.8 : 0.5) ? Node.Condition(Pick(keys).Reference, Roll() < 0.8 ? " IS NOT NULL" : " IS NULL")
                    : Predicate(items with { Windows = false }, 0));
            }

            // The select list: the families asked for, or one to MaxItems of any.
            // Mostly a few columns, sometimes up to MaxItems: a shrunk case is quicker to reach from a small one.
            // FOR JSON: asked for, or now and then at the top, where the procedure's result set is then JSON. AUTO needs a table;
            // PATH may nest the first columns under a key by their names, which must come together (13601).
            var json = forJson || (queryDepth == 0 && !setOperand && !scalar && unmodelled != "for-xml-raw" && (returnsJson ?? (Roll() < 0.12)));
            // AUTO needs a table among the sources when it runs, not only OPENJSON (13600).
            var auto = json && scoped.Any(c => c.Origin is not null) && Roll() < 0.35;
            var dotted = json && !auto && Roll() < 0.3 ? 1 + Next(2) : 0;

            // Now and then a column of JSON, except in a set operation's operand, which compares its rows.
            var families = want ?? [.. Enumerable.Range(0, Roll() < 0.8 ? 1 + Next(3) : 1 + Next(MaxItems))
                .Select(_ => !setOperand && Roll() < 0.1 ? Family.Json : PickFamily(items))];
            // The columns a condition names, which are the ones it can say something of: a wrong thing said of one shows only when
            // the query returns it. A subtotal says something of each key: that it is NULL there.
            var named = from.Descendants().Concat(where.Descendants()).Concat(having.Descendants()).Where(n => n.Kids.IsEmpty).Select(n => n.ToString()).ToHashSet(StringComparer.Ordinal);
            var conditioned = (mode == Mode.Row ? scoped : keys).Where(c => named.Contains(c.Reference.ToString()) || (subtotals && having.IsEmpty)).ToList();
            if (want is null && conditioned.Count > 0)
                families = [.. families.Select(f => f != Family.Json && Roll() < 0.4 ? Pick(conditioned).Family : f).Select(f => setOperand && f == Family.Json ? PickFamily() : f)];
            var selected = new List<(string, Family)>();
            var itemNodes = new List<Node>();
            foreach (var (family, i) in families.Select((f, i) => (f, i)))
            {
                var name = i < dotted ? $"[o.c{i + 1}]" : $"c{i + 1}";
                var told = conditioned.Where(c => c.Family == family).ToList();
                neverNull = queryDepth == 0 && Roll() < 0.4;
                var item = subtotals && family == Family.Int && Roll() < 0.15 ? Grouping(keys)
                    : told.Count > 0 && Roll() < 0.5 ? Told(Pick(told), mode)
                    : neverNull && items.Windows && Roll() < 0.25 && Window(items, family) is { } window ? window
                    : Expression(items, family, 0);
                neverNull = false;
                itemNodes.Add(Node.Of(Role.Fixed, null, item, $" AS {name}"));
                selected.Add((name, family));
            }

            subtotalled = outside;

            var distinct = Roll() < 0.12 && !families.Contains(Family.Json) ? Node.Optional("DISTINCT ") : Node.Empty;
            if (!distinct.IsEmpty)
                Use("distinct");

            // TOP, or OFFSET and FETCH: only where an ORDER BY may follow, so not in a set operation's operand, whose order the
            // whole operation decides; and ordered by the select list's names, which DISTINCT requires.
            var top = Node.Empty;
            var order = Node.Empty;
            // A scalar subquery over rows has TOP (1), whatever its mode: one without an aggregate in its list returns every row.
            var limited = scalar ? scoped.Count > 0 : !setOperand && Roll() < 0.25;
            if (limited && (scalar || Roll() < 0.8))
            {
                var (text, form) = (scalar ? 0 : Next(5)) switch
                {
                    0 or 1 => ("TOP (1) ", "top:1"),
                    2 => ($"TOP ({Next(4).ToString(CultureInfo.InvariantCulture)}) ", "top:n"),
                    3 => ("TOP (50) PERCENT ", "top:percent"),
                    // A parameter may be NULL or negative, which TOP refuses (1014, 127): masked to 0 to 7, which no value can fail.
                    _ => (parameters.FirstOrDefault(p => p.Family == Family.Int) is { } p ? $"TOP (ISNULL({p.Name}, 2) & 7) " : "TOP (2) ", "top:variable"),
                };
                Use(form);
                order = Roll() < 0.7 ? OrderBy(selected, required: false) : Node.Empty;
                if (!scalar && !order.IsEmpty && Roll() < 0.3)
                {
                    // Every row that ties with the last: TOP (1) of them may be several. It needs its ORDER BY (1062).
                    Use("top:with-ties");
                    text += "WITH TIES ";
                    order = order with { Role = Role.Fixed };
                }

                top = Node.Optional(text);
            }
            else if (limited)
            {
                Use("offset-fetch");
                order = Node.Of(Role.Optional, null, OrderBy(selected, required: true),
                    $" OFFSET {Next(3).ToString(CultureInfo.InvariantCulture)} ROWS FETCH NEXT {(1 + Next(3)).ToString(CultureInfo.InvariantCulture)} ROWS ONLY");
            }
            else if (ordered && Roll() < 0.3)
            {
                order = OrderBy(selected, required: false);
            }

            var forXml = unmodelled == "for-xml-raw" && queryDepth == 0 && !setOperand ? Unmodelled("for-xml-raw") : Node.Empty;
            if (!forXml.IsEmpty)
                forXml = Node.Optional(" FOR XML RAW, BINARY BASE64"); // RAW refuses binary without BASE64 (6829).

            var forJsonNode = json ? ForJson(auto, dotted > 0, subquery: forJson) : Node.Empty;
            var list = Node.List("", ", ", "", itemNodes);
            return new Query(
                Node.Of(Role.Query, null, "SELECT ", distinct, top, list, from, where, groupBy, having, order, forXml, forJsonNode),
                selected);
        }

        /// <summary>A FOR JSON clause and its options; ROOT and WITHOUT_ARRAY_WRAPPER can't be used together (13620).</summary>
        private Node ForJson(bool auto, bool dotted, bool subquery)
        {
            Use(auto ? "json:for-json-auto" : "json:for-json-path");
            Use(subquery ? "json:for-json-subquery" : "json:for-json-result");
            if (dotted)
                Use("json:for-json-nested-names");
            var options = new List<Node>();
            var roll = Roll();
            if (roll < 0.25)
            {
                Use("json:root");
                options.Add(Node.Optional(", ROOT('r')"));
            }
            else if (roll < 0.5)
            {
                Use("json:without-array-wrapper");
                options.Add(Node.Optional(", WITHOUT_ARRAY_WRAPPER"));
            }

            if (Roll() < 0.4)
            {
                Use("json:include-null-values");
                options.Add(Node.Optional(", INCLUDE_NULL_VALUES"));
            }

            var clause = Node.Of(Role.Fixed, null, auto ? " FOR JSON AUTO" : " FOR JSON PATH", Node.List("", "", "", options));
            return subquery ? clause : Node.Optional(clause);
        }

        private Node OrderBy(IReadOnlyList<(string Name, Family Family)> all, bool required)
        {
            // JSON is never a key: the json type can't be sorted (13636).
            var columns = all.Where(c => c.Family != Family.Json).ToList();
            if (columns.Count == 0)
                return required ? Node.Text("\nORDER BY (SELECT NULL)") : Node.Empty;
            var count = 1 + Next(Math.Min(2, columns.Count));
            var keys = Distinct(Enumerable.Range(0, count).Select(_ => Pick(columns).Name))
                .Select(n => Node.Text(n + (Roll() < 0.3 ? " DESC" : "")));
            var list = Node.List("\nORDER BY ", ", ", "", keys);
            return required ? Node.Of(Role.Fixed, null, list) : Node.Optional(list);
        }

        // ---- sources ------------------------------------------------------------------------------

        /// <param name="first">The source to start from, a write's target, say; one of <see cref="Single"/>'s otherwise.</param>
        private (Node Node, IReadOnlyList<Scoped> Columns) Source(Scope? outer, int queryDepth, ref int budget, (Node Node, IReadOnlyList<Scoped> Columns)? first = null)
        {
            budget--;
            var (left, leftColumns) = first ?? (Roll() < 0.02 && Pivot() is { } turned ? turned : Single(queryDepth));
            while (budget > 0)
            {
                budget--;
                var roll = Roll();
                var jsonColumns = leftColumns.Where(c => c.Family == Family.Json).ToList();
                if (roll < 0.08 && jsonColumns.Count > 0)
                {
                    // OPENJSON over a column of the left side, row by row.
                    var kind = Roll() < 0.5 ? "CROSS APPLY" : "OUTER APPLY";
                    Use("apply:" + kind);
                    var (rowset, rowsetColumns) = OpenJson(Pick(jsonColumns).Reference);
                    left = Node.Of(Role.Source, null, left, $"\n{kind} ", rowset);
                    leftColumns = [.. leftColumns, .. rowsetColumns];
                    continue;
                }

                if (roll < 0.1)
                {
                    // A rowset function over the left side's columns, row by row.
                    var kind = Roll() < 0.5 ? "CROSS APPLY" : "OUTER APPLY";
                    var (rowset, rowsetColumns) = RowsetFunction(new Context(new Scope(leftColumns, outer), Mode.Row, [], false, false, false, queryDepth));
                    left = Node.Of(Role.Source, null, left, $"\n{kind} ", rowset);
                    leftColumns = [.. leftColumns, .. rowsetColumns];
                    continue;
                }

                if (roll < 0.15 && queryDepth < MaxQueryDepth)
                {
                    // APPLY: a query that reads the left side's columns, row by row.
                    var kind = Roll() < 0.5 ? "CROSS APPLY" : "OUTER APPLY";
                    Use("apply:" + kind);
                    var applied = new Context(new Scope(leftColumns, outer), Mode.Row, [], false, false, true, queryDepth + 1);
                    var query = Select(applied, null, queryDepth + 1, ordered: false, setOperand: false);
                    var alias = Alias("a");
                    left = Node.Of(Role.Source, null, left, $"\n{kind} (", query.Node, $") AS {alias}");
                    leftColumns = [.. leftColumns, .. query.Columns.Select(c => new Scoped(alias, c.Name, c.Family))];
                    continue;
                }

                if (roll is >= 0.25 and < 0.33)
                {
                    left = Nested(left, ref leftColumns, outer, queryDepth);
                    continue;
                }

                var (right, rightColumns) = Single(queryDepth);
                if (roll < 0.25)
                {
                    Use("join:cross");
                    left = Node.Of(Role.Source, null, left, "\nCROSS JOIN ", right);
                }
                else
                {
                    var join = Pick(["INNER JOIN", "INNER JOIN", "LEFT JOIN", "LEFT JOIN", "RIGHT JOIN", "FULL JOIN"]);
                    Use("join:" + join);
                    var both = new Scope([.. leftColumns, .. rightColumns], outer);
                    var on = On(leftColumns, rightColumns, new Context(both, Mode.Row, [], false, false, false, queryDepth));
                    left = Node.Of(Role.Source, null, left, $"\n{join} ", right, " ON ", on);
                }

                leftColumns = [.. leftColumns, .. rightColumns];
            }

            return (left, leftColumns);
        }

        /// <summary>A join's condition: along a foreign key when the two sides have one, else equal columns of a family, perhaps with more.</summary>
        private Node On(IReadOnlyList<Scoped> left, IReadOnlyList<Scoped> right, Context context)
        {
            var keyed = (from l in left
                         from r in right
                         where Follows(l, r) || Follows(r, l)
                         select (l, r)).ToList();
            var paired = (from l in left from r in right where l.Family == r.Family && l.Family != Family.Json select (l, r)).ToList();
            Node condition;
            if (keyed.Count > 0 && Roll() < 0.8)
            {
                var (l, r) = Pick(keyed);
                condition = Node.Condition(l.Reference, " = ", r.Reference);
            }
            else if (paired.Count > 0)
            {
                var (l, r) = Pick(paired);
                condition = Node.Condition(l.Reference, " = ", r.Reference);
            }
            else
            {
                condition = Predicate(context, 1);
            }

            return Roll() < 0.2 ? Node.Condition(condition, " AND ", Predicate(context, 1)) : condition;
        }

        private static bool Follows(Scoped child, Scoped parent) =>
            child.Origin is { } c && parent.Origin is { } p
            && c.Table.ForeignKeys.Any(k => k.Column == c.Column.Name && k.Parent == p.Table.Name && k.Key == p.Column.Name);

        /// <summary>One table, derived table, CTE or VALUES list.</summary>
        private (Node Node, IReadOnlyList<Scoped> Columns) Single(int queryDepth)
        {
            var roll = Roll();
            if (roll < 0.1 && queryDepth < MaxQueryDepth)
            {
                Use("derived");
                var query = AnyQuery(new Context(new Scope([], null), Mode.Row, [], false, false, true, queryDepth + 1), null, queryDepth + 1, ordered: false);
                var alias = Alias("d");
                return (Node.Of(Role.Source, null, "(", query.Node, $") AS {alias}"), [.. query.Columns.Select(c => new Scoped(alias, c.Name, c.Family))]);
            }

            if (roll < 0.2 && ctes.Count > 0)
            {
                Use("cte:read");
                var cte = Pick(ctes);
                var alias = Alias("r");
                return (Node.Of(Role.Source, null, $"{cte.Name} AS {alias}"), [.. cte.Columns.Select(c => new Scoped(alias, c.Name, c.Family))]);
            }

            if (roll < 0.25)
            {
                Use("values");
                var families = Enumerable.Range(0, 1 + Next(3)).Select(_ => PickFamily()).ToList();
                var rows = Enumerable.Range(0, 1 + Next(3))
                    .Select(_ => Node.List("(", ", ", ")", families.Select(f => Roll() < 0.15 ? Null(f) : Literal(f))));
                var alias = Alias("v");
                var names = families.Select((_, i) => $"c{i + 1}").ToList();
                return (Node.Of(Role.Source, null, Node.List("(VALUES ", ", ", $") AS {alias} ({string.Join(", ", names)})", rows)),
                    [.. families.Select((f, i) => new Scoped(alias, names[i], f))]);
            }

            if (roll < 0.29)
            {
                var given = parameters.Where(p => p.Family == Family.Json).ToList();
                return OpenJson(given.Count > 0 && Roll() < 0.5 ? Node.Expr(Family.Json, Pick(given).Name) : Literal(Family.Json));
            }

            if (roll is >= 0.32 and < 0.35 && Chance() is { } chance)
                return chance;

            if (roll < 0.32 && Pivot() is { } turned)
            {
                // Beside a join a PIVOT turns the joined rows, not the table before it (4104), so there it has a query of its own.
                var alias = Alias("d");
                return (Node.Of(Role.Source, null, "(SELECT * FROM ", turned.Node, $") AS {alias}"), [.. turned.Columns.Select(c => c with { Alias = alias })]);
            }

            var table = Pick(schema.Tables);
            var tableAlias = Alias("t");
            return (Node.Of(Role.Source, null, $"{table.Name} AS {tableAlias}"),
                [.. table.Columns.Select(c => new Scoped(tableAlias, c.Name, c.Family, (table, c)))]);
        }

        /// <summary>OPENJSON over <paramref name="json"/>: its key, value and type, or the columns a WITH declares.</summary>
        private (Node Node, IReadOnlyList<Scoped> Columns) OpenJson(Node json)
        {
            var alias = Alias("j");
            var path = Roll() < 0.3 ? Node.Optional(", ", Node.Text(Pick(["'$.arr'", "'$.o'", "'$[0]'", "'lax $.s'"]))) : Node.Empty;
            if (Roll() < 0.5)
            {
                Use("json:openjson");
                return (Node.Of(Role.Source, null, "OPENJSON(", json, path, $") AS {alias}"),
                    // key has a binary collation, which a comparison with the database's columns can't resolve (468).
                    [new(alias, "[key] COLLATE DATABASE_DEFAULT", Family.String), new(alias, "value", Family.String), new(alias, "type", Family.Int)]);
            }

            // The keys the data's JSON holds; a string longer than its column is cut short, and a value that isn't a number is
            // an error the batch counts.
            Use("json:openjson-with");
            return (Node.Of(Role.Source, null, "OPENJSON(", json, path,
                    $") WITH (n float '$.n', s nvarchar(20) '$.s', a int '$.a', o nvarchar(max) '$.o' AS JSON) AS {alias}"),
                [new(alias, "n", Family.Float), new(alias, "s", Family.String), new(alias, "a", Family.Int), new(alias, "o", Family.Json)]);
        }

        // The paths the JSON functions read: keys the data and the literals hold, and some they don't.
        private static readonly string[] JsonPaths = ["'$'", "'$.a'", "'$.s'", "'$.n'", "'$.o'", "'$.o.b'", "'$.arr'", "'$.arr[1]'", "'$[0]'", "'$.c1'", "'$.o.c1'", "'$.r'"];

        private string Alias(string prefix) => prefix + (++aliases).ToString(CultureInfo.InvariantCulture);

        // ---- predicates ---------------------------------------------------------------------------

        /// <summary>
        /// Rows looked up by a key of one of the tables, each of its columns equal to a value or NULL: what a claim of at most one
        /// row rests on. A filtered index's key comes with its filter and without it, where it proves nothing.
        /// </summary>
        private Node Lookup(Context context)
        {
            var found = (from t in context.Scope.Columns.Where(c => c.Origin is not null).GroupBy(c => c.Alias, StringComparer.Ordinal)
                         from key in t.First().Origin!.Value.Table.Keys
                         select (Columns: key.Columns.Select(k => t.Single(c => c.Name == k)).ToList(), Filter: t.SingleOrDefault(c => c.Name == key.Filter))).ToList();
            if (found.Count == 0)
                return Predicate(context, 0);
            Use("where:key");
            var (columns, filter) = Pick(found);
            var bare = new Context(new Scope([], context.Scope.Outer), Mode.Row, [], false, false, false, context.QueryDepth);
            var parts = columns.Select(c => Roll() < 0.12 ? Node.Condition(c.Reference, " IS NULL") : Node.Condition(c.Reference, " = ", Sought(c))).ToList();

            // A value some row has, most often: a lookup that finds nothing says nothing of how many it may find.
            Node Sought(Scoped column) => Roll() switch
            {
                < 0.2 when column.Origin is { } o && column.Family.IsOrderedForAggregates() => Node.Expr(column.Family, $"(SELECT {Pick(["MIN", "MAX"])}(k.{o.Column.Name}) FROM {o.Table.Name} AS k)"),
                < 0.8 when column.Family is Family.Int or Family.String or Family.Date => Node.Expr(column.Family, Pick(Literals.Sought(column.Family))),
                _ => Leaf(bare, column.Family),
            };

            if (filter is not null && Roll() < 0.5)
                parts.Add(Node.Condition(filter.Reference, " IS NOT NULL"));
            return parts.Aggregate((one, other) => Node.Condition(one, " AND ", other));
        }

        private Node Predicate(Context context, int depth)
        {
            var outside = neverNull;
            neverNull = false;
            var condition = Condition(context, depth);
            neverNull = outside;
            return condition;
        }

        private Node Condition(Context context, int depth)
        {
            var roll = Roll();
            if (depth < MaxDepth - 1 && roll < 0.15)
            {
                var op = Roll() < 0.6 ? " AND " : " OR ";
                return Node.Condition("(", Predicate(context, depth + 1), op, Predicate(context, depth + 1), ")");
            }

            if (depth < MaxDepth - 1 && roll < 0.2)
                return Node.Condition("NOT (", Predicate(context, depth + 1), ")");

            if (context.Subqueries && roll < 0.24)
            {
                Use("exists");
                var query = Select(Inner(context), null, context.QueryDepth + 1, ordered: false, setOperand: false);
                return Node.Condition(Roll() < 0.7 ? "EXISTS (" : "NOT EXISTS (", query.Node, ")");
            }

            var family = PickFamily(context);
            if (context.Subqueries && roll < 0.27)
            {
                Use("in-subquery");
                var query = Select(Inner(context), [family], context.QueryDepth + 1, ordered: false, setOperand: false);
                return Node.Condition(Expression(context, family, depth + 1), Roll() < 0.7 ? " IN (" : " NOT IN (", query.Node, ")");
            }

            if (roll < 0.45)
                return Node.Condition(Expression(context, family, depth + 1), Roll() < 0.5 ? " IS NULL" : " IS NOT NULL");

            if (roll < 0.52 && family != Family.Bit)
            {
                return Node.Condition(Expression(context, family, depth + 1), Roll() < 0.8 ? " BETWEEN " : " NOT BETWEEN ",
                    Expression(context, family, depth + 1), " AND ", Expression(context, family, depth + 1));
            }

            if (roll < 0.6)
            {
                var list = Node.List(Roll() < 0.8 ? " IN (" : " NOT IN (", ", ", ")",
                    Enumerable.Range(0, 1 + Next(3)).Select(_ => Literal(family)));
                return Node.Condition(Expression(context, family, depth + 1), list);
            }

            if (roll < 0.66)
            {
                var pattern = Pick(["N'%'", "N'a%'", "N'%e%'", "'_'", "N''", "N'[A-Z]%'", "N'% '"]);
                return Node.Condition(Expression(context, Family.String, depth + 1), $" LIKE {pattern}");
            }

            if (roll < 0.7)
            {
                Use("distinct-from");
                return Node.Condition(Expression(context, family, depth + 1), Roll() < 0.5 ? " IS DISTINCT FROM " : " IS NOT DISTINCT FROM ", Expression(context, family, depth + 1));
            }

            if (roll < 0.72)
            {
                Use("regexp-like");
                return Node.Condition("REGEXP_LIKE(", Expression(context, Family.String, depth + 1), ", N'^[a-n]')");
            }

            var comparison = Pick([" = ", " <> ", " < ", " <= ", " > ", " >= "]);
            if (context.Subqueries && roll < 0.75)
            {
                Use("quantified");
                var query = Select(Inner(context), [family], context.QueryDepth + 1, ordered: false, setOperand: false);
                return Node.Condition(Expression(context, family, depth + 1), comparison + Pick(["ANY (", "ALL ("]), query.Node, ")");
            }

            var other = family;
            if (family.ComparedWith() is { Count: > 0 } others && Roll() < 0.3)
            {
                Use("compare:two-families");
                other = Pick(others);
            }

            return Node.Condition(Expression(context, family, depth + 1), comparison, Expression(context, other, depth + 1));
        }

        /// <summary>The context of a subquery in <paramref name="context"/>: correlated to it only where it reads rows.</summary>
        private static Context Inner(Context context) =>
            new(context.Mode == Mode.Row ? context.Scope : new Scope([], null), Mode.Row, [], false, false, true, context.QueryDepth + 1);

        // ---- expressions --------------------------------------------------------------------------

        private Node Expression(Context context, Family family, int depth)
        {
            // Where aggregates may stand, first: a leaf there is a key or a constant, and says little about the group.
            if (context.Aggregates && Roll() < 0.5 && Aggregate(context, family) is { } aggregate)
                return aggregate;
            if (context.Windows && depth < MaxDepth && Roll() < 0.12 && Window(context, family) is { } window)
                return window;

            var leafOnly = depth >= MaxDepth;
            var roll = leafOnly ? Roll() * 0.5 : Roll();

            if (roll < 0.6)
                return Leaf(context, family);

            if (roll < 0.66 && context.Subqueries)
            {
                Use("scalar-subquery");
                var inner = Inner(context);
                var query = Select(inner, [family], context.QueryDepth + 1, ordered: false, setOperand: false, scalar: true);
                return Node.Expr(family, "(", query.Node, ")");
            }

            if (roll < 0.85 && conditionals >= MaxConditionals)
                return Leaf(context, family);

            if (roll < 0.72)
            {
                using var _ = Nest();
                Use("case");
                var whens = Enumerable.Range(0, 1 + Next(2))
                    .Select(_ => Node.Of(Role.Fixed, null, " WHEN ", Predicate(context, depth + 1), " THEN ", Expression(context, family, depth + 1)));
                var otherwise = Roll() < 0.7 ? Node.Optional(" ELSE ", Expression(context, family, depth + 1)) : Node.Empty;
                return Node.Expr(family, "CASE", Node.List("", "", "", whens), otherwise, " END");
            }

            if (roll < 0.75)
            {
                using var _ = Nest();
                Use("iif");
                return Node.Expr(family, "IIF(", Predicate(context, depth + 1), ", ", Expression(context, family, depth + 1), ", ", Expression(context, family, depth + 1), ")");
            }

            if (roll < 0.8)
            {
                using var _ = Nest();
                Use("coalesce");
                var arguments = Enumerable.Range(0, 2 + Next(2)).Select(_ => Expression(context, family, depth + 1));
                return Node.Expr(family, Node.List("COALESCE(", ", ", ")", arguments));
            }

            // ISNULL converts to its first argument's type, and the json type converts to text only explicitly (257).
            if (roll < 0.83 && family != Family.Json)
            {
                Use("isnull");
                return Node.Expr(family, "ISNULL(", Expression(context, family, depth + 1), ", ", Expression(context, family, depth + 1), ")");
            }

            if (roll < 0.85 && family != Family.Json)
            {
                using var _ = Nest();
                Use("nullif");
                return Node.Expr(family, "NULLIF(", Expression(context, family, depth + 1), ", ", Expression(context, family, depth + 1), ")");
            }

            return Function(context, family, depth) ?? Leaf(context, family);
        }

        /// <summary>A column, parameter, literal or NULL of the family.</summary>
        private Node Leaf(Context context, Family family)
        {
            if (neverNull)
            {
                var sure = (context.Mode == Mode.Row ? context.Scope.Columns : context.Keys).Where(c => c.Family == family && c.Origin is { Column.Nullable: false }).ToList();
                return sure.Count > 0 && Roll() < 0.7 ? Pick(sure).Reference : Literal(family);
            }

            var readable = context.Mode == Mode.Row ? context.Scope.Columns : context.Keys;
            var own = readable.Where(c => c.Family == family).ToList();
            var outer = context.Mode == Mode.Row
                ? (context.Scope.Outer?.Columns ?? []).Where(c => c.Family == family).ToList()
                : [];
            var roll = Roll();
            if (own.Count > 0 && roll < 0.65)
                return Pick(own).Reference;
            if (outer.Count > 0 && roll < 0.75)
            {
                Use("correlated");
                return Pick(outer).Reference;
            }

            if (parameters.Where(p => p.Family == family).ToList() is { Count: > 0 } given && roll < 0.82)
                return Node.Expr(family, Pick(given).Name);
            if (roll < 0.86)
                return Null(family);
            return Literal(family);
        }

        private static Node Null(Family family) => Node.Expr(family, $"CAST(NULL AS {family.NullType()})");

        private Node Literal(Family family) => Node.Expr(family, Pick(Literals.For(family)));

        /// <summary>A column a condition says something of: read bare, or in a group perhaps through an aggregate that gives its family.</summary>
        private Node Told(Scoped column, Mode mode)
        {
            if (mode == Mode.Row || Roll() < 0.5)
                return column.Reference;
            Use("aggregate");
            // One of these reads a value of any group, not of the row's own; the server runs none of them with subtotals (8710).
            return !subtotalled && column.Family is Family.Int or Family.Money or Family.Float && Roll() < 0.6
                ? Node.Expr(column.Family, "APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY ", column.Reference, ")")
                : column.Family.IsOrderedForAggregates() ? Node.Expr(column.Family, Pick(["MIN(", "MAX("]), column.Reference, ")") : column.Reference;
        }

        private Node? Aggregate(Context context, Family family)
        {
            // An aggregate's argument reads the rows, not the groups, and holds no aggregate, window or subquery (130).
            var rows = new Context(new Scope(context.Scope.Columns, null), Mode.Row, [], false, false, false, context.QueryDepth);
            Node Argument(Family f) => Expression(rows, f, MaxDepth - 1);
            var distinct = Roll() < 0.15 ? "DISTINCT " : "";
            Use("aggregate");
            if (unmodelled == "checksum-agg" && family == Family.Int)
            {
                Use("unmodelled:checksum-agg");
                unmodelled = null;
                return Node.Expr(family, "CHECKSUM_AGG(CAST(", Argument(Family.Bit), " AS int))");
            }

            if (family == Family.Json)
            {
                var value = Pick(Families.All);
                return Roll() < 0.5
                    ? Use("json:arrayagg", Node.Expr(family, "JSON_ARRAYAGG(", Argument(value), ")"))
                    : Use("json:objectagg", Node.Expr(family, "JSON_OBJECTAGG(CONCAT(N'k', ", Argument(Family.Int), ") : ", Argument(value), ")"));
            }

            return family switch
            {
                Family.Int => Next(7) switch
                {
                    6 => Node.Expr(family, "PRODUCT(", Argument(family), " % 3)"),
                    0 => Node.Expr(family, "COUNT(*)"),
                    1 => Node.Expr(family, $"COUNT({distinct}", Argument(PickFamily()), ")"),
                    2 => Node.Expr(family, "COUNT_BIG(*)"),
                    3 => Node.Expr(family, $"SUM({distinct}", Argument(family), ")"),
                    4 => Node.Expr(family, "AVG(", Argument(family), ")"),
                    _ => Node.Expr(family, Roll() < 0.5 ? "MIN(" : "MAX(", Argument(family), ")"),
                },
                Family.Decimal or Family.Money => Next(3) switch
                {
                    0 => Node.Expr(family, $"SUM({distinct}", Argument(family), ")"),
                    1 => Node.Expr(family, "AVG(", Argument(family), ")"),
                    _ => Node.Expr(family, Roll() < 0.5 ? "MIN(" : "MAX(", Argument(family), ")"),
                },
                Family.Float => Next(5) switch
                {
                    4 when !subtotalled && rows.Scope.Columns.Where(c => c.Family == family).ToList() is { Count: > 0 } keys =>
                        // It orders by a column for the reason a window does (5309).
                        Node.Expr(family, Pick(["APPROX_PERCENTILE_CONT", "APPROX_PERCENTILE_DISC"]) + "(0.5) WITHIN GROUP (ORDER BY ", Pick(keys).Reference, ")"),
                    0 => Node.Expr(family, "SUM(", Argument(family), ")"),
                    1 => Node.Expr(family, "AVG(", Argument(family), ")"),
                    2 => Node.Expr(family, Pick(["STDEV(", "VAR(", "STDEVP(", "VARP(", "PRODUCT("]), Argument(Pick([Family.Int, Family.Decimal, Family.Float])), ")"),
                    _ => Node.Expr(family, Roll() < 0.5 ? "MIN(" : "MAX(", Argument(family), ")"),
                },
                Family.String when !subtotalled && Roll() < 0.3 => Use("string-agg", Node.Expr(family, "STRING_AGG(", Argument(family), ", ', ')")),
                Family.Bit => null,
                Family.Date or Family.Time when Roll() < 0.2 => Node.Expr(family, "MAX(", Argument(family), ")"),
                _ => Node.Expr(family, Roll() < 0.5 ? "MIN(" : "MAX(", Argument(family), ")"),
            };
        }

        private Node? Window(Context context, Family family)
        {
            // A window function's arguments and keys read the row, and hold no other window function, aggregate or subquery.
            var rows = context with { Aggregates = false, Windows = false, Subqueries = false };
            // A window's keys are columns: SQL Server refuses a constant there (5309), which an expression could fold to.
            var keyed = context.Scope.Columns.Where(c => c.Family != Family.Json).ToList();
            if (keyed.Count == 0)
                return null;
            // A string or binary key is cut to 450 characters or bytes: a max type may not order a RANGE frame (8728), which an ORDER BY with no frame is.
            Node Key() => Pick(keyed) is var c && c.Family is Family.String or Family.Binary
                ? Node.Expr(c.Family, "CAST(", c.Reference, c.Family == Family.String ? " AS nvarchar(450))" : " AS varbinary(450))")
                : c.Reference;
            Node Over(bool ordered) => Node.Of(Role.Fixed, null, " OVER (",
                Roll() < 0.5 ? Node.Optional("PARTITION BY ", Key(), ordered ? " " : "") : Node.Empty,
                ordered ? Node.Of(Role.Fixed, null, "ORDER BY ", Key()) : Node.Empty, ")");
            Use("window");
            if (unmodelled == "checksum-over" && family == Family.Int)
            {
                Use("unmodelled:checksum-over");
                unmodelled = null;
                return Node.Expr(family, "CHECKSUM_AGG(CAST(", Expression(rows, Family.Bit, MaxDepth - 1), " AS int))", Over(false));
            }

            if (Roll() < 0.5)
            {
                return OtherWindow(rows, family,
                    frame => Node.Of(Role.Fixed, null, " OVER (", Roll() < 0.4 ? Node.Optional("PARTITION BY ", Key(), " ") : Node.Empty, "ORDER BY ", Key(), Node.Optional(frame), ")"),
                    () => Over(false));
            }

            return Next(5) switch
            {
                0 when family == Family.Int => Node.Expr(family, Pick(["ROW_NUMBER()", "RANK()", "DENSE_RANK()", "NTILE(3)"]), Over(true)),
                1 => Node.Expr(family, Roll() < 0.5 ? "LAG(" : "LEAD(", Expression(rows, family, MaxDepth - 1), ")", Over(true)),
                2 => Node.Expr(family, "FIRST_VALUE(", Expression(rows, family, MaxDepth - 1), ")", Over(true)),
                3 when family == Family.Int => Node.Expr(family, "COUNT(*)", Over(false)),
                _ when family.IsNumeric() => Node.Expr(family, "SUM(", Expression(rows, family, MaxDepth - 1), ")", Over(false)),
                _ when family.IsOrderedForAggregates() => Node.Expr(family, Roll() < 0.5 ? "MIN(" : "MAX(", Expression(rows, family, MaxDepth - 1), ")", Over(false)),
                _ => null,
            };
        }

        /// <summary>A function or operator giving the family, perhaps from another family by a route no value can make fail.</summary>
        private Node? Function(Context context, Family family, int depth)
        {
            Node E(Family f) => Expression(context, f, depth + 1);
            Node AnyDate() => E(Pick([Family.Date, Family.DateTime2, Family.DateTimeOffset]));
            string Small() => Next(-30, 31).ToString(CultureInfo.InvariantCulture);
            Use("function");
            if (unmodelled == "sql-variant" && family == Family.Int)
            {
                Use("unmodelled:sql-variant");
                unmodelled = null;
                return Node.Expr(family, "CAST(SQL_VARIANT_PROPERTY(", E(Family.Int), ", 'Precision') AS int)");
            }

            if (unmodelled == "principal-id" && family == Family.Int)
            {
                Use("unmodelled:principal-id");
                unmodelled = null;
                return Node.Expr(family, "DATABASE_PRINCIPAL_ID()");
            }

            if (Roll() < 0.5 && Call(context, family, depth) is { } call)
                return call;

            return family switch
            {
                Family.Int => Next(13) switch
                {
                    0 => Node.Expr(family, "(", E(family), " + ", E(family), ")"),
                    1 => Node.Expr(family, "(", E(family), " - ", E(family), ")"),
                    2 => Node.Expr(family, "(", E(family), " * ", E(family), ")"),
                    3 => Node.Expr(family, "(", E(family), " % NULLIF(", E(family), ", 0))"),
                    4 => Node.Expr(family, "LEN(", E(Family.String), ")"),
                    5 => Node.Expr(family, "DATALENGTH(", E(PickFamily()), ")"),
                    6 => Node.Expr(family, "CHARINDEX(", E(Family.String), ", ", E(Family.String), ")"),
                    7 => Node.Expr(family, Pick(["ABS(", "SIGN("]), E(family), ")"),
                    8 => Node.Expr(family, Pick(["YEAR(", "MONTH(", "DAY("]), AnyDate(), ")"),
                    9 => DateDiff(),
                    10 => Node.Expr(family, "CAST(", E(Family.Bit), " AS int)"),
                    11 => Use("json:functions", Roll() < 0.5
                        ? Node.Expr(family, "ISJSON(", E(Family.Json), ")")
                        : Node.Expr(family, "JSON_PATH_EXISTS(", E(Family.Json), $", {Pick(JsonPaths)})")),
                    _ => Node.Expr(family, "CAST(", E(family), " AS bigint)"),
                },
                Family.Decimal => Next(7) switch
                {
                    0 => Node.Expr(family, "(", E(family), Pick([" + ", " - ", " * "]), E(family), ")"),
                    1 => Node.Expr(family, "(", E(family), " / NULLIF(", E(family), ", 0))"),
                    2 => Node.Expr(family, "ROUND(", E(family), ", 2)"),
                    3 => Node.Expr(family, Pick(["ABS(", "FLOOR(", "CEILING("]), E(family), ")"),
                    4 => Node.Expr(family, "CAST(", E(Family.Int), " AS decimal(19, 0))"),
                    5 => Node.Expr(family, "CAST(", E(Family.Money), " AS decimal(19, 4))"),
                    _ => Node.Expr(family, "(", E(family), " + ", E(Family.Int), ")"),
                },
                Family.Float => Next(5) switch
                {
                    0 => Node.Expr(family, "(", E(family), Pick([" + ", " - ", " * "]), E(family), ")"),
                    1 => Node.Expr(family, "ABS(", E(family), ")"),
                    2 => Node.Expr(family, "SQRT(ABS(", E(family), "))"),
                    _ => Node.Expr(family, "CAST(", E(Pick([Family.Int, Family.Decimal, Family.Money])), " AS float)"),
                },
                Family.Money => Next(3) switch
                {
                    0 => Node.Expr(family, "(", E(family), Pick([" + ", " - "]), E(family), ")"),
                    1 => Node.Expr(family, "ABS(", E(family), ")"),
                    _ => Node.Expr(family, "CAST(", E(Family.Int), " AS money)"),
                },
                Family.Bit when conditionals < MaxConditionals => Node.Expr(family, "CAST(IIF(", Predicate(context, depth + 1), ", 1, 0) AS bit)"),
                Family.String => Next(10) switch
                {
                    0 => Node.Expr(family, "(", E(family), " + ", E(family), ")"),
                    1 => Node.Expr(family, Node.List("CONCAT(", ", ", ")", Enumerable.Range(0, 2 + Next(2)).Select(_ => E(PickFamily())))),
                    2 => Node.Expr(family, Pick(["UPPER(", "LOWER(", "LTRIM(", "RTRIM(", "TRIM(", "REVERSE("]), E(family), ")"),
                    3 => Node.Expr(family, Pick(["LEFT(", "RIGHT("]), E(family), $", {Next(0, 50).ToString(CultureInfo.InvariantCulture)})"),
                    4 => Node.Expr(family, "SUBSTRING(", E(family), $", {Next(1, 6).ToString(CultureInfo.InvariantCulture)}, {Next(0, 12).ToString(CultureInfo.InvariantCulture)})"),
                    5 => Node.Expr(family, "REPLACE(", E(family), ", N'a', N'bb')"),
                    6 => Node.Expr(family, "QUOTENAME(", E(family), ")"),
                    7 => Use("json:functions", Node.Expr(family, "JSON_VALUE(", E(Family.Json), $", {Pick(JsonPaths)})")),
                    _ => Node.Expr(family, "CAST(", E(Pick(Families.All.Where(f => f != Family.String).ToList())), " AS nvarchar(4000))"),
                },
                Family.Date => Next(4) switch
                {
                    0 => Node.Expr(family, "CAST(", E(Pick([Family.DateTime2, Family.DateTimeOffset])), " AS date)"),
                    1 => Node.Expr(family, $"DATEADD(day, {Small()}, ", E(family), ")"),
                    _ => Node.Expr(family, "EOMONTH(", E(family), ")"),
                },
                Family.DateTime2 => Next(3) switch
                {
                    0 => Node.Expr(family, "CAST(", E(Family.Date), " AS datetime2(3))"),
                    1 => Node.Expr(family, "CAST(", E(Family.DateTimeOffset), " AS datetime2(2))"),
                    _ => Node.Expr(family, $"DATEADD(minute, {Small()}, ", E(family), ")"),
                },
                Family.DateTimeOffset => Next(3) switch
                {
                    0 => Node.Expr(family, "TODATETIMEOFFSET(", E(Family.DateTime2), ", '+05:30')"),
                    1 => Node.Expr(family, "SWITCHOFFSET(", E(family), ", '-08:00')"),
                    _ => Node.Expr(family, $"DATEADD(hour, {Small()}, ", E(family), ")"),
                },
                Family.Time => Next(3) switch
                {
                    0 => Node.Expr(family, "CAST(", E(Family.DateTime2), " AS time(0))"),
                    1 => Node.Expr(family, "CAST(", E(Family.DateTimeOffset), " AS time(2))"),
                    _ => Node.Expr(family, $"DATEADD(second, {Small()}, ", E(family), ")"),
                },
                Family.Json => Json(),
                Family.Binary => Next(2) switch
                {
                    0 => Node.Expr(family, "CAST(", E(Family.String), " AS varbinary(40))"),
                    _ => Node.Expr(family, "HASHBYTES('SHA2_256', ", E(Family.String), ")"),
                },
                _ => null,
            };

            Node Json()
            {
                switch (Next(5))
                {
                    case 0 when context.Subqueries:
                        var query = Select(Inner(context), null, context.QueryDepth + 1, ordered: false, setOperand: false, forJson: true);
                        return Node.Expr(Family.Json, "(", query.Node, ")");
                    case 1:
                    {
                        Use("json:object");
                        var count = Next(4);
                        var pairs = Enumerable.Range(0, count).Select(k => Node.Of(Role.Fixed, null, $"'c{(k + 1).ToString(CultureInfo.InvariantCulture)}': ", E(Pick(Families.All))));
                        return Node.Expr(Family.Json, Node.List("JSON_OBJECT(", ", ", ConstructorOptions(count) + ")", pairs));
                    }

                    case 2:
                    {
                        Use("json:array");
                        var count = Next(4);
                        var values = Enumerable.Range(0, count).Select(_ => E(Pick(Families.All)));
                        return Node.Expr(Family.Json, Node.List("JSON_ARRAY(", ", ", ConstructorOptions(count) + ")", values));
                    }

                    case 3:
                        Use("json:query");
                        return Node.Expr(Family.Json, "JSON_QUERY(", E(Family.Json), Roll() < 0.5 ? ")" : $", {Pick(JsonPaths)})");
                    default:
                        if (conditionals >= MaxConditionals)
                            return Node.Expr(Family.Json, "JSON_QUERY(", E(Family.Json), ")");

                        // JSON in one branch and text in the other: whether the result nests as JSON depends on the branch taken.
                        using (Nest())
                        {
                            Use("json:case-json-or-text");
                            return Node.Expr(Family.Json, "CASE WHEN ", Predicate(context, depth + 1), " THEN ", E(Family.Json), " ELSE ", E(Family.String), " END");
                        }
                }
            }

            // An empty constructor takes no options (156); the rest keep or drop NULLs, and some return the json type.
            string ConstructorOptions(int count) => count == 0 ? "" : (Roll() switch { < 0.3 => " NULL ON NULL", < 0.6 => " ABSENT ON NULL", _ => "" })
                + (Roll() < 0.5 ? " RETURNING json" : "");

            Node DateDiff()
            {
                var f = Pick([Family.Date, Family.DateTime2, Family.DateTimeOffset]);
                return Node.Expr(Family.Int, "DATEDIFF(day, ", E(f), ", ", E(f), ")");
            }
        }

        // ---- choices ------------------------------------------------------------------------------

        // Weighted towards the families the schema has most of, and that most of what haruspex models reads.
        private static readonly Family[] Weighted =
        [
            Family.Int, Family.Int, Family.Int, Family.String, Family.String, Family.String, Family.Decimal, Family.Float,
            Family.Money, Family.Bit, Family.Date, Family.DateTime2, Family.DateTimeOffset, Family.Time, Family.Guid, Family.Binary,
        ];

        private Family PickFamily() => Pick(Weighted);

        /// <summary>A family the query has a column of, mostly: one of another family can only be a literal, a parameter or NULL.</summary>
        private Family PickFamily(Context context)
        {
            var readable = (context.Mode == Mode.Grouped ? context.Keys : context.Scope.Columns).Where(c => c.Family != Family.Json).ToList();
            return readable.Count > 0 && Roll() < 0.7 ? Pick(readable).Family : PickFamily();
        }

        // Whether the column being written reads only values that are never NULL, so that the one thing that may make it NULL is
        // what is done to them: a reason lost beside another reason shows in no value.
        private bool neverNull;

        private T Pick<T>(IReadOnlyList<T> items) => items[Next(items.Count)];

#pragma warning disable CA5394 // Seeded on purpose, so a batch can be made again from its seed; nothing here is a secret.
        private double Roll() => random.NextDouble();

        private int Next(int count) => random.Next(count);

        private int Next(int least, int beyond) => random.Next(least, beyond);
#pragma warning restore CA5394

        private static IEnumerable<T> Distinct<T>(IEnumerable<T> items) => items.Distinct();

        private void Use(string form) => forms.Add(form);

        /// <summary>Counts a CASE-like expression open until the result is disposed (<see cref="MaxConditionals"/>).</summary>
        private Nesting Nest()
        {
            conditionals++;
            return new Nesting(this);
        }

        private readonly struct Nesting(Build build) : IDisposable
        {
            public void Dispose() => build.conditionals--;
        }

        private Node Use(string form, Node node)
        {
            forms.Add(form);
            return node;
        }
    }
}
