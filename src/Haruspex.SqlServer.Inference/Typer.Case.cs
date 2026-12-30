using System.Globalization;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Inference.Typing;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// CASE, IIF, CHOOSE and NULLIF, and COALESCE and ISNULL over JSON. README.md in this folder ("CASE, IIF, CHOOSE and
// NULLIF", "COALESCE and ISNULL over JSON") gives the rules and the observations they rest on (CaseObservationTests in the
// differential tests).
internal sealed partial class Typer
{
    // ---- what a branch knows --------------------------------------------------------------------------------------------

    /// <summary>
    /// A variable or parameter, never null in a branch or under a filter that proved it so, unless it is an inline function's parameter
    /// given what the server may compute again: the server puts the argument in its place, in the test and where it is read (observed:
    /// A_test_proves_nothing_of_an_inline_functions_parameter_given_a_marked_clr_functions_value), or an argument that may give another
    /// value each time (<see cref="Value.Copied"/>; observed: A_test_proves_nothing_of_an_inline_functions_parameter_given_an_argument_that_differs_each_time).
    /// </summary>
    private static Value Branched(VariableReference variable, Value value, ReadScope scope)
    {
        var read = value.Copied is null ? value : value with { Copied = null, Digits = value.Digits, Pieces = value.Pieces };
        if (value.Shape is UnknownShape || !scope.Facts.Proved(Binder.Resolve(variable, scope.Names).Name))
            return read;
        return read.WithNullableBecause((value.ComputedAgain?.Reason ?? value.Copied) is { } again && value.NullableBecause.Count > 0
            ? NullReasons.Join(value.NullableBecause, [again])
            : []);
    }

    /// <summary>
    /// What a branch knows: <paramref name="held"/> was TRUE (none for an ELSE) and each of <paramref name="failed"/> was FALSE
    /// or UNKNOWN. A value is proved non-null when, were it NULL, no condition could take the truth value it took
    /// (<see cref="Possible(BooleanExpression, Assumption)"/>, the three-valued logic of refinement). Only columns, variables and the query's aggregates are
    /// proved: each is the same value wherever it is read in the row. A subquery or a call may give another value when read
    /// again (Coalesce_reads_a_subquery_twice…), so testing one proves nothing about it.
    /// </summary>
    private Facts.Found Branch(IReadOnlyList<BooleanExpression> failed, BooleanExpression? held, ReadScope scope)
    {
        var found = new Facts.Found(Facts.Proof.OfTheValue, scope.Query, []);
        if (held is not null)
            Prove(held, Truth.True, scope, found);
        foreach (var condition in failed)
            Prove(condition, Truth.False | Truth.Unknown, scope, found);
        return found;
    }

    private void Prove(BooleanExpression condition, Truth took, ReadScope scope, Facts.Found found)
    {
        bool Impossible(Func<ScalarExpression, bool> target) => (Possible(condition, target) & took) == Truth.None;

        // Each column, variable and aggregate once, however often the condition names it: the answer is the same, and each asks for the whole condition.
        var columns = new HashSet<(BoundSource, ColumnKey)>(new SourceAndKey());
        var variables = new HashSet<VariableResolution>();
        var aggregates = new HashSet<AggregateKey>();
        foreach (var operand in Operands(condition))
        {
            switch (operand)
            {
                case ColumnReferenceExpression { ColumnType: ColumnType.Regular } column when Bound(column, scope) is var (source, key):
                    if (columns.Add((source, key)) && Impossible(e => e is ColumnReferenceExpression c && Bound(c, scope) is var (s, k) && ReferenceEquals(s, source) && k == key))
                    {
                        found.Value(source, key);
                        found.Row(source);
                    }

                    break;
                case VariableReference variable:
                    if (Binder.Resolve(variable, scope.Names) is var proved && variables.Add(proved) && Impossible(e => e is VariableReference v && Binder.Resolve(v, scope.Names) == proved))
                        found.Variable(proved.Name);
                    break;
                case FunctionCall call when IsAggregate(call) && scope.Query is not null:
                    var aggregate = AggregateKey.Of(call);
                    if (aggregates.Add(aggregate) && Impossible(e => e is FunctionCall c && IsAggregate(c) && AggregateKey.Of(c) == aggregate))
                        found.Aggregate(aggregate);
                    break;
            }
        }
    }

    private (BoundSource Source, ColumnKey Key)? Bound(ColumnReferenceExpression column, ReadScope scope) => binder.Resolve(column, scope.Bound) switch
    {
        TableColumn c => (c.Source, ColumnKey.Of(c)),
        RelationColumn { Ordinal: >= 0 } l => (l.Source, ColumnKey.Of(l)),
        _ => null,
    };

    // ---- CASE and IIF ---------------------------------------------------------------------------------------------------

    /// <summary>A searched CASE: each WHEN's condition, its result, and the ELSE.</summary>
    private Value Case(SearchedCaseExpression expression, ReadScope scope) =>
        Branches(expression, [.. expression.WhenClauses.Select(w => (w.WhenExpression, w.ThenExpression))], expression.ElseExpression, scope);

