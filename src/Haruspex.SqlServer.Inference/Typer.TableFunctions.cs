using Haruspex.Collections;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Typing;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// Table-valued functions as table sources. README.md in this folder ("Table-valued functions") gives the rules and
// the observations they rest on (TableFunctionObservationTests in the differential tests).
internal sealed partial class Typer
{
    /// <summary>
    /// A call of a table-valued function in FROM or APPLY: its arguments read where the call is (an APPLY's left input's
    /// columns too), converted to its parameters' types, and the function read with them (<see cref="Summaries.TableFunction"/>).
    /// </summary>
    /// <param name="symbol">The call, bound: which function it names was resolved by binding.</param>
    /// <param name="scope">The scope its arguments are read in.</param>
    /// <param name="hinted">Whether a hint has the tables it reads scanned (<see cref="Cardinality.IsScanned"/>).</param>
    private LocalRelationValues TableFunction(TableFunctionCall symbol, ReadScope scope, RowsRead hinted)
    {
        var call = symbol.Syntax;
        var at = At(call);
        LocalRelationValues Fails(IrUnknownReason reason, string detail) => LocalRelationValues.Unknown(Unsupported(reason, $"{Text(call)}: {detail}", at));

        // A column list at the call is refused for a function (observed: 317), and so are table hints (a syntax error); XML's
        // nodes(), which takes one, binding tells apart (XmlNodesCall).
        if (call.Columns.Count > 0)
            return Fails(IrUnknownReason.Refused, "a table-valued function cannot have a column alias, which SQL Server refuses (317).");
        // Which function the call names, binding resolved; why none, it says, and the words for it are said here.
        return symbol.Callee switch
        {
            KnownCallee known => Rows(known.Function),
            ForeignCallee => Fails(IrUnknownReason.UnsupportedSource, "a function of another database is not modelled yet."),
            AmbiguousCallee { Why: { } why } => Fails(IrUnknownReason.UnresolvedTable, why),
            AmbiguousCallee ambiguous => Fails(IrUnknownReason.UnresolvedTable, $"{ambiguous.Name} is not schema-qualified, and {string.Join(" and ", ambiguous.Candidates.Select(c => c.Name))} have that name."),
            MissingCallee { Why: { } why } => Fails(IrUnknownReason.UnresolvedTable, why),
            MissingCallee => Fails(IrUnknownReason.UnresolvedTable, $"there is no such function in the project.{SchemaGaps.MayBeIn(model)}"),
            NotAFunctionCallee { Through: { } synonym } other => Fails(IrUnknownReason.UnresolvedTable, $"it names the synonym {synonym.Name}, which stands for the {SchemaNames.Kind(other.Named)} {other.Named.Name}, not a function."),
            NotAFunctionCallee other => Fails(IrUnknownReason.UnresolvedTable, $"it names the {SchemaNames.Kind(other.Named)} {other.Named.Name}, which is not a function."),
            ChangedCallee changed => LocalRelationValues.Unknown(new UnknownShape(IrUnknownReason.Redefined, Redefinitions.Why(Text(call), changed.Change), changed.Change.At)),
        };

        LocalRelationValues Rows(Function function)
        {
            if (function.Redefinition is { } redefinition)
                return LocalRelationValues.Unknown(new UnknownShape(IrUnknownReason.Redefined, Redefinitions.Why(redefinition), redefinition.At));
            // Every table function has a column, so one whose declaration lists none is one whose columns a package didn't keep,
            // which binding reads as not known rather than none.
            if (function is TableFunction { Body: ClrBody, Returns.Columns.Count: 0 })
                return Fails(IrUnknownReason.ExternalCode, $"{function.Name} is a CLR function, and the columns it declares can't be read.");
            if (function is TableFunction { Returns.Columns.Count: 0 })
                return Fails(IrUnknownReason.EncryptedDefinition, $"{function.Name} lists no columns in the source, as a package keeps an encrypted function, so its columns can't be read.");
            if (function is ScalarFunction)
                return Fails(IrUnknownReason.UnresolvedTable, $"{function.Name} is a scalar function, not a table.");

            var parameters = function.Parameters;
            if (call.Parameters.Count != parameters.Count)
                return Fails(IrUnknownReason.UnsupportedSource, $"{function.Name} takes {parameters.Count} arguments.");

            if (UncheckedRows(call.Parameters, scope) is { } rows)
                return LocalRelationValues.Unknown(rows);

            // An inline function's parameter is its argument, which the server puts in its place, so what it may compute again
            // goes with it (Projected); any other function's parameter holds the value it was given.
            var arguments = parameters.Select((p, i) => KeyValuePair.Create(
                new LocalName(p.Name),
                function is InlineFunction ? Copied(Projected(Argument(function, p, call.Parameters[i], scope), call.Parameters[i], scope), call.Parameters[i]) : Argument(function, p, call.Parameters[i], scope)));
            return summaries.TableFunction(function, [.. arguments], ReadAs(scope).With(hinted), source);

            Value Copied(Value value, ScalarExpression argument) => EvaluationsOf(argument, scope).MayDiffer
                ? value with { Copied = new IrNullReason(IrNullRule.ReadTwice, At(argument).ToString()), Digits = value.Digits, Pieces = value.Pieces }
                : value;
        }
    }

