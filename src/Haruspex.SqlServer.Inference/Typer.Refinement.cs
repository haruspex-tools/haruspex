using Haruspex.Collections;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Refinement: what a query's filters prove about the rows they keep. WHERE, an inner join's ON and HAVING keep
/// only rows for which their condition is TRUE, so a condition that cannot be TRUE when a column is NULL proves the column
/// non-null in every row kept. Which conditions those are is decided by three-valued logic (<see cref="Possible(BooleanExpression, Assumption)"/>), and
/// each engine rule it uses is observed in <c>RefinementObservationTests</c>. The README beside this file says why each
/// step is sound.
/// </summary>
internal sealed partial class Typer
{
    /// <summary>Why a column read in <paramref name="scope"/> may be NULL in a super-aggregate row (<see cref="Facts.Rolled(BoundSource, ColumnKey?, IReadOnlyList{QuerySpecification?})"/>).</summary>
    private static IrNullReason? Rolled(BoundSource source, ColumnKey? key, ReadScope scope) => scope.Facts.Rolled(source, key, scope.Aggregating);

    /// <summary>A value that is NULL too in the super-aggregate rows that total over the whole expression (<see cref="GroupedExpressions"/>).</summary>
    private static Value TotalledOver(Value value, IrNullReason[] rolled) =>
        rolled.Length == 0 || value.Shape is UnknownShape ? value : value.WithNullableBecause(NullReasons.Join(value.NullableBecause, [.. rolled]));

    /// <summary>Whether HAVING, or a branch read in its row, tests this aggregate of the query whose select list is being read, and passes only where it isn't null.</summary>
    private static bool TestedAggregate(FunctionCall call, ReadScope scope) => scope.Facts.Proved(scope.Query, AggregateKey.Of(call));

    /// <summary>
    /// Why an aggregate is still null after what tests it: never, unless the server may compute its argument again after the test, as it does where it knows
    /// each group is one row (observed: <c>A_test_of_an_aggregate_proves_nothing_of_one_over_a_marked_clr_function</c>; decision 0150).
    /// </summary>
    /// <param name="call">The aggregate.</param>
    /// <param name="scope">The scope it is read in.</param>
    /// <param name="because">Why it may be null with no test.</param>
    private EquatableArray<IrNullReason> AfterItsTest(FunctionCall call, ReadScope scope, EquatableArray<IrNullReason> because) =>
        TestedAggregate(call, scope) ? Proved(because, EvaluationsOf(call, scope).Again) : because;

    // ---- what a query's filters prove ---------------------------------------------------------------------------------

    /// <summary>What a query's filters prove of the rows it keeps, for reading its select list.</summary>
    private Facts.Found Filters(QuerySpecification query, ReadScope scope)
    {
        var rolled = SuperAggregate(query) ? query.GroupByClause : null;
        var found = new Facts.Found(Facts.Proof.WhereTheRowIsThere, query, scope.Bound.Sources)
        {
            Rolled = rolled is null ? null : new IrNullReason(IrNullRule.SubtotalRow, At(rolled).ToString()),
            Expressions = rolled is null ? null : new GroupedExpressions(rolled, scope.Bound, binder),
        };

        // A query that aggregates without GROUP BY returns its one row even when WHERE and ON removed every row (observed:
        // An_aggregate_subquery_returns_its_row_even_when_its_where_rejects_the_outer_column). Its own columns are read only
        // inside its aggregates, over the rows kept, so what WHERE proves of them holds there; an enclosing query's column
        // is read as it is, so nothing WHERE or ON proves of it holds. HAVING filters the one row, so its facts hold.
        var own = MayAggregateWithoutGrouping(query, scope, scope.Bound) ? new HashSet<BoundSource>(found.Own, ReferenceEqualityComparer.Instance) : null;
        if (query.WhereClause?.SearchCondition is { } where)
            Refine(where, scope, found, rows: true, only: own);
        foreach (var reference in query.FromClause?.TableReferences ?? [])
            Joins(reference, scope, found, optional: null, own);

        found.Grouped();

        // HAVING keeps the groups for which it is TRUE: a grouped column or an aggregate it proves non-null is non-null in
        // every group kept (observed: Having_over_no_groups_returns_no_row_and_without_group_by_at_most_one).
        if (query.HavingClause?.SearchCondition is { } having)
        {
            Refine(having, scope, found, rows: true, only: null);
            if (found.Expressions is { } grouped)
                ProveItems(having, Truth.True, scope, grouped, found);
            foreach (var aggregate in Operands(having).OfType<FunctionCall>().Where(IsAggregate).Select(AggregateKey.Of).Distinct())
            {
                if (!Possible(having, e => e is FunctionCall call && IsAggregate(call) && AggregateKey.Of(call) == aggregate).HasFlag(Truth.True))
                    found.Aggregate(aggregate);
            }
        }

        return found;
    }