    /// <summary>
    /// A simple CASE, <c>CASE x WHEN 1 THEN …</c>, compares with <c>=</c> (observed: WHEN NULL never matches), so each WHEN is
    /// read as <c>x = 1</c>. With ANSI_NULLS off when the body was created it matches NULL with NULL whatever is compared, as
    /// <c>IN</c> does and <c>=</c> doesn't, so each WHEN is read as <c>x IN (1)</c> (observed:
    /// In_and_a_simple_case_match_null_with_null_under_ansi_nulls_off_whatever_they_compare; decision 0277).
    /// </summary>
    private Value Case(SimpleCaseExpression expression, ReadScope scope) =>
        Branches(
            expression,
            [.. expression.WhenClauses.Select(w => (SimpleWhen(expression.InputExpression, w.WhenExpression), w.ThenExpression))],
            expression.ElseExpression,
            scope);

    /// <summary>What a simple CASE's <paramref name="input"/> matching <paramref name="when"/> is read as.</summary>
    private BooleanExpression SimpleWhen(ScalarExpression input, ScalarExpression when) => ansiNullsOff
        ? new InPredicate { Expression = input, Values = { when } }
        : new BooleanComparisonExpression { ComparisonType = BooleanComparisonType.Equals, FirstExpression = input, SecondExpression = when };

    /// <summary><c>IIF(c, a, b)</c> is <c>CASE WHEN c THEN a ELSE b END</c> (observed: the same types).</summary>
    private Value Iif(IIfCall call, ReadScope scope) =>
        Branches(call, [(call.Predicate, call.ThenExpression)], call.ElseExpression, scope);

    /// <summary>
    /// The branches of a CASE: each read knowing what held (<see cref="Branch"/>). Its type is the precedence over its results
    /// (<see cref="Results(TSqlFragment, List{ValueTuple{ScalarExpression, Value}}, EquatableArray{IrNullReason}, ReadScope, bool[])"/>); without ELSE it is NULL when no WHEN holds (<c>no-branch-matched</c>).
    /// </summary>
    private Value Branches(TSqlFragment at, IReadOnlyList<(BooleanExpression When, ScalarExpression Then)> whens, ScalarExpression? otherwise, ReadScope scope)
    {
        var results = new List<(ScalarExpression Expression, Value? Value)>();

        // What the WHENs so far prove by not being taken, kept from one to the next: proving each again for every branch would take the square of their number.
        var failed = new Facts.Found(Facts.Proof.OfTheValue, scope.Query, []);
        foreach (var (when, then) in whens)
        {
            if (IsNullLiteral(then))
            {
                results.Add((then, null));
            }
            else
            {
                var proved = failed.Copy();
                Prove(when, Truth.True, scope, proved);
                results.Add((then, Expression(then, scope.Branching(proved))));
            }

            Prove(when, Truth.False | Truth.Unknown, scope, failed);
        }

        if (otherwise is not null)
            results.Add((otherwise, IsNullLiteral(otherwise) ? null : Expression(otherwise, scope.Branching(failed))));

        // What the filters prove may leave some branches, or no branch at all, never taken (Reached); the type is still the
        // CASE's, over every result (observed: A_case_decided_by_a_filter_keeps_the_type_of_every_result).
        var reached = Reached([.. whens.Select(w => w.When)], scope);

        // Where constants decide the result taken, no row takes another, folded or not: the condition's truth is fixed (CaseFolding).
        if (CaseFolding(at) is { Kind: Folds.Known, Result: var taken } && reached[taken])
            reached = [.. reached.Select((_, i) => i == taken)];
        var unmatched = otherwise is null && reached[^1] ? (EquatableArray<IrNullReason>)[new IrNullReason(IrNullRule.NoBranchMatched, At(at).ToString())] : [];
        return Results(at, results, unmatched, scope, otherwise is null ? reached[..^1] : reached);
    }

