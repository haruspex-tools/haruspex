using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The collation of an expression's value when SQL Server creates the module that holds it, and how firmly the value holds to it, or null where
/// haruspex doesn't know both (observed: <c>RefusedCollationObservationTests</c>). <see cref="OperandTypes"/> gives its type.
/// </summary>
/// <remarks>
/// Unknown are a temporary table's column, whose statement the server binds only when it runs; a column of the server's own views, whose collation
/// isn't the database's; one of <c>OPENJSON</c>, <c>STRING_SPLIT</c>, <c>PIVOT</c> or <c>UNPIVOT</c>; and one without a <c>COLLATE</c> where nothing
/// names the database's collation.
/// </remarks>
/// <param name="summaries">The run's summaries, whose bindings are shared.</param>
/// <param name="types">The types of expressions, which hold each statement's CTEs.</param>
/// <param name="takesAnyDatabase">
/// Whether a column of the database's collation has one where nothing names it, <see cref="Unnamed"/>: enough for what asks only whether strings have the same one, as
/// <see cref="AcceptedQueries"/> does, and no name to report.
/// </param>
internal sealed class OperandCollations(Summaries summaries, OperandTypes types, bool takesAnyDatabase = false)
{
    /// <summary>What stands for the name of the database's collation where nothing gives it. No collation has it, so it differs from every one a column or <c>COLLATE</c> names.</summary>
    private const string Unnamed = "?";

    private static readonly Dictionary<BuiltInFunction, CollationRule> Rules = new(
    [
        .. Each(
            CollationRule.GivesDefault,
            ScalarFunctions.Format,
            ScalarFunctions.DbName,
            ScalarFunctions.UserName,
            ScalarFunctions.SuserSname,
            ScalarFunctions.ObjectName,
            ScalarFunctions.SchemaName,
            ScalarFunctions.ErrorMessage,
            ScalarFunctions.ErrorProcedure,
            ScalarFunctions.HostName,
            ScalarFunctions.AppName,
            ScalarFunctions.CurrentUser,
            ScalarFunctions.DateName,
            ScalarFunctions.CharOf,
            ScalarFunctions.NcharOf,
            ScalarFunctions.Str,
            ScalarFunctions.Space,
            ScalarFunctions.FormatMessage,
            ScalarFunctions.ParseName,
            ScalarFunctions.JsonObject,
            ScalarFunctions.JsonArray),
        .. Each(
            CollationRule.KeepsFirst,
            ScalarFunctions.Upper,
            ScalarFunctions.Lower,
            ScalarFunctions.Left,
            ScalarFunctions.Right,
            ScalarFunctions.Substring,
            ScalarFunctions.Reverse,
            ScalarFunctions.Replicate,
            ScalarFunctions.Soundex,
            AggregateFunctions.Min,
            AggregateFunctions.Max,
            WindowFunctions.Min,
            WindowFunctions.Max,
            WindowFunctions.FirstValue,
            WindowFunctions.LastValue,
            WindowFunctions.Lag,
            WindowFunctions.Lead),
        .. Each(
            CollationRule.Compares,
            ScalarFunctions.CharIndex,
            ScalarFunctions.PatIndex,
            ScalarFunctions.Difference,
            ScalarFunctions.Replace,
            ScalarFunctions.Translate,
            ScalarFunctions.Stuff,
            ScalarFunctions.Trim,
            ScalarFunctions.LTrim,
            ScalarFunctions.RTrim,
            ScalarFunctions.Greatest,
            ScalarFunctions.Least,
            ScalarFunctions.EditDistance,
            ScalarFunctions.RegexpReplace,
            ScalarFunctions.RegexpSubstr,
            ScalarFunctions.RegexpCount,
            ScalarFunctions.RegexpLike,
            AggregateFunctions.StringAgg),
        .. Each(CollationRule.CombinesFirst, ScalarFunctions.JsonValue),
        .. Each(CollationRule.Loses, ScalarFunctions.Concat, ScalarFunctions.ConcatWithSeparator, ScalarFunctions.JsonQuery, ScalarFunctions.JsonModify, ScalarFunctions.QuoteName, ScalarFunctions.StringEscape),
    ]);

