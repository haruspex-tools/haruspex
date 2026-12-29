using System.Globalization;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// What SQL Server folds to a constant, where the answer changes a type. Constant folding (rewriting an expression whose value
// the compiler can work out into that value) happens twice, with different reach, and each changes something different:
//
// - When the server derives a column's type, it counts an int it folds to a literal by the literal's own digits beside a
//   decimal. It folds only expressions over literals; a column (even a derived table's literal), a variable, a parameter or
//   a subquery is never folded there, and OPTION (RECOMPILE) changes nothing.
// - When it decides whether a value nests as JSON or as escaped text, the plan matters: a derived table's json_query of a
//   literal is folded through, and with OPTION (RECOMPILE) a parameter's value is too. Only JSON built from a table's rows,
//   and conditions on a table's columns, are never folded there.
//
// Each rule below was observed at every compatibility level from 130 to 170, with and without OPTION (RECOMPILE)
// (FoldingObservationTests in the differential tests). README.md in this folder, "What the server folds", explains them, and
// decision 0088 says why only these are modelled.
internal sealed partial class Typer
{
    // ---- when the server derives a type ---------------------------------------------------------------------------------

    /// <summary>
    /// Whether the server never folds <paramref name="expression"/> to a constant when it derives a type: a column of any
    /// source (a derived table's literal column too, but not one that is only NULL), a variable or parameter, or a subquery (observed:
    /// <c>Only_expressions_over_literals_are_folded_when_a_type_is_derived</c>). Anything else may be.
    /// </summary>
    private bool NeverConstant(ScalarExpression expression) =>
        Strip(expression) is ColumnReferenceExpression { ColumnType: ColumnType.Regular } or VariableReference or ScalarSubquery && !IsNullOrNullColumn(expression);

    /// <summary>
    /// Whether the server never folds <paramref name="condition"/> to TRUE or FALSE when it derives a type: a comparison,
    /// <c>IS NULL</c>, <c>IN</c>, <c>LIKE</c> or <c>BETWEEN</c> over a value never constant and literals other than NULL, or
    /// <c>NOT</c>, <c>AND</c> and <c>OR</c> of such conditions, even a contradiction (observed:
    /// <c>A_condition_on_a_column_is_never_folded_but_one_with_a_constant_or_null_may_be</c>). A comparison with NULL, and
    /// <c>OR 1 = 1</c>, are folded.
    /// </summary>
    private bool NeverConstant(BooleanExpression condition) => condition switch
    {
        BooleanParenthesisExpression parenthesis => NeverConstant(parenthesis.Expression),
        BooleanNotExpression not => NeverConstant(not.Expression),
        BooleanBinaryExpression binary => NeverConstant(binary.FirstExpression) && NeverConstant(binary.SecondExpression),
        BooleanComparisonExpression comparison => Operands(comparison.FirstExpression, comparison.SecondExpression),
        BooleanIsNullExpression isNull => NeverConstant(isNull.Expression),
        InPredicate { Subquery: null } inList => NeverConstant(inList.Expression) && inList.Values.All(NotNullOperand),
        LikePredicate like => NeverConstant(like.FirstExpression) && NotNullOperand(like.SecondExpression) && (like.EscapeExpression is null || NotNullOperand(like.EscapeExpression)),
        BooleanTernaryExpression between => NeverConstant(between.FirstExpression) && NotNullOperand(between.SecondExpression) && NotNullOperand(between.ThirdExpression),
        _ => false,
    };

    private bool Operands(ScalarExpression first, ScalarExpression second) =>
        NotNullOperand(first) && NotNullOperand(second) && (NeverConstant(first) || NeverConstant(second));

    /// <summary>A value never constant, or a literal other than NULL: an operand that can't make a condition fold.</summary>
    private bool NotNullOperand(ScalarExpression expression) =>
        NeverConstant(expression) || (LiteralOf(expression) is ({ } literal, _) && literal is not NullLiteral);

    /// <summary>
    /// Whether the server never folds a CASE or IIF to one of its results when it derives a type: its first condition is never
    /// constant, so which result is taken is known only per row (observed:
    /// <c>Only_expressions_over_literals_are_folded_when_a_type_is_derived</c>; a later constant condition doesn't fold it).
    /// </summary>
    private bool NeverFoldsToOneResult(TSqlFragment at) => at switch
    {
        SearchedCaseExpression searched => NeverConstant(searched.WhenClauses[0].WhenExpression),
        SimpleCaseExpression simple => NeverConstant(simple.InputExpression),
        IIfCall iif => NeverConstant(iif.Predicate),
        _ => false,
    };