    /// <summary>
    /// The ON conditions of a FROM clause's joins. An inner join keeps the rows of its two inputs for which ON is TRUE: what
    /// it proves holds wherever those rows are. Inside an outer join's optional side, or an OUTER APPLY's, those are the rows that side
    /// gave: the condition then holds of each source of the side whose row is there, but doesn't prove a row there, and proves
    /// nothing of a source outside the side, whose rows come back without a match (observed:
    /// An_inner_joins_on_inside_an_optional_side_keeps_a_row_whose_outer_column_fails_it,
    /// An_on_inside_an_outer_apply_never_drops_the_row_it_is_applied_to). An outer join's ON never removes a row of its kept side (observed:
    /// A_condition_in_the_on_of_an_outer_join_never_drops_a_row_of_the_kept_side), so it proves only what holds of its
    /// optional side's row when it matched.
    /// </summary>
    /// <param name="optional">The sources of the nearest optional side <paramref name="reference"/> is inside; null outside any.</param>
    /// <param name="own">When set, only these sources' columns are refined (see <see cref="Filters"/>).</param>
    private void Joins(TableReference reference, ReadScope scope, Facts.Found found, HashSet<BoundSource>? optional, HashSet<BoundSource>? own)
    {
        switch (reference)
        {
            case QualifiedJoin { QualifiedJoinType: QualifiedJoinType.Inner } join:
                Joins(join.FirstTableReference, scope, found, optional, own);
                Joins(join.SecondTableReference, scope, found, optional, own);
                Refine(join.SearchCondition, scope, found, rows: optional is null, only: optional ?? own);
                break;
            case QualifiedJoin { QualifiedJoinType: QualifiedJoinType.LeftOuter } join:
                // The optional side's sources are the query's own, so own changes nothing there.
                var right = Sources(join.SecondTableReference, scope);
                Joins(join.FirstTableReference, scope, found, optional, own);
                Joins(join.SecondTableReference, scope, found, right, own);
                Refine(join.SearchCondition, scope, found, rows: false, only: right);
                break;
            case QualifiedJoin { QualifiedJoinType: QualifiedJoinType.RightOuter } join:
                // Mirrored: the left side is optional, and the ON proves only what holds of its row when it matched
                // (observed: A_right_joins_on_never_drops_a_row_of_its_right_side).
                var left = Sources(join.FirstTableReference, scope);
                Joins(join.FirstTableReference, scope, found, left, own);
                Joins(join.SecondTableReference, scope, found, optional, own);
                Refine(join.SearchCondition, scope, found, rows: false, only: left);
                break;
            case QualifiedJoin { QualifiedJoinType: QualifiedJoinType.FullOuter } join:
                // Both sides are optional, and its ON proves nothing of either: a row of one side that fails it comes back
                // unmatched, with whatever it holds (observed: A_full_outer_joins_on_proves_nothing_of_either_side).
                Joins(join.FirstTableReference, scope, found, Sources(join.FirstTableReference, scope), own);
                Joins(join.SecondTableReference, scope, found, Sources(join.SecondTableReference, scope), own);
                break;
            case UnqualifiedJoin { UnqualifiedJoinType: UnqualifiedJoinType.CrossJoin } cross:
                Joins(cross.FirstTableReference, scope, found, optional, own);
                Joins(cross.SecondTableReference, scope, found, optional, own);
                break;
            case UnqualifiedJoin { UnqualifiedJoinType: UnqualifiedJoinType.CrossApply or UnqualifiedJoinType.OuterApply } apply:
                // An APPLY has no ON. What its right side's joins prove holds of its rows; under OUTER APPLY that side is optional,
                // as an outer join's is, and the row it is applied to comes back without a match. What the applied query's own WHERE proves stays inside it
                // (its facts are its own, read while it is), so it never refines the outer columns it reads.
                Joins(apply.FirstTableReference, scope, found, optional, own);
                Joins(apply.SecondTableReference, scope, found, apply.UnqualifiedJoinType == UnqualifiedJoinType.OuterApply ? Sources(apply.SecondTableReference, scope) : optional, own);
                break;
            case JoinParenthesisTableReference parenthesis:
                Joins(parenthesis.Join, scope, found, optional, own);
                break;
        }
    }