    /// <summary>
    /// Which results of a CASE a row the filters keep can take: one for each WHEN, and last the ELSE, or no WHEN holding where
    /// there is none. A filter that proves a column one of a set of values (<see cref="Facts.Sets"/>) decides each test of it the
    /// set fixes, by the same three-valued logic as refinement (<see cref="Possible(BooleanExpression, Assumption)"/>): for each
    /// value of the set in turn, and for NULL where the column may still be NULL as read, each WHEN is TRUE, FALSE or either, a
    /// comparison with a literal decided only where it compares as the filter did (<see cref="FilterValues.Decides"/>). A result
    /// is taken for a value when its WHEN can be TRUE and no earlier one must be; the ELSE when none must be. Only one column is
    /// read so, the first a WHEN tests that a filter proves a set of; every other test can be anything. A column the server may
    /// compute again after the filter (decision 0150) decides nothing.
    /// </summary>
    private bool[] Reached(IReadOnlyList<BooleanExpression> whens, ReadScope scope)
    {
        var reached = new bool[whens.Count + 1];
        var decided = whens.SelectMany(Operands).OfType<ColumnReferenceExpression>()
            .Where(c => c.ColumnType == ColumnType.Regular)
            .SelectMany(c => Bound(c, scope) is var (source, key)
                ? [(Column: c, Source: source, Key: key, Resolved: binder.Resolve(c, scope.Bound), Set: scope.Facts.Sets(source, key).FirstOrDefault())]
                : Array.Empty<(ColumnReferenceExpression Column, BoundSource Source, ColumnKey Key, Resolution Resolved, FilterValues? Set)>())
            .FirstOrDefault(c => c.Set is not null);
        var value = decided.Set is null ? null : Expression(decided.Column, scope);
        if (decided.Set is not { } set || value is null || value.ComputedAgain is not null || value.Shape is UnknownShape)
        {
            Array.Fill(reached, true);
            return reached;
        }

        bool IsColumn(ColumnReferenceExpression c) => Bound(c, scope) is var (s, k) && ReferenceEquals(s, decided.Source) && k == decided.Key;
        bool Target(ScalarExpression e) => e is ColumnReferenceExpression c && IsColumn(c);
        Truth Equal(int item, ScalarExpression other)
        {
            var test = new BooleanComparisonExpression { ComparisonType = BooleanComparisonType.Equals, FirstExpression = decided.Column, SecondExpression = other };
            return FilterSet(test, IsColumn, decided.Resolved, scope, set.Values.From[0]) is { } compared && set.Decides(item, compared) is { } equal
                ? (equal ? Truth.True : Truth.False)
                : Truth.True | Truth.False;
        }

        var assumptions = Enumerable.Range(0, set.Count).Select(i => new Assumption(Target, other => Equal(i, other))).ToList();
        if (value.NullableBecause.Count > 0)
            assumptions.Add(new Assumption(Target));
        foreach (var assumed in assumptions)
        {
            var held = false;
            for (var i = 0; i < whens.Count && !held; i++)
            {
                var truth = Possible(whens[i], assumed);
                reached[i] |= truth.HasFlag(Truth.True);
                held = truth == Truth.True;
            }

            reached[^1] |= !held;
        }

        return reached;
    }

    /// <summary>
    /// The value of a CASE, IIF or CHOOSE from its results (a null value for the NULL literal): the type of highest precedence
    /// over them, as COALESCE's (<see cref="TypeChain.Of"/>; observed:
    /// Case_iif_and_choose_take_the_type_of_highest_precedence_over_their_results); null when a result may be, or is the NULL
    /// literal (<c>null-literal</c>), or converting one to the type may overflow (<c>arithmetic-overflow</c>), or for
    /// <paramref name="also"/>. Its
    /// set is the union of the sets of the results a row can take, each converted to the type (<see cref="JoinedSets"/>; decision
    /// 0229): a literal beside a char is varchar, never padded, so trailing spaces are its own (observed:
    /// A_literal_result_keeps_its_trailing_spaces_and_a_fixed_length_result_pads). Over live JSON it is text unless the server
    /// folds it to one branch (observed: Case_iif_choose_and_coalesce_over_json_are_text_unless_the_server_folds_them_to_one_branch),
    /// so it is typed only where it is text in every context (<see cref="MayNestAsJson"/>), or directly a column of FOR JSON, where
    /// it is text unless folded when its type is derived (<see cref="NestsAsTextInForJson"/>), or directly a column the statement
    /// returns as rows, the same text either way (<see cref="ReturnedAsRows"/>). Written into JSON by json_object or json_array,
    /// one whose last result is JSON built here is that JSON (<see cref="NestsAsJsonWhereWritten"/>), unless it may be text. Results that are all JSON
    /// text are JSON text of their join, and where folding does not matter (under json_query, or assigned), so are any.
    /// </summary>
    /// <param name="at">The CASE, IIF or CHOOSE.</param>
    /// <param name="results">Each result's expression, and its value; null for the NULL literal.</param>
    /// <param name="also">Other reasons it may be NULL.</param>
    /// <param name="scope">The scope it is read in.</param>
    /// <param name="reached">
    /// Which results a row can take (<see cref="Reached"/>); all when null. Every result counts for the type, as the server
    /// types the expression, but only those reached for what makes it NULL and for its value set.
    /// </param>
    private Value Results(TSqlFragment at, List<(ScalarExpression Expression, Value? Value)> results, EquatableArray<IrNullReason> also, ReadScope scope, bool[]? reached = null) =>
        MarkedAsResults(ResultsUnmarked(at, results, also, scope, reached), results, At(at), scope);