    /// <summary>The functions that give a national string whatever they are given.</summary>
    private static readonly HashSet<BuiltInFunction> GiveNational =
    [
        ScalarFunctions.Format, ScalarFunctions.DbName, ScalarFunctions.UserName, ScalarFunctions.SuserSname, ScalarFunctions.ObjectName, ScalarFunctions.SchemaName, ScalarFunctions.ErrorMessage,
        ScalarFunctions.ErrorProcedure, ScalarFunctions.HostName, ScalarFunctions.AppName, ScalarFunctions.CurrentUser, ScalarFunctions.DateName, ScalarFunctions.NcharOf, ScalarFunctions.QuoteName,
        ScalarFunctions.StringEscape, ScalarFunctions.JsonModify, ScalarFunctions.FormatMessage, ScalarFunctions.ParseName, ScalarFunctions.JsonValue, ScalarFunctions.JsonQuery, ScalarFunctions.JsonObject, ScalarFunctions.JsonArray,
    ];

    /// <summary>
    /// The functions known to give a string whatever they are given, so that one is a string where <see cref="OperandTypes"/> has no type for it: SQL Server gave a string for every call of
    /// them it took, over each type, each clause and each level (observed: <c>CollationSweepObservationTests</c>, which has a call of each). Any other needs a type that is known, as
    /// <c>JSON_ARRAY</c> does, which gives a <c>json</c> over one, and so does one the server takes few calls of, as <c>HOST_NAME</c> and <c>STRING_ESCAPE</c>.
    /// </summary>
    internal static IReadOnlySet<BuiltInFunction> GiveText { get; } = new HashSet<BuiltInFunction>
    {
        ScalarFunctions.Format, ScalarFunctions.DbName, ScalarFunctions.UserName, ScalarFunctions.SuserSname, ScalarFunctions.ObjectName, ScalarFunctions.SchemaName, ScalarFunctions.DateName,
        ScalarFunctions.CharOf, ScalarFunctions.NcharOf, ScalarFunctions.Str, ScalarFunctions.Space, ScalarFunctions.FormatMessage, ScalarFunctions.ParseName,
        ScalarFunctions.Upper, ScalarFunctions.Lower, ScalarFunctions.Left, ScalarFunctions.Right, ScalarFunctions.Reverse, ScalarFunctions.Replicate, ScalarFunctions.Soundex,
        ScalarFunctions.Replace, ScalarFunctions.Translate, ScalarFunctions.Stuff, ScalarFunctions.Trim, ScalarFunctions.LTrim, ScalarFunctions.RTrim, ScalarFunctions.RegexpReplace, ScalarFunctions.RegexpSubstr,
        AggregateFunctions.StringAgg, ScalarFunctions.Concat, ScalarFunctions.ConcatWithSeparator, ScalarFunctions.QuoteName,
    };

    /// <summary>The functions that take a string without a collation and give one, so that the refusal is what reads theirs.</summary>
    private static readonly HashSet<BuiltInFunction> PassOn =
    [
        ScalarFunctions.Concat, ScalarFunctions.ConcatWithSeparator, ScalarFunctions.QuoteName, ScalarFunctions.JsonValue, ScalarFunctions.Replicate, WindowFunctions.Lag, WindowFunctions.FirstValue,
    ];

    private readonly DatabaseModel model = summaries.Model;
    private readonly Dictionary<SchemaObject, IReadOnlyList<StringCollation?>?> columnsOf = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<BoundQuery, IReadOnlyList<StringCollation?>?> queries = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(ScalarExpression, QueryScope), StringCollation?> sums = [];
    private readonly HashSet<CommonTableExpression> reading = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether a computed column's expression is being read, which reads no other (<see cref="OperandTypes"/>).</summary>
    private bool inComputedColumn;

    /// <summary>What a function does with its arguments' collations, or null for one that wasn't observed.</summary>
    /// <param name="function">The function.</param>
    public static CollationRule? RuleOf(BuiltInFunction function) => Rules.TryGetValue(function, out var rule) ? rule : null;

