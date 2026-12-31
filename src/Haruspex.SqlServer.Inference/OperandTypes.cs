using System.Globalization;
using Haruspex.SqlServer.Inference.Typing;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The type SQL Server gives an expression when it creates the module that holds it, or null where haruspex doesn't know it exactly.
/// It is what a refusal rests on (<see cref="OperatorRefusals"/>), so it isn't <see cref="Typer"/>'s value: that may be a bound, one of
/// several, or an answer to what a call gives. Each form here was seen to be taken by every operator as a column of the type given
/// here is (<c>OperandTypeObservationTests</c>), and any other form is unknown.
/// </summary>
/// <remarks>
/// It depends on the project's text and declared types alone: not on what a body does, nor on whether the server refuses a view or
/// function it reads, so the answer is the same whichever module is asked about first. A view or inline function that reads itself, through
/// others or not, can't be created, and its columns are unknown.
/// </remarks>
/// <param name="summaries">The run's summaries, whose bindings are shared.</param>
internal sealed class OperandTypes(Summaries summaries)
{
    private static readonly ScalarType Int = ScalarType.Of(BuiltInType.Int);
    private static readonly ScalarType BigInt = ScalarType.Of(BuiltInType.BigInt);
    private static readonly ScalarType Float = ScalarType.Of(BuiltInType.Float);
    private static readonly ScalarType DateTime = ScalarType.Of(BuiltInType.DateTime);
    private static readonly ScalarType Name = ScalarType.CharacterString(national: true, varying: true, 128);

    /// <summary>Each built-in function whose result has one type whatever its arguments, but for the length of a string or a time's digits.</summary>
    private static readonly Dictionary<BuiltInFunction, ScalarType> Fixed = new(
    [
        .. Each(DateTime, ScalarFunctions.GetDate, ScalarFunctions.GetUtcDate, ScalarFunctions.CurrentTimestamp, ScalarFunctions.DateTimeFromParts),
        .. Each(ScalarType.Of(BuiltInType.SmallDateTime), ScalarFunctions.SmallDateTimeFromParts),
        .. Each(new ScalarType(BuiltInType.DateTime2, Precision: 7), ScalarFunctions.SysDateTime, ScalarFunctions.SysUtcDateTime, ScalarFunctions.DateTime2FromParts),
        .. Each(new ScalarType(BuiltInType.DateTimeOffset, Precision: 7), ScalarFunctions.SysDateTimeOffset, ScalarFunctions.DateTimeOffsetFromParts, ScalarFunctions.ToDateTimeOffset, ScalarFunctions.SwitchOffset),
        .. Each(ScalarType.Of(BuiltInType.Date), ScalarFunctions.EndOfMonth, ScalarFunctions.DateFromParts),
        .. Each(new ScalarType(BuiltInType.Time, Precision: 7), ScalarFunctions.TimeFromParts),
        .. Each(
            Int,
            ScalarFunctions.DateDiff,
            ScalarFunctions.DatePart,
            ScalarFunctions.Year,
            ScalarFunctions.Month,
            ScalarFunctions.Day,
            ScalarFunctions.IsDate,
            ScalarFunctions.IsNumeric,
            ScalarFunctions.Ascii,
            ScalarFunctions.Unicode,
            ScalarFunctions.Difference,
            ScalarFunctions.Checksum,
            ScalarFunctions.ObjectId,
            ScalarFunctions.ErrorNumber,
            ScalarFunctions.ErrorSeverity,
            ScalarFunctions.ErrorState,
            ScalarFunctions.ErrorLine,
            AggregateFunctions.Count,
            WindowFunctions.Count),
        .. Each(BigInt, ScalarFunctions.DateDiffBig, ScalarFunctions.RowCountBig, AggregateFunctions.CountBig, WindowFunctions.CountBig, WindowFunctions.RowNumber, WindowFunctions.Rank, WindowFunctions.DenseRank, WindowFunctions.NTile),
        .. Each(new ScalarType(BuiltInType.Numeric, Precision: 38), ScalarFunctions.ScopeIdentity, ScalarFunctions.IdentCurrent),
        .. Each(Float, ScalarFunctions.Pi, ScalarFunctions.Rand, ScalarFunctions.Sqrt, ScalarFunctions.Square, ScalarFunctions.Exp, ScalarFunctions.Log, ScalarFunctions.Log10),
        .. Each(ScalarType.Of(BuiltInType.UniqueIdentifier), ScalarFunctions.NewId),
        .. Each(Name, ScalarFunctions.DateName, ScalarFunctions.DbName, ScalarFunctions.ObjectName, ScalarFunctions.SchemaName, ScalarFunctions.UserName, ScalarFunctions.SuserSname, ScalarFunctions.HostName, ScalarFunctions.AppName, ScalarFunctions.OriginalLogin, ScalarFunctions.ErrorProcedure, ScalarFunctions.ErrorMessage, ScalarFunctions.CurrentUser, ScalarFunctions.SessionUser, ScalarFunctions.SystemUser, ScalarFunctions.User, ScalarFunctions.QuoteName, ScalarFunctions.Format, ScalarFunctions.NcharOf),
        .. Each(ScalarType.CharacterString(national: false, varying: true, 8000), ScalarFunctions.CharOf, ScalarFunctions.Str, ScalarFunctions.Space),
        .. Each(ScalarType.ByteString(varying: true, 8000), ScalarFunctions.HashBytes),
        .. Each(ScalarType.Of(BuiltInType.SqlVariant), ScalarFunctions.ServerProperty, ScalarFunctions.SessionContext),
    ]);

    /// <summary>The functions that give a string (not <c>max</c>) back as one of varying length (<see cref="Widened"/>).</summary>
    private static readonly BuiltInFunction[] KeepText = [ScalarFunctions.Upper, ScalarFunctions.Lower, ScalarFunctions.LTrim, ScalarFunctions.RTrim, ScalarFunctions.Reverse, ScalarFunctions.Substring, ScalarFunctions.Left, ScalarFunctions.Right];