    /// <summary>
    /// The digits the server counts in arithmetic for <c>NULLIF(a, b)</c> whose arguments are literals or such NULLIFs, which it
    /// folds, however deep, to <c>a</c>'s integer, or to NULL (one digit) when the two are equal or <c>a</c> folds to NULL; null
    /// for any other expression (observed: <c>Nullif_of_two_literals_is_folded_and_outside_arithmetic_a_tinyint_counts_its_types_digits</c>).
    /// </summary>
    private int? FoldedNullIfDigits(ScalarExpression expression) =>
        FoldsTo(expression) is NullIfExpression && Folded(expression) is { } folded ? (folded.Null ? 1 : folded.Digits) : null;

    /// <summary>
    /// The integer constant <paramref name="expression"/> folds to: an integer literal, signed, or a NULLIF of such constants;
    /// NULL when a NULLIF's arguments are equal or its first is NULL. Null when it is anything else.
    /// </summary>
    private (bool Null, decimal Value, int Digits)? Folded(ScalarExpression expression)
    {
        expression = FoldsTo(expression);
        if (IntegerLiteralOf(expression) is var (literal, negative) && NumberOf(expression) is { } number)
            return (false, number, IntDigits.CountOf(literal.Value, negative));
        if (Strip(expression) is not NullIfExpression nullIf || Folded(nullIf.FirstExpression) is not { } a)
            return null;
        if (a.Null)
            return a;

        // A string that is not a number fails the comparison (245), so no value comes back and either count holds.
        decimal? b;
        if (IsDroppedFor(nullIf))
            b = null;
        else if (Folded(nullIf.SecondExpression) is { } inner)
            b = inner.Null ? null : inner.Value;
        else if (NumberOf(nullIf.SecondExpression) is { } value)
            b = value;
        else if (LiteralOf(nullIf.SecondExpression) is ({ } text and StringLiteral, false))
            b = decimal.TryParse(text.Value.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
        else
            return null;
        return b == a.Value ? (true, 0, 1) : a;
    }

    /// <summary>
    /// What <paramref name="expression"/> is to the server, through what it drops: parentheses, a plus sign, a NULLIF of a column and a constant
    /// NULL (<see cref="IsDroppedFor"/>), and a <c>COALESCE</c> that constants decide, for the argument they pick, as <c>COALESCE(NULL, a)</c> is <c>a</c> (observed:
    /// <c>What_folds_to_an_int_literal_or_to_a_constant_column_counts_its_digits_as_a_query</c>).
    /// </summary>
    private ScalarExpression FoldsTo(ScalarExpression expression)
    {
        var stripped = Strip(expression);
        if (stripped is UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive } plus && LiteralOf(plus) is null)
            return FoldsTo(plus.Expression);
        if (stripped is NullIfExpression nullIf && IsDroppedFor(nullIf) && FoldsTo(nullIf.FirstExpression) is ColumnReferenceExpression column)
            return column;
        if (stripped is not CoalesceExpression coalesce)
            return stripped;
        var arguments = coalesce.Expressions.Where(e => !IsNullLiteral(e)).ToList();
        if (arguments.Count == 1)
            return FoldsTo(arguments[0]);
        return arguments.Count > 0 && CoalesceFolding(arguments, endsBare: IsNullLiteral(coalesce.Expressions[^1])) is { Kind: Folds.Known, Result: var taken }
            ? FoldsTo(arguments[taken])
            : stripped;
    }

    /// <summary>
    /// Whether <paramref name="expression"/> is a column to the server (<see cref="FoldsTo"/>), or a cast of one that isn't only NULL: inside an expression an int
    /// one counts its type's digits, though the column holds one literal.
    /// </summary>
    private bool IsOfAColumn(ScalarExpression expression) => FoldsTo(expression) switch
    {
        ColumnReferenceExpression => true,
        CastCall cast => OfTyped(cast.Parameter),
        ConvertCall convert => OfTyped(convert.Parameter),
        TryCastCall cast => OfTyped(cast.Parameter),
        TryConvertCall convert => OfTyped(convert.Parameter),
        _ => false,
    };

    private bool OfTyped(ScalarExpression operand) => !IsNullOrNullColumn(FoldsTo(operand)) && IsOfAColumn(operand);

    /// <summary>
    /// Whether <paramref name="expression"/> is a NULLIF over an integer literal that the server may fold in arithmetic but
    /// <see cref="Folded"/> can't work out: its second argument is not a literal or such a NULLIF, yet may be constant.
    /// </summary>
    private bool NullIfMayFold(ScalarExpression expression) =>
        Strip(expression) is NullIfExpression nullIf && FoldedNullIfDigits(expression) is null && LiteralRooted(nullIf.FirstExpression)
        && !NeverConstant(nullIf.SecondExpression);

    /// <summary>
    /// Whether the server takes <paramref name="nullIf"/> as its first argument alone, which counts what it does by itself, because the second is a NULL constant
    /// (observed: <c>A_nullif_with_a_null_constant_is_its_first_argument_and_a_null_one_counts_one_digit</c>). A NULL that a column with a type holds isn't one
    /// here, though a column that is only NULL is, so where a column is written in any other second, false is "not known to be".
    /// </summary>
    private bool IsDroppedFor(NullIfExpression nullIf) =>
        IsNullConstant(nullIf.SecondExpression) && (IsNullLiteral(nullIf.SecondExpression) || !ColumnMentions.In(nullIf.SecondExpression));

