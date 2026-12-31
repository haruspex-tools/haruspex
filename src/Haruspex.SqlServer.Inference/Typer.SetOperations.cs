using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Inference.Typing;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// Set operations (UNION, UNION ALL, INTERSECT, EXCEPT and parenthesised queries) and OPENJSON. README.md in this
// folder ("Set operations", "OPENJSON") gives the rules and the observations they rest on (SetJoinObservationTests in the
// differential tests). CROSS JOIN and FULL OUTER JOIN are binding's (Binder.cs), refinement's and cardinality's.
internal sealed partial class Typer
{
    /// <summary>
    /// The row any query expression gives: a query specification's, or a set operation's over the queries it combines. Each
    /// query is read on its own, with its own filters, so what its WHERE proves holds of its own columns only.
    /// </summary>
    /// <param name="bound">The query, bound.</param>
    /// <param name="outer">The scope it is read inside: the enclosing query's, or a statement's.</param>
    private Row Query(BoundQuery bound, ReadScope outer)
    {
        if (bound is BoundSpecification specification)
            return Query(specification, outer);

        // A chain of set operations, which the parser gives left to right; parentheses group a query of their own.
        var members = new List<BoundQuery>();
        var operators = new List<BinaryQueryExpression>();
        Flatten(bound, members, operators);
        var rows = members.Select(m => members.Count > 1 && OwnDocument(m) is { } document ? document : m is BoundParenthesis p ? Parenthesised(p, outer) : Query(m, outer)).ToList();
        if (operators.Any(o => o.All))
            rows = [.. rows.Select(r => r with { Columns = [.. r.Columns.Select(c => c with { Value = Listed(c.Value) })] })];
        return Limited(rows.Count == 1 ? rows[0] : Combine(rows, operators, At(bound.Syntax), CombinedAtOnce(members, operators)), OffsetOf(bound.Syntax));
    }

    /// <summary>
    /// Whether the server combines the columns of a chain's queries in one step, as <see cref="Combine(List{Row}, List{BinaryQueryExpression}, SourceLocation, bool)"/> does: every operator is the same,
    /// none after an <c>EXCEPT</c>, and no query is a set operation in parentheses. The server combines a run of one operation at once, through its
    /// parentheses, and takes a different one as a step of its own (<see cref="QueryChain"/>).
    /// </summary>
    private static bool CombinedAtOnce(List<BoundQuery> members, List<BinaryQueryExpression> operators)
    {
        static bool Combines(BoundQuery query) => query is BoundSetOperation || (query is BoundParenthesis p && Combines(p.Inner));
        return !members.Any(Combines)
            && operators.Select(o => (o.BinaryQueryExpressionType, o.All)).Distinct().Count() < 2
            && (operators.Count < 2 || operators[0].BinaryQueryExpressionType != BinaryQueryExpressionType.Except);
    }

    /// <summary>
    /// The row of a query of a set operation that has a FOR clause for itself: created only beside an INTERSECT (<see cref="SetOperationFor"/>), where it
    /// compares the text of a document with the other query's values. Not modelled, so its columns are unknown. Null for any other query.
    /// </summary>
    private Row? OwnDocument(BoundQuery member) => SetOperationFor.OfOne(member.Syntax) is { } clause
        ? new Row([], Unsupported(IrUnknownReason.UnsupportedQuery, $"{(clause is XmlForClause ? "FOR XML" : "FOR JSON")} on a query of an INTERSECT is that query's alone, not the whole's, which is not modelled.", At(clause)))
        : null;

    /// <summary>A statement's own query, bound with the names in force at <paramref name="at"/>, outside any other query.</summary>
    internal Row Outermost(QueryExpression query, ReadScope at) => Query(binder.Bind(query, null, at.Names), at);

    /// <summary>A subquery of the query whose scope is <paramref name="scope"/>, which it reads beyond its own sources.</summary>
    private Row Nested(QueryExpression query, ReadScope scope) => Query(binder.Bind(query, scope.Bound, scope.Names), scope);

    /// <summary>
    /// The FOR clause of a query expression. A set operation's ORDER BY, OFFSET and FOR belong to the whole of it, but the
    /// parser puts them on its last query when it is a subquery or a derived table, and on the set operation itself only when
    /// it is a statement's; so they are looked for in both places. A query in parentheses keeps its own. SQL Server refuses
    /// FOR there on a set operation anywhere but a statement (1086, <see cref="SetOperationFor"/>), so in a subquery this only stops the
    /// last query being read as a plain one; but after an INTERSECT it creates the module, and FOR is the last query's alone.
    /// </summary>
    internal static ForClause? ForOf(QueryExpression query) => ForClauses.OfWhole(query);

    /// <summary>The OFFSET clause of a query expression; see <see cref="ForOf"/>.</summary>
    /// <remarks>
    /// Read on the last query too, where it also bounds that query alone. That only claims less: a FETCH of at most one row
    /// bounds the whole as well, and OFFSET alone only makes a query of one row at most one.
    /// </remarks>
    private static OffsetClause? OffsetOf(QueryExpression query) => query.OffsetClause ?? (query is BinaryQueryExpression ? Last(query)?.OffsetClause : null);