    /// <summary>The functions that give a number back as the widest of its kind (<see cref="Widened"/>).</summary>
    private static readonly BuiltInFunction[] KeepNumber = [ScalarFunctions.Abs, ScalarFunctions.Ceiling, ScalarFunctions.Floor, ScalarFunctions.Round, AggregateFunctions.Sum, AggregateFunctions.Avg, WindowFunctions.Sum, WindowFunctions.Avg];

    /// <summary>The type of what <c>FOR XML</c> without <c>TYPE</c>, or <c>FOR JSON</c>, gives.</summary>
    private static readonly OperandType DocumentText = new(ScalarType.CharacterString(national: true, varying: true, -1), false);

    /// <summary>The functions that give their argument's own type.</summary>
    private static readonly BuiltInFunction[] KeepType = [AggregateFunctions.Min, AggregateFunctions.Max, WindowFunctions.Min, WindowFunctions.Max, WindowFunctions.FirstValue, WindowFunctions.LastValue, WindowFunctions.Lag, WindowFunctions.Lead];

    private static readonly BuiltInFunction[] LeastOrMost = [AggregateFunctions.Min, AggregateFunctions.Max, WindowFunctions.Min, WindowFunctions.Max];

    private readonly DatabaseModel model = summaries.Model;
    private readonly Dictionary<SchemaObject, IReadOnlyList<OperandType?>?> columnsOf = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<CommonTableExpression, BoundQuery> commonTables = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<BoundQuery, IReadOnlyList<OperandType?>?> queries = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<BoundSetOperation, IReadOnlyList<OperandType?>?> operations = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(ScalarExpression, QueryScope), OperandType?> results = [];
    private readonly HashSet<CommonTableExpression> reading = new(ReferenceEqualityComparer.Instance);

    /// <summary>What a recursive CTE's anchor gives, which its other members read of it.</summary>
    private readonly Dictionary<CommonTableExpression, IReadOnlyList<OperandType?>?> anchors = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether a computed column's expression is being read, in which no other computed column is.</summary>
    private bool inComputedColumn;

    /// <summary>A statement's <c>WITH</c>, bound, whose CTEs' queries are then what a column of each is typed from.</summary>
    /// <param name="with">The <c>WITH</c>, or null for none.</param>
    /// <param name="names">The names in force before it.</param>
    /// <param name="binder">The binder of the module it is in.</param>
    public BoundWith Bind(WithCtesAndXmlNamespaces? with, NameEnvironment names, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(binder);
        var bound = binder.BindWith(with, names);
        foreach (var cte in bound.Ctes)
            commonTables[cte.Symbol.Definition] = cte.Query;
        return bound;
    }

    /// <summary>The project's scalar function <paramref name="call"/> calls by its schema and name, or null.</summary>
    /// <param name="call">A call.</param>
    public ScalarFunction? Called(FunctionCall call)
    {
        ArgumentNullException.ThrowIfNull(call);
        return call.CallTarget is MultiPartIdentifierCallTarget { MultiPartIdentifier.Identifiers: [var schema] }
            && model.FindCalled(new ObjectName(schema.Value, call.FunctionName.Value)) is ScalarFunction { Redefinition: null } function ? function : null;
    }

    /// <summary>Whether a type is a CLR type of the project's own.</summary>
    /// <param name="type">The type as declared; null where there is none.</param>
    public bool IsOwnClr(SqlType? type) => SchemaRules.ResolveClrType(model, type) is not null;

    /// <summary>What finds the calls of the CLR types' methods.</summary>
    /// <param name="binder">The binder of the module.</param>
    /// <param name="read">What gives the type of a temporary table's column, where that is known.</param>
    public ClrMethodReads Clr(Binder binder, Func<ColumnReferenceExpression, BuiltInType?>? read = null) => new(this, model, binder, read);

    /// <summary>A declared type, a parameter's or a function's; null where it isn't a built-in type or an alias of one.</summary>
    /// <param name="type">The type.</param>
    public OperandType? Of(SqlType? type) => Declared(type);

    /// <summary>
    /// A conversion's target, a built-in type: CAST takes no alias type (243). One without a length has a default of its own, not a
    /// declaration's, so its length isn't named.
    /// </summary>
    /// <param name="target">The type written.</param>
    public OperandType? OfTarget(DataTypeReference target) =>
        SyntaxReader.Type(target) is { } type && (type.Kind != SqlTypeKind.Named || BuiltInType.Of(type) is not null) && Declared(type) is { } to
            ? to with { Declared = to.Type is { IsString: false, IsBinary: false } || target is ParameterizedDataTypeReference { Parameters.Count: > 0 } }
            : null;

    /// <summary>
    /// The types a query gives a write or a set operation, in order: <see cref="OperandType.Null"/> for a column of nothing but NULL literals, which takes
    /// any type there, and null for one not known exactly. Null altogether where a star can't be expanded.
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="binder">The binder of the module it is in.</param>
    public IReadOnlyList<OperandType?>? Given(BoundQuery query, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(binder);
        return query switch
        {
            BoundParenthesis parenthesis => Given(parenthesis.Inner, binder),
            BoundSetOperation set => OfOperation(set, binder),
            BoundSpecification { Query: var written } specification => Document(written) ?? Elements(specification, binder),
        };
    }

    /// <summary>
    /// What a set operation gives, kept once worked out, since each <c>EXCEPT</c> of a long list asks for what the one inside it gives. While a CTE or a computed column is being read it
    /// isn't kept: what reads that again gets no type.
    /// </summary>
    private IReadOnlyList<OperandType?>? OfOperation(BoundSetOperation set, Binder binder)
    {
        if (operations.TryGetValue(set, out var known))
            return known;
        var given = !QueryChain.Regrouped(set) && Given(QueryChain.Of(set), binder) is { } queries ? queries[0].Select((_, i) => Together([.. queries.Select(q => q[i])])).ToList() : null;
        if (reading.Count == 0 && !inComputedColumn)
            operations[set] = given;
        return given;
    }