    /// <summary>The value of a CASE, IIF or CHOOSE, before <see cref="MarkedAsResults"/>.</summary>
    private Value ResultsUnmarked(TSqlFragment at, List<(ScalarExpression Expression, Value? Value)> results, EquatableArray<IrNullReason> also, ReadScope scope, bool[]? reached)
    {
        bool Reached(int i) => reached is null || reached[i];
        var given = new List<(ScalarExpression Expression, Value Value)>();
        var taken = new HashSet<(ScalarExpression Expression, Value Value)>(new ByExpression());
        foreach (var ((expression, result), i) in results.Select((r, i) => (r, i)))
        {
            if (result is not null)
            {
                given.Add((expression, result));
                if (Reached(i))
                    taken.Add((expression, result));
            }
        }

        if (given.Count == 0)
            return NotModelled(at, "every result is NULL.");
        if (given.FirstOrDefault(r => r.Value.Shape is UnknownShape) is { Value: { } unknown })
            return unknown;

        EquatableArray<IrNullReason> JsonNulls() => given.Select(r => r.Value.NullableBecause)
            .Concat(results.Where(r => r.Value is null).Select(r => (EquatableArray<IrNullReason>)[new IrNullReason(IrNullRule.NullLiteral, At(r.Expression).ToString())]))
            .Append(also)
            .Aggregate((EquatableArray<IrNullReason>)[], NullReasons.Join);

        var where = At(at);

        // One result of the type json makes the whole CASE json, so it nests as JSON whatever the plan (OfOneTypeJson). The rules
        // below are for JSON held as text, so they are asked only where every result is surely that, or where only the text is read
        // and what every result holds is known. CHOOSE over JSON held as text is typed only where folding is moot.
        var ofJson = Together(given.Select(r => OfTypeJson(r.Expression, r.Value, scope)));
        given = [.. given.Select(r => (r.Expression, HeldInJson(r.Value, ofJson)))];
        var foldingMoot = ReferenceEquals(at, scope.FoldingMoot) || ReturnedAsRows(at, scope);
        if (ofJson is true && given.Any(r => r.Value.IsLiveJson) && (!foldingMoot || JsonContent(given) is not (true, not (null or UnknownShape))))
            return OfOneTypeJson(at, given, JsonNulls());
        if (ofJson is null && at is not FunctionCall && !foldingMoot && given.Any(r => r.Value.IsLiveJson))
            return NotModelled(at, MaybeOfTypeJson);

        // Written into JSON by json_object or json_array, a CASE whose last result is JSON built here, and every
        // result JSON or NULL, is the JSON of the result taken (NestsAsJsonWhereWritten), unless it may be text (WrittenAsText)
        // or a result may not arrive whole.
        if (NestsAsJsonWhereWritten(at, results, scope) && JsonContent(given.Select(r => (r.Expression, r.Value))) is (true, { } written))
        {
            if (WrittenAsText(at, scope) is { } text)
                return NotModelled(at, text);
            if (CombinedText(given, where) is { } nested && !MayChange(given, nested.Type, OneCollation(given, scope)))
                return new Value(written, JsonNulls(), IsLiveJson: true) { IsTypeJson = ofJson };
        }

        // Under json_query, or assigned, whether the server folds it no longer matters (ReadScope.FoldingMoot), so what it holds
        // is the join of its results' JSON, literals parsed. Directly a column of FOR JSON it is text unless folded when its type
        // is derived (NestsAsTextInForJson), and directly a column the statement returns as rows it is the text of the result
        // taken, folded or not (ReturnedAsRows). Elsewhere, JSON text in every result is JSON text.
        if (given.Any(r => r.Value.IsLiveJson) && !foldingMoot && !NestsAsTextInForJson(at, scope) && MayNestAsJson(at, scope, JsonContent(given.Select(r => (r.Expression, r.Value))) is (true, not null)) is { } why)
            return NotModelled(at, why);

        if (foldingMoot || given.Any(r => IsJson(r.Value)))
        {
            var (json, content) = JsonContent(given.Select(r => (r.Expression, r.Value)));

            // It is JSON only if every result arrives whole in the type they combine to. An expression around it may cut it by its own
            // type, so where folding leaves that type open the value is unknown (below); where folding is moot nothing reads the type.
            if (json && CombinedText(given, where) is { } whole && !MayChange(given, whole.Type, OneCollation(given, scope)))
            {
                var own = FoldedType(at is FunctionCall ? Folding.None : CaseFolding(at), results, whole.Type, scope).Type;
                if (own is not null || foldingMoot)
                    return new Value(JsonText(content, whole with { Type = own ?? whole.Type }, where), JsonNulls()) { IsTypeJson = ofJson };
            }
        }

        var combined = Chained([.. given.Select(r => (r.Value, r.Expression, where))]);
        if (combined.Type is not { } over)
            return NotModelled(at, combined.Why!); // Never null: a chain without a type says why (Chained).

        // Folded to one result, it may keep that result's own type (FoldedType); CHOOSE is never folded here.
        var folded = FoldedType(at is FunctionCall ? Folding.None : CaseFolding(at), results, over, scope);
        if (folded.Type is not { } type)
            return NotModelled(at, folded.Why!); // Never null: an unknown folded type says why (FoldedType).

        // A result no row takes adds nothing it may be NULL for, its conversion included.
        var because = taken.Select(r => r.Value.NullableBecause)
            .Concat(combined.Converted.Count == given.Count ? combined.Converted.Where((_, i) => taken.Contains(given[i])) : combined.Converted)
            .Concat(results.Where((r, i) => r.Value is null && Reached(i)).Select(r => (EquatableArray<IrNullReason>)[new IrNullReason(IrNullRule.NullLiteral, At(r.Expression).ToString())]))
            .Append(also)
            .Aggregate((EquatableArray<IrNullReason>)[], NullReasons.Join);
        // A CASE whose condition is constant is folded to one result, an int literal then counting its own digits (observed:
        // An_int_constant_counts_its_own_digits_beside_a_decimal); one whose first condition never is, is never folded.
        var value = Typed(type, because, at) with
        {
            Digits = type.Type == BuiltInType.Int && !NeverFoldsToOneResult(at) ? IntDigits.Foldable(given.Select(r => r.Value.Digits)) : IntDigits.OfType,
            Pieces = EitherPieces([.. given.Select(r => r.Expression)], [.. given.Select(r => r.Value)], type, first: false),
        };
        return JoinedSets(taken.Select(r => r.Value), type, where) is { } set && value.Shape is ScalarShape scalar
            ? value with { Shape = scalar with { Type = scalar.Type with { Facets = (scalar.Type.Facets ?? new IrFacets()) with { Values = set } } }, Digits = value.Digits, Pieces = value.Pieces }
            : value;
    }