    /// <summary>The arguments of a call whose collations meet, in the order they stand; null where the call isn't one observed.</summary>
    /// <param name="call">A function's call.</param>
    /// <param name="function">The function.</param>
    public static IReadOnlyList<ScalarExpression>? Meeting(TSqlFragment call, BuiltInFunction function)
    {
        var given = call switch
        {
            RegexpLikePredicate like => [like.Text, like.Pattern],
            FunctionCall { JsonParameters.Count: 0 } written => written.Parameters,
            LeftFunctionCall left => left.Parameters,
            RightFunctionCall right => right.Parameters,
            _ => null,
        };
        if (given is null)
            return null;
        return function == ScalarFunctions.Stuff ? given is [var text, _, _, var put] ? [text, put] : null
            : function == ScalarFunctions.Trim || function == ScalarFunctions.LTrim || function == ScalarFunctions.RTrim || function == ScalarFunctions.QuoteName
                || function == ScalarFunctions.CharIndex || function == ScalarFunctions.EditDistance || function == ScalarFunctions.RegexpSubstr || function == ScalarFunctions.RegexpCount ? [.. given.Take(2)]
            : function == ScalarFunctions.RegexpReplace ? [.. given.Take(3)]
            : [.. given];
    }

    /// <summary>The collation of <paramref name="expression"/>, or null where it isn't known.</summary>
    /// <param name="expression">The expression.</param>
    /// <param name="scope">The scope its columns are read in.</param>
    /// <param name="binder">The binder of the module.</param>
    public StringCollation? Of(ScalarExpression? expression, QueryScope scope, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(binder);
        if (expression is PrimaryExpression { Collation: { } collation })
        {
            // Over a national string the server ignores a COLLATE that changes _UTF8 alone, so there the name isn't sure (docs/decisions/0243).
            var own = Uncollated(expression, scope, binder);
            return Named(CollationStrength.Explicit, collation.Value, own?.National) is { } named && own?.Strength != CollationStrength.NoString && own is not { Strength: CollationStrength.None, National: not true }
                && (own?.National == false || named.Name?.EndsWith("_UTF8", StringComparison.OrdinalIgnoreCase) == false) ? named : null;
        }

        return Uncollated(expression, scope, binder);
    }

    /// <summary>The string without a collation that a <c>COLLATE</c> is written over; null for anything else.</summary>
    /// <param name="expression">The expression with the <c>COLLATE</c>.</param>
    /// <param name="scope">The scope its columns are read in.</param>
    /// <param name="binder">The binder of the module.</param>
    public StringCollation? NoneUnder(PrimaryExpression expression, QueryScope scope, Binder binder) =>
        expression?.Collation is not null && Uncollated(expression, scope, binder) is { Strength: CollationStrength.None } none ? none : null;

    /// <summary>What becomes of the collations of <paramref name="values"/> where the server combines them into one value; no string where any of them is none.</summary>
    /// <param name="values">The values, the NULL literal among them counting for nothing.</param>
    /// <param name="scope">The scope they are read in.</param>
    /// <param name="binder">The binder of the module.</param>
    public CollationMeeting Chain(IEnumerable<ScalarExpression?> values, QueryScope scope, Binder binder) =>
        CollationMeeting.Combining(Together([.. values.Where(v => v is not null && !IsNull(v, scope, binder)).Select(v => Of(v, scope, binder))]));

    /// <summary>As <see cref="Chain"/>, of what a column has in each query of a chain (<see cref="QueryChain"/>).</summary>
    /// <param name="given">The collation of each.</param>
    public static CollationMeeting Together(IReadOnlyList<StringCollation?> given)
    {
        ArgumentNullException.ThrowIfNull(given);

        // A number or a date beside a string makes the string one, so nothing is left to conflict.
        return given.All(g => g is not null) && given.Any(g => g?.Strength == CollationStrength.NoString) ? new(Alike(given)) : CollationMeeting.Of(given);

        // Where the types differ in whether one needs a collation, which the result does isn't worked out.
        static StringCollation Alike(IReadOnlyList<StringCollation?> given) =>
            given.Where(g => g?.Strength == CollationStrength.NoString).Select(g => g?.NeedsCollation).Distinct().ToList() is [var needs] ? StringCollation.NoString with { NeedsCollation = needs } : StringCollation.NoString;
    }

    /// <summary>The collation of each column of <paramref name="query"/>; null where its columns can't be listed.</summary>
    /// <param name="query">The query.</param>
    /// <param name="binder">The binder of the module.</param>
    public IReadOnlyList<StringCollation?>? Columns(BoundQuery query, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(binder);
        if (!queries.TryGetValue(query, out var known))
            queries[query] = known = Listed(query, binder);
        return known;
    }