    /// <summary>
    /// The digits of a NULLIF that isn't two literals: its first argument's where that or the second is a NULL constant (<see cref="IsDroppedFor"/>), an int's 10
    /// where the server doesn't fold it, and either where which it does isn't worked out here.
    /// </summary>
    private IntDigits DigitsOfNullIf(NullIfExpression nullIf, IntDigits first)
    {
        var own = IsVariableOrSubquery(nullIf.FirstExpression) ? IntDigits.OfType : first;
        // Two constants that are different numbers fold to the first.
        if (IsDroppedFor(nullIf) || IsNullConstant(nullIf.FirstExpression) || DifferAsWritten(nullIf.FirstExpression, nullIf.SecondExpression))
            return own;
        var firstStays = IsNeverComputed(nullIf.FirstExpression);
        if (firstStays && IsNoNullConstant(nullIf.SecondExpression))
            return IntDigits.OfType;
        if (!IsNeverComputed(nullIf.SecondExpression))
            return firstStays ? IntDigits.Between(own.Least, 10) : IntDigits.Unknown;
        return IntegerWritten(nullIf.FirstExpression) is not null ? IntDigits.OfType : IntDigits.Between(own.Least, 10);
    }

    /// <summary>
    /// Whether the server never folds <paramref name="nullIf"/> to NULL: its first argument is never computed when a type is derived, or it is a number as written
    /// and the second is never computed or another number.
    /// </summary>
    private bool NeverFoldedToNull(NullIfExpression nullIf) =>
        IsNeverComputed(nullIf.FirstExpression) || DifferAsWritten(nullIf.FirstExpression, nullIf.SecondExpression)
        || (IntegerWritten(nullIf.FirstExpression) is not null && IsNeverComputed(nullIf.SecondExpression));

    /// <summary>
    /// Whether the server never works <paramref name="expression"/> out when it derives a type: it is never constant, or never folded, or reads the time or a value of
    /// the session (<see cref="SessionReadFinder"/>).
    /// </summary>
    private bool IsNeverComputed(ScalarExpression expression) =>
        NeverConstant(expression) || NeverFolded(expression) || SessionReadFinder.Computes(expression);

    private bool IsNoNullConstant(ScalarExpression expression) =>
        IsNeverComputed(expression) || (LiteralOf(expression) is ({ } literal, _) && literal is not NullLiteral);

    /// <summary>Whether <paramref name="expression"/> is a variable or a subquery, never folded alone or not (observed: <c>Only_expressions_over_literals_are_folded_when_a_type_is_derived</c>).</summary>
    private bool IsVariableOrSubquery(ScalarExpression expression) =>
        Strip(expression) is ScalarSubquery || (Strip(expression) is VariableReference variable && InlinedAs(variable) == InlinedVariable.NeverFolded);

    private static bool IsShortInteger(ScalarType type) => type.Type.IsAnyOf(BuiltInType.SmallInt, BuiltInType.TinyInt);

    /// <summary>
    /// Whether <paramref name="expression"/> is the NULL literal cast to a type, however many times to the same one, which arithmetic counts one digit
    /// for where that is <c>smallint</c> or <c>tinyint</c>; anywhere else, and cast from another type, it counts its type's (observed:
    /// <c>A_null_and_a_nullif_of_constants_count_one_digit_in_arithmetic_whatever_integer_they_are</c>).
    /// </summary>
    private bool IsNullCastToOneType(ScalarExpression expression)
    {
        SqlDataTypeOption? only = null;
        while (true)
        {
            var (type, inner) = CastFrom(FoldsTo(expression));
            if (inner is null)
                return only is not null && IsNullOrNullColumn(FoldsTo(expression));
            if (type is not null)
            {
                if (type is not SqlDataTypeReference { SqlDataTypeOption: var option } || (only is { } before && before != option))
                    return false;
                only = option;
            }

            expression = inner;
        }
    }

    /// <summary>What a cast or a conversion without a style takes, with the type it gives, and what a NULLIF gives back, with none; nulls for anything else.</summary>
    private static (DataTypeReference? Type, ScalarExpression? Inner) CastFrom(ScalarExpression expression) => expression switch
    {
        CastCall cast => (cast.DataType, cast.Parameter),
        ConvertCall { Style: null } convert => (convert.DataType, convert.Parameter),
        TryCastCall cast => (cast.DataType, cast.Parameter),
        TryConvertCall { Style: null } convert => (convert.DataType, convert.Parameter),
        NullIfExpression nullIf => (null, nullIf.FirstExpression),
        _ => (null, null),
    };

