using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>The table a <c>CREATE TABLE</c> or a <c>SELECT … INTO</c> makes, and whether it gives two columns one name (2705).</summary>
public static class MadeTables
{
    /// <summary>Whether a statement makes a temporary table with two columns of one name, a name such as <c>g.x</c> taken for a column's whatever its first part is.</summary>
    /// <param name="statement">The statement.</param>
    public static bool IsTemporaryWithAColumnTwice(TSqlStatement statement) =>
        Made(statement) is { } made && Binder.Temporary(made) is not null && Twice(statement, NameComparison.Server.Is, _ => true) is not null;

    /// <summary>
    /// The table a statement surely makes with two columns of one name, as written, and that name, or null. A permanent table's columns are compared by the database's collation, and a temporary
    /// table's by tempdb's, which no source records. In a <c>SELECT … INTO</c> a name such as <c>g.STX</c> counts only where its first part is a source's, since a property gives its column no name.
    /// </summary>
    /// <param name="statement">The statement.</param>
    /// <param name="names">How the database compares names.</param>
    public static (string Table, string Column)? WithAColumnTwice(TSqlStatement statement, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (Made(statement) is not { } made)
            return null;
        var isOurs = Binder.Temporary(made) is null && made.DatabaseIdentifier is null;
        var sources = statement is SelectStatement { QueryExpression: var query } && First(query).FromClause is { } from
            ? DmlTarget.Sources(from.TableReferences).Select(DmlTarget.Alias).OfType<string>().ToList()
            : [];
        var column = Twice(
            statement,
            (one, other) => isOurs ? names.Compare(one, other) == NameMatch.Same : NameComparison.Server.Is(one, other),
            parts => parts.Count == 1 || sources.Any(s => names.Compare(s, parts[^2].Value) == NameMatch.Same));
        return column is null ? null : (FragmentText.OneLine(made), column);
    }

    private static SchemaObjectName? Made(TSqlStatement statement) => statement switch
    {
        CreateTableStatement { SelectStatement: null, Definition: not null } create => create.SchemaObjectName,
        SelectStatement { Into: { } into } => into,
        _ => null,
    };

    /// <summary>The first column of a table a statement makes whose name one before it has.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="same">Whether two names are surely one.</param>
    /// <param name="named">Whether a column selected by a name of these parts is named by the last.</param>
    private static string? Twice(TSqlStatement statement, Func<string, string, bool> same, Func<IList<Identifier>, bool> named)
    {
        List<string> given = [.. (statement switch
        {
            CreateTableStatement { Definition: { } made } => made.ColumnDefinitions.Select(c => c.ColumnIdentifier.Value),
            SelectStatement { QueryExpression: var query } => First(query).SelectElements.OfType<SelectScalarExpression>().Select(Named),
            _ => [],
        }).OfType<string>()];
        return given.Where((name, i) => given.Take(i).Any(n => same(n, name))).FirstOrDefault()?.TrimEnd();

        string? Named(SelectScalarExpression element) => element.ColumnName?.Value
            ?? (element.Expression is ColumnReferenceExpression { ColumnType: ColumnType.Regular, MultiPartIdentifier.Identifiers: var parts } && named(parts) ? parts[^1].Value : null);
    }

    // A set operation's columns are named by its first query.
    private static QuerySpecification First(QueryExpression query) => query switch
    {
        BinaryQueryExpression set => First(set.FirstQueryExpression),
        QueryParenthesisExpression parenthesis => First(parenthesis.QueryExpression),
        _ => (QuerySpecification)query,
    };
}