    /// <summary>The collations of each column in the queries of a chain, one list for each column; null where they can't be listed or differ in number.</summary>
    /// <param name="set">The outermost operation of the chain.</param>
    /// <param name="binder">The binder of the module.</param>
    public IReadOnlyList<IReadOnlyList<StringCollation?>>? Met(BoundSetOperation set, Binder binder)
    {
        if (QueryChain.Regrouped(set))
            return null;
        var given = QueryChain.Of(set).Select(q => Columns(q, binder)).OfType<IReadOnlyList<StringCollation?>>().ToList();
        return given.Count == QueryChain.Of(set).Count && given.All(g => g.Count == given[0].Count) ? [.. given[0].Select((_, i) => (IReadOnlyList<StringCollation?>)[.. given.Select(g => g[i])])] : null;
    }

    /// <summary>What a function takes a string for: <c>JSON_MODIFY</c> and those that give one of their own as it does make it national first, so that <c>_UTF8</c> alone never makes two conflict.</summary>
    /// <param name="function">The function.</param>
    /// <param name="collation">The collation of what it is given; null where that isn't known.</param>
    public static StringCollation? Given(BuiltInFunction function, StringCollation? collation) =>
        collation is { National: not null, Strength: not CollationStrength.NoString } && (function == ScalarFunctions.QuoteName || function == ScalarFunctions.StringEscape || function == ScalarFunctions.JsonQuery || function == ScalarFunctions.JsonModify)
            ? collation with { National = true } : collation;

    /// <summary>Whether a string has no collation.</summary>
    /// <param name="collation">Its collation; null where it isn't known.</param>
    public static bool IsNone(StringCollation? collation) => collation?.Strength == CollationStrength.None;

    /// <summary>What a <c>COALESCE</c> gives: as a <c>CASE</c>, but nothing where a value it tests has no collation, which it is refused for. Each value is worked out once, since one may be deep.</summary>
    private StringCollation? Tested(IList<ScalarExpression> values, QueryScope scope, Binder binder)
    {
        var given = values.Where(v => !IsNull(v, scope, binder)).Select(v => (Value: v, Collation: Of(v, scope, binder))).ToList();
        return given.Any(g => IsNone(g.Collation) && !ReferenceEquals(g.Value, values[^1])) ? null : Combined(CollationMeeting.Combining(Together([.. given.Select(g => g.Collation)])));
    }

    /// <summary>What <c>+</c>, a <c>CASE</c> or a <c>UNION ALL</c> gives: a national string without a collation where columns of two meet, and nothing known where they are refused there.</summary>
    private static StringCollation? Combined(CollationMeeting met) => met.Conflict is not null && met.Result?.National != true ? null : met.Result;

    private StringCollation? Uncollated(ScalarExpression? expression, QueryScope scope, Binder binder) =>
        expression is null || Made(expression, scope, binder) is not { } made ? null
        : types.Of(expression, scope, binder) is { } type ? AsTyped(made, type)
        : made.Strength != CollationStrength.NoString && Typer.TypingOf(expression)?.Function is { } function && GiveText.Contains(function) ? made with { Long = LongText.None }
        : null;

    /// <summary>
    /// What a <c>+</c> gives, kept once worked out: a chain of them is asked about at each, and each asks about all before it. Not kept while a computed column or a common table expression is being read, when the
    /// answer may be cut short.
    /// </summary>
    private StringCollation? Sum(BinaryExpression sum, QueryScope scope, Binder binder)
    {
        var whole = !inComputedColumn && reading.Count == 0;
        if (whole && sums.TryGetValue((sum, scope), out var known))
            return known;
        var made = Combined(Together([Of(sum.FirstExpression, scope, binder), Of(sum.SecondExpression, scope, binder)]));
        if (whole)
            sums[(sum, scope)] = made;
        return made;
    }