    /// <summary>What each of <paramref name="queries"/> gives, or null where one isn't known or they differ in how many columns they have (205).</summary>
    /// <param name="queries">The queries of a set operation (<see cref="QueryChain"/>).</param>
    /// <param name="binder">The binder of the module they are in.</param>
    public IReadOnlyList<IReadOnlyList<OperandType?>>? Given(IReadOnlyList<BoundQuery> queries, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(queries);
        var given = queries.Select(q => Given(q, binder)).OfType<IReadOnlyList<OperandType?>>().ToList();
        return given.Count == queries.Count && given.All(g => g.Count == given[0].Count) ? given : null;
    }

    /// <summary>
    /// The type values take together in a set operation, a <c>VALUES</c> list or a <c>CASE</c>, whichever of them are NULL literals; null where one isn't
    /// known, or the server refuses them (<see cref="ImplicitConversion.Refused(IReadOnlyList{OperandType?})"/>), or a vector is beside a string. Of kinds no rule of
    /// length is observed for, only the kind counts.
    /// </summary>
    /// <param name="types">The values' types.</param>
    public static OperandType? Together(IReadOnlyList<OperandType?> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        if (types.Any(t => t is null) || ImplicitConversion.VectorBesideString(types) || ImplicitConversion.Refused(types) is not null)
            return null;
        var known = types.Where(t => t?.Type is not null).ToList();
        return known.Count == 0 ? OperandType.Null : Combined(known) ?? ImplicitConversion.Highest(known.OfType<OperandType>()) with { Declared = false };
    }

    /// <summary>What <c>x op= e</c> gives, before <c>x</c> takes it; null where it isn't known or the server refuses the operator.</summary>
    /// <param name="op">The operator.</param>
    /// <param name="left">The type of what is assigned.</param>
    /// <param name="right">The value's type.</param>
    public static OperandType? Result(BinaryExpressionType op, OperandType? left, OperandType? right)
    {
        if (left is not { Type: { } l } || right is not { Type: { } r } || OperatorOf(op) is not { } pair || OperandPairs.Refusal(pair, l, r, null) is not null)
            return null;
        var type = op switch
        {
            BinaryExpressionType.BitwiseAnd or BinaryExpressionType.BitwiseOr or BinaryExpressionType.BitwiseXor => Bitwise.Logical(l, r),
            BinaryExpressionType.LeftShift or BinaryExpressionType.RightShift => Bitwise.Shifted(l, r),
            BinaryExpressionType.Concat => Bitwise.Concatenated(l, r),
            BinaryExpressionType.Add when l.IsString && r.IsString => Bitwise.Concatenated(l, r),
            BinaryExpressionType.Add when l.IsBinary && r.IsBinary => Bitwise.Joined(l, r),

            // A binary is a number beside a datetime, which gives its own type (observed: BinaryAndDateTimeObservationTests).
            BinaryExpressionType.Add or BinaryExpressionType.Subtract when l.IsBinary && r.Type.IsAnyOf(BuiltInType.DateTime, BuiltInType.SmallDateTime) => ScalarType.Of(r.Type),
            BinaryExpressionType.Add or BinaryExpressionType.Subtract when r.IsBinary && l.Type.IsAnyOf(BuiltInType.DateTime, BuiltInType.SmallDateTime) => ScalarType.Of(l.Type),
            BinaryExpressionType.Add => Arithmetic.TypeOf('+', Operand.OfType(l), Operand.OfType(r)),
            BinaryExpressionType.Subtract => Arithmetic.TypeOf('-', Operand.OfType(l), Operand.OfType(r)),
            BinaryExpressionType.Multiply => Arithmetic.TypeOf('*', Operand.OfType(l), Operand.OfType(r)),
            BinaryExpressionType.Divide => Arithmetic.TypeOf('/', Operand.OfType(l), Operand.OfType(r)),
            BinaryExpressionType.Modulo => Arithmetic.TypeOf('%', Operand.OfType(l), Operand.OfType(r)),
            _ => null,
        };
        return type is null ? null : new OperandType(type, false);
    }

    /// <summary>The type of a table's column, or null where it isn't known exactly or there is no column.</summary>
    /// <param name="table">A table, or a table variable's declaration.</param>
    /// <param name="column">The column.</param>
    public OperandType? Of(ITable table, Column? column)
    {
        ArgumentNullException.ThrowIfNull(table);
        return Column(table, column, computed: true);
    }

    /// <summary>The type of <paramref name="expression"/>, or null where it isn't known exactly.</summary>
    /// <param name="expression">An expression.</param>
    /// <param name="scope">The scope it is read in.</param>
    /// <param name="binder">The binder of the module it is in.</param>
    public OperandType? Of(ScalarExpression? expression, QueryScope scope, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(binder);

        // Only a string has a collation: of anything else COLLATE is what the server refuses (447, observed:
        // A_collation_of_anything_but_a_string_is_refused_before_what_the_value_is_given_to).
        var type = Uncollated(expression, scope, binder);
        return expression is PrimaryExpression { Collation: not null } && (type?.Type is not { } collated || !(collated.IsString || collated.Type.IsAnyOf(BuiltInType.Text, BuiltInType.NText))) ? null : type;
    }

    /// <summary>The type of <paramref name="expression"/> as it is without its <c>COLLATE</c>.</summary>
    private OperandType? Uncollated(ScalarExpression? expression, QueryScope scope, Binder binder)
    {
        return expression switch
        {
            null => null,
            ParenthesisExpression inner => Of(inner.Expression, scope, binder),
            NullLiteral => OperandType.Null,
            Literal literal => LiteralType(literal),
            VariableReference variable => Declared(Binder.Resolve(variable, scope.Names) switch
            {
                LocalVariable local => local.Type,
                ParameterVariable parameter => parameter.Parameter.Type,
                _ => null,
            }),
            ColumnReferenceExpression column => Column(binder.Resolve(column, scope), binder),
            CastCall cast => OfTarget(cast.DataType),
            ConvertCall convert => OfTarget(convert.DataType),
            TryCastCall cast => OfTarget(cast.DataType),
            TryConvertCall convert => OfTarget(convert.DataType),
            UnaryExpression or BinaryExpression or CoalesceExpression or CaseExpression or IIfCall or NullIfExpression or FunctionCall or UserDefinedTypePropertyAccess => Result(expression, scope, binder),
            ScalarSubquery subquery => ForClauses.Of(subquery.QueryExpression) is null && Columns(binder.Bind(subquery.QueryExpression, scope, scope.Names), binder) is [{ } only] ? AsRead(only) : null,
            AtTimeZoneCall => new OperandType(new ScalarType(BuiltInType.DateTimeOffset, Precision: 7), false),
            _ => Called(expression, scope, binder),
        };
    }