    private static QuerySpecification? Last(QueryExpression query) => query switch
    {
        BinaryQueryExpression binary => Last(binary.SecondQueryExpression),
        QuerySpecification specification => specification,
        _ => null,
    };

    /// <summary>A parenthesised query: its query's row, under its own OFFSET … FETCH when it has one.</summary>
    private Row Parenthesised(BoundParenthesis parenthesis, ReadScope outer) =>
        Limited(Query(parenthesis.Inner, outer), parenthesis.Parenthesis.OffsetClause);

    private static Row Limited(Row row, OffsetClause? offset) => offset is null ? row : row with { Rows = Cardinality.Limited(row.Rows, offset), AsPlain = row.AsPlain is { } plain ? Limited(plain, offset) : null, AsStatement = row.AsStatement is { } own ? Limited(own, offset) : null };

    /// <summary>
    /// A set operation's row from its queries' rows (<paramref name="rows"/>) and the operators
    /// between them, in the order written.
    /// <list type="bullet">
    /// <item>Names are the first query's; each column's type is the one of highest precedence over every query's at once, an
    /// integer literal with its own digits, as COALESCE's (observed:
    /// A_chain_of_set_operations_is_typed_over_all_its_queries_at_once_so_an_integer_literal_keeps_its_digits), but what it counts after a step
    /// of another operation is <see cref="DigitsOf(IReadOnlyList{RowColumn}, SetNode, bool)"/>'s; a NULL literal
    /// adds nothing but its null.</item>
    /// <item>INTERSECT binds tighter than UNION and EXCEPT, which apply left to right (observed:
    /// Intersect_binds_tighter_than_union_and_except_whatever_the_parser_shows); the parser gives the chain left to right, so
    /// it is regrouped here.</item>
    /// <item>Which queries' values come out, and what can be null: UNION and UNION ALL every query's, null if any is;
    /// INTERSECT the left side's, never null when either side is never null, since NULLs compare equal there and a null left
    /// value needs a null on the right, unless the server may compute the left value again after comparing it (observed:
    /// An_intersects_value_can_be_null_where_a_marked_clr_function_computes_the_left_one); EXCEPT the left side's, null as it is (observed:
    /// Intersect_and_except_treat_nulls_as_equal_so_intersect_with_a_non_null_side_has_no_null,
    /// Intersect_and_except_return_the_left_sides_values_and_compare_under_the_collation).</item>
    /// <item>Rows: UNION of anything may be many; INTERSECT at most the fewer side's, EXCEPT at most the left side's. No key
    /// survives (<see cref="Row.Sources"/> is null).</item>
    /// <item>Its set of values, unless a string may have been cut in a step this doesn't follow (<paramref name="atOnce"/> false). A varchar of
    /// over 4000 characters is cut to 4000 beside a national string when nothing combined with them is of max, so then a set
    /// holding a string of 4000 characters or more is not claimed (observed: <c>long_union_step</c> and the forms after it in
    /// LiteralValueSetObservationTests).</item>
    /// </list>
    /// </summary>
    /// <param name="atOnce">Whether the server combines them in one step (<see cref="CombinedAtOnce"/>).</param>
    private Row Combine(List<Row> rows, List<BinaryQueryExpression> operators, SourceLocation at, bool atOnce)
    {
        // Regroup: INTERSECT first, then UNION and EXCEPT left to right. Each node says which queries' values come out of it.
        var nodes = Enumerable.Range(0, rows.Count).Select(i => new SetNode([i], null, null, false, rows[i].Rows) { GivesNoRow = rows[i].GivesNoRow, CommittedRows = rows[i].CommittedRows }).ToList();
        var pending = operators.Select(o => new SetKind(o.BinaryQueryExpressionType, o.All)).ToList();
        for (var i = 0; i < pending.Count;)
        {
            if (pending[i].Type == BinaryQueryExpressionType.Intersect)
            {
                nodes[i] = Join(nodes[i], nodes[i + 1], pending[i]);
                nodes.RemoveAt(i + 1);
                pending.RemoveAt(i);
            }
            else
            {
                i++;
            }
        }

        var node = nodes[0];
        for (var i = 0; i < pending.Count; i++)
            node = Join(node, nodes[i + 1], pending[i]);

        // A query that never returns a row leaves the other's to count, which the warning HAR2111 does by those read committed.
        bool? several = rows.Any(r => r.GivesNoRow) && (node.GivesNoRow || node.CommittedRows != IrCardinality.Many) ? false : null;
        if (rows.FirstOrDefault(r => r.Unlisted is not null) is { } unlisted)
            return new Row([], unlisted.Unlisted) { FirstReadsNoTable = ReadsNoTable(rows[0]), Named = rows[0] is { Columns: { Count: > 0 } first } ? first : rows[0].Named, MayRepeatName = rows[0].MayRepeatName, GivesNoRow = node.GivesNoRow, Several = several };
        var count = rows[0].Columns.Count;
        if (rows.Any(r => r.Columns.Count != count))
        {
            // SQL Server refuses it (205), so the procedure is never created; nothing to describe.
            var refused = Value.Unknown(Unsupported(IrUnknownReason.Refused, "The queries of this set operation list different numbers of columns, which SQL Server refuses.", at));
            return new Row([.. rows[0].Columns.Select(c => c with { Value = refused, Origin = null, Description = null, Bare = null })], null) { FirstReadsNoTable = ReadsNoTable(rows[0]) };
        }

        var columns = new List<RowColumn>();
        for (var c = 0; c < count; c++)
        {
            var first = rows[0].Columns[c];
            var each = rows.Select(r => r.Columns[c]).ToList();
            var value = SetColumn(each, node, first.At, atOnce);
            if (!atOnce && HoldsAsLongAs(value, BuiltInType.NVarChar.MostLength))
                value = SetReplaced(value, null);
            columns.Add(new RowColumn(first.Name, value, first.At)
            {
                // Every query's columns, since a value of the set may come from any of them.
                From = [.. rows.SelectMany(r => r.Columns[c].From).Distinct()],

                // So it describes a value of the set only where every query's column gives the same description.
                Description = rows.Select(r => r.Columns[c].Description).Aggregate(CommonDescriptions.Same),
                Widths = rows.Select(r => r.Columns[c].Widths).Aggregate((all, one) => all.Meet(one)),

                IsUntyped = rows.All(r => r.Columns[c].IsUntyped),
                IsNullLiteral = rows.All(r => r.Columns[c].IsNullLiteral),
                Content = rows.Any(r => r.Columns[c].Content == SentContent.Any) ? SentContent.Any : rows.Max(r => r.Columns[c].Content),
                MayBeConstantNull = MayBeConstantNull(node, [.. rows.Select(r => r.Columns[c])]),

                // A set operation takes its first query's names, so whether it has one, and what makes it have none, too.
                Unnamed = first.Unnamed,
                NameNotKnown = first.NameNotKnown,
                InRun = node.Kind is { } kind ? new RunOperands(kind, [.. DigitsOf(each, node, least: true).Run], [.. DigitsOf(each, node, least: false).Run]) : null,
            });
        }

        return new Row([.. columns], null, node.Rows) { LookedUp = rows.Max(r => r.LookedUp), LookedUpInTest = rows.Max(r => r.LookedUpInTest), FirstReadsNoTable = ReadsNoTable(rows[0]), GivesNoRow = node.GivesNoRow, Several = several };
    }