    /// <summary>
    /// Whether arithmetic may count one digit for a <c>smallint</c> or <c>tinyint</c> value because the server folds it to NULL, by a rule not worked out here:
    /// a NULL constant of another form than <see cref="IsNullCastToOneType"/>, or a NULLIF whose arguments may be equal constants.
    /// </summary>
    private bool MayCountANull(Value value, ScalarExpression expression) =>
        TypeOf(value) is { } type && IsShortInteger(type) && !IsNullCastToOneType(expression) && FoldedNullIfDigits(expression) is null
        && (FoldsTo(expression) is NullIfExpression nullIf ? !NeverFoldedToNull(nullIf) : FoldsTo(expression) is not ColumnReferenceExpression && IsNullConstant(expression));

    private static bool LiteralRooted(ScalarExpression expression) =>
        IntegerLiteralOf(expression) is not null || (Strip(expression) is NullIfExpression nullIf && LiteralRooted(nullIf.FirstExpression));

    // ---- when the server decides whether a value nests as JSON ----------------------------------------------------------

    /// <summary>
    /// Whether <paramref name="expression"/> is JSON the server builds from rows, which it never folds to a constant JSON
    /// value: a FOR JSON subquery, even without FROM; <c>json_arrayagg</c> or <c>json_objectagg</c>, even of a literal; a
    /// subquery of one of those, cast or converted to <c>nvarchar(max)</c>; <c>json_query</c> of one; and <c>json_object</c>
    /// or <c>json_array</c> of a value that is or of a stored column (observed:
    /// <c>Coalesce_over_json_built_from_rows_is_text_wherever_it_nests_at_every_level</c>). Each is <c>nvarchar(max)</c>: JSON
    /// of a shorter type stays JSON through COALESCE, CASE and NULLIF (observed:
    /// <c>Json_of_a_type_shorter_than_max_stays_json_through_case_and_coalesce</c>), so <c>json_query</c> of a column, whose type
    /// is the column's, is not one. A column of a derived table, CTE or view, a variable or a parameter may be folded (a derived
    /// table's <c>json_query(N'[1]')</c> is), so none is.
    /// </summary>
    /// <param name="expression">The expression.</param>
    /// <param name="scope">Where its columns are bound; null inside a subquery, whose columns are not read here.</param>
    private bool BuiltFromRows(ScalarExpression expression, ReadScope? scope) => Strip(expression) switch
    {
        ScalarSubquery subquery when ForOf(subquery.QueryExpression) is JsonForClause => true,
        ScalarSubquery { QueryExpression: QuerySpecification { SelectElements: [SelectScalarExpression only] } } => BuiltFromRows(only.Expression, null),
        CastCall cast => IsMaxString(cast.DataType) && BuiltFromRows(cast.Parameter, scope),
        ConvertCall { Style: null } convert => IsMaxString(convert.DataType) && BuiltFromRows(convert.Parameter, scope),
        FunctionCall { CallTarget: null, OverClause: null } call when BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Aggregate) is { } aggregate
            && (aggregate == AggregateFunctions.JsonArrayAgg || aggregate == AggregateFunctions.JsonObjectAgg) => true,
        // json_query WITH ARRAY WRAPPER is unknown (JsonQueryCall), so none of these rules reads it as json_query of its argument.
        FunctionCall { CallTarget: null, Parameters: [var inner], WithArrayWrapper: false } call when BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) == ScalarFunctions.JsonQuery =>
            BuiltFromRows(inner, scope),
        FunctionCall { CallTarget: null } call when IsTextConstructor(call) =>
            call.JsonParameters.Select(p => p.JsonValue).Concat(call.Parameters).Any(v => BuiltFromRows(v, scope) || StoredColumn(v, scope)),
        _ => false,
    };

    private static bool IsMaxString(DataTypeReference type) =>
        type is SqlDataTypeReference { SqlDataTypeOption: SqlDataTypeOption.NVarChar or SqlDataTypeOption.VarChar, Parameters: [MaxLiteral] };

    /// <summary>
    /// <c>json_object</c> or <c>json_array</c>, not <c>RETURNING json</c>: JSON of type <c>nvarchar(max)</c>, but where a value given to it is
    /// of the type <c>json</c> (<see cref="Value.IsTypeJson"/>), which the rules that ask this rule out first.
    /// </summary>
    private static bool IsTextConstructor(FunctionCall call) =>
        call.CallTarget is null && call.ReturnType is not { Count: > 0 }
        && BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) is { } scalar
        && (scalar == ScalarFunctions.JsonObject || scalar == ScalarFunctions.JsonArray);

    /// <summary>
    /// Whether <paramref name="expression"/> is JSON of type <c>nvarchar(max)</c>, which makes a CASE over it text rather than
    /// JSON where it is never folded: JSON built from rows, <c>json_object</c> or <c>json_array</c>, or <c>json_query</c> of one.
    /// </summary>
    private bool MaxJson(ScalarExpression expression, ReadScope scope) => NeverFoldedAsJson(expression, scope)
        || (Strip(expression) is FunctionCall { CallTarget: null, Parameters: [var inner], WithArrayWrapper: false } call
            && BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) == ScalarFunctions.JsonQuery && MaxJson(inner, scope));

    /// <summary>Whether <paramref name="expression"/> reads a stored column of a table, never a constant, nor computed from one.</summary>
    private bool StoredColumn(ScalarExpression expression, ReadScope? scope) =>
        scope is not null && Strip(expression) is ColumnReferenceExpression { ColumnType: ColumnType.Regular } column
        && binder.Resolve(column, scope.Bound) is TableColumn { Column.IsComputed: false };

    /// <summary>
    /// Whether <paramref name="expression"/> nests as text however the plan folds it, as the first argument of a COALESCE or a
    /// query of a UNION: JSON built from rows (<see cref="BuiltFromRows"/>), or a <c>json_object</c> or <c>json_array</c>,
    /// which come out as text even of constants (observed:
    /// <c>Case_iif_choose_and_coalesce_over_json_are_text_unless_the_server_folds_them_to_one_branch</c>,
    /// <c>A_union_over_json_built_from_rows_is_text_in_every_row</c>).
    /// </summary>
    private bool NeverFoldedAsJson(ScalarExpression expression, ReadScope scope) =>
        BuiltFromRows(expression, scope) || (Strip(expression) is FunctionCall call && IsTextConstructor(call));

    /// <summary>
    /// Whether a CASE or IIF over JSON is directly a column of a FOR JSON query, PATH or AUTO, and nests there as text whatever the
    /// plan. FOR JSON decides how a column nests when it derives the column's type, before the plan folds a parameter's value
    /// under OPTION (RECOMPILE) or a column it proves never NULL, and there a last result of JSON built here doesn't make it JSON
    /// (observed:
    /// <c>A_case_directly_a_column_of_for_json_is_text_wherever_its_first_condition_is_not_folded_when_the_type_is_derived</c>,
    /// <c>A_case_directly_a_column_of_for_json_is_text_in_a_nested_path_a_function_and_a_batch</c>). So it is text where the
    /// server never folds it when it derives a type (<see cref="NeverFoldsToOneResult"/>) and a result is JSON of type
    /// <c>nvarchar(max)</c> (<see cref="MaxJson"/>). A set operation's FOR is on the set operation, not on its last query, in a
    /// statement, and anywhere else SQL Server refuses it (1086), or it is that query's alone, so the query's own FOR says it.
    /// </summary>
    private bool NestsAsTextInForJson(TSqlFragment at, ReadScope scope) =>
        scope.Query is { ForClause: JsonForClause } query
        && query.SelectElements.Any(e => e is SelectScalarExpression scalar && ReferenceEquals(Strip(scalar.Expression), at))
        && NeverFoldsToOneResult(at)
        && ResultsOf(at).Any(r => MaxJson(r, scope));

    /// <summary>
    /// Whether a CASE or IIF over JSON is directly a column the statement returns as rows, where folding can't change the text
    /// (<see cref="ReadScope.ReturnedAsRows"/>): whether or not the server folds it, its value is the text of the result taken,
    /// so it is JSON text of what its results hold (observed:
    /// <c>A_case_directly_a_column_the_statement_returns_as_rows_is_the_same_text_whether_or_not_the_server_folds_it</c>).
    /// </summary>
    private static bool ReturnedAsRows(TSqlFragment at, ReadScope scope) =>
        at is SearchedCaseExpression or SimpleCaseExpression or IIfCall && IsColumnReturned(at, scope);

    /// <summary>Whether an expression is directly a column of the query whose rows the statement returns as rows (<see cref="ReadScope.ReturnedAsRows"/>).</summary>
    private static bool IsColumnReturned(TSqlFragment at, ReadScope scope) =>
        scope.ReturnedAsRows is { } query && ReferenceEquals(scope.Query, query)
        && query.SelectElements.Any(e => e is SelectScalarExpression scalar && ReferenceEquals(Strip(scalar.Expression), at));

    /// <summary>
    /// Whether a CASE or IIF over JSON is directly a value <c>json_object</c> or <c>json_array</c> writes
    /// (<see cref="ReadScope.WrittenAsJson"/>), its last result JSON of type <c>nvarchar(max)</c> built here (<see cref="MaxJson"/>) and
    /// every result JSON or the NULL literal. It nests there as JSON whatever the plan, unless <see cref="WrittenAsText"/> says otherwise.
    /// A string literal result is written in as it is unless the CASE is folded to it, when it is a string; the JSON aggregates
    /// nest such a CASE as text unless it is folded; and <c>json_modify</c> nests it as JSON or as text as the plan decides
    /// (over a whole table, or under a filter, a join or TOP); so none of them is typed here.
    /// </summary>
    private bool NestsAsJsonWhereWritten(TSqlFragment at, IEnumerable<(ScalarExpression Expression, Value? Value)> results, ReadScope scope) =>
        ReferenceEquals(at, scope.WrittenAsJson)
        && Branches(at) is (_, _, { } last)
        && MaxJson(last, scope)
        && results.All(r => r.Value is null || r.Value.IsLiveJson);

    /// <summary>
    /// Why a CASE that <see cref="NestsAsJsonWhereWritten"/> takes may be written as text all the same; null where it never is. It is text in a
    /// query without a FROM clause, unless the server folds it to one result or a result is a subquery. And it is text where the server
    /// folds it to JSON of a type shorter than <c>nvarchar(max)</c>, so such a result counts only where no condition is ever folded
    /// (observed: <c>A_case_over_max_json_is_text_in_a_constructor_of_a_query_without_from_unless_it_is_folded_or_a_result_is_a_subquery</c>,
    /// <c>A_case_whose_last_result_is_max_json_is_json_in_a_constructor_unless_the_plan_folds_it_to_a_short_one</c>).
    /// </summary>
    private string? WrittenAsText(TSqlFragment at, ReadScope scope)
    {
        const string Remedy = "; json_query around it makes it JSON wherever it nests.";
        var results = ResultsOf(at).ToList();
        if (scope.Query is not { FromClause: not null } && !results.Any(r => Strip(r) is ScalarSubquery))
            return "in a query without a FROM clause, json_object and json_array write it as text unless the server folds it to one result (observed)" + Remedy;
        return results.FirstOrDefault(r => MayBeShort(r, scope)) is { } first && !NeverFoldedByThePlan(at, scope)
            ? $"json_object and json_array write it as text where the server folds it to {Text(first)}, which may be of a type shorter than nvarchar(max) (observed)" + Remedy
            : null;
    }

    /// <summary>Whether <paramref name="result"/>, which is JSON not of the type <c>json</c> or the NULL literal, may be JSON of a type shorter than <c>nvarchar(max)</c>.</summary>
    private bool MayBeShort(ScalarExpression result, ReadScope scope) =>
        !IsNullLiteral(result) && !MaxJson(result, scope)
        && !(ConvertedTo(result) is { IsMax: true } type && type.Type == BuiltInType.NVarChar);

    /// <summary>
    /// Whether the plan never folds a CASE to one result: every condition compares a stored column with a literal other than NULL, or tests
    /// one for NULL, but for what <see cref="FoldedNotNull"/> and <see cref="FoldedNull"/> find may be folded.
    /// </summary>
    private bool NeverFoldedByThePlan(TSqlFragment at, ReadScope scope) =>
        Branches(at) is var (conditions, _, _) && conditions.All(c => OnStoredColumns(c, scope)) && FoldedNotNull(at, conditions) is null
        && FoldedNull(conditions, scope) is null;

    /// <summary>
    /// The <c>IS NOT NULL</c> among <paramref name="conditions"/> that the plan may fold to TRUE, and what is known of the query's level
    /// (<see cref="QueryLevels"/>); null where there is none, or the level is known to be <see cref="NotNullNeverFoldedLevel"/> or above.
    /// </summary>
    private (BooleanExpression Test, string Level)? FoldedNotNull(TSqlFragment at, IReadOnlyList<BooleanExpression> conditions) =>
        conditions.FirstOrDefault(TestsNotNull) is { } test && summaries.Levels.Folding(at, source) is var query && query.Level is not >= NotNullNeverFoldedLevel
            ? (test, query.Why ?? LevelGiven())
            : null;

    /// <summary>
    /// The <c>IS NULL</c> among <paramref name="conditions"/> that the plan may fold to TRUE; null where there is none. It folds one of a column
    /// it knows an outer join gives no row for: at level 170 where the WHERE keeps only the rows without a match (<c>LEFT JOIN … WHERE t.id IS
    /// NULL</c>), and from level 150, or 140 under OPTION (RECOMPILE), where the join can't match. Which the optimiser finds is not modelled, so
    /// every such test of a column on an optional side counts, unless a filter proves its row matched
    /// (observed: <c>Is_null_of_a_column_of_an_outer_join_without_a_match_is_folded_and_the_case_nests_as_its_result_does</c>,
    /// <c>Is_null_of_a_stored_column_is_not_folded_where_its_row_is_there</c>).
    /// </summary>
    private BooleanExpression? FoldedNull(IReadOnlyList<BooleanExpression> conditions, ReadScope scope) => conditions.FirstOrDefault(c => TestsNullOfNoRow(c, scope));

    private bool TestsNullOfNoRow(BooleanExpression condition, ReadScope scope) => condition switch
    {
        BooleanParenthesisExpression parenthesis => TestsNullOfNoRow(parenthesis.Expression, scope),
        BooleanIsNullExpression { IsNot: false } isNull => Strip(isNull.Expression) is ColumnReferenceExpression column
            && binder.Resolve(column, scope.Bound) is TableColumn { Source: { Optional: not null } source } && !scope.Facts.Matched(source),
        _ => false,
    };

    /// <summary>The results of a CASE, simple or searched, or of an IIF, the NULL literal among them; none for anything else.</summary>
    private static IEnumerable<ScalarExpression> ResultsOf(TSqlFragment at) => at switch
    {
        SearchedCaseExpression searched => searched.WhenClauses.Select(w => w.ThenExpression).Append(searched.ElseExpression).OfType<ScalarExpression>(),
        SimpleCaseExpression simple => simple.WhenClauses.Select(w => w.ThenExpression).Append(simple.ElseExpression).OfType<ScalarExpression>(),
        IIfCall iif => [iif.ThenExpression, iif.ElseExpression],
        _ => [],
    };

    /// <summary>
    /// The compatibility level from which the server never folds <c>IS NOT NULL</c> of a column it can prove is never NULL. Below
    /// it, under OPTION (RECOMPILE), it folds the test to TRUE where the column is declared NOT NULL, a CHECK keeps
    /// it from NULL, or a WHERE or a join rejects NULL (observed:
    /// <c>A_column_proved_not_null_is_folded_in_is_not_null_at_levels_130_to_150_under_recompile_and_then_nests_as_json_outside_for_json</c>
    /// and, from level 100, <c>A_case_on_is_not_null_of_a_column_proved_not_null_nests_as_json_under_recompile_at_every_level_below_160</c>).
    /// Which proofs the optimiser finds is not modelled, so every such test counts, at a level not known to be this or above.
    /// </summary>
    private const int NotNullNeverFoldedLevel = 160;

    /// <summary>
    /// Why a CASE, IIF or CHOOSE over JSON may nest as JSON in FOR JSON or in <c>json_object</c>, <c>json_array</c>,
    /// <c>json_modify</c> or the JSON aggregates; null where it nests as text in all of them, whatever the plan. It does when every
    /// condition compares a stored column of a table with a literal other than NULL, or tests it for NULL, so the server never
    /// folds it to one result; one of its results is JSON of type <c>nvarchar(max)</c> (<see cref="MaxJson"/>), since of a
    /// shorter type it stays JSON; and its last result is absent, NULL, a string literal or <c>json_query</c> of one, since
    /// <c>json_object</c> and <c>json_array</c> nest one whose last result is JSON built here as JSON, and <c>json_modify</c> may.
    /// Each reason says which of these fails, and, when <paramref name="remedied"/> (every result is JSON, NULL or a literal that
    /// is a JSON document, so <c>json_query</c> of any of them is not error 13609), that <c>json_query</c> around it makes it JSON
    /// wherever it nests (observed:
    /// <c>A_case_the_plan_may_fold_nests_as_json_in_a_constructor_and_a_functions_column_as_its_reader_nests_it</c>,
    /// <c>A_case_over_json_on_a_tables_column_is_text_where_its_last_result_is_null_or_a_literal</c>). <c>IS NOT NULL</c> counts
    /// only where the query's level (<see cref="QueryLevels"/>) is known to be <see cref="NotNullNeverFoldedLevel"/> or above, and
    /// <c>IS NULL</c> not of a column an outer join may give no row for (<see cref="FoldedNull"/>).
    /// </summary>
    private string? MayNestAsJson(TSqlFragment at, ReadScope scope, bool remedied)
    {
        var remedy = remedied ? "; json_query around it makes it JSON wherever it nests." : ".";
        if (at is FunctionCall)
        {
            return "over JSON, CHOOSE nests as JSON in json_object, json_array and json_modify where the server folds its index: a literal at "
                + "compatibility level 150 and above, and a parameter or a variable under OPTION (RECOMPILE) (observed)" + remedy;
        }

        if (Branches(at) is not var (conditions, results, last) || !conditions.All(c => OnStoredColumns(c, scope)))
        {
            return "over JSON it nests as JSON in json_object, json_array, json_modify and the JSON aggregates where the server folds it to one "
                + "result, as it may a condition on anything but a table's column against a literal: it folds one on a parameter or a variable "
                + "under OPTION (RECOMPILE), which a Query Store hint or a plan guide can add (observed); it is typed directly as a column of "
                + "FOR JSON, which decides before the plan" + remedy;
        }

        if (!results.Any(r => MaxJson(r, scope)))
            return "over JSON of a type shorter than nvarchar(max), or not built here, it nests as JSON wherever the server takes that result (observed)" + remedy;
        if (!LastResultConstant(last))
        {
            return "over JSON, with a last result of JSON built here, it nests as text in FOR JSON and the JSON aggregates, as JSON in "
                + "json_object and json_array, and in json_modify as the plan decides (observed); it is typed directly as a column of FOR JSON "
                + "or, in a query with a FROM clause, a value of json_object or json_array, "
                + "and a derived table's or a function's column nests as its reader nests it" + remedy;
        }

        if (FoldedNotNull(at, conditions) is var (notNull, level))
        {
            return $"over JSON it nests as JSON in json_object, json_array, json_modify and the JSON aggregates where the server folds {Text(notNull)} "
                + $"to TRUE, which it does below compatibility level {NotNullNeverFoldedLevel} under OPTION (RECOMPILE) wherever it can prove the column is never "
                + $"NULL (observed); it is typed only at a level known to be {NotNullNeverFoldedLevel} or above, and {level}" + remedy;
        }

        if (FoldedNull(conditions, scope) is { } isNull)
        {
            return $"over JSON it nests as JSON in json_object, json_array, json_modify and the JSON aggregates where the server folds {Text(isNull)} "
                + "to TRUE, which it does where it can prove that the column's side of an outer join has no matching row, as in LEFT JOIN … WHERE … IS "
                + "NULL (observed)" + remedy;
        }

        return null;
    }

    /// <summary>What is known of the database's compatibility level, as a clause that ends a reason resting on it.</summary>
    private string LevelGiven() => (model.CompatibilityLevel, model.Settings) switch
    {
        ({ } known, _) => model.LevelIsDeclared ? $"{LevelSource()} is {known}" : $"{LevelSource()} level is {known}",
        (null, null) => "the scripts don't record the database's level (the config file's compatibilityLevel declares it)",
        _ => "the project doesn't give the database's level (a .sqlproj's CompatibilityMode or DSP does, or the config file's compatibilityLevel)",
    };

    /// <summary>
    /// What gives the database's known compatibility level, for a reason that names the level after it: the project or package, or
    /// the config file's setting, which is then what the reader would change.
    /// </summary>
    private string LevelSource() => LevelSource(model);

    /// <summary>What gives <paramref name="model"/>'s known compatibility level (<see cref="LevelSource()"/>).</summary>
    internal static string LevelSource(Model.DatabaseModel model) => model.LevelIsDeclared ? "the config file's compatibilityLevel" : "the project's";

    /// <summary>A searched CASE's or IIF's conditions, its results (the NULL literal among them) and its last result, if any; null for anything else.</summary>
    private static (IReadOnlyList<BooleanExpression> Conditions, IReadOnlyList<ScalarExpression> Results, ScalarExpression? Last)? Branches(TSqlFragment at) => at switch
    {
        SearchedCaseExpression searched => ([.. searched.WhenClauses.Select(w => w.WhenExpression)], [.. ResultsOf(at)], searched.ElseExpression),
        IIfCall iif => ([iif.Predicate], [.. ResultsOf(at)], iif.ElseExpression),
        _ => null,
    };

    /// <summary>Whether <paramref name="condition"/> is, or has in parentheses, an <c>IS NOT NULL</c> test.</summary>
    private static bool TestsNotNull(BooleanExpression condition) => condition switch
    {
        BooleanParenthesisExpression parenthesis => TestsNotNull(parenthesis.Expression),
        BooleanIsNullExpression isNull => isNull.IsNot,
        _ => false,
    };

    /// <summary>
    /// Whether <paramref name="condition"/> compares a stored column with a literal other than NULL, or tests one for NULL, and so is never
    /// folded, but for the <c>IS NOT NULL</c> of <see cref="FoldedNotNull"/> and the <c>IS NULL</c> of <see cref="FoldedNull"/>.
    /// </summary>
    private bool OnStoredColumns(BooleanExpression condition, ReadScope scope) => condition switch
    {
        BooleanParenthesisExpression parenthesis => OnStoredColumns(parenthesis.Expression, scope),
        BooleanIsNullExpression isNull => StoredColumn(isNull.Expression, scope),
        BooleanComparisonExpression comparison =>
            (StoredColumn(comparison.FirstExpression, scope) && NotNullLiteral(comparison.SecondExpression))
            || (StoredColumn(comparison.SecondExpression, scope) && NotNullLiteral(comparison.FirstExpression)),
        _ => false,
    };

    private static bool NotNullLiteral(ScalarExpression expression) => LiteralOf(expression) is ({ } literal, _) && literal is not NullLiteral;

    /// <summary>
    /// Whether the last result of a CASE, IIF or COALESCE is absent, NULL, a string literal or <c>json_query</c> of one, so
    /// that <c>json_object</c> nests it as text: where the last is JSON built here, it nests as JSON (observed for both).
    /// </summary>
    private bool LastResultConstant(ScalarExpression? last) => last is null || IsNullLiteral(last) || Strip(last) switch
    {
        StringLiteral => true,
        FunctionCall { CallTarget: null, Parameters: [var inner], WithArrayWrapper: false } call =>
            BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) == ScalarFunctions.JsonQuery && LiteralOf(inner) is ({ } and StringLiteral, false),
        _ => false,
    };
}