    private StringCollation? Made(ScalarExpression expression, QueryScope scope, Binder binder)
    {
        return expression switch
        {
            ParenthesisExpression inner => Of(inner.Expression, scope, binder),
            NullLiteral => StringCollation.Default(false),
            Literal or VariableReference => OfType(types.Of(expression, scope, binder)),
            ColumnReferenceExpression column => Column(binder.Resolve(column, scope), binder),
            CastCall cast => Converted(cast.Parameter, cast.DataType, scope, binder),
            ConvertCall convert => Converted(convert.Parameter, convert.DataType, scope, binder),
            TryCastCall cast => Converted(cast.Parameter, cast.DataType, scope, binder),
            TryConvertCall convert => Converted(convert.Parameter, convert.DataType, scope, binder),
            BinaryExpression { BinaryExpressionType: BinaryExpressionType.Add } sum => Sum(sum, scope, binder),
            ScalarSubquery subquery => ForClauses.Of(subquery.QueryExpression) switch
            {
                null => Columns(binder.Bind(subquery.QueryExpression, scope, scope.Names), binder) is [{ } only] ? only : null,
                JsonForClause => StringCollation.Default(true),
                _ => null,
            },
            CoalesceExpression coalesce => Tested(coalesce.Expressions, scope, binder),
            SearchedCaseExpression or SimpleCaseExpression or IIfCall => Combined(Chain(ResultsOf(expression), scope, binder)),
            NullIfExpression nullIf => Of(nullIf.FirstExpression, scope, binder) is { Strength: not CollationStrength.None } kept ? kept : null,
            FunctionCall call when types.Called(call) is { } function => OfType(types.Of(function.Returns)),
            _ => Called(expression, scope, binder),
        };
    }

    /// <summary>The results of a <c>CASE</c> or an <c>IIF</c>.</summary>
    /// <param name="expression">The expression.</param>
    public static IEnumerable<ScalarExpression?> ResultsOf(ScalarExpression expression) => expression switch
    {
        SearchedCaseExpression searched => [.. searched.WhenClauses.Select(w => w.ThenExpression), searched.ElseExpression],
        SimpleCaseExpression simple => [.. simple.WhenClauses.Select(w => w.ThenExpression), simple.ElseExpression],
        IIfCall iif => [iif.ThenExpression, iif.ElseExpression],
        _ => [],
    };

    private StringCollation? Called(ScalarExpression expression, QueryScope scope, Binder binder)
    {
        if (Typer.TypingOf(expression)?.Function is not { } function)
            return NoStringOf(types.Of(expression, scope, binder));
        if (function == ScalarFunctions.Choose)
            return expression is FunctionCall { Parameters: var choices } ? Combined(Chain(choices.Skip(1), scope, binder)) : null;
        if (function == ScalarFunctions.IsNull)
        {
            return expression is FunctionCall { Parameters: [var value, var instead] } && Of(IsNull(value, scope, binder) ? instead : value, scope, binder) is { } first
                && first is not { Strength: CollationStrength.None, National: not true } ? first : null;
        }

        if (RuleOf(function) is not { } rule || Meeting(expression, function) is not { } arguments)
            return NoStringOf(types.Of(expression, scope, binder));
        if (function == ScalarFunctions.CharIndex || function == ScalarFunctions.PatIndex || function == ScalarFunctions.Difference || function == ScalarFunctions.EditDistance || function == ScalarFunctions.RegexpCount)
            return StringCollation.NoString with { NeedsCollation = true };
        var national = GiveNational.Contains(function);
        if (rule == CollationRule.GivesDefault)
            return StringCollation.Default(national);

        // A call without the arguments it needs is refused for that (174).
        if (arguments.Count == 0)
            return null;
        var given = arguments.Select(a => Of(a, scope, binder)).ToList();
        if (given.Any(IsNone) && !PassOn.Contains(function))
            return null;

        // A JSON_VALUE whose path has none is refused where its value isn't national (457).
        if (function == ScalarFunctions.JsonValue && !IsNone(given[0]) && given.Any(IsNone))
            return null;

        // CONCAT gives a string without a collation of one, national or not, and the others take only a national one.
        if (rule == CollationRule.Loses && given.FirstOrDefault(IsNone) is { National: not true } none)
            return function == ScalarFunctions.Concat && given.All(g => g?.Strength is CollationStrength.None or CollationStrength.Default) && given.All(g => g?.National == false) ? none : null;
        given = [.. given.Select(g => Given(function, g))];
        var result = rule == CollationRule.KeepsFirst ? given.FirstOrDefault()
            : function == ScalarFunctions.Greatest || function == ScalarFunctions.Least ? Together(given).Result
            : CollationMeeting.Of(given).Conflict is not null && (rule == CollationRule.Compares || (rule == CollationRule.CombinesFirst && given[0]?.National != true)) ? null
            : CollationMeeting.Of(given).Result;

        // MIN, MAX and the functions of a window give back what they are given; any other makes a string of it.
        if (result?.Strength == CollationStrength.NoString)
            return types.Of(expression, scope, binder) is { Type.IsString: true } text ? StringCollation.Default(text.Type.IsNational) : NoStringOf(types.Of(expression, scope, binder)) ?? result;
        return national && result is not null ? result with { National = true } : result;
    }