    /// <summary>
    /// One step of a set operation: which queries' values come out (<paramref name="Out"/>), and the tree it was built from,
    /// for nulls.
    /// </summary>
    private sealed record SetNode(EquatableArray<int> Out, SetNode? Left, SetNode? Right, bool Intersect, IrCardinality Rows)
    {
        /// <summary>The operation; null for a query.</summary>
        public SetKind? Kind { get; init; }

        /// <summary>Whether it never returns a row (<see cref="Row.GivesNoRow"/>).</summary>
        public bool GivesNoRow { get; init; }

        /// <summary>How many rows it returns were every one read committed (<see cref="Row.CommittedRows"/>), a side that never returns one left out.</summary>
        public IrCardinality CommittedRows { get; init; } = IrCardinality.Many;

        /// <summary>The right side of an <c>EXCEPT</c>, none of whose values come out.</summary>
        public SetNode? Removed { get; init; }

        /// <summary>
        /// What the server combines in this step: its two sides, and in the place of one that is the same operation, that one's, unless it is an
        /// <c>EXCEPT</c> (<see cref="QueryChain"/>).
        /// </summary>
        public List<SetNode> Run()
        {
            // One list for the whole run: an iterator for each step would pass every query through all those above it.
            var parts = new List<SetNode>();
            Add(this);
            return parts;

            void Add(SetNode step)
            {
                foreach (var side in new[] { step.Left, step.Right ?? step.Removed }.OfType<SetNode>())
                {
                    if (side.Kind == Kind && Kind?.Type != BinaryQueryExpressionType.Except)
                        Add(side);
                    else
                        parts.Add(side);
                }
            }
        }
    }

    /// <summary>A UNION ALL of <paramref name="count"/> queries of one row each: every one's values come out, and it is many.</summary>
    private static SetNode UnionAll(int count) =>
        Enumerable.Range(1, count - 1).Aggregate(
            new SetNode([0], null, null, false, IrCardinality.One),
            (left, i) => Join(left, new SetNode([i], null, null, false, IrCardinality.One), new SetKind(BinaryQueryExpressionType.Union, All: true)));

    private static SetNode Join(SetNode left, SetNode right, SetKind kind) => kind.Type switch
    {
        BinaryQueryExpressionType.Intersect => new SetNode(left.Out, left, right, true, left.Rows != IrCardinality.Many || right.Rows != IrCardinality.Many ? IrCardinality.AtMostOne : IrCardinality.Many)
        {
            Kind = kind,
            GivesNoRow = left.GivesNoRow || right.GivesNoRow,
            CommittedRows = left.CommittedRows != IrCardinality.Many || right.CommittedRows != IrCardinality.Many ? IrCardinality.AtMostOne : IrCardinality.Many,
        },
        BinaryQueryExpressionType.Except => new SetNode(left.Out, left, null, false, left.Rows != IrCardinality.Many ? IrCardinality.AtMostOne : IrCardinality.Many) { Kind = kind, Removed = right, GivesNoRow = left.GivesNoRow, CommittedRows = left.CommittedRows },
        _ => new SetNode([.. left.Out, .. right.Out], left, right, false, IrCardinality.Many)
        {
            Kind = kind,
            GivesNoRow = left.GivesNoRow && right.GivesNoRow,
            CommittedRows = left.GivesNoRow ? right.CommittedRows : right.GivesNoRow ? left.CommittedRows : IrCardinality.Many,
        },
    };