    /// <summary>The type of an expression made of others, worked out once: it is asked of each part of a chain, and of the whole.</summary>
    private OperandType? Result(ScalarExpression expression, QueryScope scope, Binder binder)
    {
        if (!results.TryGetValue((expression, scope), out var known))
            results[(expression, scope)] = known = IsBareNull(expression, scope, binder) is true ? OperandType.Null : Computed(expression, scope, binder);
        return known;
    }

    /// <summary>Whether an expression is the NULL literal to the server (<see cref="BareNull"/>), by the types of what it is made of.</summary>
    private bool? IsBareNull(ScalarExpression expression, QueryScope scope, Binder binder)
    {
        return BareNull.Is(expression, part => part is null ? true : Answer(Of(part, scope, binder)), column => Answer(Of(column, scope, binder)));

        static bool? Answer(OperandType? type) => type is null ? null : type.Type is null;
    }

    private OperandType? Computed(ScalarExpression expression, QueryScope scope, Binder binder)
    {
        return expression switch
        {
            // A NULL that a minus makes an int.
            UnaryExpression unary when Of(unary.Expression, scope, binder) == OperandType.Null => new OperandType(Int, false),
            UnaryExpression unary when IsLeastInt(unary) is { } negative => new OperandType(negative ? Int : new ScalarType(BuiltInType.Numeric, Precision: 38), false),
            UnaryExpression unary => Of(unary.Expression, scope, binder) is { Type: not null } operand
                && OperandPairs.Refusal(unary.UnaryExpressionType, operand.Type, null) is null ? Signed(unary.UnaryExpressionType, operand) with { Declared = false } : null,
            BinaryExpression binary => Computed(binary, scope, binder),
            CoalesceExpression coalesce => Chain(coalesce.Expressions, scope, binder),
            SearchedCaseExpression searched => Chain([.. searched.WhenClauses.Select(w => w.ThenExpression), .. Given(searched.ElseExpression)], scope, binder),
            SimpleCaseExpression simple => Chain([.. simple.WhenClauses.Select(w => w.ThenExpression), .. Given(simple.ElseExpression)], scope, binder),
            IIfCall iif => Chain([iif.ThenExpression, iif.ElseExpression], scope, binder),
            NullIfExpression nullIf => Typer.SmallestInteger(nullIf.FirstExpression) is { } smallest ? new OperandType(smallest, false) : First(nullIf.FirstExpression, scope, binder),
            FunctionCall call when Called(call) is { } function => Declared(function.Returns),
            FunctionCall { CallTarget: not null } or UserDefinedTypePropertyAccess when Clr(binder).TypeOf((PrimaryExpression)expression, scope) is { } given => new OperandType(given, given is { IsString: false, IsBinary: false }),
            FunctionCall call when new XmlMethodReads(model, binder).TypeOf(call, scope) is { } given => new OperandType(given, given is { IsString: false, IsBinary: false }),
            _ => Called(expression, scope, binder),
        };

        static ScalarExpression[] Given(ScalarExpression? otherwise) => otherwise is null ? [] : [otherwise];
    }

    // ---- columns -----------------------------------------------------------------------------------------------------------

    /// <summary>The types of the columns a query gives, in order; null where a star in it can't be expanded.</summary>
    /// <param name="query">The query.</param>
    /// <param name="binder">The binder of the module it is in.</param>
    public IReadOnlyList<OperandType?>? Columns(BoundQuery query, Binder binder)
    {
        if (!queries.TryGetValue(query, out var known))
            queries[query] = known = Listed(query, binder);
        return known;
    }

    private IReadOnlyList<OperandType?>? Listed(BoundQuery query, Binder binder)
    {
        switch (query)
        {
            case BoundParenthesis parenthesis:
                return Columns(parenthesis.Inner, binder);
            case BoundSetOperation set:
                if (Columns(set.First, binder) is not { } first || Columns(set.Second, binder) is not { } second || first.Count != second.Count)
                    return null;
                return [.. first.Zip(second, (a, b) => Beside([a, b]))];
            case BoundSpecification { Query: var written } specification:
                return Document(written) ?? Elements(specification, binder);
            default:
                return null;
        }
    }

    /// <summary>
    /// The types of the columns <paramref name="query"/> selects, whether or not a FOR clause closes it, which a document is written from; null where a star in it can't
    /// be expanded, or a set operation's queries can't be combined. A document among them is an <c>xml</c> with <c>TYPE</c>, and else an <c>nvarchar(max)</c>.
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="binder">The binder of the module it is in.</param>
    public IReadOnlyList<OperandType?>? Selected(BoundQuery query, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(binder);
        return query switch
        {
            BoundParenthesis parenthesis => Selected(parenthesis.Inner, binder),
            BoundSpecification specification => Elements(specification, binder, documents: true),
            _ => Given(query, binder),
        };
    }

    /// <summary>
    /// What a query with <c>FOR XML</c> or <c>FOR JSON</c> gives: one column, an <c>nvarchar(max)</c>, or not known with <c>TYPE</c>, which gives an
    /// <c>xml</c> the server refuses beside another type with an error this doesn't tell apart (observed:
    /// <c>A_document_beside_an_intersect_is_compared_as_the_nvarchar_max_it_is</c>). Null for any other query.
    /// </summary>
    private static IReadOnlyList<OperandType?>? Document(QuerySpecification query) => query.ForClause switch
    {
        JsonForClause => [DocumentText],
        XmlForClause xml => [xml.Options.Any(o => o.OptionKind == XmlForClauseOptions.Type) ? null : DocumentText],
        _ => null,
    };