    /// <summary>
    /// Why a query grouped by <c>GROUP BY ALL</c> is unknown, or null for any other. ALL returns a group for each value of the
    /// grouped columns in every row read, whatever WHERE keeps: WHERE only chooses the rows the aggregates read. So its
    /// aggregates may be NULL (or 0) over a column never null, WHERE proves nothing of its grouped columns, and a filter fixing a
    /// key bounds nothing (observed: Group_by_all_returns_a_group_for_every_value_where_rejects_with_null_aggregates). The
    /// keyword is deprecated, so until it is modelled, every form that reads such a query is unknown rather than read as
    /// <c>GROUP BY</c>.
    /// </summary>
    internal UnknownShape? GroupedByAll(QuerySpecification query) => query.GroupByClause is { All: true } group
        ? Unsupported(IrUnknownReason.UnsupportedQuery, "GROUP BY ALL is not modelled yet: its groups include rows WHERE rejects, with NULL aggregates.", At(group))
        : null;

    /// <summary>
    /// Whether the query groups by ROLLUP, CUBE or GROUPING SETS (or WITH ROLLUP, WITH CUBE): anything but a list of
    /// expressions, or GROUP BY () alone. A composite grouping is counted too, which only claims less.
    /// </summary>
    internal static bool SuperAggregate(QuerySpecification query) =>
        query.GroupByClause is { } group
        && (group.GroupByOption != GroupByOption.None
            || group.GroupingSpecifications.Any(s => s is not ExpressionGroupingSpecification
                && !(s is GrandTotalGroupingSpecification && group.GroupingSpecifications.Count == 1)));

    /// <summary>
    /// Whether the query may aggregate without GROUP BY, erring towards yes, since yes only claims less here: HAVING, or a
    /// built-in aggregate in its select list or ORDER BY (outside subqueries, wherever its arguments read), or a call of a
    /// function the project does not show to be a scalar function, which may be a CLR aggregate, called with its database's name or not
    /// (observed: A_clr_function_or_aggregate_called_with_its_databases_name_is_as_one_called_without_it).
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="scope">What the query's sources hold; null where it isn't entered.</param>
    /// <param name="bound">The query's own scope.</param>
    private bool MayAggregateWithoutGrouping(QuerySpecification query, ReadScope? scope, QueryScope bound)
    {
        if (query.GroupByClause is not null)
            return false;
        if (query.HavingClause is not null)
            return true;
        var finder = new Cardinality.AggregateFinder(call => cardinality.MayCallFunction(call, scope, bound)
            && !(FunctionSummaries.Callee(call) is { } callee && model.FindFunction(callee) is ScalarFunction));
        foreach (var element in query.SelectElements)
            element.Accept(finder);
        query.OrderByClause?.Accept(finder);
        return finder.Found.Count > 0;
    }

