using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Whether SQL Server surely accepts the query of a view or an inline function, as it creates it. As <see cref="AcceptedExpressions"/> does with an expression, it
/// holds a list of forms seen to be accepted, and any other is a doubt: joins and <c>APPLY</c> of the project's tables, views and inline functions, derived tables and
/// CTEs, with the clauses, set operations and subqueries <see cref="AcceptedQuery"/> reads. That what they name is there, and that no check refuses the
/// module, is <see cref="CreatedModules"/>'s question.
/// </summary>
/// <remarks>
/// A list of what the server refuses would never be finished: a call with too many arguments, an aggregate out of its place, a recursive CTE of two types and dozens more
/// each refuse the view. Queries made at random of the forms on this list are all accepted (observed: <c>RefusedQueryObservationTests</c>; decision 0260).
/// </remarks>
/// <param name="types">The types of expressions.</param>
/// <param name="collations">The collations of expressions.</param>
/// <param name="model">The project's model.</param>
/// <param name="binder">The binder of the module.</param>
/// <param name="isBound">Whether the module is <c>WITH SCHEMABINDING</c>, so that all it names must be too (4513), by its schema (4512), with no <c>*</c> (1054).</param>
internal sealed class AcceptedQueries(OperandTypes types, OperandCollations collations, DatabaseModel model, Binder binder, bool isBound)
{
    /// <summary>The most columns a view may have (4505).</summary>
    private const int MostColumns = 1024;

    /// <summary>The most parameters a function may have (180).</summary>
    private const int MostParameters = 2100;

    /// <summary>The most characters of a parameter's name, its <c>@</c> among them (103).</summary>
    private const int LongestName = 128;

    /// <summary>The collation of the string columns read so far of those that may meet (<see cref="Alone"/>), empty for the database's, whichever that is; null before the first.</summary>
    private string? collation;

    /// <summary>The types of expressions.</summary>
    public OperandTypes Types => types;

    /// <summary>The project's model.</summary>
    public DatabaseModel Model => model;

    /// <summary>The binder of the module.</summary>
    public Binder Binder => binder;

    /// <summary>Whether the module is <c>WITH SCHEMABINDING</c>.</summary>
    public bool IsBound => isBound;

    /// <summary>Whether the server surely accepts the query of <paramref name="view"/>, and the options it is created with.</summary>
    /// <param name="summaries">The run's summaries.</param>
    /// <param name="view">A view of the project.</param>
    /// <param name="binder">The binder of the view.</param>
    public static bool Accepts(Summaries summaries, View view, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(summaries);
        ArgumentNullException.ThrowIfNull(view);
        return view is { Query: { } query, Redefinition: null, Options.HasOthers: false }
            && new AcceptedQueries(summaries.OperandTypes, summaries.AnyCollations, summaries.Model, binder, view.Options.IsSchemaBound).IsAccepted(query, NameEnvironment.Empty, view.Columns);
    }

    /// <summary>Whether the server surely accepts the query of <paramref name="function"/>, its parameters and the options it is created with.</summary>
    /// <param name="summaries">The run's summaries.</param>
    /// <param name="function">An inline function of the project.</param>
    /// <param name="binder">The binder of the function.</param>
    public static bool Accepts(Summaries summaries, InlineFunction function, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(summaries);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(binder);
        return function is { Redefinition: null, Options.HasOthers: false, Parameters.Count: <= MostParameters } && function.Parameters.All(p => IsAccepted(summaries, p)) && summaries.Model.Names.AllDiffer([.. function.Parameters.Select(p => p.Name)])
            && !NewIds.In(function.Query)
            && new AcceptedQueries(summaries.OperandTypes, summaries.AnyCollations, summaries.Model, binder, function.Options.IsSchemaBound)
                .IsAccepted(function.Query, NameEnvironment.Empty.WithDeclarations(binder.Declarations(function.Parameters)), []);
    }

    /// <summary>Whether a parameter is of a built-in type, with no default but NULL and no <c>NOT NULL</c>, which only a natively compiled module's may have (11555).</summary>
    private static bool IsAccepted(Summaries summaries, Parameter parameter) =>
        parameter is { IsOutput: false, IsReadOnly: false, IsNotNull: false, Name.Length: <= LongestName, Type: { Kind: not SqlTypeKind.Named } declared } && (parameter.Default is null || parameter.DefaultIsNull) && !NamesInDoubt.Holds(parameter.Name)
        && summaries.OperandTypes.Of(declared) is { Type: { } type } known && AcceptedExpressions.IsPlain(known) && SurelyCreatedTable.HasValidArguments(type);

    private bool IsAccepted(SelectStatement select, NameEnvironment names, IReadOnlyList<string> columns)
    {
        if (select is not { Into: null, On: null, OptimizerHints.Count: 0, ComputeClauses.Count: 0, QueryExpression: { } query } || select.WithCtesAndXmlNamespaces is { XmlNamespaces: not null } or { ChangeTrackingContext: not null }
            || !AcceptedExpressions.NestsFewEnough(select) || columns.Any(NamesInDoubt.Holds) || Identifiers.InDoubt(select))
        {
            return false;
        }

        // One that nothing reads is refused as any other is (8155). Two of one name are refused before this is asked (239, RepeatedCte), so that check only keeps the list whole.
        var with = types.Bind(select.WithCtesAndXmlNamespaces, names, binder);
        return model.Names.AllDiffer([.. with.Ctes.Select(c => c.Symbol.Definition.ExpressionName.Value)])
            && with.Ctes.All(c => !c.Symbol.IsRecursive && !IsTemporary(c.Symbol.Definition.ExpressionName) && AreNamed(c.Symbol.Columns) && IsAccepted(c.Query, around: null))
            && binder.Bind(query, null, with.Names) is var bound && AreNamed(bound.Listed(columns, model.Names)) && IsAccepted(bound, around: null);
    }

