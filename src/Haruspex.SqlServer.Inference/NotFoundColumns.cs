using System.Globalization;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The columns SQL Server can't find, wherever a body names them, and the warning HAR2110 for each that reaches no output
/// (docs/decisions/0230-a-column-sql-server-can-t-find-is-a-warning-where-it-reaches-no-output.md). The typer records each column
/// it binds, and the coverage pass binds the rest, the clauses the typer never reads for a value: WHERE, ON, HAVING, GROUP BY,
/// ORDER BY, the conditions of IF, WHILE and CASE, an aggregate's argument, RETURN, and the subqueries in them. Neither changes a
/// value: a column found here claims nothing, and is only warned of. A trigger's body, which nothing walks, is bound on its own.
/// </summary>
/// <remarks>
/// <para>
/// A warning is given only where the server surely refuses the reference (<see cref="Unresolved.Refusal"/>), and only over sources
/// whose columns are surely known: a table of the project not named through a synonym, a view, a CTE, a derived table, a table
/// variable, a temporary table, or a trigger's <c>inserted</c> and <c>deleted</c>. Over anything else (a table-valued function, OUTPUT,
/// MERGE, APPLY, a table outside the project) nothing is said. A place is warned of once however often it is walked; a caller's temporary
/// table, once for each caller.
/// </para>
/// <para>
/// When the server refuses it follows its binding order, observed in <c>BindingObservationTests.ColumnsNotFound</c>: it binds a
/// statement's names in order, and the first it can't find decides, a table deferring the statement to when it runs, a column
/// refusing the module at CREATE. That order is not modelled, so a statement that also names a table which may not be there at
/// CREATE is worded for both. A table, view or function of the project is there only where the server surely creates it, by the
/// question HAR2109 asks (<see cref="CreatedModules"/>; decision 0260).
/// </para>
/// </remarks>
/// <param name="model">The model whose bodies are read.</param>
/// <param name="callers">The procedures being walked, the outermost first (<see cref="ProcedureCalls"/>'s stack).</param>
/// <param name="created">What the server surely creates.</param>
/// <param name="bindings">The run's binders.</param>
/// <param name="types">The types of expressions, which hold each statement's CTEs for <paramref name="stored"/>.</param>
/// <param name="stored">What says whether the server reads what an <c>UPDATE</c> sets.</param>
/// <param name="refusal">The first refusal of a module or a query file, sure or not (<see cref="ModuleRefusals"/>), or null.</param>
internal sealed partial class NotFoundColumns(
    DatabaseModel model, Func<IReadOnlyList<ObjectName>> callers, CreatedModules created, Bindings bindings, OperandTypes types, WrittenColumns stored, Func<object, FoundRefusal?> refusal)
{
    /// <summary>A column the server can't find, where it is read, and what decides when the server refuses it.</summary>
    /// <param name="Column">The binder's resolution: its detail and the error.</param>
    /// <param name="Name">The column's name, as written.</param>
    /// <param name="Temporary">The temporary table it is a column of, when that is the only source it can be of.</param>
    /// <param name="Caller">The procedure or query file that creates <paramref name="Temporary"/>, when the module reading it doesn't.</param>
    private sealed record Found(Unresolved Column, string Name, string? Temporary, string? Caller);

    private readonly Dictionary<(SourceLocation At, string? Caller), Found> found = [];

    /// <summary>The <c>UPDATE</c>s whose <c>SET</c> the server may not read, so that a column it can't find there refuses nothing (<see cref="WrittenColumns.ReadsSet"/>).</summary>
    private readonly HashSet<UpdateSpecification> unread = new(ReferenceEqualityComparer.Instance);

    /// <summary>The query file being walked, its path and statements, which is the outermost caller when it calls a procedure.</summary>
    public QueryFile? File { get; set; }

    // ---- recording -------------------------------------------------------------------------------------------------------

    /// <summary>Records a column reference the binder can't resolve, if the server surely refuses it over sources whose columns are known.</summary>
    /// <param name="column">The binder's resolution.</param>
    /// <param name="reference">The reference.</param>
    /// <param name="scope">The scope it was resolved in.</param>
    public void Record(Unresolved column, ColumnReferenceExpression reference, QueryScope scope)
    {
        if (column.Refusal is null || column.Problem.At is not { } at)
            return;
        var sources = column is MissingColumn { Owner: { } owner } ? [owner] : Chain(scope).ToList();
        var module = Of(at);
        if (sources.Any(s => !Certain(s, module)))
            return;

        // A temporary table is the column's when it is the one source the name can be of: its qualifier, or the nearest scope's only source.
        var temporary = (column is MissingColumn { Owner: { } named } ? named : scope.Sources is [var only] ? only : null)?.Target is RelationTarget { Relation: TemporaryTable { Name: var t } }
            ? t
            : null;
        string? caller = null;
        if (temporary is not null && module is not null)
        {
            switch (CreationOf(module.Statements, at, temporary))
            {
                case Creation.Before:
                    break;
                case Creation.Maybe:
                    return;
                default:
                    caller = CreatorOf(module.Name, temporary);
                    if (caller is null)
                        return;
                    break;
            }
        }

        // A name with no qualifier may be a column of any caller's temporary table it can see, and a caller's table has what
        // columns that caller gives it: one may have the name. Only the nearest scope's only source is followed, caller by caller.
        var theirs = sources.Any(s => s.Target is RelationTarget { Relation: TemporaryTable { Name: var other } }
            && !NameComparison.Folded.Equals(other, temporary)
            && (module is null || CreationOf(module.Statements, at, other) != Creation.Before));
        if (theirs && column is not MissingColumn { Owner: not null })
            return;

        found.TryAdd((at, caller), new Found(column, StatementNames.Column(reference), temporary, caller));
    }

    /// <summary>The sources a name may be of: those of its scope and every scope around it.</summary>
    private static IEnumerable<BoundSource> Chain(QueryScope scope)
    {
        for (var s = scope; s is not null; s = s.Parent)
        {
            foreach (var source in s.Sources)
                yield return source;
        }
    }

    /// <summary>
    /// Whether a source's columns are surely those the server sees: not through a synonym, and not a relation of another kind.
    /// <c>inserted</c> and <c>deleted</c> are a trigger's own; an <c>OUTPUT</c>'s are not followed.
    /// </summary>
    private static bool Certain(BoundSource source, Owner? module) => source.Target switch
    {
        TableTarget => !source.ThroughSynonym,
        RelationTarget { Relation: PseudoTable } => module is { Module: Trigger },
        RelationTarget { Relation: CommonTable or DerivedTable or ViewRelation or TableVariable or TemporaryTable or ValuesTable } => true,
        _ => false,
    };

    /// <summary>The nearest procedure walked, or the query file, outside <paramref name="module"/> that creates <paramref name="temporary"/>.</summary>
    private string? CreatorOf(string module, string temporary)
    {
        foreach (var name in callers().Reverse())
        {
            if (name.ToString() != module && model.FindProcedure(name) is { Body: SqlBody { Statements: var statements } } && Creates(statements, temporary))
                return name.ToString();
        }

        return File is { } file && file.Path != module && Creates(file.Statements, temporary) ? file.Path : null;
    }

    /// <summary>Whether a temporary table a module reads is surely its own where it is read.</summary>
    private enum Creation
    {
        /// <summary>The module doesn't create it before the place: it is a caller's.</summary>
        None,

        /// <summary>The module surely creates it before the place: every path to the place passes the CREATE.</summary>
        Before,

        /// <summary>It may be either: created before only in a branch, or in a loop around the place.</summary>
        Maybe,
    }

    /// <summary>
    /// Whether <paramref name="temporary"/> is the module's own at a place: created by a statement every path to the place passes
    /// (the state HAR2014 follows), the caller's when it is created only after, and either when it is created in a branch before
    /// the place or the place is in a loop.
    /// </summary>
    private static Creation CreationOf(StatementList? statements, SourceLocation at, string temporary)
    {
        if (statements is null)
            return Creation.None;
        var made = StatementNames.Creating(statements, temporary);
        if (made.Count == 0)
            return Creation.None;
        if (Before(statements, at, temporary))
            return Creation.Before;
        var loops = new LoopFinder(at);
        statements.Accept(loops);
        return loops.Within || made.Any(m => Earlier(m, at)) ? Creation.Maybe : Creation.None;
    }

    /// <summary>Whether a statement of <paramref name="statements"/> that every path to <paramref name="at"/> passes creates the table.</summary>
    private static bool Before(StatementList statements, SourceLocation at, string temporary)
    {
        foreach (var statement in statements.Statements)
        {
            if (Holds(statement, at))
            {
                return statement switch
                {
                    BeginEndBlockStatement block => Before(block.StatementList, at, temporary),
                    TryCatchStatement attempt => attempt.TryStatements.Statements.Any(s => Holds(s, at)) && Before(attempt.TryStatements, at, temporary),
                    IfStatement branch => Branch(branch.ThenStatement) || Branch(branch.ElseStatement),
                    WhileStatement loop => Branch(loop.Statement),
                    _ => false,
                };
            }

            if (StatementNames.Creates(statement, temporary))
                return true;
        }

        return false;

        bool Branch(TSqlStatement? branch)
        {
            if (branch is null || !Holds(branch, at))
                return false;
            var list = new StatementList();
            list.Statements.Add(branch);
            return Before(list, at, temporary);
        }
    }

    private static bool Earlier(TSqlFragment fragment, SourceLocation at) =>
        fragment.StartLine < at.Line || (fragment.StartLine == at.Line && fragment.StartColumn < at.Column);

    private sealed class LoopFinder(SourceLocation at) : TSqlFragmentVisitor
    {
        public bool Within { get; private set; }

        public override void Visit(WhileStatement node) => Within |= Holds(node, at);
    }

    // ---- the coverage pass -----------------------------------------------------------------------------------------------

    /// <summary>
    /// Binds every column a query reads in its own clauses, and each subquery in them in its own scope: those the typer binds for
    /// a value again, which is harmless, and those it never reads.
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="scope">The scope the typer reads it in.</param>
    /// <param name="binder">The body's binder.</param>
    public void Specification(QuerySpecification query, QueryScope scope, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.FromClause?.TableReferences.Any(HasPivot) == true)
            return;
        var checker = new Checker(this, binder, scope);
        foreach (var element in query.SelectElements)
            element.Accept(checker);
        foreach (var reference in query.FromClause?.TableReferences ?? [])
            Joins(reference, checker, binder, scope);
        query.WhereClause?.Accept(checker);
        query.GroupByClause?.Accept(checker);
        query.HavingClause?.Accept(checker);
        query.TopRowFilter?.Accept(checker);
        query.OffsetClause?.Accept(checker);

        // A one-part name in ORDER BY is a column of the select list before any source's (SQL Server's rule), so one that names
        // a column of the select list is not bound against the sources.
        foreach (var element in query.OrderByClause?.OrderByElements ?? [])
        {
            if (!StatementNames.NamesSelectListColumn(query, element.Expression, model.Names))
                element.Accept(checker);
        }
    }

    /// <summary>The joins' conditions, read in the query's scope, and each derived table's own query, bound in the scope around the query.</summary>
    private void Joins(TableReference reference, Checker checker, Binder binder, QueryScope scope)
    {
        switch (reference)
        {
            case QualifiedJoin join:
                Joins(join.FirstTableReference, checker, binder, scope);
                Joins(join.SecondTableReference, checker, binder, scope);
                join.SearchCondition?.Accept(checker);
                break;
            case UnqualifiedJoin join:
                Joins(join.FirstTableReference, checker, binder, scope);
                Joins(join.SecondTableReference, checker, binder, scope);
                break;
            case JoinParenthesisTableReference parenthesis:
                Joins(parenthesis.Join, checker, binder, scope);
                break;
            case QueryDerivedTable derived:
                Query(derived.QueryExpression, scope.Parent, scope.Names, binder);
                break;
        }
    }

    /// <summary>Binds a query that the typer may not read, and checks each of its query specifications.</summary>
    private void Query(QueryExpression query, QueryScope? outer, NameEnvironment names, Binder binder) => Each(binder.Bind(query, outer, names), binder);

    /// <summary>Checks each query specification of a bound query.</summary>
    private void Each(BoundQuery part, Binder binder)
    {
        switch (part)
        {
            case BoundSpecification specification:
                Specification(specification.Query, specification.Scope, binder);
                break;
            case BoundSetOperation set:
                Each(set.First, binder);
                Each(set.Second, binder);
                break;
            case BoundParenthesis parenthesis:
                Each(parenthesis.Inner, binder);
                break;
        }
    }

    /// <summary>
    /// Binds the columns a statement reads outside its queries: a condition of IF or WHILE, RETURN's value, an UPDATE's SET and
    /// WHERE, a DELETE's WHERE, each read in the scope the statement starts in.
    /// </summary>
    /// <param name="statement">The statement.</param>
    /// <param name="at">The scope it starts in.</param>
    /// <param name="typer">The body's typer, which reads a statement's CTEs.</param>
    /// <param name="binder">The body's binder.</param>
    public void Statement(TSqlStatement statement, ReadScope at, Typer typer, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(at);
        ArgumentNullException.ThrowIfNull(typer);
        switch (statement)
        {
            case IfStatement branch:
                branch.Predicate.Accept(new Checker(this, binder, at.Bound));
                break;
            case WhileStatement loop:
                loop.Predicate.Accept(new Checker(this, binder, at.Bound));
                break;
            case ReturnStatement { Expression: { } value }:
                value.Accept(new Checker(this, binder, at.Bound));
                break;
            case UpdateStatement { UpdateSpecification: var update } updating:
                typer.WithCtes(updating.WithCtesAndXmlNamespaces, at, scope =>
                {
                    WithCtes(updating.WithCtesAndXmlNamespaces, at.Bound.Names, binder);
                    Update(update, scope.Names, binder);
                    return true;
                }, _ => false);
                break;
            case DeleteStatement { DeleteSpecification: var delete } deleting:
                typer.WithCtes(deleting.WithCtesAndXmlNamespaces, at, scope =>
                {
                    Delete(delete, scope.Names, binder);
                    return true;
                }, _ => false);
                break;
        }
    }

    /// <summary>The names in force in a statement with its CTEs, whose queries <see cref="WrittenColumns"/> then finds.</summary>
    private BoundWith WithCtes(WithCtesAndXmlNamespaces? with, NameEnvironment names, Binder binder) => types.Bind(with, names, binder);

    /// <summary>The columns an <c>UPDATE</c> reads: its <c>WHERE</c>, its joins and the values it sets, which the server may not read. The statement's CTEs are in <paramref name="names"/>.</summary>
    private void Update(UpdateSpecification update, NameEnvironment names, Binder binder)
    {
        var bound = binder.BindUpdate(update, names).Scope;
        var checker = new Checker(this, binder, bound);
        update.WhereClause?.Accept(checker);
        foreach (var reference in update.FromClause?.TableReferences ?? [])
            Joins(reference, checker, binder, bound);
        foreach (var set in update.SetClauses.OfType<AssignmentSetClause>())
            set.NewValue?.Accept(checker);
        if (!stored.ReadsSet(update, names, binder))
            unread.Add(update);
    }

    /// <summary>The columns a <c>DELETE</c> reads: its <c>WHERE</c> and its joins.</summary>
    private void Delete(DeleteSpecification delete, NameEnvironment names, Binder binder)
    {
        var query = new QuerySpecification { FromClause = delete.FromClause ?? new FromClause { TableReferences = { delete.Target } }, WhereClause = delete.WhereClause };
        var bound = ((BoundSpecification)binder.Bind(query, null, names)).Scope;
        var checker = new Checker(this, binder, bound);
        delete.WhereClause?.Accept(checker);
        foreach (var reference in delete.FromClause?.TableReferences ?? [])
            Joins(reference, checker, binder, bound);
    }

    private static bool HasPivot(TableReference reference) => reference switch
    {
        PivotedTableReference or UnpivotedTableReference => true,
        QualifiedJoin join => HasPivot(join.FirstTableReference) || HasPivot(join.SecondTableReference),
        UnqualifiedJoin join => HasPivot(join.FirstTableReference) || HasPivot(join.SecondTableReference),
        JoinParenthesisTableReference parenthesis => HasPivot(parenthesis.Join),
        _ => false,
    };

    /// <summary>
    /// Binds each column reference it meets in one scope; a subquery is bound in a scope of its own, inside this one. It doesn't
    /// go into OUTPUT, nor into the first argument of a function that takes a date part there (<c>DATEADD(day, …)</c>).
    /// </summary>
    private sealed class Checker(NotFoundColumns columns, Binder binder, QueryScope scope) : TSqlFragmentVisitor
    {
        /// <summary>The arguments that are keywords, not columns, in the calls walked so far.</summary>
        private readonly HashSet<TSqlFragment> keywords = [];

        public override void ExplicitVisit(ColumnReferenceExpression node)
        {
            if (!keywords.Contains(node) && binder.Resolve(node, scope) is Unresolved unresolved)
                columns.Record(unresolved, node, scope);
        }

        public override void ExplicitVisit(ScalarSubquery node) => columns.Query(node.QueryExpression, scope, scope.Names, binder);

        public override void ExplicitVisit(QueryDerivedTable node) => columns.Query(node.QueryExpression, scope.Parent, scope.Names, binder);

        public override void ExplicitVisit(OutputClause node)
        {
        }

        public override void ExplicitVisit(OutputIntoClause node)
        {
        }

        public override void ExplicitVisit(FunctionCall node)
        {
            if (node.CallTarget is not null)
            {
                base.ExplicitVisit(node);
                return;
            }

            // An unqualified call is of a built-in function. An argument the catalogue says is a keyword (ISJSON's kind) ScriptDom
            // parses as a column's name, which SQL Server doesn't bind; and of a function the catalogue lacks, which argument is a
            // keyword can't be told, so none is checked.
            if (BuiltInFunctions.Named(node.FunctionName.Value) is not { } function)
                return;
            if (function.KeywordArgument is { } keyword && keyword < node.Parameters.Count)
                keywords.Add(node.Parameters[keyword]);
            base.ExplicitVisit(node);
        }

        // An ODBC function's interval (SQL_TSI_DAY, in TIMESTAMPADD) is a keyword ScriptDom parses as a column's name, and the
        // catalogue doesn't list the ODBC functions, so which argument is one can't be told: none is checked.
        public override void ExplicitVisit(OdbcFunctionCall node)
        {
        }
    }

    // ---- the warnings ----------------------------------------------------------------------------------------------------

    /// <summary>A module of the project, or a query file, whose text holds a place.</summary>
    /// <param name="Name">The object's name, or the file's path.</param>
    /// <param name="Kind">What a message calls it: procedure, trigger, function, view or file.</param>
    /// <param name="Span">Where its definition is.</param>
    /// <param name="Statements">Its body's statements; null for a view or an inline function, which is a query.</param>
    /// <param name="Deferred">Whether a statement of it can be deferred to when it runs: false for a view or inline function.</param>
    /// <param name="Body">Its text: the statements, or a view's or inline function's query.</param>
    /// <param name="Module">The module, or null for a file or a DDL trigger, which is in no schema.</param>
    private sealed record Owner(string Name, string Kind, SourceSpan Span, StatementList? Statements, bool Deferred, TSqlFragment? Body, SchemaObject? Module);

    /// <summary>The modules a warning given says SQL Server refuses to create.</summary>
    public HashSet<string> SaidRefused { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The warning for each place recorded that no unknown in <paramref name="document"/> already reports, in the order of the
    /// files and the positions in them.
    /// </summary>
    /// <param name="document">The document, whose unknowns are reported each with a note of its own.</param>
    /// <param name="queries">The query files walked.</param>
    /// <param name="refusedObjects">The views and functions SQL Server surely refuses to create for another reason (HAR2109's).</param>
    public IEnumerable<Diagnostic> Warnings(IrDocument document, IReadOnlyList<QueryFile> queries, IEnumerable<string> refusedObjects)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(queries);
        ArgumentNullException.ThrowIfNull(refusedObjects);
        Triggers();
        var reported = document.Unknowns.Select(u => u.At).ToHashSet(StringComparer.Ordinal);
        var places = found
            .Where(f => !reported.Contains(f.Key.At.ToString()))
            .SelectMany(f => Of(f.Key.At, queries) is { } owner ? [(f.Key.At, Found: f.Value, Owner: owner)] : Array.Empty<(SourceLocation At, Found Found, Owner Owner)>())
            .OrderBy(f => f.At.File, StringComparer.Ordinal).ThenBy(f => f.At.Line).ThenBy(f => f.At.Column)
            .ToList();

        var refused = Refused(queries, refusedObjects);

        // A file the server only parses isn't refused, and calls nothing either.
        var parsed = queries.Where(q => FileSettings.IsOnlyParsed(q.Statements)).Select(q => q.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var (at, column, owner) in places.Where(p => !(p.Owner.Kind == "file" && parsed.Contains(p.Owner.Name)) && !(p.Found.Caller is { } caller && parsed.Contains(caller))))
        {
            if (Warning(at, column, owner, refused, First(owner, queries)) is { } message)
                yield return InferenceCodes.ColumnNotFound.At(at, message);
        }
    }

    /// <summary>
    /// Whether SQL Server surely refuses the statement at a place for a column it can't find, whatever reports the column, or for a call in <c>FROM</c> that is refused or that the declared
    /// level lacks (208), or refuses the module the statement is in, as a warning given says (<see cref="SaidRefused"/>). Asked once every warning has been given.
    /// </summary>
    /// <param name="at">A place in a statement, a view or an inline function.</param>
    /// <param name="queries">The query files walked.</param>
    /// <param name="calls">The calls refused for the types they are given, whoever calls (<see cref="Summaries.RefusedCalls"/>).</param>
    public bool Refuses(SourceLocation at, IReadOnlyList<QueryFile> queries, IReadOnlySet<SourceLocation> calls)
    {
        if (Of(at, queries) is not { } owner)
            return false;
        if (SaidRefused.Contains(owner.Name))
            return true;
        var statement = owner.Statements is { } statements ? StatementAt(statements, at) : null;
        if ((statement is null ? owner.Body : Bound(statement)) is { } compiled
            && (RowsetCalls.AreRefusedIn(compiled) || Typer.NotFound(compiled, model).Count > 0
                || calls.Any(c => c.File == at.File && (statement is null ? Within(owner.Span, c) : Holds(compiled, c)))))
        {
            return true;
        }

        // A caller's temporary table refuses the statement for that caller alone.
        return found.Keys.Any(k => k.Caller is null && k.At.File == at.File && (statement is null ? owner.Statements is null && Within(owner.Span, k.At) : Holds(Bound(statement), k.At) && !Silenced(statement, k.At)));
    }

    /// <summary>Whether <paramref name="file"/> names a column the server can't find, whatever reports it: its error may be the first the file gives.</summary>
    /// <param name="file">A query file walked.</param>
    public bool IsIn(QueryFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return found.Keys.Any(k => k.At.File == file.Path);
    }

    /// <summary>
    /// The views and inline functions SQL Server may not have created, which are then perhaps not there for a statement that reads
    /// them: one with a column the server can't find, whatever reports it, one it refuses for another reason (HAR2109's), and one
    /// that names a table that may not be there, a view or function of these included. An unknown alone is no reason: it says what
    /// haruspex can't type, not what the server refuses.
    /// </summary>
    private HashSet<string> Refused(IReadOnlyList<QueryFile> queries, IEnumerable<string> refusedObjects)
    {
        var queried = Modules(queries).Where(m => !m.Deferred).ToList();
        var refused = queried
            .Where(m => found.Keys.Any(k => k.At.File == m.Span.File && Within(m.Span, k.At)))
            .Select(m => m.Name)
            .Concat(refusedObjects)
            .Concat(queried.Where(m => m.Body is { } body && LevelRefuses(body)).Select(m => m.Name))
            .Concat(Unchecked())
            .ToHashSet(StringComparer.Ordinal);
        for (var more = true; more;)
        {
            more = false;
            foreach (var module in queried.Where(m => !refused.Contains(m.Name)))
            {
                if (module.Body is { } body && Absents(body, module, refused).Any())
                    more |= refused.Add(module.Name);
            }
        }

        return refused;
    }

    /// <summary>
    /// The scalar and multi-statement functions SQL Server may not have created for a column it can't find, or for a type, XML
    /// schema collection or linked server it can't find, or for calling <c>UPDATE(column)</c>: one whose T-SQL body names a column or such an object, or makes that call. Their bodies are
    /// not all read here (a scalar function's only where it may return JSON), so a column of one is not known to be there; a
    /// function that names none is created, as far as columns go.
    /// </summary>
    private IEnumerable<string> Unchecked() =>
        model.Functions
            .Select(f => (f.Name, Body: f switch { ScalarFunction scalar => scalar.Body, TableFunction table => table.Body, _ => null }))
            .Where(f => f.Body is SqlBody { Statements: var body }
                && (StatementNames.NamesColumn(body) || StatementNames.Refusing(body, model, f.Name.Schema) is not null || StatementNames.AsksWhatChanged(body) || LevelRefuses(body)))
            .Select(f => f.Name.ToString());

    /// <summary>The first refusal of <paramref name="owner"/> for something other than a name it can't find, or null.</summary>
    private FoundRefusal? First(Owner owner, IReadOnlyList<QueryFile> queries) =>
        (owner.Module ?? (object?)queries.FirstOrDefault(q => owner.Kind == "file" && q.Path == owner.Name)) is { } text ? refusal(text) : null;

    /// <param name="at">Where the column is read.</param>
    /// <param name="column">The column.</param>
    /// <param name="owner">What reads it.</param>
    /// <param name="refused">The views and functions that may not be there.</param>
    /// <param name="first">The first refusal of <paramref name="owner"/> for something else.</param>
    private string? Warning(SourceLocation at, Found column, Owner owner, HashSet<string> refused, FoundRefusal? first)
    {
        var detail = Lowered(column.Column.Problem.Detail.TrimEnd('.'));

        // Some refusals end the check, a variable set beside a column it can't hold among them, and the server gives no later one; after others it
        // goes on and gives both (observed: BindingObservationTests.AfterARefusal). Which end it isn't kept here, so the message allows for one that comes before.
        // A statement that may wait until it runs is passed over, so one after it comes first too. One for another object's sake, a type the server refuses, is named below.
        var before = owner.Deferred && first is { IsForAnother: false, Why.Statement: var statementAt } && (statementAt is not { } place || Reaches(place, at) || MayWait());
        var error = string.Create(CultureInfo.InvariantCulture, $"{column.Column.Refusal}{(before ? ", unless it finds another error first" : "")}");
        var file = owner.Kind == "file";

        // A type, XML schema collection or linked server SQL Server can't find refuses the module for itself, and its error may
        // come first, in this statement or another: nothing is said.
        if (owner.Body is { } body && StatementNames.Refusing(body, model, SchemaOf(owner)) is not null)
            return null;

        // So does UPDATE(column) outside a trigger on a table or view.
        if (owner is { Module: not Trigger, Body: { } asking } && StatementNames.AsksWhatChanged(asking))
            return null;

        // So does a construct the declared level refuses at CREATE with an error of its own, a syntax error among them (decision
        // 0231).
        if (owner.Body is { } held && LevelRefuses(held))
            return null;

        // And a type of the project the server may not have created: the module is refused for it or for the column. One the
        // project lacks, anywhere among them, says nothing, as above.
        var doubted = owner.Body is { } text ? TypesInDoubt(owner, text) : [];
        if (doubted.Any(t => t.Found is null))
            return null;
        List<Absent> types = [.. doubted.Select(t => new Absent(t.Name, NotCreated))];

        // A trigger is refused for a table or view that isn't there, or a view it can't be on, before its body is read (8197).
        if (owner.Module is Trigger trigger)
        {
            if ((model.FindTable(trigger.Parent) ?? model.FindReadable(trigger.Parent)) is not { } on || !(on is Table || (on is View && trigger.InsteadOf)))
                return null;
            if (!IsThere(on, owner))
                types.Add(new Absent(on.Name.ToString(), NotCreated));
        }

        if (!owner.Deferred)
        {
            if (owner.Body is not SelectStatement query || Silenced(query, at))
                return null;

            // Never deferred: refused at CREATE whatever it meets first, but for a name it can't find, met first, with that error.
            List<Absent> others = [.. types, .. Absents(query, owner, refused)];
            return others.Count > 0 ? RefusedForOneOf(others) : RefusedAtCreate();
        }

        if (owner.Statements is null || StatementAt(owner.Statements, at) is not { } statement || Silenced(statement, at))
            return null;

        // Refused at CREATE for the type or for the column, unless the statement also waits: then which isn't said.
        if (types.Count > 0)
            return Absents(Bound(statement), owner, refused).Any() ? null : RefusedForOneOf(types);

        // A statement bound only when it runs fails for the first name it can't find then: one other than a temporary table may
        // come before the column, with an error of its own, so nothing is said.
        if (column.Temporary is not null && Absents(Bound(statement), owner, refused, temporaries: false).Any())
            return null;
        if (column.Caller is { } caller)
            return $"When {caller} calls the {owner.Kind} {owner.Name}, SQL Server refuses this statement as it runs: the {column.Temporary} {caller} creates has no column {column.Name} (error {error}).";
        if (column.Temporary is { } temporary)
            return $"SQL Server refuses this statement of the {owner.Kind} {owner.Name} when it runs: {temporary} has no column {column.Name} (error {error}). The {owner.Kind} creates {temporary} itself, so the statement is bound only when it runs.";

        // The first in the order may be there after all and a later one not, so each is named.
        if (Absents(Bound(statement), owner, refused).ToList() is { Count: > 0 } absent)
        {
            var when = file ? "before any of it runs" : "at CREATE";
            return $"SQL Server refuses the {owner.Kind} {owner.Name}: {detail} (error {error}). It does so {when}, or, if it meets {Listed(absent)} first in the statement and can't find it, only when the statement runs.";
        }

        return RefusedAtCreate();

        bool MayWait() => column.Temporary is not null
            || (owner.Statements is { } statements && StatementAt(statements, at) is { } waiting && Absents(Bound(waiting), owner, refused).Any());

        string Refuses()
        {
            SaidRefused.Add(owner.Name);
            return Refused();
        }

        string Refused() => file ? $"SQL Server refuses the file {owner.Name} before any of it runs" : $"SQL Server refuses to create the {owner.Kind} {owner.Name}";
        string RefusedAtCreate() => $"{Refuses()}: {detail} (error {error}).";
        string RefusedForOneOf(IReadOnlyList<Absent> others) => $"{Refuses()}: {detail} (error {error}), or, if it meets {Listed(others)} first and can't find it, for that.";
    }

    /// <summary>Whether <paramref name="place"/> is at or before <paramref name="at"/> in their file.</summary>
    private static bool Reaches(SourceLocation place, SourceLocation at) => place.Line < at.Line || (place.Line == at.Line && place.Column <= at.Column);

    /// <summary>An object that may not be there when the module is created, as a message names it.</summary>
    /// <param name="Name">Its name, with what it is where that is the reason: <c>the synonym shop.lines</c>.</param>
    /// <param name="Why">Why it may not be there, as a clause; null where the name says it.</param>
    private readonly record struct Absent(string Name, string? Why);

    /// <summary>Why an object of the project that the server doesn't surely create may not be there.</summary>
    private const string NotCreated = "which SQL Server may not have created";

    /// <summary>Each of <paramref name="absent"/> once, those with one reason together: <c>a, b or c, which SQL Server may not have created,</c>.</summary>
    private static string Listed(IReadOnlyList<Absent> absent) =>
        string.Join(" or ", absent.Distinct().GroupBy(a => a.Why, a => a.Name).Select(same =>
            string.Join(", ", same.SkipLast(1)) is { Length: > 0 } before ? Because($"{before} or {same.Last()}", same.Key) : Because(same.Last(), same.Key)));

    private static string Because(string names, string? why) => why is null ? names : $"{names}, {why},";

    /// <summary>Whether the server surely creates <paramref name="named"/>, a table, view, function or type of the project, before <paramref name="owner"/>.</summary>
    private bool IsThere(SchemaObject named, Owner owner) => owner.Module is { } module
        ? created.Before(named, module)
        : created.ForAFile(named) && !(named.Span.File == owner.Span.File && SourceSpan.InSourceOrder.Compare(named.Span, owner.Span) > 0);

    /// <summary>Where a name without a schema is looked for in a DDL trigger: <c>dbo</c>, whoever runs the statement that fires it (<see cref="FiredTriggers"/>).</summary>
    private static readonly SchemaSearch DatabaseTriggers = SchemaSearch.Within("dbo");

    private static SchemaSearch SearchOf(Owner owner) => owner switch
    {
        { Module: { } module } => SchemaSearch.Within(module),
        { Kind: "file" } => SchemaSearch.Caller,
        _ => DatabaseTriggers,
    };

    /// <summary>The types that may refuse a module before its statements do (<see cref="Binder.TypesInDoubt"/>).</summary>
    private IReadOnlyList<(string Name, UserType? Found)> TypesInDoubt(Owner owner, TSqlFragment text) =>
        bindings.For(owner.Span, SearchOf(owner)).TypesInDoubt(owner.Module, text, named => IsThere(named, owner));

    /// <summary>A sentence of the binder's as a clause: <c>The table …</c> and <c>No table …</c> start in lower case.</summary>
    private static string Lowered(string detail) =>
        detail.StartsWith("The ", StringComparison.Ordinal) || detail.StartsWith("No ", StringComparison.Ordinal)
            ? char.ToLowerInvariant(detail[0]) + detail[1..]
            : detail;

    /// <summary>
    /// Whether nothing is said of a statement: MERGE, a statement with APPLY, and a place inside OUTPUT, whose sources are not
    /// followed with certainty here, and one inside a SET the server may not read, which refuses nothing.
    /// </summary>
    private bool Silenced(TSqlFragment statement, SourceLocation at)
    {
        if (statement is MergeStatement)
            return true;
        if (statement is UpdateStatement { UpdateSpecification: var update } && unread.Contains(update) && update.SetClauses.Any(s => Holds(s, at)))
            return true;
        var finder = new SilenceFinder(at);
        statement.Accept(finder);
        return finder.Silenced;
    }

    private sealed class SilenceFinder(SourceLocation at) : TSqlFragmentVisitor
    {
        public bool Silenced { get; private set; }

        public override void Visit(UnqualifiedJoin node) => Silenced |= node.UnqualifiedJoinType is UnqualifiedJoinType.CrossApply or UnqualifiedJoinType.OuterApply;

        public override void Visit(OutputClause node) => Silenced |= Holds(node, at);

        public override void Visit(OutputIntoClause node) => Silenced |= Holds(node, at);

        public override void Visit(MergeStatement node) => Silenced = true;
    }

    /// <summary>What SQL Server binds of a statement at once: an IF or WHILE its condition alone, its statements one by one.</summary>
    private static TSqlFragment Bound(TSqlStatement statement) => statement switch
    {
        IfStatement branch => branch.Predicate,
        WhileStatement loop => loop.Predicate,
        _ => statement,
    };

    /// <summary>Whether the declared level refuses something in <paramref name="body"/> at CREATE with an error of its own; false where no level is declared.</summary>
    private bool LevelRefuses(TSqlFragment body) => model.CompatibilityLevel is { } level && Typer.RefusedAtCreate(body, level) is not null;

    /// <summary>The module's schema, which a name without one is looked for in; null for a query file.</summary>
    private static string? SchemaOf(Owner owner) => owner switch
    {
        { Kind: "file" } => null,
        { Module: { } module } => module.Name.Schema,
        _ => DatabaseTriggers.Own,
    };

    /// <summary>
    /// The objects a fragment names, in the order SQL Server binds them, that may not be there when the module is created, as a
    /// message names each: a temporary table, a synonym, a table or function the project doesn't define, a built-in rowset
    /// function the declared level doesn't have, or a table, view or function SQL Server may not have created. Empty when every one
    /// is there.
    /// </summary>
    private IEnumerable<Absent> Absents(TSqlFragment named, Owner owner, HashSet<string> refused, bool temporaries = true)
    {
        foreach (var name in StatementNames.InBindingOrder(named, model, SchemaOf(owner)))
        {
            // The rows a DML trigger was fired for are always there.
            if (owner.Module is Trigger && (NameComparison.Folded.Equals(name.Written, "inserted") || NameComparison.Folded.Equals(name.Written, "deleted")))
                continue;
            Absent? said = name switch
            {
                { Kind: WrittenObjectKind.Temporary } => temporaries ? new Absent($"the temporary table {name.Written}", null) : null,
                { Kind: WrittenObjectKind.Elsewhere or WrittenObjectKind.Missing } => new Absent(name.Written, "which the project doesn't define"),
                { Kind: WrittenObjectKind.Servers } => new Absent(name.Written, "a name SQL Server has an object of its own by"),
                { Kind: WrittenObjectKind.BuiltIn } when model.CompatibilityLevel is { } level && Typer.NotFoundAt(name.Written, level) =>
                    new Absent(name.Written, $"which compatibility level {level} doesn't have"),
                { Found: Synonym } => new Absent($"the synonym {name.Written}", null),
                { Found: View or Function } when refused.Contains(name.Found.Name.ToString()) => new Absent(name.Written, NotCreated),
                { Found: { } found } when !IsThere(found, owner) => new Absent(name.Written, NotCreated),
                _ => null,
            };
            if (said is { } absent)
                yield return absent;
        }
    }

    /// <summary>The innermost statement of <paramref name="statements"/> that holds <paramref name="at"/>, a block's or a branch's included.</summary>
    private static TSqlStatement? StatementAt(StatementList statements, SourceLocation at)
    {
        foreach (var statement in statements.Statements)
        {
            if (!Holds(statement, at))
                continue;
            var inner = statement switch
            {
                BeginEndBlockStatement block => StatementAt(block.StatementList, at),
                TryCatchStatement attempt => StatementAt(attempt.TryStatements, at) ?? StatementAt(attempt.CatchStatements, at),
                IfStatement branch => InBranch(branch.ThenStatement) ?? InBranch(branch.ElseStatement),
                WhileStatement loop => InBranch(loop.Statement),
                _ => null,
            };
            return inner ?? statement;
        }

        return null;

        TSqlStatement? InBranch(TSqlStatement? branch)
        {
            if (branch is null || !Holds(branch, at))
                return null;
            var list = new StatementList();
            list.Statements.Add(branch);
            return StatementAt(list, at);
        }
    }

    /// <summary>Whether a fragment's text holds a place: from its first token to the end of its last.</summary>
    private static bool Holds(TSqlFragment fragment, SourceLocation at)
    {
        if (fragment.FirstTokenIndex < 0 || fragment.ScriptTokenStream is null)
            return false;
        var last = fragment.ScriptTokenStream[fragment.LastTokenIndex];
        var start = (fragment.StartLine, fragment.StartColumn);
        var end = (last.Line, last.Column + last.Text.Length);
        var place = (at.Line, at.Column);
        return Compare(start, place) <= 0 && Compare(place, end) < 0;

        static int Compare((int Line, int Column) a, (int Line, int Column) b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column);
    }

    /// <summary>Whether a body's statements create a temporary table: by CREATE TABLE or SELECT … INTO.</summary>
    private static bool Creates(StatementList? statements, string temporary) =>
        statements is not null && StatementNames.Creating(statements, temporary).Count > 0;

    /// <summary>The module, of the project's own database, whose definition holds a place; recorded places use this.</summary>
    private Owner? Of(SourceLocation at) => Of(at, []);

    private Owner? Of(SourceLocation at, IReadOnlyList<QueryFile> queries) =>
        Modules(queries).FirstOrDefault(m => m.Span.File == at.File && Within(m.Span, at));

    private IEnumerable<Owner> Modules(IReadOnlyList<QueryFile> queries)
    {
        foreach (var procedure in model.Procedures)
            yield return Of(procedure, "procedure", procedure.Span, procedure.Body);
        foreach (var trigger in model.Triggers)
            yield return Of(trigger, "trigger", trigger.Span, trigger.Body);
        foreach (var trigger in model.DdlTriggers)
            yield return new Owner(trigger.Name, "trigger", trigger.Span, (trigger.Body as SqlBody)?.Statements, true, (trigger.Body as SqlBody)?.Statements, null);
        foreach (var function in model.Functions)
        {
            yield return function switch
            {
                ScalarFunction scalar => Of(scalar, "function", scalar.Span, scalar.Body),
                TableFunction table => Of(table, "function", table.Span, table.Body),
                InlineFunction inline => new Owner(inline.Name.ToString(), "function", inline.Span, null, false, inline.Query, inline),
            };
        }

        foreach (var view in model.Views)
            yield return new Owner(view.Name.ToString(), "view", view.Span, null, false, view.Query, view);
        foreach (var query in queries)
            yield return new Owner(query.Path, "file", query.Span, query.Statements, true, query.Statements, null);
        if (File is { } file && queries.Count == 0)
            yield return new Owner(file.Path, "file", file.Span, file.Statements, true, file.Statements, null);

        static Owner Of(SchemaObject module, string kind, SourceSpan span, ModuleBody body) =>
            new(module.Name.ToString(), kind, span, (body as SqlBody)?.Statements, true, (body as SqlBody)?.Statements, module);
    }

    private static bool Within(SourceSpan span, SourceLocation at) =>
        (at.Line > span.Line || (at.Line == span.Line && at.Column >= span.Column))
        && (at.Line < span.EndLine || (at.Line == span.EndLine && at.Column <= span.EndColumn));
}