    /// <summary>
    /// The sources of this scope that a table reference binds (<see cref="QueryScope.SourcesUnder"/>), with an alias or without:
    /// an <c>OPENJSON</c> without one is filtered by an outer join's ON as an aliased one is (observed:
    /// An_openjson_without_an_alias_on_an_outer_joins_optional_side_is_filtered_by_the_on_as_one_with_an_alias_is).
    /// </summary>
    internal static HashSet<BoundSource> Sources(TableReference reference, ReadScope scope) =>
        new(scope.Bound.SourcesUnder(reference), ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Records every column that <paramref name="condition"/> proves non-null in the rows it keeps: those for which it is
    /// never TRUE when the column is NULL. With <paramref name="rows"/>, the column's source's row is proved there too: an
    /// outer join's null-extended row has every column NULL, so it is never kept. With <paramref name="only"/>, only
    /// columns of those sources are recorded. Each such column's value set, where the condition compares it with literals
    /// (<see cref="FilterSet"/>), is recorded too. A variable or parameter it proves non-null is recorded where the row the
    /// condition kept is the row read: with <paramref name="rows"/>, and with no <paramref name="only"/>, which an aggregate
    /// without GROUP BY sets, since its one row is returned whatever was kept.
    /// </summary>
    private void Refine(BooleanExpression condition, ReadScope scope, Facts.Found found, bool rows, HashSet<BoundSource>? only)
    {
        var bindings = new Dictionary<ColumnReferenceExpression, (BoundSource Source, ColumnKey Key, Resolution Column)?>(ReferenceEqualityComparer.Instance);
        (BoundSource Source, ColumnKey Key, Resolution Column)? Bind(ColumnReferenceExpression column)
        {
            if (!bindings.TryGetValue(column, out var bound))
            {
                bound = binder.Resolve(column, scope.Bound) switch
                {
                    TableColumn c => (c.Source, ColumnKey.Of(c), c),
                    RelationColumn { Ordinal: >= 0 } l => (l.Source, ColumnKey.Of(l), l),
                    _ => null,
                };
                bindings[column] = bound;
            }

            return bound;
        }

        var candidates = Operands(condition).OfType<ColumnReferenceExpression>().Select(Bind).OfType<(BoundSource Source, ColumnKey Key, Resolution Column)>()
            .DistinctBy(c => (c.Source, c.Key), new SourceAndKey()).ToList();
        foreach (var (source, key, resolved) in candidates)
        {
            if (only is not null && !only.Contains(source))
                continue;
            bool Is(ColumnReferenceExpression column) => Bind(column) is { } b && ReferenceEquals(b.Source, source) && b.Key == key;
            var possible = Possible(condition, e => e is ColumnReferenceExpression column && Is(column));
            if (possible.HasFlag(Truth.True))
                continue;
            found.Value(source, key);
            if (rows)
                found.Row(source);
            if (FilterSet(condition, Is, resolved, scope, new FilterSource(At(condition).ToString())) is { } set)
                found.Set(source, key, set);
        }

        if (!rows || only is not null)
            return;
        foreach (var variable in Operands(condition).OfType<VariableReference>().Select(v => Binder.Resolve(v, scope.Names)).Distinct())
        {
            if (!Possible(condition, e => e is VariableReference v && Binder.Resolve(v, scope.Names) == variable).HasFlag(Truth.True))
                found.Variable(variable.Name);
        }
    }

    /// <summary>
    /// The values <paramref name="condition"/> proves a column holds in the rows it keeps, read as a CHECK is
    /// (<see cref="CheckReader.ReadFilter"/>, which says why that is sound). A table's column compares under its collation
    /// (<see cref="SchemaRules.EffectiveCollation"/>), and a computed one is not read, having no declared type. A CTE's, derived
    /// table's or temporary table's column is read for numbers only: its strings' collation is the query's that made it, which
    /// isn't tracked. The server may compute a column again after the filter (decision 0150), which the value read says, so
    /// whether a set holds is decided where it is read (<see cref="Filtered"/>).
    /// </summary>
    private FilterValues? FilterSet(BooleanExpression condition, Func<ColumnReferenceExpression, bool> isColumn, Resolution column, ReadScope scope, FactSource from) =>
        column switch
        {
            TableColumn { Column: { IsComputed: false } declared, Table: var table } => SchemaRules.ResolveType(model, declared.Type)?.Scalar is { } declaredType
                ? CheckReader.ReadFilter(condition, isColumn, declaredType, SchemaRules.EffectiveCollation(model, table, declared), model.DefaultCollation, from)
                : null,
            RelationColumn { Ordinal: >= 0 } local when scope.Of(local.Source).Values is { } values && TypeOf(values[local.Ordinal]) is { IsString: false } localType =>
                CheckReader.ReadFilter(condition, isColumn, localType, null, model.DefaultCollation, from),
            _ => null,
        };

    /// <summary>
    /// A value read from a column with the value sets the filters in force prove of it (<see cref="Facts.Sets"/>) met with its
    /// own, each as a column of its length holds it (<see cref="SqlTypes.AsStored"/>): none where the server may compute it again after the filter (decision 0150), or where it is not a scalar.
    /// </summary>
    private static Value Filtered(Value value, BoundSource source, ColumnKey key, ReadScope scope)
    {
        if (value.ComputedAgain is not null || value.Shape is not ScalarShape scalar)
            return value;
        var facets = scalar.Type.Facets;
        var met = facets?.Values;
        foreach (var set in scope.Facts.Sets(source, key))
            met = ScalarFacets.Met(met, SqlTypes.AsStored(SqlTypes.ValueSet(set.Values), facets?.Length));
        return ReferenceEquals(met, facets?.Values)
            ? value
            : value with { Shape = scalar with { Type = scalar.Type with { Facets = (facets ?? new IrFacets()) with { Values = met } } } };
    }

    /// <summary>Two bound columns compared by their source, by reference, and their key.</summary>
    private sealed class SourceAndKey : IEqualityComparer<(BoundSource Source, ColumnKey Key)>
    {
        public bool Equals((BoundSource Source, ColumnKey Key) x, (BoundSource Source, ColumnKey Key) y) => ReferenceEquals(x.Source, y.Source) && x.Key == y.Key;

        public int GetHashCode((BoundSource Source, ColumnKey Key) obj) => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Source), obj.Key);
    }

    // ---- three-valued logic ---------------------------------------------------------------------------------------

    /// <summary>A set of truth values: what a condition can be.</summary>
    [Flags]
    private enum Truth
    {
        None = 0,
        True = 1,
        False = 2,
        Unknown = 4,
        Any = True | False | Unknown,
    }

    /// <summary>
    /// What a condition is read assuming of one value, the one <paramref name="Target"/> recognises: that it is NULL, or, with
    /// <paramref name="Equal"/>, that it is not, and what it can be compared equal with a given operand (TRUE, FALSE, or both where
    /// that isn't known). A CASE's tests are read so, for each value a filter proves a column holds (Typer.Case.cs).
    /// </summary>
    private sealed record Assumption(Func<ScalarExpression, bool> Target, Func<ScalarExpression, Truth>? Equal = null);

    /// <summary>What <paramref name="condition"/> can be when the value <paramref name="target"/> recognises is NULL.</summary>
    private Truth Possible(BooleanExpression condition, Func<ScalarExpression, bool> target) => Possible(condition, new Assumption(target));

    /// <summary>
    /// What <paramref name="condition"/> can be when the value <paramref name="assumed"/> recognises is NULL, whatever every
    /// other value is; or, where it says the value is not NULL, what it can be given what the value compares equal with. Only a comparison, LIKE, BETWEEN or IN with the value itself as an operand is UNKNOWN for it (observed:
    /// A_comparison_with_a_null_column_is_unknown_and_keeps_no_row, Like_is_unknown_when_the_value_or_the_pattern_is_null);
    /// <c>IS NULL</c> is TRUE and <c>IS NOT NULL</c> FALSE; anything else, the value inside ISNULL, COALESCE, CASE, an
    /// expression or a subquery included, can be anything (observed:
    /// A_null_inside_isnull_coalesce_or_case_can_make_the_predicate_true). AND, OR and NOT combine the sets by SQL's
    /// three-valued logic (observed: Not_of_an_unknown_comparison_is_unknown_and_keeps_no_null,
    /// Or_keeps_a_null_when_any_disjunct_can_be_true); treating their operands as independent can only add values.
    /// </summary>
    private Truth Possible(BooleanExpression condition, Assumption assumed)
    {
        bool Is(ScalarExpression? e) => e is not null && assumed.Target(Strip(e));

        // Where the value is assumed not NULL, a test of it is what its comparison can be, and nothing it is never.
        var valued = assumed.Equal;
        var unknown = valued is null ? Truth.Unknown : Truth.Any;
        switch (condition)
        {
            case BooleanParenthesisExpression parenthesis:
                return Possible(parenthesis.Expression, assumed);
            case BooleanNotExpression not:
                return Not(Possible(not.Expression, assumed));
            case BooleanBinaryExpression { BinaryExpressionType: BooleanBinaryExpressionType.And } and:
                return Combine(Possible(and.FirstExpression, assumed), Possible(and.SecondExpression, assumed), And);
            case BooleanBinaryExpression { BinaryExpressionType: BooleanBinaryExpressionType.Or } or:
                return Combine(Possible(or.FirstExpression, assumed), Possible(or.SecondExpression, assumed), Or);
            case BooleanIsNullExpression isNull when Is(isNull.Expression):
                return isNull.IsNot == (valued is null) ? Truth.False : Truth.True;
            case BooleanComparisonExpression comparison when Is(comparison.FirstExpression) || Is(comparison.SecondExpression):
            {
                var (itself, other) = Is(comparison.FirstExpression)
                    ? (comparison.FirstExpression, comparison.SecondExpression)
                    : (comparison.SecondExpression, comparison.FirstExpression);
                if (valued is null)
                    return Comparison(comparison.ComparisonType, itself, other);
                return comparison.ComparisonType switch
                {
                    BooleanComparisonType.Equals => valued(other),
                    BooleanComparisonType.NotEqualToBrackets or BooleanComparisonType.NotEqualToExclamation => Not(valued(other)),
                    _ => Truth.Any,
                };
            }

            case BooleanComparisonExpression comparison when valued is null && ComparedReplacement(comparison, Is) is { } replaced:
                return replaced;
            case LikePredicate like when Is(like.FirstExpression) || Is(like.SecondExpression):
                return valued is not null ? Truth.Any : like.NotDefined ? Not(Truth.Unknown) : Truth.Unknown;
            case BooleanTernaryExpression between:
            {
                // x BETWEEN a AND b is x >= a AND x <= b; NOT BETWEEN is its negation.
                var low = Is(between.FirstExpression) || Is(between.SecondExpression) ? unknown : Truth.Any;
                var high = Is(between.FirstExpression) || Is(between.ThirdExpression) ? unknown : Truth.Any;
                var result = Combine(low, high, And);
                return between.TernaryExpressionType == BooleanTernaryExpressionType.NotBetween ? Not(result) : result;
            }

            case InPredicate @in:
            {
                // x IN (a, b) is x = a OR x = b. x IN (subquery) is FALSE when the subquery returns no rows, even for a
                // null x, and UNKNOWN otherwise (observed: In_a_subquery_with_no_rows_is_false_and_not_in_it_is_true_even_for_a_null).
                // With ANSI_NULLS off when the body was created, IN matches NULL with NULL whatever is on either side, two
                // columns included, so it is not read as = is (decision 0277).
                Truth result;
                if (ansiNullsOff && valued is null)
                    result = Truth.Any;
                else if (@in.Subquery is not null)
                    result = Is(@in.Expression) && valued is null ? Truth.False | Truth.Unknown : Truth.Any;
                else if (Is(@in.Expression))
                    result = @in.Values.Select(v => valued is null ? Truth.Unknown : valued(v)).Aggregate((a, b) => Combine(a, b, Or));
                else
                    result = @in.Values.Select(v => Is(v) ? unknown : Truth.Any).Aggregate((a, b) => Combine(a, b, Or));
                return @in.NotDefined ? Not(result) : result;
            }

            default:
                return Truth.Any;
        }
    }

    /// <summary>
    /// What <c>ISNULL(x, L) = L</c> or <c>COALESCE(x, L) = L</c> is when x is the NULL value: TRUE, the same literal compared with
    /// itself, or an error when the literal doesn't convert; <c>&lt;&gt;</c> is FALSE. The error is no truth value: it fails the call,
    /// and the procedure goes on after the statement, which the refusal walk follows (Walker.Refusals.cs) and the result walk, which
    /// describes calls that succeed, needn't. Null for any
    /// other comparison. COALESCE's type is the precedence of its arguments', so the literal comes back as itself. ISNULL's is
    /// its first argument's, so the literal is converted to it first: <c>ISNULL(@bit, 5)</c> is 1 and <c>ISNULL(@x, 'abc')</c> of
    /// a <c>varchar(1)</c> is <c>'a'</c>, and the comparison is FALSE. So for ISNULL only an empty string or 0 counts, which
    /// every type converts back to itself or refuses (observed:
    /// A_null_replaced_by_isnull_or_coalesce_and_compared_with_the_same_literal_may_still_not_be_true).
    /// </summary>
    private static Truth? ComparedReplacement(BooleanComparisonExpression comparison, Func<ScalarExpression?, bool> isNull)
    {
        var truth = comparison.ComparisonType switch
        {
            BooleanComparisonType.Equals => Truth.True,
            BooleanComparisonType.NotEqualToBrackets or BooleanComparisonType.NotEqualToExclamation => Truth.False,
            _ => (Truth?)null,
        };
        if (truth is null)
            return null;
        foreach (var (replacing, other) in new[] { (comparison.FirstExpression, comparison.SecondExpression), (comparison.SecondExpression, comparison.FirstExpression) })
        {
            if (Strip(other) is not Literal compared)
                continue;
            var replacement = Strip(replacing) switch
            {
                CoalesceExpression { Expressions: [var first, var second] } when isNull(first) => Strip(second) as Literal,
                FunctionCall { Parameters: [var first, var second], CallTarget: null } call when BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) == ScalarFunctions.IsNull && isNull(first)
                    => Strip(second) is Literal { Value: "" or "0" } kept and (StringLiteral or IntegerLiteral) ? kept : null,
                _ => null,
            };
            if (replacement is not null && Same(replacement, compared))
                return truth;
        }

        return null;

        // The same literal as written: a string of the same kind (national or not) and characters, or an integer of the same digits.
        static bool Same(Literal a, Literal b) => (a, b) switch
        {
            (StringLiteral x, StringLiteral y) => x.IsNational == y.IsNational && string.Equals(x.Value, y.Value, StringComparison.Ordinal),
            (IntegerLiteral x, IntegerLiteral y) => string.Equals(x.Value, y.Value, StringComparison.Ordinal),
            _ => false,
        };
    }

    /// <summary>
    /// A comparison of the null value, written as <paramref name="itself"/>, with <paramref name="other"/>: UNKNOWN. With
    /// ANSI_NULLS off when the body was created, <c>=</c> and <c>&lt;&gt;</c> are TRUE or FALSE instead where either side is a
    /// variable or NULL (observed: A_procedure_created_with_ansi_nulls_off_keeps_a_null_that_equals_a_null_variable,
    /// A_variable_equal_to_a_column_may_be_null_under_ansi_nulls_off), and are taken to be so unless a column is compared with
    /// a column or an aggregate, which stays UNKNOWN (observed: Two_columns_an_order_and_like_match_no_null_under_ansi_nulls_off,
    /// An_aggregate_equal_to_a_column_is_never_null_under_ansi_nulls_off; decision 0277).
    /// </summary>
    private Truth Comparison(BooleanComparisonType type, ScalarExpression itself, ScalarExpression other)
    {
        if (!ansiNullsOff || (Strip(other) is ColumnReferenceExpression && Strip(itself) is not VariableReference))
            return Truth.Unknown;
        return type is BooleanComparisonType.Equals or BooleanComparisonType.NotEqualToBrackets or BooleanComparisonType.NotEqualToExclamation
            ? Truth.Any
            : Truth.Unknown;
    }

    private static Truth Not(Truth a) =>
        (a.HasFlag(Truth.True) ? Truth.False : Truth.None) | (a.HasFlag(Truth.False) ? Truth.True : Truth.None) | (a & Truth.Unknown);

    private static Truth And(Truth a, Truth b) =>
        a == Truth.False || b == Truth.False ? Truth.False : a == Truth.True && b == Truth.True ? Truth.True : Truth.Unknown;

    private static Truth Or(Truth a, Truth b) =>
        a == Truth.True || b == Truth.True ? Truth.True : a == Truth.False && b == Truth.False ? Truth.False : Truth.Unknown;

    /// <summary>Every value <paramref name="op"/> gives for some value of each set.</summary>
    private static Truth Combine(Truth a, Truth b, Func<Truth, Truth, Truth> op)
    {
        var result = Truth.None;
        foreach (var x in new[] { Truth.True, Truth.False, Truth.Unknown }.Where(x => a.HasFlag(x)))
        {
            foreach (var y in new[] { Truth.True, Truth.False, Truth.Unknown }.Where(y => b.HasFlag(y)))
                result |= op(x, y);
        }

        return result;
    }

    /// <summary>
    /// An expression without its parentheses; not through one with <c>COLLATE</c>, which may change a string's characters
    /// (<see cref="Collated"/>), so that no rule reads <c>('é') COLLATE Greek_CI_AS</c> as the literal it holds. No wrong claim
    /// reaches this today, since a literal that isn't ASCII and isn't N'' is unknown already and an ASCII one keeps its
    /// characters in every code page; it stays so that the next rule to read a literal through <c>Strip</c> can't make one.
    /// </summary>
    internal static ScalarExpression Strip(ScalarExpression e)
    {
        while (e is ParenthesisExpression { Collation: null } p)
            e = p.Expression;
        return e;
    }

    /// <summary>
    /// The direct operands of a condition's comparisons, LIKE, BETWEEN, IN and IS NULL, through AND, OR, NOT and
    /// parentheses, without parentheses: the only values <see cref="Possible(BooleanExpression, Assumption)"/> can find UNKNOWN or FALSE for.
    /// </summary>
    private static List<ScalarExpression> Operands(BooleanExpression condition)
    {
        // One list for the whole condition: an iterator for each AND would pass every operand through all those above it.
        var found = new List<ScalarExpression>();
        Add(condition);
        return found;

        void Add(BooleanExpression part)
        {
            switch (part)
            {
                case BooleanParenthesisExpression p:
                    Add(p.Expression);
                    return;
                case BooleanNotExpression n:
                    Add(n.Expression);
                    return;
                case BooleanBinaryExpression b:
                    Add(b.FirstExpression);
                    Add(b.SecondExpression);
                    return;
            }

            IEnumerable<ScalarExpression?> operands = part switch
            {
                BooleanIsNullExpression n => [n.Expression],
                BooleanComparisonExpression c => [c.FirstExpression, c.SecondExpression, .. Replacing(c.FirstExpression), .. Replacing(c.SecondExpression)],
                LikePredicate l => [l.FirstExpression, l.SecondExpression],
                BooleanTernaryExpression t => [t.FirstExpression, t.SecondExpression, t.ThirdExpression],
                InPredicate i => [i.Expression, .. i.Values],
                _ => [],
            };
            found.AddRange(operands.OfType<ScalarExpression>().Select(Strip));
        }

        // What ISNULL or COALESCE replaces when it is NULL, which a comparison of the call may prove (ComparedReplacement).
        static IEnumerable<ScalarExpression> Replacing(ScalarExpression side) => Strip(side) switch
        {
            CoalesceExpression { Expressions: [var first, _] } => [first],
            FunctionCall { Parameters: [var first, _], CallTarget: null } call when BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) == ScalarFunctions.IsNull => [first],
            _ => [],
        };
    }

    // ---- built-in aggregates ----------------------------------------------------------------------------------------

    /// <summary>
    /// A call of a built-in aggregate as an aggregate, which makes a query without GROUP BY return exactly one row: with a
    /// window (OVER) it is computed per row instead. A user's function is always called with its schema, so a name without
    /// one is the built-in. The JSON aggregates are among them. One with <c>WITHIN GROUP (GRAPH PATH)</c> is not: it is computed
    /// over each path's steps, a row per path, and the server refuses <c>GROUP BY</c> or another aggregate beside it (8120;
    /// observed: A_graph_path_aggregate_gives_a_row_per_path_and_refuses_group_by_beside_it).
    /// </summary>
    internal static bool IsAggregate(FunctionCall call) =>
        call is { CallTarget: null, OverClause: null } && !IsGraphPathAggregate(call)
        && BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Aggregate) is not null;

    /// <summary>A call with <c>WITHIN GROUP (GRAPH PATH)</c>: an aggregate over the steps of a <c>SHORTEST_PATH</c>'s path.</summary>
    internal static bool IsGraphPathAggregate(FunctionCall call) => call.WithinGroupClause is { HasGraphPath: true };

    /// <summary>
    /// COUNT and COUNT_BIG: 0 over no rows and never NULL, except that COUNT overflows int to NULL under a caller's
    /// ANSI_WARNINGS and ARITHABORT off (observed:
    /// Count_over_more_rows_than_int_holds_is_null_under_the_callers_ansi_warnings_and_arithabort_off), which a procedure can't
    /// prevent (docs/decisions/0014-count-is-nullable.md); COUNT_BIG can't overflow.
    /// </summary>
    private Value Count(FunctionCall call, ReadScope scope, bool big)
    {
        var at = At(call);

        // A test proves it whatever it counts: it isn't NULL where the argument is, and a group of one row, whose argument may be computed again, is within int's range.
        var because = !big && !TestedAggregate(call, scope) ? CountPastInt(call) : [];
        return Value.Computed(SqlTypes.ToConvertedShape(ScalarType.Of(big ? BuiltInType.BigInt : BuiltInType.Int), at), because);
    }

    /// <summary>
    /// The reason a COUNT past int's range gives NULL: none when the callers' sessions make it an error, as for any overflow
    /// (<see cref="SessionOptions.OverflowIsAnError"/>; observed under each combination of the two options:
    /// Count_over_more_rows_than_int_holds_is_an_error_unless_ansi_warnings_and_arithabort_are_both_off).
    /// </summary>
    private EquatableArray<IrNullReason> CountPastInt(FunctionCall call) =>
        summaries.Session.OverflowIsAnError ? [] : [new IrNullReason(IrNullRule.CountOverflow, At(call).ToString())];

    /// <summary>
    /// MIN and MAX return one of their argument's values, so its type and facets, and are NULL over no rows (without GROUP BY)
    /// and when every value is (observed: An_aggregate_without_group_by_returns_exactly_one_row_even_over_no_rows,
    /// An_aggregate_with_group_by_returns_no_row_over_no_rows).
    /// </summary>
    private Value MinOrMax(FunctionCall call, ReadScope scope, BuiltInFunction function)
    {
        var at = At(call);
        var name = function.Name.ToUpperInvariant();
        var argument = Expression(call.Parameters[0], scope.InAggregate());
        if (argument.Shape is UnknownShape unknown)
            return Value.Unknown(unknown);
        if (argument.IsLiveJson || argument.Shape is not ScalarShape)
            return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"{name} of a value that is not a scalar is not modelled: {Text(call)}", at));

        // Refused when the procedure is created (8117; observed: Min_and_max_of_a_bit_are_refused_with_or_without_a_window), and
        // so is an image (Max_and_min_keep_a_binary_or_rowversion_type_and_refuse_an_image).
        if (TypeOf(argument) is { IsBit: true })
            return NotModelled(call, $"SQL Server refuses {name} of bit.");
        if (TypeOf(argument) is { } image && image.Type == BuiltInType.Image)
            return NotModelled(call, $"SQL Server refuses {name} of image.");

        // xml can't be compared, so it has no least or greatest (8117; observed over the catalogue sweep, CatalogueSweepGridTests).
        if (TypeOf(argument) is { } xml && xml.Type == BuiltInType.Xml)
            return NotModelled(call, $"SQL Server refuses {name} of xml.");
        return argument.PickedFromRows(AfterItsTest(call, scope, [.. argument.NullableBecause, .. Aggregate(call, scope)]));
    }

    /// <summary>An aggregate, or a form of one, that is not modelled.</summary>
    private Value AggregateNotModelled(FunctionCall call) =>
        Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"The aggregate {Text(call)} is not modelled yet.", At(call)));
}