    /// <summary>What a function's parameters hold with nothing known of the call: any value of the type, or the JSON one is declared to hold.</summary>
    public EquatableMap<LocalName, Value> AnyArguments(Function function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return function.Parameters.ToEquatableMap(p => new LocalName(p.Name), p => Any(function, p));
    }

    private Value Any(Function function, Parameter parameter)
    {
        EquatableArray<IrNullReason> because = [new IrNullReason(IrNullRule.Parameter, parameter.Name)];
        var declared = SqlTypes.ToConvertedShape(model, parameter.Type, parameter.At);
        if (declared is UnknownShape unknown)
            return Value.Unknown(unknown);
        var json = SchemaRules.ResolveType(model, parameter.Type)?.Type == BuiltInType.Json;
        return summaries.DeclaredParameters.Content(parameter, function.Span) is { } content
            ? json ? LiveJson(content, because) : Value.Computed(new JsonTextShape(content) { Text = declared as ScalarShape }, because)
            : json ? LiveJson(OfAnyShape(parameter), because)
            : Value.Computed(SqlTypes.AtMostWherePassedShort(declared), because);
    }

    private static UnknownShape OfAnyShape(Parameter parameter) => new(IrUnknownReason.JsonShapeUnknown, $"{parameter.Name} is a json parameter: its shape is in the data.", parameter.At);

    private static Value LiveJson(Shape content, EquatableArray<IrNullReason> because) => new(content, because, IsLiveJson: true) { IsLongJson = true, IsTypeJson = true };

    /// <summary>
    /// What a parameter holds for one call: the argument, converted to the parameter's type as an assignment converts it (a
    /// string cut short, an overflow NULL under a caller's ANSI_WARNINGS and ARITHABORT off: observed,
    /// An_argument_is_converted_to_its_parameters_type_as_an_assignment_is), null exactly when the argument may be or the
    /// conversion may overflow or round to fewer places (<see cref="Converting"/>). <c>DEFAULT</c> passes the parameter's default (observed: Default_passes_the_parameters_default).
    /// An argument of the parameter's own type keeps its facts. One not modelled is any value of the type, or null
    /// (<c>parameter</c>), as a scalar function's parameter is. It holds the argument's mask whatever the conversion
    /// (observed: An_inline_functions_parameter_holds_its_arguments_mask_whatever_it_is_converted_to). One of the type <c>json</c> holds live JSON
    /// of that type, as any <c>json</c> value does.
    /// </summary>
    private Value Argument(Function function, Parameter parameter, ScalarExpression argument, ReadScope scope)
    {
        var declared = SqlTypes.ToConvertedShape(model, parameter.Type, parameter.At);
        var json = SchemaRules.ResolveType(model, parameter.Type)?.Type == BuiltInType.Json;
        var any = Value.Computed(SqlTypes.AtMostWherePassedShort(declared), [new IrNullReason(IrNullRule.Parameter, parameter.Name)]);
        if (declared is UnknownShape unknown)
            return MaskAlone(argument, scope) is { } alone ? Value.Unknown(unknown).Masked(alone, At(argument)) : Value.Unknown(unknown);

        // A parameter declared to hold JSON of a schema holds it, as every caller is claimed to send it, null exactly when the
        // argument may be (docs/decisions/0143-a-parameter-s-json-may-be-declared.md). The function's body takes it, so the
        // declaration is recorded as read there. DEFAULT sends the default, which no declaration covers, so it is read as it is below.
        if (Strip(argument) is not DefaultLiteral && summaries.DeclaredParameters.Content(parameter, function.Span) is { } content)
        {
            var passed = Expression(argument, scope);
            var because = passed.Shape is UnknownShape ? any.NullableBecause : passed.NullableBecause;
            return Holding(passed, json ? LiveJson(content, because) : Value.Computed(new JsonTextShape(content) { Text = declared as ScalarShape }, because));
        }

        Value value;
        if (Strip(argument) is DefaultLiteral)
        {
            // The default is read where the function is defined; a constant reads nothing there.
            if (parameter.Default is not { } fallback)
                return OfItsType(any);
            value = Expression(fallback, ReadScope.Statement(NameEnvironment.Empty, scope.State));
        }
        else
        {
            value = Expression(argument, scope);
        }

        if (value.Shape is UnknownShape || value.IsLiveJson)
            return Holding(value, OfItsType(any));
        var target = (declared as ScalarShape)?.BuiltIn;
        if (TypeOf(value) is { } from && target is not null && from == target)
            return value;
        var fits = LiteralOf(argument) is ({ } literal, var negative) && target is not null
            ? Conversions.Fits(literal, target, negative)
            : null;
        return Holding(value, OfItsType(Value.Computed(declared, Converting(value, declared, At(argument), summaries.Session, argument, fits: fits == true))));

        // A json value nests as JSON, and its shape is in the data, as a procedure's parameter's is.
        Value OfItsType(Value held) => json
            ? LiveJson(OfAnyShape(parameter), held.NullableBecause)
            : held;

        Value Holding(Value given, Value held) => given.MaskedBy is { } by ? held.Masked(by, At(argument)) : held;
    }