    /// <summary>A result by its expression, which is one node of the syntax: two results may hold equal values.</summary>
    private sealed class ByExpression : IEqualityComparer<(ScalarExpression Expression, Value Value)>
    {
        public bool Equals((ScalarExpression Expression, Value Value) x, (ScalarExpression Expression, Value Value) y) => ReferenceEquals(x.Expression, y.Expression);

        public int GetHashCode((ScalarExpression Expression, Value Value) obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Expression);
    }

    // ---- CHOOSE ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>CHOOSE(i, a, b, …)</c>: the precedence over its values, as CASE (<see cref="Results(TSqlFragment, List{ValueTuple{ScalarExpression, Value}}, EquatableArray{IrNullReason}, ReadScope, bool[])"/>). NULL when i is, or is below 1
    /// or above the count (<c>out-of-range</c>; observed: Case_without_else_choose_out_of_range_and_nullif_of_equal_values_are_null),
    /// unless i is an integer literal in range or an integer whose bounds (a CHECK's) keep it in range. Its values are not read
    /// as branches: which one is taken is a number, not a condition.
    /// </summary>
    private Value Choose(FunctionCall call, ReadScope scope)
    {
        var count = call.Parameters.Count - 1;
        var index = Expression(call.Parameters[0], scope);
        var results = call.Parameters.Skip(1).Select(p => (p, IsNullLiteral(p) ? null : Expression(p, scope))).ToList();
        var because = InRange(index, call.Parameters[0], count)
            ? index.NullableBecause
            : NullReasons.Join(index.NullableBecause, [new IrNullReason(IrNullRule.OutOfRange, At(call).ToString())]);
        return Results(call, results, because, scope);
    }