    /// <summary>What the last step of a set operation combines for one of its columns, and which queries make that depend on folding.</summary>
    /// <param name="Fewest">Its operands, each int counting the fewest digits it may.</param>
    /// <param name="Most">The same, each counting the most.</param>
    /// <param name="Uncertain">Whether each query's column that isn't the NULL literal may count either.</param>
    private sealed record StepOperands(EquatableArray<Operand> Fewest, EquatableArray<Operand> Most, EquatableArray<bool> Uncertain);

    /// <summary>
    /// The operands of a set operation's last step for one column, and the column it gives, step by step: in one step an int counts its own digits, and a
    /// step is an operand of the next. After it, an int column of a <c>UNION</c> or a <c>UNION ALL</c> counts its type's, and one of an <c>INTERSECT</c> or an
    /// <c>EXCEPT</c> the first query's, whatever the others count (observed:
    /// <c>An_intersect_and_an_except_count_the_digits_of_their_first_query_and_a_union_its_types</c>).
    /// </summary>
    /// <param name="columns">That column of every query.</param>
    /// <param name="node">The set operation.</param>
    /// <param name="least">Whether to count the fewest digits a value may have, rather than the most.</param>
    private (List<Operand> Run, Operand? Result) DigitsOf(IReadOnlyList<RowColumn> columns, SetNode node, bool least)
    {
        if (node.Kind is not { } kind)
        {
            var own = CountedOf(columns[node.Out[0]], least);
            return (own is null ? [] : [own], own);
        }

        var parts = new List<Operand>();
        Operand? first = null;
        var atFirst = true;
        foreach (var part in node.Run())
        {
            var given = DigitsOf(columns, part, least).Result;
            if (atFirst)
                first = given;
            atFirst = false;

            // A query in parentheses that is the same operation is of this run too, with every operand of its own.
            if (part.Kind is null && InRunOf(columns[part.Out[0]], kind) is { } inner)
                parts.AddRange(least ? inner.Fewest : inner.Most);
            else if (given is not null)
                parts.Add(given);
        }

        // What isn't an integer counts its type's digits after the step, whatever its queries counted in it.
        if (TypeChain.Combined(parts) is not { } all)
            return (parts, first);
        if (!all.Type.IsInteger)
            return (parts, all);
        return (parts, new Operand(all.Type, kind.Type == BinaryQueryExpressionType.Union ? null : OfFirst(first, all.Type)));

        // A NULL literal counts 1 as an int, as the NULL cast to one does; a query of another type is converted, and counts the column's.
        static int? OfFirst(Operand? first, ScalarType type) =>
            first is null ? (type.Type == BuiltInType.Int ? 1 : null) : first.Type == type ? first.Digits : null;
    }

    /// <summary>What a query's column counts as it stands; null for the NULL literal, and for a value of no type.</summary>
    private Operand? CountedOf(RowColumn column, bool least) =>
        column.IsNullLiteral ? null : OperandOf(column.Value, column.Expression ?? new NullLiteral(), least, query: true);

    /// <summary>
    /// The operands the type of a set operation's column is of: its last step's where every query's is an exact number, whose digits and order the steps
    /// decide; null where another type takes part, which every query's own type gives.
    /// </summary>
    private StepOperands? StepOf(List<RowColumn> columns, SetNode node)
    {
        if (!columns.All(c => c.IsNullLiteral || TypeOf(c.Value) is { IsInteger: true } or { IsDecimal: true } or { IsMoney: true } or { IsBit: true }))
            return null;
        var around = Around(node);
        var uncertain = columns.Select((c, i) => (Column: c, Run: InRunOf(c, around.GetValueOrDefault(i)))).Where(c => !c.Column.IsNullLiteral)
            .Select(c => c.Run is { } run ? run.Fewest != run.Most : CountedOf(c.Column, least: true) != CountedOf(c.Column, least: false));
        return new StepOperands([.. DigitsOf(columns, node, least: true).Run], [.. DigitsOf(columns, node, least: false).Run], [.. uncertain]);
    }

    /// <summary>
    /// The operands of a query in parentheses where it is of one run with the operation around it (<see cref="RowColumn.InRun"/>); null where it isn't.
    /// </summary>
    private static RunOperands? InRunOf(RowColumn column, SetKind? around) =>
        around is { Type: not BinaryQueryExpressionType.Except } && column.InRun is { } run && run.Kind == around ? run : null;