    /// <summary>
    /// A CLR table-valued function's rows: the columns its <c>RETURNS TABLE</c> declares, in that order and by those names
    /// (observed: A_clr_table_functions_columns_are_named_and_ordered_by_its_declaration). SQL Server converts each value the
    /// fill-row method sets to its column's type or fails the call, so the type's facts hold, in the column's collation
    /// (A_clr_functions_value_is_converted_to_its_declared_type_or_fails_the_call). Any value may be NULL: the server refuses
    /// <c>NOT NULL</c> in the declaration, with a key, a <c>CHECK</c>, a <c>DEFAULT</c> and <c>IDENTITY</c>
    /// (A_clr_table_functions_column_may_be_null_and_takes_no_not_null), so whatever a script writes of them proves nothing.
    /// How many rows it returns is the .NET code's.
    /// </summary>
    public LocalRelationValues ReadClrTable(TableFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        var name = function.Name.ToString();
        var table = function.Returns;
        var declared = table with
        {
            Columns = [.. table.Columns.Select(c => c with { Nullability = DeclaredNullability.Null, IsIdentity = false, HasDefault = false })],
            PrimaryKey = [],
            Checks = [],
            UniqueKeys = [],
        };
        var values = declared.Columns.Zip(table.Columns, (c, original) => c.IsComputed
            ? Value.Unknown(Unsupported(IrUnknownReason.Refused, $"{name}.{c.Name} is declared as a computed column, which SQL Server refuses in a CLR function (6526).", c.At))
            : SqlTypes.ClrRefuses(model, c.Type, column: true, c.At) is { } refused
                ? Value.Unknown(refused)
                : Declared(DeclaredValue(declared, c, name, temporary: false), original));
        return new LocalRelationValues([.. declared.Columns.Select(c => c.Name)], [.. values], null);

        // A column declared to return JSON of a schema holds text of that JSON, as a declared table column does, still nullable
        // (docs/decisions/0151-json-a-clr-function-returns-may-be-declared.md). The declaration is found by the column the model
        // holds, before its nullability was cleared above.
        Value Declared(Value value, Column original) =>
            value.Shape is ScalarShape text && summaries.DeclaredFunctions.Content(original, source) is { } content
                ? value with { Shape = new JsonTextShape(content) { Text = text } }
                : value;
    }

    /// <summary>
    /// An inline function's rows: its query read as a view's is (<see cref="ReadView"/>), in its own file and ANSI_NULLS, with
    /// its parameters holding the call's values, which the query reads as constants: a key compared with one is fixed. Its
    /// keys pass through as a view's do (<see cref="ViewKeys"/>).
    /// </summary>
    public LocalRelationValues ReadInline(InlineFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        var select = function.Query;
        var names = NameEnvironment.Empty.WithDeclarations(binder.Declarations(function.Parameters));
        var at = At(select);
        LocalRelationValues Fails(string detail) => LocalRelationValues.Unknown(Unsupported(IrUnknownReason.UnsupportedQuery, $"{function.Name}: {detail}", at));
        var refused = NotCreated(function, select, resolvedAtCreate: true);
        if (refused is not null && !IsReadAllTheSame(function))
            return refused;

        var read = WithCtes(
            select.WithCtesAndXmlNamespaces,
            ReadScope.Statement(names, FlowState.Start([])),
            scope =>
            {
                if (select.QueryExpression is not { } query || ForOf(query) is not null)
                    return Fails("a function whose query is FOR XML or FOR JSON is not modelled yet.");
                var bound = binder.Bind(query, null, scope.Names);
                var row = Query(bound, scope);
                return Holds(bound.Listed([], model.Names), row) is { } relation
                    ? WithPlain(row, r => relation with
                    {
                        Rows = r.Rows,
                        CommittedRows = r.CommittedRows,
                        GivesNoRow = r.GivesNoRow,
                        CommittedKeys = r.CommittedKeys,
                        SoughtRows = r.SoughtRows,
                        KeylessRows = r.KeylessRows,

                        // Each call gives its own parameters, so what a query with no FROM looks up by one is looked up for each row it is called for.
                        KeylessRowsForEachRow = r.LookedUp != KeyedBy.Nothing && query is QuerySpecification { FromClause: null, TopRowFilter: null } ? IrCardinality.Many : r.KeylessRowsForEachRow,
                        LookedUp = r.LookedUp,
                        LookedUpInTest = r.LookedUpInTest,
                        AtLeastOne = r.AtLeastOne,
                        Keys = Keys(query, r, scope, ReferenceEquals(r, row) ? CountedAs.Claimed : CountedAs.Plain),
                        SoughtKeys = Keys(query, r, scope, CountedAs.Sought),
                    })
                    : Unlisted(function.Name.ToString(), row, at);
            },
            LocalRelationValues.Unknown,
            warned: select);
        return refused ?? read;
    }
}