    private static bool InRange(Value index, ScalarExpression expression, int count)
    {
        if (LiteralOf(expression) is ({ } literal and IntegerLiteral, var negative))
            return !negative && long.TryParse(literal.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= count;
        if (index.Shape is not ScalarShape { Type.Facets: { Min: { } min, Max: { } max }, BuiltIn.IsInteger: true })
            return false;
        if (!ExactDecimal.TryParse(min.Value, out var low) || !ExactDecimal.TryParse(max.Value, out var high))
            return false;

        // An integer above an exclusive bound is at least the next one: > 0 is >= 1.
        var one = ExactDecimal.Parse("1");
        var ceiling = ExactDecimal.Parse(count.ToString(CultureInfo.InvariantCulture));
        return (min.Inclusive ? low.CompareTo(one) >= 0 : low.CompareTo(ExactDecimal.Parse("0")) >= 0)
            && (max.Inclusive ? high.CompareTo(ceiling) <= 0 : high.CompareTo(ExactDecimal.Parse((count + 1).ToString(CultureInfo.InvariantCulture))) <= 0);
    }

    // ---- NULLIF ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>NULLIF(a, b)</c>: a's value, unchanged, or NULL when a and b compare equal (<c>null-when-equal</c>), so a's type and facts; never
    /// equal when b is the NULL literal. An integer literal a is the smallest integer type that holds it (observed:
    /// Nullif_is_its_first_arguments_type_but_an_integer_literal_is_the_smallest_integer_holding_it). Over JSON text it is that
    /// text or NULL; over live JSON it nests as text in FOR JSON but as JSON in json_object, which is not modelled (observed:
    /// Nullif_over_json_text_is_text_or_null_in_every_context).
    /// </summary>
    private Value NullIf(NullIfExpression nullIf, ReadScope scope)
    {
        if (IsNullLiteral(nullIf.FirstExpression))
            return NotModelled(nullIf, "NULLIF of the NULL literal is an error.");
        var value = Expression(nullIf.FirstExpression, Through(nullIf, nullIf.FirstExpression, scope));
        if (value.Shape is UnknownShape)
            return value;
        var smallest = SmallestInteger(nullIf.FirstExpression);

        // Folded to its first argument or to NULL, an int counts that one's digits, wherever it stands (observed:
        // What_folds_to_an_int_literal_or_to_a_constant_column_counts_its_digits_as_a_query), though not always known here which.
        var digits = Folded(nullIf) is { } folded ? IntDigits.Literal(folded.Null ? 1 : folded.Digits) : DigitsOfNullIf(nullIf, value.Digits);
        if (IsNullLiteral(nullIf.SecondExpression))
        {
            return smallest is not null && LiteralOf(nullIf.FirstExpression) is var (literal, negative)
                ? OwnValue(Typed(smallest, value.NullableBecause, nullIf), NumberValue(literal.Value.TrimStart('+'), negative), literal) with { Digits = digits }
                : value with { Digits = digits };
        }

        if (value.IsLiveJson)
            return NotModelled(nullIf, "over JSON, NULLIF nests as text in FOR JSON but as JSON in json_object (observed), which one shape can't say.").Marked(neverRaw: false, surelyJson: true);

        // NULLIF compares its arguments, and xml can't be compared (305; observed over the catalogue sweep, CatalogueSweepGridTests).
        if (TypeOf(value) is { } xml && xml.Type == BuiltInType.Xml)
            return NotModelled(nullIf, "SQL Server refuses NULLIF of xml, which can't be compared.");

        // Over JSON text it is that text or NULL, text wherever it nests (observed: Nullif_over_json_text_is_text_or_null_in_every_context).
        var because = NullReasons.Join(value.NullableBecause, [new IrNullReason(IrNullRule.NullWhenEqual, At(nullIf).ToString())]);
        if (value.Shape is JsonTextShape)
            return new Value(value.Shape, because);
        if (smallest is not null)
            return Typed(smallest, because, nullIf) with { Digits = digits };
        return value with { NullableBecause = because, Digits = digits };
    }

    /// <summary>Whether <paramref name="first"/>, an integer literal or one cast to int, is another number than the literal <paramref name="second"/>.</summary>
    private static bool DifferAsWritten(ScalarExpression first, ScalarExpression second) =>
        IntegerWritten(first) is { } written && ExactOf(written) is { } a && ExactOf(second) is { } b && a.CompareTo(b) != 0;

    /// <summary>The integer literal <paramref name="expression"/> is, or casts; null for anything else.</summary>
    private static ScalarExpression? IntegerWritten(ScalarExpression expression)
    {
        var written = Strip(expression) switch
        {
            CastCall cast => cast.Parameter,
            ConvertCall { Style: null } convert => convert.Parameter,
            var other => other,
        };
        return LiteralOf(written) is (IntegerLiteral, _) ? written : null;
    }

    /// <summary>
    /// The smallest integer type that holds an integer literal, signed or not, which is the type of a NULLIF whose first argument it
    /// is; null for any other expression, and for an integer that int can't hold, whose type is <c>numeric</c>.
    /// </summary>
    internal static ScalarType? SmallestInteger(ScalarExpression expression)
    {
        if (LiteralOf(expression) is not ({ } literal and IntegerLiteral, var negative)
            || !long.TryParse(literal.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n))
        {
            return null;
        }

        return (negative ? -n : n) switch
        {
            >= byte.MinValue and <= byte.MaxValue => ScalarType.Of(BuiltInType.TinyInt),
            >= short.MinValue and <= short.MaxValue => ScalarType.Of(BuiltInType.SmallInt),
            >= int.MinValue and <= int.MaxValue => ScalarType.Of(BuiltInType.Int),
            _ => null,
        };
    }

    // ---- COALESCE and ISNULL over JSON ----------------------------------------------------------------------------------

    private static bool IsJson(Value value) => value.IsLiveJson || value.Shape is JsonTextShape;

    /// <summary>
    /// What a value built from <paramref name="parts"/> holds as JSON, each written as it is: a live value its shape, JSON text its
    /// content, and a literal that is a JSON document its parsed shape (<see cref="JsonLiterals"/>), not only
    /// <c>'[]'</c> and <c>'{}'</c>. <c>NotJson</c> when a part may not be JSON (a column, a literal that is not a
    /// document); otherwise JSON, its content null when not known (a JSON text of unknown content, or <c>'null'</c>, which is
    /// JSON but not a document). The content is the join of the parts' (<see cref="JsonShapes.Join"/>): <c>'[]'</c> lets
    /// arrays have no items, and shapes that do not join are a union.
    /// </summary>
    private (bool Json, Shape? Content) JsonContent(IEnumerable<(ScalarExpression Expression, Value Value)> parts)
    {
        Shape? content = null;
        var known = true;
        foreach (var (expression, value) in parts)
        {
            Shape shape;
            if (value.IsLiveJson)
            {
                shape = value.Shape;
            }
            else if (value.Shape is JsonTextShape text)
            {
                if (text.Content is null)
                {
                    known = false;
                    continue;
                }

                shape = text.Content;
            }
            else if (LiteralOf(expression) is ({ } literal and StringLiteral, _))
            {
                if (literal.Value.Trim(' ', '\t', '\r', '\n') == "null")
                {
                    known = false;
                    continue;
                }

                shape = JsonLiterals.Parse(literal.Value, literal is StringLiteral { IsNational: true }, At(literal));
                if (shape is UnknownShape)
                    return (false, null);
            }
            else
            {
                return (false, null);
            }

            content = content is null ? shape.Stated() : JsonShapes.Join(content, shape.Stated());
        }

        return (true, known ? content : null);
    }

    /// <summary>
    /// A CASE, IIF, CHOOSE, COALESCE or ISNULL with a result of the type <c>json</c>, which makes the whole <c>json</c>: live JSON of what its
    /// results hold, wherever it nests and whatever the plan folds (observed:
    /// <c>A_choice_of_the_type_json_nests_as_json_in_a_constructor_and_in_for_json</c>).
    /// </summary>
    private Value OfOneTypeJson(TSqlFragment at, IReadOnlyCollection<(ScalarExpression Expression, Value Value)> results, EquatableArray<IrNullReason> because) =>
        HeldAsTypeJson(results, Text(at), At(at)) is { } held
            ? new Value(held, because, IsLiveJson: true) { IsLongJson = true, IsTypeJson = true }
            : NotModelled(at, "one of its results is of the type json, and SQL Server refuses a value beside it that is neither a string, JSON nor a vector (206).");

    /// <summary>
    /// What <paramref name="what"/>, which is of the type <c>json</c> since one of its <paramref name="results"/> is, holds. SQL Server converts each
    /// other result to <c>json</c>, so text beside it is JSON or the call fails (13609), inside TRY_CAST too, and it is never NULL and never written
    /// as it is (observed: <c>Text_that_is_not_json_beside_json_is_an_error_whatever_reads_it_and_never_null</c>): what the whole holds is then not
    /// known, but that it is JSON is (docs/decisions/0252-text-beside-a-value-of-the-type-json-is-json.md). Null where a result is of a type
    /// it isn't converted from (observed: <c>Any_other_type_beside_json_is_refused_and_so_is_isnull_of_text_and_json</c>).
    /// </summary>
    private Shape? HeldAsTypeJson(IReadOnlyCollection<(ScalarExpression Expression, Value Value)> results, string what, SourceLocation at)
    {
        if (JsonContent(results) is (true, var content))
            return content ?? Unsupported(IrUnknownReason.JsonShapeUnknown, $"{what} is of the type json, and what one of its results holds is not known.", at);
        return results.All(r => IsJson(r.Value) || StringOf(r.Value) is not null)
            ? Unsupported(IrUnknownReason.JsonShapeUnknown, $"{what} is of the type json, so SQL Server converts the text beside it to json, which fails where it isn't JSON (13609), and what that text holds is not known.", at)
            : null;
    }

    /// <summary>Why a choice with a result that may be of the type <c>json</c> is not typed.</summary>
    private const string MaybeOfTypeJson = "one of its results may be of the type json, which would make the whole json and nest as JSON (observed), and of any other type it may nest as text.";

    /// <summary>
    /// <c>COALESCE</c> with a JSON argument: text wherever it nests, never live JSON (observed:
    /// Coalesce_over_a_for_json_subquery_nests_as_escaped_text_and_isnull_as_json), nvarchar(max) in a rowset, unless the server
    /// folds it to a live first argument; so it is typed where that argument is never folded (<see cref="NeverFoldedAsJson"/>),
    /// where no live argument can be folded to (<see cref="BuiltFromRows"/>), or where folding doesn't matter. Its content is
    /// what its arguments hold (<see cref="JsonContent"/>), which json_query makes live again. Null as any COALESCE: a FOR JSON
    /// subquery before the fallback is read twice, so <c>COALESCE((SELECT … FOR JSON PATH), '[]')</c> keeps the subquery's
    /// <c>empty-subquery</c> (observed: Coalesce_reads_a_for_json_subquery_twice_so_it_can_be_null_though_its_fallback_is_not).
    /// </summary>
    private Value CoalesceJson(CoalesceExpression coalesce, List<ScalarExpression> arguments, List<Value> values, EquatableArray<IrNullReason> because, ReadScope scope)
    {
        // The server folds COALESCE only to its first argument, so in FOR JSON it is text wherever that is never folded, or wherever
        // no live argument can be folded to. In json_object it is JSON too where its last argument is JSON built here (observed:
        // Coalesce_over_json_built_from_rows_is_text_wherever_it_nests_at_every_level), as a CASE is (MayNestAsJson).
        var live = values.Any(v => v.IsLiveJson);
        var ofJson = Together(arguments.Zip(values, (a, v) => OfTypeJson(a, v, scope)));
        values = [.. values.Select(v => HeldInJson(v, ofJson))];
        if (live && ofJson is true && (!ReferenceEquals(coalesce, scope.FoldingMoot) || JsonContent(arguments.Zip(values)) is not (true, not (null or UnknownShape))))
            return OfOneTypeJson(coalesce, [.. arguments.Zip(values)], because);
        if (live && ofJson is null && !ReferenceEquals(coalesce, scope.FoldingMoot))
            return NotModelled(coalesce, MaybeOfTypeJson);
        if (live && !ReferenceEquals(coalesce, scope.FoldingMoot) && !LastResultConstant(arguments[^1]))
        {
            return NotModelled(coalesce, "over JSON, COALESCE nests as JSON in json_object where its last argument is JSON built here (observed), "
                + "and as text in FOR JSON, which one shape can't say.");
        }

        if (live && !ReferenceEquals(coalesce, scope.FoldingMoot) && !NeverFoldedAsJson(arguments[0], scope)
            && arguments.Where((a, i) => values[i].IsLiveJson && !BuiltFromRows(a, scope)).Any())
        {
            return NotModelled(coalesce, "over JSON, COALESCE nests as JSON where the server folds it to its first argument, which it can when that "
                + "is not JSON built from a table's rows (a FOR JSON or json_arrayagg subquery, json_object; observed).");
        }
        var (json, content) = JsonContent(arguments.Zip(values));
        if (values.Where((v, i) => !IsJson(v) && TypeOf(v) is not { IsString: true }).Any())
            return NotModelled(coalesce, "COALESCE of JSON and a value that is not a string is not modelled.");
        var parts = arguments.Zip(values).ToList();
        if (CombinedText(parts, At(coalesce)) is not { } whole)
            return NotModelled(coalesce, "the type of COALESCE over JSON and these strings is not modelled.");
        var folded = FoldedType(CoalesceFolding(arguments, endsBare: IsNullLiteral(coalesce.Expressions[^1])), [.. parts.Select(p => (p.First, (Value?)p.Second))], whole.Type, scope);
        if (folded is (null, { } why) && !ReferenceEquals(coalesce, scope.FoldingMoot))
            return NotModelled(coalesce, why);
        var type = folded.Type ?? whole.Type;
        if (json && !MayChange(parts, whole.Type, OneCollation(parts, scope)))
            return new Value(JsonText(content, whole with { Type = type }, At(coalesce)), because) { IsTypeJson = ofJson };
        return whole.IsKnown ? Typed(type, because, coalesce) : NotModelled(coalesce, "whether COALESCE cuts a longer string beside this JSON depends on the JSON's own type, which isn't known here.");
    }

    /// <summary>
    /// <c>ISNULL(a, b)</c> with a JSON and maybe null. Over a of the type <c>json</c> it is of that type (<see cref="OfOneTypeJson"/>). Else ISNULL
    /// takes a's JSON-ness: over live JSON it is live, and b is written into the JSON as it is, unchecked (observed: Isnull_writes_its_fallback_into_the_json_as_it_is), so only a b that is JSON
    /// is modelled: a literal that is a JSON document (<c>'[1]'</c> is <c>[1]</c>, observed in
    /// Under_json_query_coalesce_case_and_isnull_with_a_json_literal_give_the_json_of_the_branch_taken; <c>'[1]x'</c> is not
    /// JSON), or a live JSON value or JSON text whose content is known; <c>'null'</c> is JSON null that is not SQL NULL, so a key
    /// holding it is never left out, which is not modelled. Over JSON text (WITHOUT_ARRAY_WRAPPER) it is text. It reads a once, so it is
    /// NULL only when b is too: b's reasons say why.
    /// </summary>
    private Value IsNullJson(FunctionCall call, ScalarExpression a, Value first, ScalarExpression b, Value second, ReadScope scope)
    {
        if (second.Shape is UnknownShape)
            return second;
        second = HeldInJson(second, OfTypeJson(a, first, scope));

        // A value of the type json: b is converted to it, never cut and never written as it is.
        if (first.IsLiveJson && OfTypeJson(a, first, scope) is true)
            return OfOneTypeJson(call, [(a, first), (b, second)], second.NullableBecause);
        var (json, content) = JsonContent([(a, first), (b, second)]);

        // b is converted to a's type, whatever that is: cut to its length, and changed to its code page (MayChange).
        var type = TextOf(first) ?? new(ShortNational, IsKnown: false);
        var kept = json && !MayChange(b, second, type.Type, PlainCollation(a, scope) && PlainCollation(b, scope));
        if (first.IsLiveJson)
        {
            return kept && content is not null
                ? new Value(content, second.NullableBecause, IsLiveJson: true) { IsLongJson = first.IsLongJson, IsTypeJson = first.IsTypeJson }
                : NotModelled(call, "ISNULL writes its fallback into JSON held as text as it is; only '[]', '{}' or JSON that is surely no longer than its first argument's type is modelled.");
        }

        if (kept)
            return new Value(JsonText(content, type, At(call)), second.NullableBecause);
        return type.IsKnown ? Typed(type.Type, second.NullableBecause, call) : NotModelled(call, "whether ISNULL cuts its fallback depends on the type of the JSON before it, which isn't known here.");
    }
}