    /// <summary>What a cast gives: a string made of a string has its collation, and one made of anything else is as firm as a literal.</summary>
    private StringCollation? Converted(ScalarExpression value, DataTypeReference target, QueryScope scope, Binder binder)
    {
        if (types.OfTarget(target) is not { Type: { } to })
            return null;
        if (!IsText(to))
            return OfType(new OperandType(to, false));
        var national = to.IsNational || to.Type == BuiltInType.NText;
        if (IsNull(value, scope, binder) || (types.Of(value, scope, binder) is { Type: { } from } && !IsText(from)))
            return StringCollation.Default(national);
        return Of(value, scope, binder) is { } given ? given.Strength == CollationStrength.NoString ? StringCollation.Default(national) : IsNone(given) && !national ? null : given with { National = national, WasNational = given.WasNational || given.National != false } : null;
    }

    // ---- columns -----------------------------------------------------------------------------------------------------------

    private IReadOnlyList<StringCollation?>? Listed(BoundQuery query, Binder binder)
    {
        switch (query)
        {
            case BoundParenthesis parenthesis:
                return Columns(parenthesis.Inner, binder);
            case BoundSetOperation set:
                return Met(set, binder) is { } met ? [.. met.Select((m, i) => Resulting(set, m, i, binder))] : null;
            case BoundSpecification { Query.ForClause: null } specification:
                var columns = new List<StringCollation?>();
                foreach (var element in specification.Query.SelectElements)
                {
                    switch (element)
                    {
                        case SelectScalarExpression scalar:
                            columns.Add(Of(scalar.Expression, specification.Scope, binder));
                            break;
                        case SelectStarExpression star when binder.Star(star, specification.Scope) is ExpandedStar { Columns: var starred }:
                            columns.AddRange(starred.Select(c => Column(c.Column, binder)));
                            break;
                        default:
                            return null;
                    }
                }

                return columns;
            default:
                return null;
        }
    }

    /// <summary>
    /// What a column of <paramref name="set"/> has: what a <c>UNION</c>'s queries combine to, and for an <c>EXCEPT</c> or an <c>INTERSECT</c>, whose rows are its first query's, that query's
    /// string. Where the operation settled on the collation that string has, it stays as firm as it was, and it is otherwise converted to what the others decided, as it is where it is made
    /// national or a <c>max</c>.
    /// </summary>
    private StringCollation? Resulting(BoundSetOperation set, IReadOnlyList<StringCollation?> met, int ordinal, Binder binder)
    {
        var together = Together(met);
        if (set.Operation.All)
            return Combined(CollationMeeting.Combining(together));
        if (met.Any(IsNone) || together.Conflict is not null || together.Result is not { } settled)
            return null;
        if (set.Operation.BinaryQueryExpressionType == BinaryQueryExpressionType.Union || settled.Strength is CollationStrength.NoString or CollationStrength.Default || met[0] is not { } first)
            return settled;
        if (first.National is not { } wasNational || settled.National is not { } national)
            return null;
        if (national && !wasNational)
            return settled;
        return (first.Strength == CollationStrength.Default ? OfDatabase(first.National) : first)?.DiffersFrom(settled, national) switch
        {
            null => null,
            true => settled,
            false when first.Strength == settled.Strength => first,
            false => MadeMax(set, ordinal, binder) switch
            {
                null => null,
                true => settled,
                false => first with { WasNational = first.WasNational || settled.WasNational },
            },
        };
    }

    /// <summary>Whether a column of <paramref name="set"/> is a <c>max</c> that its first query's isn't; null where a type isn't known.</summary>
    private bool? MadeMax(BoundSetOperation set, int ordinal, Binder binder)
    {
        var lengths = QueryChain.Of(set).Select(q => types.Columns(q, binder)?.ElementAtOrDefault(ordinal)?.Type?.IsMax).ToList();
        return lengths[0] == true ? false : lengths.Contains(null) ? null : lengths.Contains(true);
    }