    /// <summary>The operation each query of <paramref name="node"/> stands in directly, by the query's number.</summary>
    private static Dictionary<int, SetKind?> Around(SetNode node)
    {
        var around = new Dictionary<int, SetKind?>();
        Add(node);
        return around;

        void Add(SetNode step)
        {
            foreach (var part in step.Run())
            {
                if (part.Kind is not null)
                    Add(part);
                else
                    around.TryAdd(part.Out[0], step.Kind);
            }
        }
    }

    /// <summary>The digits a set operation's int column counts, from its fewest to its most; its type's where it isn't an int's.</summary>
    private IntDigits DigitsOf(List<RowColumn> columns, SetNode node) =>
        IntDigits.Between(DigitsOf(columns, node, least: true).Result?.Digits ?? 10, DigitsOf(columns, node, least: false).Result?.Digits ?? 10);

    /// <summary>Why a column of a set operation's node may be null, given each query's own reasons.</summary>
    /// <param name="node">The node.</param>
    /// <param name="columns">That column of every query.</param>
    /// <param name="because">Why each query's value may be null, once converted to the column's type.</param>
    private static EquatableArray<IrNullReason> SetNulls(SetNode node, IReadOnlyList<RowColumn> columns, IReadOnlyList<EquatableArray<IrNullReason>> because)
    {
        if (node.Left is null)
            return because[node.Out[0]];

        // A run of UNIONs gives every query's reasons, joined at once: one at a time would take the square of their number.
        if (node is { Right: not null, Intersect: false })
            return NullReasons.JoinAll(node.Run().Select(part => SetNulls(part, columns, because)));

        var left = SetNulls(node.Left, columns, because);
        if (node.Right is null)
            return left;
        var right = SetNulls(node.Right, columns, because);

        // A right side never null is a filter of the left's NULLs, which proves nothing of a value that may be computed again. INTERSECT
        // binds tightest, so the left's value is one query's.
        // Where the right side may be null too, the server may still take the column for never null: an ISNULL of a value computed again is never null
        // to it (observed: A_not_null_column_of_the_same_type_lets_through_a_null_the_server_computed_again).
        var again = columns[node.Left.Out[0]].Value.ComputedAgain;
        return right.Count > 0 && again is null ? left : Proved(left, again);
    }

    /// <summary>
    /// Whether a set operation's column may be a constant NULL: an INTERSECT or an EXCEPT gives its left query's column, and a UNION's
    /// is a column of its own, never one. An INTERSECT's may be one where its right
    /// query's is never null too: one of COUNT(*) leaves the left's a constant, though one of a literal doesn't (observed: <c>A_constant_null_and_a_path_not_taken_fail_no_call_and_any_other_null_does</c>).
    /// </summary>
    private static bool MayBeConstantNull(SetNode node, IReadOnlyList<RowColumn> columns) =>
        node.Left is null ? columns[node.Out[0]].MayBeConstantNull : (node.Intersect || node.Right is null) && MayBeConstantNull(node.Left, columns);

    /// <summary>Whether an operator of the node is UNION or UNION ALL, whose conversion to the column's type the server takes for never NULL (<see cref="Value.ListConverted"/>).</summary>
    private static bool HasUnion(SetNode node) =>
        node.Left is not null && ((node.Right is not null && !node.Intersect) || HasUnion(node.Left) || (node.Right is not null && HasUnion(node.Right)));

    /// <summary>Whether an INTERSECT is among the node's operators.</summary>
    private static bool HasIntersect(SetNode node) =>
        node.Intersect || (node.Left is { } left && HasIntersect(left)) || (node.Right is { } right && HasIntersect(right));

    /// <summary>Whether every operator of the node is UNION or UNION ALL.</summary>
    private static bool OnlyUnions(SetNode node) =>
        node.Left is null || (node.Right is not null && !node.Intersect && OnlyUnions(node.Left) && OnlyUnions(node.Right));

    /// <summary>
    /// One column of a set operation, from that column of every query (see <see cref="Combine(List{Row}, List{BinaryQueryExpression}, SourceLocation, bool)"/>),
    /// or of a VALUES list, from that column of every row, as a UNION ALL of its rows (<see cref="UnionAll"/>).
    /// </summary>
    /// <param name="columns">That column of every query, or row.</param>
    /// <param name="node">Which queries' values come out.</param>
    /// <param name="at">Where the set operation is.</param>
    /// <param name="atOnce">Whether the server combines them in one step (<see cref="CombinedAtOnce"/>).</param>
    /// <param name="column">How a reason it gives names the column.</param>
    /// <remarks>
    /// A column one query masks is masked in every row, whichever query gave it: <c>SELECT rating … UNION ALL SELECT 42</c> gives
    /// <c>0</c> for the 42 too (observed: <c>A_set_operation_s_column_is_masked_when_one_query_s_is</c>). One that a query whose values
    /// come out may compute again (<see cref="ComputedAgain"/>) may be computed again after its conversion to the column's type too (observed:
    /// <c>A_filter_proves_nothing_of_a_marked_clr_functions_value_a_set_operation_or_a_values_list_converts</c>).
    /// </remarks>
    private Value SetColumn(List<RowColumn> columns, SetNode node, SourceLocation at, bool atOnce = true, string column = "This set operation's column")
    {
        var value = SetColumnUnmasked(columns, node, at, atOnce, column).MarkedAsEach([.. columns.Where(c => !c.IsNullLiteral).Select(c => c.Value)]);
        if (value.ComputedAgain is null && node.Out.Select(i => columns[i].Value.ComputedAgain).FirstOrDefault(c => c is not null) is { } again)
            value = value with { ComputedAgain = again, Digits = value.Digits, Pieces = value.Pieces };
        var converted = NullReasons.JoinAll(node.Out.Select(i => columns[i].Value.ListConverted).Prepend(value.ListConverted));
        if (converted != value.ListConverted)
            value = value with { ListConverted = converted, Digits = value.Digits, Pieces = value.Pieces };

        // After the mark, which an INTERSECT takes from its left side alone, whatever is known of its right.
        if (value.ComputedAgain is not null || (HasIntersect(node) && node.Out.Any(i => IsReadTwice(columns[i].Value))))
            value = WithNoSet(value);
        return columns.Select(c => c.Value.MaskedBy).FirstOrDefault(by => by is not null) is { } masked ? value.Masked(masked, at) : value;
    }