    /// <summary>The types of the columns a star gives, null for one not known; null altogether where the star can't be expanded.</summary>
    /// <param name="star">The star.</param>
    /// <param name="scope">The scope of its query.</param>
    /// <param name="binder">The binder of the module it is in.</param>
    public IReadOnlyList<OperandType?>? Starred(SelectStarExpression star, QueryScope scope, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(binder);
        return binder.Star(star, scope) is ExpandedStar { Columns: var columns } ? [.. columns.Select(c => Column(c.Column, binder))] : null;
    }

    /// <summary>The types of a select list's columns, one that is only NULL being the NULL literal to what reads it; a document's only with <paramref name="documents"/>.</summary>
    private List<OperandType?>? Elements(BoundSpecification query, Binder binder, bool documents = false)
    {
        var columns = new List<OperandType?>();
        foreach (var element in query.Query.SelectElements)
        {
            switch (element)
            {
                case SelectScalarExpression { Expression: ScalarSubquery { QueryExpression: var inner } } when documents && ForClauses.Of(inner) is XmlForClause or JsonForClause:
                    columns.Add(ForClauses.Of(inner) is XmlForClause xml && xml.Options.Any(o => o.OptionKind == XmlForClauseOptions.Type) ? new OperandType(ScalarType.Of(BuiltInType.Xml), false) : DocumentText);
                    break;
                case SelectScalarExpression scalar:
                    columns.Add(Of(scalar.Expression, query.Scope, binder));
                    break;
                case SelectStarExpression star when Starred(star, query.Scope, binder) is { } starred:
                    columns.AddRange(starred);
                    break;
                default:
                    return null;
            }
        }

        return columns;
    }

    /// <summary>
    /// Whether a column may be only NULL, so that the server takes it for the NULL literal (<see cref="BareNull"/>): one of a derived table, a CTE, a <c>VALUES</c> list, a
    /// <c>PIVOT</c> or an <c>UNPIVOT</c> that is, or whose type isn't known.
    /// </summary>
    /// <param name="column">What the column's name resolves to.</param>
    /// <param name="binder">The binder of the module.</param>
    public bool MayBeOnlyNull(Resolution column, Binder binder) =>
        column is RelationColumn { Relation: DerivedTable or CommonTable or ValuesTable or PivotTable or UnpivotTable } && Column(column, binder) is not { Type: not null };

    /// <summary>The type of the column a name resolves to; null where it isn't known.</summary>
    /// <param name="column">What the column's name resolves to.</param>
    /// <param name="binder">The binder of the module.</param>
    public OperandType? Of(Resolution column, Binder binder) => Column(column, binder);

    private OperandType? Column(Resolution column, Binder binder) => column switch
    {
        TableColumn { Table: var table, Column: var read } => Column(table, read, computed: true),
        RelationColumn { Relation: var relation, Ordinal: >= 0 and var ordinal } => relation switch
        {
            TableVariable variable => Column(variable.Declaration, variable.Declaration.Columns.ElementAtOrDefault(ordinal), computed: false),
            PseudoTable { Written: { } written, Columns: { } names } => names.ElementAtOrDefault(ordinal) is { } name ? Column(written, written.Column(name), computed: true) : null,
            DerivedTable derived => ForClauses.Of(derived.Query.Syntax) is null ? Columns(derived.Query, binder)?.ElementAtOrDefault(ordinal) : null,
            CommonTable common => Column(common, ordinal, binder),
            ValuesTable values => Beside([.. values.Syntax.RowValues.Select(r => r.ColumnValues.ElementAtOrDefault(ordinal)).Select(v => Of(v, values.Rows, binder))]),
            ViewRelation view => ColumnsOf(view.View)?.ElementAtOrDefault(ordinal),
            TableFunctionCall { Callee: KnownCallee { Function: var function } } => ColumnsOf(function)?.ElementAtOrDefault(ordinal),
            _ => null,
        },
        _ => null,
    };

    /// <summary>A column that is only NULL, as what gives it a type gives it: an <c>int</c>.</summary>
    private static OperandType? AsRead(OperandType? column) => column == OperandType.Null ? new OperandType(Int, false) : column;

    /// <summary>The type of a column of a set operation or a <c>VALUES</c> list, by each query's or row's: that of those with one, and the NULL literal where none has.</summary>
    private static OperandType? Beside(List<OperandType?> types) =>
        types.TrueForAll(t => t == OperandType.Null) ? OperandType.Null : Combined([.. types.Where(t => t != OperandType.Null)]);

    /// <summary>A column of a table: its declared type, or a computed one's expression's, read over the table's own columns.</summary>
    private OperandType? Column(ITable table, Column? column, bool computed)
    {
        if (column is null)
            return null;
        if (column.Type is not null)
            return Declared(column.Type);
        // A computed column reads no computed column, itself included (1759, observed: A_computed_column_may_not_read_a_computed_column).
        // A script may still say so, and two may name each other, so one read in another's expression has no type.
        if (!computed || inComputedColumn || column.ComputedExpression is not { } expression || table is not Table { Span: var span } owner)
            return null;

        var source = new BoundSource(null, new TableTarget(owner), null, new NamedTableReference());
        inComputedColumn = true;
        try
        {
            return Of(expression, QueryScope.OfRow(source, NameEnvironment.Empty), summaries.Bindings.For(span, SchemaSearch.Within(owner))) is { Type: not null } type ? type : null;
        }
        finally
        {
            inComputedColumn = false;
        }
    }