    /// <summary>Whether a CTE's name is a temporary table's, which a view or function may not read (4508, 2772).</summary>
    private static bool IsTemporary(Identifier name) => name.Value.StartsWith('#');

    /// <summary>Whether a relation's columns are each surely named once (8155, 4506, 8156), and not too many.</summary>
    /// <param name="names">Their names; null where they can't be listed.</param>
    public bool AreNamed(IReadOnlyList<string>? names) => names is { Count: <= MostColumns } && model.Names.AllDiffer(names);

    /// <summary>Whether the server surely accepts a query.</summary>
    /// <param name="query">The query.</param>
    /// <param name="around">The query it stands in, whose columns it may read; null for none.</param>
    /// <param name="isOperand">Whether it is a set operation's, which may not be sorted (156).</param>
    /// <param name="isValue">Whether it stands in an expression, whose other strings may meet its columns.</param>
    public bool IsAccepted(BoundQuery query, AcceptedQuery? around, bool isOperand = false, bool isValue = false) => query switch
    {
        BoundParenthesis { Syntax: { OrderByClause: null, OffsetClause: null, ForClause: null } } parenthesis => IsAccepted(parenthesis.Inner, around, isOperand: true, isValue),
        BoundSetOperation { Operation: { OrderByClause: null, OffsetClause: null, ForClause: null } operation } set =>
            (!operation.All || operation.BinaryQueryExpressionType == BinaryQueryExpressionType.Union) && !QueryChain.Regrouped(set)
            && IsAccepted(set.First, around, isOperand: true, isValue) && IsAccepted(set.Second, around, isOperand: true, isValue) && AreCombined(set, isValue),
        BoundSpecification specification => (!isOperand || specification.Query.OrderByClause is null) && new AcceptedQuery(this, specification, around, isValue).IsAccepted(),
        _ => false,
    };

    /// <summary>Whether the queries of a set operation give as many columns, of types the server combines and compares, and each of one collation.</summary>
    private bool AreCombined(BoundSetOperation set, bool isValue) =>
        types.Given(QueryChain.Of(set), binder) is [{ Count: var count }, ..] given
        && Enumerable.Range(0, count).All(i => OperandTypes.Together([.. given.Select(g => g[i])]) is { Type: not null } together && AcceptedExpressions.IsPlain(together))
        && QueryChain.Of(set).Select(q => collations.Columns(q, binder) ?? []).ToList() is var strings && strings.All(s => s.Count == count)
        && Enumerable.Range(0, count).All(i => Alone(() => strings.All(s => IsOfOne(s[i])), unless: isValue));

    /// <summary>
    /// Whether the server accepts a part of a query whose strings meet none outside it: an item of a list, a condition, or a query read as a table. The columns such a part reads
    /// are of one collation, and another part's may be of another. Those of a part around it are kept for what it goes on to read.
    /// </summary>
    /// <param name="isAccepted">Reads the part.</param>
    /// <param name="unless">Whether its strings may meet some outside it all the same.</param>
    public bool Alone(Func<bool> isAccepted, bool unless = false)
    {
        if (unless)
            return isAccepted();
        var around = collation;
        collation = null;
        var accepted = isAccepted();
        collation = around;
        return accepted;
    }

    /// <summary>Whether a column, if it is a string, has the collation of every other it may meet.</summary>
    /// <param name="column">The column.</param>
    /// <param name="scope">The scope it is read in.</param>
    public bool IsOfOneCollation(ColumnReferenceExpression column, QueryScope scope) =>
        types.Of(column, scope, binder) is { Type: { IsString: false, Family: not TypeFamily.LargeObject } } || IsOfOne(collations.Of(column, scope, binder));

    private bool IsOfOne(StringCollation? given)
    {
        if (given is { Strength: CollationStrength.NoString or CollationStrength.Default })
            return true;
        if (given is not { Strength: CollationStrength.Column })
            return false;
        var name = given.OfDatabase ? "" : given.Name;
        collation ??= name;
        return name is not null && string.Equals(collation, name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Finds a name without brackets that the server may not take (<see cref="NamesInDoubt"/>).</summary>
    private sealed class Identifiers : TSqlFragmentVisitor
    {
        private bool found;

        public static bool InDoubt(TSqlFragment query)
        {
            var finder = new Identifiers();
            query.Accept(finder);
            return finder.found;
        }

        public override void Visit(Identifier node) => found |= node.QuoteType == QuoteType.NotQuoted && NamesInDoubt.Holds(node.Value);
    }

    /// <summary>Finds a call of <c>NEWID</c>, which a function may not make (443).</summary>
    private sealed class NewIds : TSqlFragmentVisitor
    {
        private bool found;

        public static bool In(TSqlFragment query)
        {
            var finder = new NewIds();
            query.Accept(finder);
            return finder.found;
        }

        public override void Visit(FunctionCall node) => found |= Typer.TypingOf(node)?.Function == ScalarFunctions.NewId;
    }
}