    /// <summary>
    /// Whether combining these columns in steps may cut one: a <c>varchar</c> of over 4000 characters, not max, and a national string
    /// not of max, which a step may combine before it meets one of max. JSON built here may be such a string (<see cref="Value.IsLongJson"/>).
    /// </summary>
    private static bool MayBeCutInAStep(List<RowColumn> columns)
    {
        var types = columns.Select(c => StringOf(c.Value)).ToList();
        return types.Any(t => t is { IsNational: false, IsMax: false } && t.Length > BuiltInType.NVarChar.MostLength)
            && (columns.Any(c => c.Value is { IsLiveJson: true, IsLongJson: false }) || types.Any(t => t is { IsNational: true, IsMax: false }));
    }

    /// <summary>One column of a set operation, as <see cref="SetColumn"/> gives it before any mask.</summary>
    private Value SetColumnUnmasked(List<RowColumn> columns, SetNode node, SourceLocation at, bool atOnce, string column)
    {
        var given = columns.Where(c => !c.IsNullLiteral).ToList();
        if (given.Count == 0)
            return columns[0].Value.WithNullableBecause(SetNulls(node, columns, [.. columns.Select(c => c.Value.NullableBecause)]));
        if (given.Select(c => c.Value.AsOperand()).FirstOrDefault(v => v.Shape is UnknownShape) is { } unknown)
            return unknown;

        // Over JSON a set operation's column has one form for every row. A UNION's is text when one query's JSON is never folded
        // to a constant, and JSON when every query's is json_query of a constant (observed:
        // A_union_over_json_built_from_rows_is_text_in_every_row); INTERSECT and EXCEPT keep the first query's form. Text holding
        // JSON stays text. Either way it is JSON text of what the queries hold, joined (JsonContent).
        var live = given.Any(c => c.Value.IsLiveJson);
        if (live && !OnlyUnions(node))
            return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, "Over JSON, INTERSECT and EXCEPT come out in the form of the first query's value (observed), which is not modelled.", at));
        // But where one query's is of the type json, so is the column, which is then JSON in every row (observed:
        // One_json_value_makes_a_case_a_coalesce_and_a_union_all_json_and_datalength_of_it_an_int).
        var ofJson = live ? Together(given.Select(c => OfTypeJson(c.Value))) : false;
        if (ofJson is true && HeldAsTypeJson([.. given.Select(c => (c.Expression ?? new NullLiteral(), HeldInJson(c.Value, ofJson)))], column, at) is { } held)
        {
            var nulls = SetNulls(node, columns, [.. columns.Select(c => c.IsNullLiteral ? [new IrNullReason(IrNullRule.NullLiteral, c.At.ToString())] : c.Value.NullableBecause)]);
            return new Value(held, nulls, IsLiveJson: true) { IsLongJson = true, IsTypeJson = true };
        }

        if (ofJson is not false)
        {
            return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, "One query's JSON is, or may be, of the type json, which makes the whole column "
                + "json and nest as JSON, and another's is not known to be of a type that converts to it, or its JSON to be of that type.", at));
        }

        if (live && !given.Any(c => c.JsonNeverFolded))
        {
            return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, "A UNION over JSON is JSON in every row when every query's JSON is "
                + "json_query of a constant, and text in every row when one query's is built from a table's rows (observed); here neither is certain.", at));
        }

        var output = node.Out.Select(i => columns[i]).Where(c => !c.IsNullLiteral).ToList();
        if (given.Any(c => IsJson(c.Value)))
        {
            var parts = output.Select(c => (c.Expression ?? new NullLiteral(), c.Value)).ToList();
            var (json, content) = JsonContent(parts);
            if (json && CombinedText([.. given.Select(c => (c.Expression ?? new NullLiteral(), c.Value))], at) is { } whole
                && !MayChange(parts, whole.Type, OneCollation(given.Select(c => (c.Expression, c.HasPlainCollation, c.Origin is not null)))) && (atOnce || !MayBeCutInAStep(given)))
            {
                var because = SetNulls(node, columns, [.. columns.Select(c => c.IsNullLiteral ? [new IrNullReason(IrNullRule.NullLiteral, c.At.ToString())] : c.Value.NullableBecause)]);
                return new Value(JsonText(content, whole, at), because);
            }

            if (live)
                return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, "A UNION of JSON and a value that may not be JSON is not modelled.", at));
        }

        // Each query's value is converted to the column's type, which may overflow or round it to fewer places, NULL under the
        // caller's options; that is one more reason that query's value may be null, before INTERSECT and EXCEPT decide whose
        // nulls come out.
        var combined = Chained([.. given.Select(c => (c.Value, c.Expression ?? new NullLiteral(), c.At))], query: true, StepOf(columns, node));
        if (combined.Type is not { } type)
            return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"{column}: {combined.Why}", at));
        var next = 0;
        var reasons = SetNulls(node, columns, [.. columns.Select(c => c.IsNullLiteral
            ? [new IrNullReason(IrNullRule.NullLiteral, c.At.ToString())]
            : NullReasons.Join(c.Value.NullableBecause, combined.Converted[next++]))]);
        next = 0;
        var made = columns.Select(c => c.IsNullLiteral ? NullReasons.None : combined.Converted[next++]).ToList();
        var comesOut = node.Out.ToHashSet();
        var converted = HasUnion(node) ? NullReasons.JoinAll(made.Where((_, i) => comesOut.Contains(i))) : NullReasons.None;

        // When every query whose values come out is of the column's type already, nothing is converted, and the facets they
        // all have hold. Otherwise those of a query whose every value converts unchanged (Conversions.Preserves: an int into a
        // bigint or a decimal holding it, a varchar into a longer one) still hold, and a query whose values may change (rounded,
        // made approximate, padded, cut short) brings only the column type's: so a range or a length widens to cover every
        // query, and is never narrower than the type's.
        Value value;
        if (output.Count > 0 && output.All(c => c.Value.Shape is ScalarShape { BuiltIn: var own } && own == type))
        {
            value = Value.JoinAll([.. output.Select(c => c.Value)], at, "this set operation's column") with { NullableBecause = reasons };
            if (value.Shape is UnknownShape)
                value = Typed(type, reasons, at);

            // The column's type is the one the server computes and describes (datetime2(7)), whatever its queries' columns
            // were declared as (datetime2, which reads the same type).
            else if (value.Shape is ScalarShape joined)
                value = value with { Shape = joined with { Type = joined.Type with { Sql = type.Text } } };
        }
        else
        {
            // A query's column of another type or length is padded as it is converted to a fixed-length one.
            value = Typed(type, reasons, at);
            if (output.Count > 0 && Padded(value, type, at).Shape is ScalarShape typed)
            {
                // What the queries' facts leave open is any value of the type, short ones included.
                var atMost = (value.Shape as ScalarShape)?.Type.Facets;
                var each = output.Select(c => c.Value.Shape is ScalarShape { Type: var own, BuiltIn: { } from } && Conversions.Preserves(Operand.OfType(from), type)
                    ? Moved(own.Facets, from, type)
                    : typed.Type.Facets).ToList();
                value = value with { Shape = typed with { Type = typed.Type with { Facets = ScalarFacets.Widened(each, atMost) } } };
            }
        }

        var digits = type.Type == BuiltInType.Int ? DigitsOf(columns, node) : IntDigits.OfType;
        return value.Shape is ScalarShape scalar
            ? value with { Shape = scalar with { Type = scalar.Type with { Facets = WithValues(scalar.Type.Facets, SetValues(output, type, at)) } }, Digits = digits, ListConverted = converted }
            : value with { Digits = digits, ListConverted = converted };
    }

    /// <summary>
    /// A value the server computes, of this type: never folded to a constant, so it counts its type's digits. One of a fixed length is at most that long, since
    /// what it was computed from may be short (<see cref="SqlTypes.AtMostItsLength"/>); what pads it says so (<see cref="OfLength"/>, <see cref="TypedPadded"/>).
    /// </summary>
    private static Value Typed(ScalarType type, EquatableArray<IrNullReason> because, SourceLocation at) =>
        Value.Computed(SqlTypes.AtMostItsLength(SqlTypes.ToConvertedShape(type, at)), because);

    private static IrFacets? WithValues(IrFacets? facets, IrValueSet? set)
    {
        var with = (facets ?? new IrFacets()) with { Values = set };
        return with.IsEmpty ? null : with;
    }

    /// <summary>
    /// The closed set of a set operation's column: the union of the sets of the queries whose values come out, a CHECK's set or a
    /// literal's, each converted to the column's type (<see cref="JoinedSets"/>); none when any has none. A fixed-length type
    /// would pad a shorter value (observed: A_fixed_length_string_pads_a_shorter_one_through_a_set_operation), so there only
    /// queries already of that type count. A UNION that removes duplicates under the collation keeps one of them, which is still
    /// one of the items (<c>'a'</c> and <c>'a  '</c> give <c>'a'</c>; under a case-insensitive collation <c>'Order'</c> and
    /// <c>'order'</c> give one).
    /// </summary>
    private static IrValueSet? SetValues(List<RowColumn> output, ScalarType type, SourceLocation at)
    {
        if (output.Count == 0)
            return null;
        if (type.Type.IsAnyOf(BuiltInType.Char, BuiltInType.NChar) && output.Any(c => c.Value.Shape is not ScalarShape { BuiltIn: var own } || own != type))
            return null;
        return JoinedSets(output.Select(c => c.Value), type, at, here: false);
    }

    // ---- OPENJSON ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What <c>OPENJSON ... WITH</c> needs: below 130 the server refuses it as it compiles the statement, 319 for a column without a
    /// path and 102 for one with a path, where <c>OPENJSON</c> alone is a name it doesn't find when it runs (208).
    /// </summary>
    internal static LevelNeeded OpenJsonWithNeeds => new(130, "319 or 102", WhenRun: false);

    /// <summary>
    /// An <c>OPENJSON</c> call's rows. Without <c>WITH</c>: <c>key</c> nvarchar(4000) and <c>type</c> tinyint, never null, and
    /// <c>value</c> nvarchar(max), NULL for a JSON null; <c>type</c> is 0 to 5 (observed:
    /// Openjson_without_with_gives_key_value_and_type). With <c>WITH</c>: each column of its declared type, the value converted
    /// to it as CAST does (a string cut short, a decimal rounded: <see cref="OpenJsonColumn"/>), and NULL for a JSON null even
    /// under a <c>strict</c> path, which only turns a missing property into an error (observed: Openjson_with_columns_are_of_their_declared_types_and_null_for_a_missing_path_or_a_json_null,
    /// Openjson_with_a_strict_path_that_is_missing_is_an_error_not_a_null). An <c>AS JSON</c> column holds an object or array,
    /// which FOR JSON nests as JSON, whose shape is in the data (observed:
    /// Openjson_as_json_is_nvarchar_max_holding_an_object_or_array_that_nests_as_json). How many rows is the data's.
    /// </summary>
    /// <param name="symbol">The call, bound.</param>
    /// <param name="scope">The scope its arguments are read in.</param>
    private LocalRelationValues OpenJsonRelation(OpenJsonCall symbol, ReadScope scope)
    {
        var reference = symbol.Syntax;
        var at = At(reference);
        var name = symbol.Name;
        static IrNullReason JsonValue(SourceLocation where) => new(IrNullRule.JsonNullOrAbsent, where.ToString());

        if (LackingRows(RowsetFunctions.OpenJson, reference, reference.SchemaDeclarationItems.Count == 0 ? null : ("OPENJSON WITH", OpenJsonWithNeeds)) is { } lacked)
            return lacked;

        // Over JSON built here its shape says more (Typer.JsonReads.cs).
        if (TracedOpenJson(reference, scope, at) is { } traced)
        {
            List<string> columns = reference.SchemaDeclarationItems.Count == 0 ? ["key", "value", "type"] : [.. reference.SchemaDeclarationItems.Select(i => i.ColumnDefinition.ColumnIdentifier.Value)];
            return new LocalRelationValues([.. columns], [.. traced], null) { Widths = OpenJsonWidths(reference, scope) };
        }

        if (reference.SchemaDeclarationItems.Count == 0)
        {
            var type = new IrValueSet(
                [.. Enumerable.Range(0, 6).Select(n => new IrValue(n.ToString(System.Globalization.CultureInfo.InvariantCulture), IsString: false))],
                IrValueMatch.Exact,
                [new IrFactSource(IrFactSourceKind.Engine, "OPENJSON type")]);
            var tinyint = (ScalarShape)SqlTypes.ToConvertedShape(ScalarType.Of(BuiltInType.TinyInt), at);
            return new LocalRelationValues(
                ["key", "value", "type"],
                [
                    Value.Computed(SqlTypes.ToConvertedShape(new ScalarType(BuiltInType.NVarChar, 4000), at), []),
                    Value.Computed(SqlTypes.ToConvertedShape(new ScalarType(BuiltInType.NVarChar, -1), at), [JsonValue(at)]),
                    Value.Computed(tinyint with { Type = tinyint.Type with { Facets = WithValues(tinyint.Type.Facets, type) } }, []),
                ],
                null)
            { Widths = OpenJsonWidths(reference, scope) };
        }

        var names = new List<string>();
        var values = new List<Value>();
        var ofJson = DocumentOfTypeJson(reference.Variable, Expression(reference.Variable, scope), scope);
        foreach (var item in reference.SchemaDeclarationItems)
        {
            var column = item.ColumnDefinition;
            var where = At(column);
            names.Add(column.ColumnIdentifier.Value);
            if (item is SchemaDeclarationItemOpenjson { AsJson: true })
            {
                values.Add(new Value(
                    Unsupported(IrUnknownReason.JsonShapeUnknown, $"{name}.{column.ColumnIdentifier.Value} is JSON read from a document: its shape is in the data.", where),
                    [JsonValue(where)],
                    IsLiveJson: true)
                { IsLongJson = true, IsTypeJson = IsJson(column.DataType) });
                continue;
            }

            values.Add(OpenJsonColumn(SyntaxReader.Type(column.DataType, search.Own), where, ofJson));
        }

        return new LocalRelationValues([.. names], [.. values], null) { Widths = OpenJsonWidths(reference, scope) };
    }
}