    /// <summary>
    /// A CTE's column. A recursive one's is its anchor's, whose type the server requires its other members to have (240), and which is what they read of it. A
    /// CTE read again otherwise while it is being read is unknown.
    /// </summary>
    private OperandType? Column(CommonTable common, int ordinal, Binder binder)
    {
        if (!commonTables.TryGetValue(common.Definition, out var query) || ForClauses.Of(query.Syntax) is not null)
            return null;
        if (!reading.Add(common.Definition))
            return anchors.GetValueOrDefault(common.Definition)?.ElementAtOrDefault(ordinal);
        try
        {
            if (!common.IsRecursive)
                return Columns(query, binder)?.ElementAtOrDefault(ordinal);
            var members = new List<BoundQuery>();
            while (query is BoundSetOperation { First: var first, Second: var second } && second.Reads(common))
            {
                members.Add(second);
                query = first;
            }

            anchors[common.Definition] = Columns(query, binder)?.Select(AsRead).ToList();
            var column = anchors[common.Definition]?.ElementAtOrDefault(ordinal);
            return Recursive(column, members.Select(m => Columns(m, binder)?.ElementAtOrDefault(ordinal))) ? column : null;
        }
        finally
        {
            reading.Remove(common.Definition);
        }
    }

    /// <summary>
    /// Whether a recursive CTE's column is of its anchor's type for sure, where one of its members gives a CLR type or an <c>xml</c>, beside which the server refuses even a string (240; observed:
    /// <c>ClrValueObservationTests</c>). Each must then be known to have that type. Of other types nothing is asked.
    /// </summary>
    private static bool Recursive(OperandType? anchor, IEnumerable<OperandType?> members)
    {
        List<OperandType?> all = [anchor, .. members];
        return !all.Exists(t => t?.Type?.Type is { Family: TypeFamily.Clr or TypeFamily.Xml }) || all.TrueForAll(t => t?.Type?.Type == anchor?.Type?.Type);
    }

    /// <summary>The query of a CTE of a statement this has bound, or null.</summary>
    /// <param name="common">The CTE.</param>
    public BoundQuery? QueryOf(CommonTable common) => commonTables.GetValueOrDefault(common.Definition);

    /// <summary>The types of a view's or table-valued function's columns.</summary>
    private IReadOnlyList<OperandType?>? ColumnsOf(SchemaObject module)
    {
        if (columnsOf.TryGetValue(module, out var known))
            return known;
        var binder = summaries.Bindings.For(module.Span, SchemaSearch.Within(module));
        var columns = module switch
        {
            TableFunction { Redefinition: null, Returns.Columns: var returned } => [.. returned.Select(c => c.Type is null ? null : Declared(c.Type))],
            View { Redefinition: null, Query: { } query } when !summaries.Created.InCycle(module) => Selected(query, NameEnvironment.Empty),
            InlineFunction { Redefinition: null } inline when !summaries.Created.InCycle(module) =>
                Selected(inline.Query, NameEnvironment.Empty.WithDeclarations(binder.Declarations(inline.Parameters))),
            _ => null,
        };
        columnsOf[module] = columns;
        return columns;

        IReadOnlyList<OperandType?>? Selected(SelectStatement select, NameEnvironment names) =>
            select.QueryExpression is { } query && ForClauses.Of(query) is null
                ? Columns(binder.Bind(query, null, Bind(select.WithCtesAndXmlNamespaces, names, binder).Names), binder)?.Select(AsRead).ToList()
                : null;
    }

    // ---- types -------------------------------------------------------------------------------------------------------------

    /// <summary>A declared type, with its alias followed; null for one that isn't built in. Those of the CLR, such as <c>geography</c>, are.</summary>
    private OperandType? Declared(SqlType? type) =>
        SchemaRules.ResolveType(model, type)?.Scalar is { } scalar ? new OperandType(scalar, true)
        : type is not null && BuiltInType.Of(type) is { Family: TypeFamily.Clr } system ? new OperandType(ScalarType.Of(system), true)
        : null;