    private StringCollation? Column(Resolution column, Binder binder) => MadeColumn(column, binder) is { } made && types.Of(column, binder) is { } type ? AsTyped(made, type) : null;

    private StringCollation? MadeColumn(Resolution column, Binder binder) => column switch
    {
        TableColumn { Table: var table, Column: var read } => ReferenceEquals(model.FindTable(table.Name), table) && model.FindTableRedefinition(table.Name) is not null ? null : Column(table, read),
        RelationColumn { Relation: var relation, Ordinal: >= 0 and var ordinal } => relation switch
        {
            TableVariable variable => variable.Declaration.Columns.ElementAtOrDefault(ordinal) is { IsComputed: false } declared ? Declared(declared, types.Of(variable.Declaration, declared)) : null,
            PseudoTable { Written: { } written, Columns: { } names } => names.ElementAtOrDefault(ordinal) is { } name && written.Column(name) is { } own ? Column(written, own) : null,
            DerivedTable derived => Columns(derived.Query, binder)?.ElementAtOrDefault(ordinal),
            CommonTable common => Column(common, ordinal, binder),
            ValuesTable values when GroupRefusals.Windows(values.Syntax).Count == 0 => Chain(values.Syntax.RowValues.Select(r => r.ColumnValues.ElementAtOrDefault(ordinal)), values.Rows, binder) is var met ? Combined(met) : null,
            ViewRelation view => ColumnsOf(view.View)?.ElementAtOrDefault(ordinal),
            TableFunctionCall { Callee: KnownCallee { Function: var function } } => ColumnsOf(function)?.ElementAtOrDefault(ordinal),
            _ => null,
        },
        _ => null,
    };

    private StringCollation? Column(ITable table, Column column)
    {
        if (!column.IsComputed)
            return Declared(column, types.Of(table, column));
        if (inComputedColumn || column.ComputedExpression is not { } expression || table is not Table { Span: var span } owner)
            return null;
        inComputedColumn = true;
        try
        {
            var source = new BoundSource(null, new TableTarget(owner), null, new NamedTableReference());
            return Published(Of(expression, QueryScope.OfRow(source, NameEnvironment.Empty), summaries.Bindings.For(span, SchemaSearch.Within(owner))));
        }
        finally
        {
            inComputedColumn = false;
        }
    }

    private StringCollation? Column(CommonTable common, int ordinal, Binder binder)
    {
        if (types.QueryOf(common) is not { } query || !reading.Add(common.Definition))
            return null;
        try
        {
            if (common.IsRecursive)
            {
                while (query is BoundSetOperation { First: var first, Second: var second } && second.Reads(common))
                    query = first;
            }

            return Columns(query, binder)?.ElementAtOrDefault(ordinal);
        }
        finally
        {
            reading.Remove(common.Definition);
        }
    }

    /// <summary>The columns of a view or a table-valued function, each a column's collation however its query makes it.</summary>
    private IReadOnlyList<StringCollation?>? ColumnsOf(SchemaObject module)
    {
        if (columnsOf.TryGetValue(module, out var known))
            return known;
        var binder = summaries.Bindings.For(module.Span, SchemaSearch.Within(module));
        var columns = module switch
        {
            TableFunction { Redefinition: null, Returns.Columns: var returned } => [.. returned.Select(c => c.Type is null ? null : Declared(c, types.Of(c.Type)))],
            View { Redefinition: null, Query: { } query } when !summaries.Created.InCycle(module) => Selected(query, NameEnvironment.Empty),
            InlineFunction { Redefinition: null } inline when !summaries.Created.InCycle(module) =>
                Selected(inline.Query, NameEnvironment.Empty.WithDeclarations(binder.Declarations(inline.Parameters))),
            _ => null,
        };
        columnsOf[module] = columns;
        return columns;

        IReadOnlyList<StringCollation?>? Selected(SelectStatement select, NameEnvironment names) =>
            select.QueryExpression is { } query && Columns(binder.Bind(query, null, types.Bind(select.WithCtesAndXmlNamespaces, names, binder).Names), binder) is { } given ? [.. given.Select(Published)] : null;
    }

