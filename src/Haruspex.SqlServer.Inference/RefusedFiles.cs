using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Finds each query file SQL Server surely refuses to run, for the warning <see cref="InferenceCodes.RefusedObject"/>: the server compiles the whole file before it runs any of
/// it, and refuses it for what it refuses a procedure of the same text for (docs/decisions/0266-a-query-file-sql-server-refuses-to-run-is-warned-of.md).
/// </summary>
/// <remarks>
/// The message names the first error the server gives, and it goes through the file statement by statement (observed: <c>QueryFileRefusalObservationTests</c>). A file is refused for
/// more than a procedure is: what a write through a CTE can't do, a fault in a table it creates, and its own <c>FOR JSON</c> and <c>FOR XML</c>. Only the last is checked
/// here, so nothing is said where a statement of another kind stands before the refused one.
/// </remarks>
internal static class RefusedFiles
{
    /// <summary>A warning at each file SQL Server surely refuses to run: at the statement it refuses, or the file's start for what it refuses as it parses the text.</summary>
    /// <param name="summaries">The run's summaries, once every query file has been walked.</param>
    /// <param name="queries">The query files walked.</param>
    public static IEnumerable<Diagnostic> In(Summaries summaries, IReadOnlyList<QueryFile> queries)
    {
        ArgumentNullException.ThrowIfNull(summaries);
        ArgumentNullException.ThrowIfNull(queries);
        return queries
            .SelectMany(q => summaries.RefusedFiles.TryGetValue(q, out var why) && (why.Statement is null || !summaries.NotFound.IsIn(q)) ? [(File: q, Why: why)] : Array.Empty<(QueryFile File, ModuleRefusal Why)>())
            .OrderBy(r => r.File.Path, StringComparer.Ordinal)
            .Select(r => InferenceCodes.RefusedObject.At(r.Why.Statement ?? r.File.Span.Start, r.Why.Detail(r.File.Path, "file")));
    }

    /// <summary>The first error SQL Server surely refuses <paramref name="file"/> with, or null where there is none or haruspex isn't sure.</summary>
    /// <param name="summaries">The run's summaries.</param>
    /// <param name="file">A query file.</param>
    /// <param name="parameters">Its parameters whose types are decided, each declared to the call with that type.</param>
    public static ModuleRefusal? Of(Summaries summaries, QueryFile file, IReadOnlyList<Parameter> parameters)
    {
        ArgumentNullException.ThrowIfNull(summaries);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(parameters);
        if (ModuleRefusals.WithItsDocuments(summaries, file, parameters) is not { Sure: true, IsForAnother: false, Why: var why })
            return null;
        var binder = summaries.Bindings.For(file.Span, SchemaSearch.Caller);
        if (FileSettings.IsOnlyParsed(file.Statements) || FileSettings.IsReadOtherwise(file.Statements) || !binder.TakesTypesOf(parameters, summaries.Created.ForAFile))
            return null;
        if (why.Statement is not { } refused)
            return why;
        var earlier = new Earlier(summaries.Model, binder, file.Span, refused);
        file.Statements.Accept(earlier);
        return earlier.MayBeRefused ? null : why;
    }

    /// <summary>
    /// Whether a statement of a file that starts at or before the refused one may be refused in a file for what no check here finds: any but those of the kinds listed, a statement whose
    /// own <c>FOR JSON</c> or <c>FOR XML</c> isn't the refused one's, and a write of anything but a table named outright.
    /// </summary>
    private sealed class Earlier(DatabaseModel model, Binder binder, SourceSpan span, SourceLocation refused) : TSqlFragmentVisitor
    {
        public bool MayBeRefused { get; private set; }

        public override void Visit(TSqlStatement node)
        {
            var at = span.At(node);
            if (at.Line > refused.Line || (at.Line == refused.Line && at.Column > refused.Column))
                return;
            MayBeRefused |= node switch
            {
                SelectStatement select => select.Into is not null || (select.QueryExpression?.ForClause is XmlForClause or JsonForClause && at != refused),
                InsertStatement insert => !IsOfATable(insert.InsertSpecification, null, insert.WithCtesAndXmlNamespaces),
                UpdateStatement update => !IsOfATable(update.UpdateSpecification, update.UpdateSpecification.FromClause, update.WithCtesAndXmlNamespaces),
                DeleteStatement delete => !IsOfATable(delete.DeleteSpecification, delete.DeleteSpecification.FromClause, delete.WithCtesAndXmlNamespaces),
                MergeStatement merge => !IsOfATable(merge.MergeSpecification, null, merge.WithCtesAndXmlNamespaces),
                BeginEndBlockStatement or TryCatchStatement or IfStatement or WhileStatement or BreakStatement or ContinueStatement or ReturnStatement
                    or DeclareVariableStatement or DeclareTableVariableStatement or SetVariableStatement or PredicateSetStatement or SetTransactionIsolationLevelStatement
                    or PrintStatement or RaiseErrorStatement or ThrowStatement or ExecuteStatement
                    or BeginTransactionStatement or CommitTransactionStatement or RollbackTransactionStatement => false,
                _ => true,
            };
        }

        // A write whose OUTPUT is read as rows.
        public override void Visit(DataModificationTableReference node) => MayBeRefused = true;

        private bool IsOfATable(DataModificationSpecification write, FromClause? from, WithCtesAndXmlNamespaces? with) =>
            DmlTarget.Of(write.Target, from, with, model.Names) is { Unmodelled: null } target
                && (target.Direct is not null || (target.Named is not null && binder.WrittenTable(write.Target, from, NameEnvironment.Empty) is not null));
    }
}