    private static OperandType? LiteralType(Literal literal)
    {
        var type = literal switch
        {
            IntegerLiteral => int.TryParse(literal.Value, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? Int : new ScalarType(BuiltInType.Numeric, Precision: 38),
            NumericLiteral => new ScalarType(BuiltInType.Numeric, Precision: 38),
            RealLiteral => Float,
            MoneyLiteral => ScalarType.Of(BuiltInType.Money),
            IdentifierLiteral => ScalarType.CharacterString(national: true, varying: true, BuiltInType.NVarChar.MostLength),
            StringLiteral text => ScalarType.CharacterString(text.IsNational, varying: true, text.Value.Length > (text.IsNational ? BuiltInType.NVarChar : BuiltInType.VarChar).MostLength ? -1 : text.Value.Length),
            BinaryLiteral bytes => ScalarType.ByteString(varying: true, (bytes.Value.Length - 1) / 2 > BuiltInType.MostBytes ? -1 : 1),
            _ => null,
        };
        return type is null ? null : new OperandType(type, type == Int);
    }

    /// <summary>
    /// What an operator of two operands gives, where the server takes them. A minus before a
    /// product is the product's (<see cref="Unsigned"/>), and makes a <c>smallint</c> of a <c>tinyint</c>.
    /// Whether the server takes a <c>~</c> before a sign and the product is for <see cref="OperatorRefusals"/> to say.
    /// </summary>
    private OperandType? Computed(BinaryExpression binary, QueryScope scope, Binder binder)
    {
        var (left, right) = (Of(Unsigned(binary), scope, binder), Of(binary.SecondExpression, scope, binder));
        if (left == OperandType.Null && right == OperandType.Null)
            return IsBareNull(binary, scope, binder) is false ? new OperandType(Int, false) : null;
        var result = SignsWithin(binary) ? null
            : left == OperandType.Null && right is not null ? BesideNull(binary.BinaryExpressionType, right)
            : right == OperandType.Null && left is not null ? BesideNull(binary.BinaryExpressionType, left)
            : Result(binary.BinaryExpressionType, left, right);
        return result is not null && IsProduct(binary) && Signs(binary.FirstExpression).Any(s => s.UnaryExpressionType == UnaryExpressionType.Negative) ? Signed(UnaryExpressionType.Negative, result) : result;
    }

    /// <summary>
    /// What an operator of the NULL literal and a value of <paramref name="given"/>'s type gives: what it gives of two such values, a string's or a binary
    /// value's NULL being of length 1 (observed: <c>An_operator_and_a_function_of_null_have_the_types_the_server_gives</c>); null where the server refuses it.
    /// </summary>
    private static OperandType? BesideNull(BinaryExpressionType op, OperandType given) =>
        given.Type is not { } type || OperatorOf(op) is not { } pair || OperandPairs.Refusal(pair, null, type, null) is not null ? null
        : Result(op, given, type.IsString ? new OperandType(ScalarType.CharacterString(national: false, varying: true, 1), false) : type.IsBinary ? new OperandType(ScalarType.ByteString(varying: true, 1), false) : given);

    /// <summary>
    /// The left operand the server gives a binary operator: without its signs where a product follows, since <c>-a * b</c> is
    /// <c>-(a * b)</c> to the server, though ScriptDom parses it as <c>(-a) * b</c> (observed:
    /// <c>A_sign_before_a_product_negates_the_product</c>).
    /// </summary>
    /// <param name="binary">The operator.</param>
    internal static ScalarExpression Unsigned(BinaryExpression binary) =>
        IsProduct(binary) && Signs(binary.FirstExpression).LastOrDefault() is { } innermost ? innermost.Expression : binary.FirstExpression;

    /// <summary>
    /// What stands before <paramref name="operand"/> and is of the whole product that follows it to the server, from the outside in: each sign, and a <c>~</c> with a sign after it. <c>~a * b</c>
    /// is <c>(~a) * b</c>, but <c>~-a * b</c> is <c>~(-(a * b))</c> (observed: <c>A_bit_not_before_a_sign_is_refused_by_the_type_of_the_product</c>).
    /// </summary>
    /// <param name="operand">An operand with a product after it.</param>
    internal static IEnumerable<UnaryExpression> Signs(ScalarExpression operand)
    {
        for (var next = operand as UnaryExpression; next is not null && TakesProduct(next); next = next.Expression as UnaryExpression)
            yield return next;

        static bool TakesProduct(UnaryExpression unary)
        {
            var last = unary;
            while (last is { UnaryExpressionType: UnaryExpressionType.BitwiseNot, Expression: UnaryExpression inner })
                last = inner;
            return last.UnaryExpressionType != UnaryExpressionType.BitwiseNot;
        }
    }

    /// <summary>Whether a <c>~</c> before the first operand of a chain of products is of the whole chain (<see cref="Signs"/>).</summary>
    /// <param name="product">The chain.</param>
    internal static bool HasBitNotBefore(ScalarExpression product)
    {
        var first = product;
        while (first is BinaryExpression inner && IsProduct(inner))
            first = inner.FirstExpression;
        return Signs(first).Any(s => s.UnaryExpressionType == UnaryExpressionType.BitwiseNot);
    }

    /// <summary>
    /// Whether <paramref name="binary"/> ends a chain of products with a sign after its first operand: <c>a * -b * c</c> is
    /// <c>a * -(b * c)</c> to the server, which isn't followed.
    /// </summary>
    /// <param name="binary">The operator.</param>
    internal static bool SignsWithin(BinaryExpression binary)
    {
        for (var inner = binary; IsProduct(inner) && inner.FirstExpression is BinaryExpression before && IsProduct(before); inner = before)
        {
            if (Signs(before.SecondExpression).Any())
                return true;
        }

        return false;
    }

    /// <summary>Whether <paramref name="expression"/> is <c>*</c>, <c>/</c> or <c>%</c>, which bind tighter than a sign.</summary>
    /// <param name="expression">An expression.</param>
    internal static bool IsProduct(ScalarExpression expression) =>
        expression is BinaryExpression { BinaryExpressionType: BinaryExpressionType.Multiply or BinaryExpressionType.Divide or BinaryExpressionType.Modulo };

    /// <summary>The group of operators <paramref name="type"/> is one of, or null for one not in the table.</summary>
    /// <param name="type">A binary operator.</param>
    internal static PairOperator? OperatorOf(BinaryExpressionType type) => type switch
    {
        BinaryExpressionType.Add => PairOperator.Plus,
        BinaryExpressionType.Subtract => PairOperator.Minus,
        BinaryExpressionType.Multiply or BinaryExpressionType.Divide => PairOperator.Product,
        BinaryExpressionType.Modulo => PairOperator.Modulo,
        BinaryExpressionType.BitwiseAnd or BinaryExpressionType.BitwiseOr or BinaryExpressionType.BitwiseXor => PairOperator.Bitwise,
        BinaryExpressionType.LeftShift or BinaryExpressionType.RightShift => PairOperator.Shift,
        BinaryExpressionType.Concat => PairOperator.Bars,
        _ => null,
    };

    /// <summary>The type values take together, leaving out any NULL literal; unknown where one is, or where all are NULL.</summary>
    private OperandType? Chain(IEnumerable<ScalarExpression> values, QueryScope scope, Binder binder)
    {
        List<OperandType?> types = [.. values.Select(v => Of(v, scope, binder)).Where(t => t != OperandType.Null)];
        return types is [{ } only] ? only with { Declared = false } : Combined(types);
    }

    /// <summary>The type the server combines <paramref name="types"/> to (<see cref="TypeChain"/>); unknown where one is, or is NULL.</summary>
    private static OperandType? Combined(List<OperandType?> types)
    {
        var known = types.Select(t => t?.Type).OfType<ScalarType>().ToList();
        if (types.Count == 0 || known.Count < types.Count)
            return null;
        return types.All(t => t == types[0]) ? types[0]
            : known.Find(t => t.Type.Family == TypeFamily.Clr) is { } clr ? BesideClr(clr, known)
            : TypeChain.Of([.. known.Select(Operand.OfType)]) is { } type ? new OperandType(type, false) : null;
    }

    /// <summary>
    /// What a value of a CLR type gives together with others: its own type, which a string and a binary value convert to; unknown beside any other, which the server refuses (206) (observed:
    /// <c>ClrValueObservationTests</c>).
    /// </summary>
    private static OperandType? BesideClr(ScalarType clr, List<ScalarType> types) =>
        types.TrueForAll(t => t.IsString || t.IsBinary || t.Type == clr.Type) ? new OperandType(clr, false) : null;

    /// <summary>The type of a value whose own type is its first argument's; unknown for a NULL literal.</summary>
    private OperandType? First(ScalarExpression expression, QueryScope scope, Binder binder) =>
        Of(expression, scope, binder) is { Type: not null } type ? type with { Declared = false } : null;

    /// <summary>
    /// The type SQL Server gives what a function of numbers or strings makes of one: an <c>int</c> of a <c>tinyint</c> or a <c>smallint</c>, <c>money</c> of a
    /// <c>smallmoney</c>, a <c>float</c> of a <c>real</c>, and a string of varying length of a fixed one. A function may take the wider type alone (observed:
    /// <c>ArgumentTypeGridTests.What_a_function_or_an_operator_gives_is_refused_as_an_argument_only_where_the_server_refuses_it</c>).
    /// </summary>
    private static OperandType Widened(OperandType given) =>
        given.Type is not { Type: var type } ? given
        : type == BuiltInType.TinyInt || type == BuiltInType.SmallInt ? given with { Type = Int }
        : type == BuiltInType.SmallMoney ? given with { Type = ScalarType.Of(BuiltInType.Money) }
        : type == BuiltInType.Real ? given with { Type = Float }
        : type == BuiltInType.Char ? given with { Type = given.Type with { Type = BuiltInType.VarChar } }
        : type == BuiltInType.NChar ? given with { Type = given.Type with { Type = BuiltInType.NVarChar } }
        : given;

    /// <summary>
    /// Whether 2147483648 with the signs before it is negative, and so the least <c>int</c>; null for any other expression. Without a minus, or with
    /// two, it is a <c>numeric</c>, as every larger literal is (observed: <c>OperandTypeObservationTests</c>).
    /// </summary>
    /// <param name="expression">An expression.</param>
    internal static bool? IsLeastInt(ScalarExpression expression) => expression switch
    {
        ParenthesisExpression { Collation: null } inner => IsLeastInt(inner.Expression),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive } sign => IsLeastInt(sign.Expression),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Negative } sign => !IsLeastInt(sign.Expression),
        IntegerLiteral or NumericLiteral when ((Literal)expression).Value.TrimStart('0') == "2147483648" => false,
        _ => null,
    };

    /// <summary>What a sign makes of a number: a <c>smallint</c> of a <c>tinyint</c> with a minus, which has no negative, and else its own type.</summary>
    private static OperandType Signed(UnaryExpressionType sign, OperandType given) =>
        sign == UnaryExpressionType.Negative && given.Type?.Type == BuiltInType.TinyInt ? given with { Type = ScalarType.Of(BuiltInType.SmallInt) } : given;

    /// <summary>What a built-in function gives.</summary>
    private OperandType? Called(ScalarExpression expression, QueryScope scope, Binder binder)
    {
        if (expression is GlobalVariableExpression global)
        {
            return global.Name.ToUpperInvariant() is "@@ROWCOUNT" or "@@ERROR" or "@@TRANCOUNT" or "@@FETCH_STATUS" or "@@NESTLEVEL" or "@@PROCID" ? new OperandType(Int, false)
                : string.Equals(global.Name, "@@IDENTITY", StringComparison.OrdinalIgnoreCase) ? new OperandType(new ScalarType(BuiltInType.Numeric, Precision: 38), false)
                : null;
        }

        if (Typer.TypingOf(expression)?.Function is not { } function)
            return null;
        if (Fixed.TryGetValue(function, out var fixedType))
            return new OperandType(fixedType, false);
        var arguments = expression switch
        {
            FunctionCall call => call.Parameters,
            LeftFunctionCall left => left.Parameters,
            RightFunctionCall right => right.Parameters,
            _ => null,
        };
        if (function == ScalarFunctions.DateAdd)
            return arguments is { Count: 3 } && arguments[2] is { } date && First(date, scope, binder) is { Type.IsDateOrTime: true } same ? same : null;
        if (function == ScalarFunctions.IsNull && arguments is { Count: 2 } && Of(arguments[0], scope, binder) == OperandType.Null)
            return First(arguments[1], scope, binder);
        if (arguments is { Count: > 0 } && Of(arguments[0], scope, binder) == OperandType.Null)
        {
            return Typer.FloatOfNull.Contains(function) ? new OperandType(Float, false)
                : KeepText.Contains(function) && function != ScalarFunctions.Substring ? new OperandType(ScalarType.CharacterString(national: false, varying: true, 1), false)
                : null;
        }

        // Of the other types a CHOOSE gives, no operator was seen to take each as a column of it.
        if (function == ScalarFunctions.Choose)
            return arguments is { Count: > 1 } && Chain(arguments.Skip(1), scope, binder) is { Type.Family: TypeFamily.Clr } chosen ? chosen : null;
        if (function == ScalarFunctions.Round && arguments is { Count: > 1 } && Of(arguments[1], scope, binder) == OperandType.Null)
            return First(arguments[0], scope, binder) is { Type.IsNumber: true } ? new OperandType(Float, false) : null;
        if (arguments is not { Count: > 0 } || First(arguments[0], scope, binder) is not { Type: { } type } first)
            return null;
        if (function == ScalarFunctions.IsNull)
            return first;
        if (KeepText.Contains(function))
            return type is { IsString: true, IsMax: false } ? Widened(first) : null;
        if (KeepNumber.Contains(function))
            return type.IsNumber ? Widened(first) : null;

        // MIN and MAX take no bit, and refuse the module themselves (8117), so there is no value for an operator to take.
        if (type.Type == BuiltInType.Bit && LeastOrMost.Contains(function))
            return null;
        return KeepType.Contains(function) && arguments.Count == 1 ? first : null;
    }

    private static IEnumerable<KeyValuePair<BuiltInFunction, ScalarType>> Each(ScalarType type, params BuiltInFunction[] functions) =>
        functions.Select(f => KeyValuePair.Create(f, type));
}