    /// <summary>What a column of an object has where its query gives <paramref name="made"/>: what was as firm as a literal has the database's.</summary>
    private StringCollation? Published(StringCollation? made) => made?.Strength switch
    {
        CollationStrength.Default => OfDatabase(made.National),
        CollationStrength.Explicit => made with { Strength = CollationStrength.Column },
        CollationStrength.NoString or CollationStrength.Column => made,
        _ => null,
    };

    private StringCollation? Declared(Column column, OperandType? type) =>
        OfType(type) is not { } own ? null
        : own.Strength == CollationStrength.NoString ? own
        : column.Collation is { } named ? Named(CollationStrength.Column, named, own.National)
        : OfDatabase(own.National);

    private StringCollation? OfDatabase(bool? national) =>
        model.DefaultCollation is { } own && CollationCatalogue.IsKnown(own) ? new(CollationStrength.Column, own, national, OfDatabase: true)
        : model.DefaultCollation is null && takesAnyDatabase ? new(CollationStrength.Column, Unnamed, national, OfDatabase: true) : null;

    private StringCollation? Named(CollationStrength strength, string name, bool? national) =>
        string.Equals(name, "DATABASE_DEFAULT", StringComparison.OrdinalIgnoreCase) ? OfDatabase(national) is { } own ? own with { Strength = strength } : null
        : CollationCatalogue.IsKnown(name) ? new(strength, name, national) : null;

    // ---- types -------------------------------------------------------------------------------------------------------------

    private static bool IsText(ScalarType type) => type.IsString || type.Type.IsAnyOf(BuiltInType.Text, BuiltInType.NText);

    /// <summary>What a value of a type has that nothing gives a collation: a string is as firm as a literal, and one that may hold a string isn't known.</summary>
    public static StringCollation? OfType(OperandType? type) => type?.Type is not { } known ? null
        : IsText(known) ? StringCollation.Default(known.IsNational || known.Type == BuiltInType.NText)
        : NoStringOf(type);

    private static StringCollation? NoStringOf(OperandType? type) =>
        type?.Type is { } known && (known.IsNumber || known.IsDateOrTime || known.Type.IsAnyOf(BuiltInType.Bit, BuiltInType.UniqueIdentifier))
            ? StringCollation.NoString with
            {
                NeedsCollation = known.Type.IsAnyOf(BuiltInType.Int, BuiltInType.BigInt, BuiltInType.SmallInt, BuiltInType.TinyInt, BuiltInType.Float, BuiltInType.Real, BuiltInType.Money, BuiltInType.SmallMoney, BuiltInType.UniqueIdentifier) ? true
                    : known.IsDateOrTime || known.Type.IsAnyOf(BuiltInType.Bit, BuiltInType.Decimal, BuiltInType.Numeric) ? false : null,
            }
            : null;

    /// <summary>Whether a value is <c>NULL</c> as written, or a column that is only <c>NULL</c>, which the server takes for it (docs/decisions/0258).</summary>
    private bool IsNull(ScalarExpression? expression, QueryScope scope, Binder binder) =>
        expression is NullLiteral || (expression is ParenthesisExpression { Collation: null } inner && IsNull(inner.Expression, scope, binder))
        || (expression is not null and not PrimaryExpression { Collation: not null } && types.Of(expression, scope, binder) == OperandType.Null);

    /// <summary>
    /// What was worked out from what a value is made of, by the type it has: a <c>NULL</c> is a string to what combines it, and an <c>int</c> once a view, an
    /// inline function or a scalar subquery gives it a type or a number meets it (docs/decisions/0258). Without a known type it isn't known to be a string,
    /// but for what the functions of <see cref="GiveText"/> give, and what isn't known leaves all it meets unknown (<see cref="CollationMeeting.Of"/>).
    /// </summary>
    private static StringCollation? AsTyped(StringCollation made, OperandType type) =>
        made.Strength == CollationStrength.NoString || type.Type is not { } known ? made
        : IsText(known) ? made with { Long = known.Type == BuiltInType.NText ? LongText.NText : known.Type == BuiltInType.Text ? LongText.Text : LongText.None }
        : NoStringOf(type);

    private static IEnumerable<KeyValuePair<BuiltInFunction, CollationRule>> Each(CollationRule rule, params BuiltInFunction[] functions) =>
        functions.Select(f => KeyValuePair.Create(f, rule));
}
