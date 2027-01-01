using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The names a statement writes that decide when SQL Server refuses a column it can't find (the warning HAR2110): the tables and
/// functions it names, in the order the server binds them, the temporary tables a body creates, and an <c>ORDER BY</c> name the
/// select list gives. Names are read here, in Semantics, and inference reads only what they mean.
/// </summary>
public static class StatementNames
{
    /// <summary>
    /// The tables and functions a fragment names, in the order SQL Server binds them (observed in
    /// <c>BindingObservationTests.ColumnsNotFound</c>): a CTE's before the statement's, and in a query FROM, then WHERE, GROUP BY
    /// and HAVING, then the select list. A table-valued function in FROM and a scalar function called <c>schema.name(…)</c> are
    /// among them, as SQL Server defers a statement that calls one it can't find (error 4121), as it does for a table. A call on a
    /// column (<c>o.doc.value(…)</c>, whose first part is a source's name or alias) calls a method, and names no object. A CTE's
    /// name is left out, and so is an INSERT's target, which the server binds after the rows it inserts, and an UPDATE's or DELETE's
    /// target that is a source of its own FROM. A name without a schema
    /// is looked for in <paramref name="schema"/> and then in <c>dbo</c>. A built-in rowset function is among them too, as
    /// <see cref="WrittenObjectKind.BuiltIn"/>: a level that lacks it takes it for a function it can't find.
    /// </summary>
    /// <param name="fragment">The statement, or a view's or function's query.</param>
    /// <param name="model">The project's model.</param>
    /// <param name="schema">The module's schema; null for a query file, whose callers' default schema isn't known.</param>
    public static IReadOnlyList<WrittenObject> InBindingOrder(TSqlFragment fragment, DatabaseModel model, string? schema)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        ArgumentNullException.ThrowIfNull(model);
        var exposed = new ExposedFinder();
        fragment.Accept(exposed);
        var finder = new NameFinder(exposed.Names, model.Names);
        fragment.Accept(finder);
        return [.. finder.Ordered
            .Where(n => !(n.Database is null && n.Schema is null && finder.Ctes.Contains(n.Base)))
            .Select(n => Meaning(n, model, schema))];
    }

    /// <summary>
    /// The first object a module's or query file's text names that SQL Server refuses it for at CREATE, with an error of its
    /// own, when it can't find it: a user-defined type (243, or 2715 in a DECLARE), an XML schema collection (6314), or a linked
    /// server (7202), none of which the project defines (observed: <c>A_missing_type_schema_collection_or_linked_server_refuses_the_module_for_itself</c>).
    /// The server may then give that error and not a missing column's, in this statement or another, so HAR2110 says nothing.
    /// Null where there is none. A sequence the server can't find refuses nothing before a missing column does, and an
    /// <c>EXEC</c> of a procedure it can't find refuses nothing at CREATE; neither is one.
    /// </summary>
    /// <param name="fragment">The module's body, a view's or inline function's query, or a query file.</param>
    /// <param name="model">The project's model.</param>
    /// <param name="schema">The module's schema; null for a query file.</param>
    public static string? Refusing(TSqlFragment fragment, DatabaseModel model, string? schema)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        ArgumentNullException.ThrowIfNull(model);
        var finder = new RefusingFinder(model, schema);
        fragment.Accept(finder);
        return finder.First;
    }

    /// <summary>
    /// Whether a fragment names a column anywhere, a name SQL Server binds to a source's column (not a variable, a keyword or a
    /// pseudo-column). A function's body that does may be refused at CREATE for one it can't find.
    /// </summary>
    /// <param name="fragment">A module's body.</param>
    public static bool NamesColumn(TSqlFragment fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        var finder = new ColumnFinder();
        fragment.Accept(finder);
        return finder.Found;
    }

    /// <summary>
    /// Whether a fragment calls <c>UPDATE(column)</c>, which only a trigger on a table or view may. Any other module is refused for the call
    /// alone (140, or 1097 in a DDL trigger), and a column it can't find isn't reported (observed:
    /// <c>Update_of_a_column_outside_a_triggers_table_refuses_the_module_for_itself</c>).
    /// </summary>
    /// <param name="fragment">A module's body, or a query file.</param>
    public static bool AsksWhatChanged(TSqlFragment fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        var finder = new UpdateCallFinder();
        fragment.Accept(finder);
        return finder.Found;
    }

    private sealed class UpdateCallFinder : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(UpdateCall node) => Found = true;
    }

    private static IEnumerable<ObjectName> Candidates(string? given, string name, string? schema) =>
        (given is not null ? [given] : new[] { schema, "dbo" }.OfType<string>()).Select(c => new ObjectName(c, name));

    private static WrittenObject Meaning(Written name, DatabaseModel model, string? schema)
    {
        if (name.BuiltIn)
            return new WrittenObject(name.Text, WrittenObjectKind.BuiltIn, null);
        if (name.Base.StartsWith('#'))
            return new WrittenObject(name.Text, WrittenObjectKind.Temporary, null);
        if (name.Database is not null)
            return new WrittenObject(name.Text, WrittenObjectKind.Elsewhere, null);
        if (model.ServerNames.Taking(name.Schema, name.Base) is not null)
            return new WrittenObject(name.Text, WrittenObjectKind.Servers, null);
        var found = Candidates(name.Schema, name.Base, schema)
            .Select(c => name.Function ? model.FindFunction(c) : (SchemaObject?)model.FindTable(c) ?? model.FindReadable(c))
            .FirstOrDefault(o => o is not null);
        return found is null
            ? new WrittenObject(name.Text, WrittenObjectKind.Missing, null)
            : new WrittenObject(name.Text, WrittenObjectKind.Found, found);
    }

    /// <summary>The statements of a fragment, at any depth, that create <paramref name="temporary"/>: CREATE TABLE or SELECT … INTO.</summary>
    /// <param name="fragment">A body's statements.</param>
    /// <param name="temporary">The temporary table's name, as a source gives it, with its <c>#</c>.</param>
    public static IReadOnlyList<TSqlStatement> Creating(TSqlFragment fragment, string temporary)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        var finder = new CreateFinder(temporary);
        fragment.Accept(finder);
        return finder.Made;
    }

    /// <summary>Whether a statement surely creates <paramref name="temporary"/> when it runs: CREATE TABLE, SELECT … INTO, or a block whose own statements do.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="temporary">The temporary table's name.</param>
    public static bool Creates(TSqlStatement statement, string temporary) => statement switch
    {
        CreateTableStatement create => Is(create.SchemaObjectName, temporary),
        SelectStatement { Into: { } into } => Is(into, temporary),
        BeginEndBlockStatement block => block.StatementList.Statements.Any(s => Creates(s, temporary)),
        _ => false,
    };

    private static bool Is(SchemaObjectName name, string temporary) => NameComparison.Folded.Equals(name.BaseIdentifier.Value, temporary);

    /// <summary>Whether a <c>SELECT … INTO</c> makes a temporary table.</summary>
    /// <param name="select">The statement.</param>
    public static bool MakesTemporary(SelectStatement select)
    {
        ArgumentNullException.ThrowIfNull(select);
        return select.Into?.BaseIdentifier.Value.StartsWith('#') == true;
    }

    /// <summary>The column a reference names, its last part as written.</summary>
    /// <param name="reference">The reference.</param>
    public static string Column(ColumnReferenceExpression reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return reference.MultiPartIdentifier.Identifiers[^1].Value;
    }

    /// <summary>How many parts a table, view or CTE is named by.</summary>
    /// <param name="table">A reference to it.</param>
    public static int Parts(NamedTableReference table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return table.SchemaObject.Count;
    }

    /// <summary>How many parts a column is named by; none for one that isn't named, such as <c>*</c>.</summary>
    /// <param name="column">A reference to it.</param>
    public static int Parts(ColumnReferenceExpression column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return column.MultiPartIdentifier?.Count ?? 0;
    }

    /// <summary>
    /// Whether an <c>ORDER BY</c> expression of a query is a column of its select list rather than of a source, or may be: a one-part
    /// name, in parentheses or after a plus sign or not, the select list may give a column, or any one-part name where the select list has a star (SQL Server's rule).
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="expression">The ORDER BY expression.</param>
    /// <param name="names">How the database compares names.</param>
    public static bool NamesSelectListColumn(QuerySpecification query, ScalarExpression expression, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(names);
        if (Sorting(expression) is not { } one)
            return false;
        return query.SelectElements.Any(e => e is SelectStarExpression)
            || query.SelectElements.Select(Listed).OfType<string>().Any(n => names.May(n, one.Value));
    }

    /// <summary>
    /// Whether an <c>ORDER BY</c> expression, out of its parentheses, is a one-part name the select list gives a column, or may, and which, null where that isn't
    /// sure: two columns have the name, a star may give another, or the database may tell the two names apart.
    /// </summary>
    /// <param name="query">The query, a set operation's first.</param>
    /// <param name="expression">The ORDER BY expression.</param>
    /// <param name="names">How the database compares names.</param>
    public static (bool Named, SelectScalarExpression? Column) SelectListColumn(QuerySpecification query, ScalarExpression expression, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(names);
        if (Sorting(expression) is not { } one)
            return (false, null);
        List<SelectScalarExpression> listed = [.. query.SelectElements.OfType<SelectScalarExpression>().Where(e => Listed(e) is { } name && names.May(name, one.Value))];
        return (listed.Count > 0, listed is [var only] && names.Is(Listed(only) ?? "", one.Value) && !query.SelectElements.Any(e => e is SelectStarExpression) ? only : null);
    }

    /// <summary>
    /// The name an <c>ORDER BY</c>'s expression is, if it is one that may be the select list's: of one part, in parentheses or after a plus sign or not. Under a <c>COLLATE</c>, as in any other expression, a name is only a source's
    /// (observed: <c>BindingObservationTests.A_query_is_sorted_by_a_name_of_its_select_list_only_where_it_stands_alone</c>).
    /// </summary>
    private static Identifier? Sorting(ScalarExpression expression) => expression switch
    {
        ParenthesisExpression { Collation: null, Expression: var inner } => Sorting(inner),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive, Expression: var inner } => Sorting(inner),
        ColumnReferenceExpression { Collation: null, MultiPartIdentifier.Identifiers: [var one] } => one,
        _ => null,
    };

    private static string? Listed(SelectElement element) => element switch
    {
        SelectScalarExpression { ColumnName.Value: { } alias } => alias,
        SelectScalarExpression { ColumnName: { } named } => named.Identifier?.Value,
        SelectScalarExpression { Expression: ColumnReferenceExpression { MultiPartIdentifier.Identifiers: [.., var last] } } => last.Value,
        _ => null,
    };

    /// <summary>A name as written: its parts, and whether a function is called by it.</summary>
    private sealed record Written(string Text, string? Database, string? Schema, string Base, bool Function, bool InCte, bool BuiltIn = false);

    /// <summary>The names and aliases of a fragment's sources, which a call's first part names when it calls a method on a column.</summary>
    private sealed class ExposedFinder : TSqlFragmentVisitor
    {
        public HashSet<string> Names { get; } = new(NameComparison.Folded);

        public override void Visit(TableReferenceWithAlias node)
        {
            if (node.Alias is { } alias)
                Names.Add(alias.Value);
        }

        public override void Visit(NamedTableReference node) => Names.Add(node.SchemaObject.BaseIdentifier.Value);
    }

    private sealed class NameFinder(HashSet<string> exposed, NameComparison collation) : TSqlFragmentVisitor
    {
        private readonly HashSet<TableReference> targets = new(ReferenceEqualityComparer.Instance);
        private readonly List<Written> names = [];
        private int ctes;

        public HashSet<string> Ctes { get; } = new(NameComparison.Folded);

        /// <summary>The names, those in a CTE first.</summary>
        public IEnumerable<Written> Ordered => names.OrderBy(n => n.InCte ? 0 : 1);

        public override void ExplicitVisit(CommonTableExpression node)
        {
            Ctes.Add(node.ExpressionName.Value);
            ctes++;
            base.ExplicitVisit(node);
            ctes--;
        }

        public override void ExplicitVisit(QuerySpecification node)
        {
            node.FromClause?.Accept(this);
            node.WhereClause?.Accept(this);
            node.GroupByClause?.Accept(this);
            node.HavingClause?.Accept(this);
            foreach (var element in node.SelectElements)
                element.Accept(this);
            node.TopRowFilter?.Accept(this);
            node.OrderByClause?.Accept(this);
            node.OffsetClause?.Accept(this);
        }

        public override void Visit(InsertSpecification node)
        {
            if (node.Target is { } target)
                targets.Add(target);
        }

        public override void Visit(UpdateSpecification node) => Target(node.Target, node.FromClause);

        public override void Visit(DeleteSpecification node) => Target(node.Target, node.FromClause);

        /// <summary>A target that is a source of its write's FROM names no other object. A MERGE's is never one.</summary>
        private void Target(TableReference target, FromClause? from)
        {
            if (DmlTarget.IsSourceOf(from, target, collation))
                targets.Add(target);
        }

        public override void Visit(NamedTableReference node)
        {
            if (!targets.Contains(node))
                names.Add(Of(node.SchemaObject, function: false));
        }

        public override void Visit(SchemaObjectFunctionTableReference node) => names.Add(Of(node.SchemaObject, function: true));

        // A built-in rowset function, which a level that lacks it takes for a function it can't find (decision 0231).
        public override void Visit(GlobalFunctionTableReference node) =>
            names.Add(new Written(node.Name.Value.ToUpperInvariant(), null, null, node.Name.Value, Function: true, ctes > 0, BuiltIn: true));

        public override void Visit(OpenJsonTableReference node)
        {
            if (node.SchemaDeclarationItems.Count == 0)
                names.Add(new Written("OPENJSON", null, null, "OPENJSON", Function: true, ctes > 0, BuiltIn: true));
        }

        public override void Visit(FunctionCall call)
        {
            if (call.CallTarget is not MultiPartIdentifierCallTarget { MultiPartIdentifier.Identifiers: { Count: > 0 } parts })
            {
                return;
            }

            // A first part before the schema that is a source's name or alias calls a method on its column; otherwise it is a
            // database's.
            var database = parts.Count > 1 ? parts[0].Value : null;
            if (database is not null && exposed.Contains(database))
            {
                return;
            }

            var schema = parts[^1];
            var callee = new ObjectName(schema.Value, call.FunctionName.Value);
            var written = string.Join('.', parts.Take(parts.Count - 1).Select(p => p.Value).Append(callee.ToString()));
            names.Add(new Written(written, database, callee.Schema, callee.Name, Function: true, ctes > 0));
        }

        private Written Of(SchemaObjectName name, bool function) => new(
            string.Join('.', name.Identifiers.Select(i => i.Value)),
            name.ServerIdentifier?.Value ?? name.DatabaseIdentifier?.Value,
            name.SchemaIdentifier?.Value,
            name.BaseIdentifier.Value,
            function,
            ctes > 0);
    }

    private sealed class ColumnFinder : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(ColumnReferenceExpression node) => Found |= node.ColumnType == ColumnType.Regular;
    }

    private sealed class RefusingFinder(DatabaseModel model, string? schema) : TSqlFragmentVisitor
    {
        /// <summary>The types SQL Server has that ScriptDom parses as a user's type's name.</summary>
        private static readonly HashSet<string> SystemTypes = new(NameComparison.Folded) { "sysname", "geography", "geometry", "hierarchyid" };

        public string? First { get; private set; }

        public override void Visit(UserDataTypeReference node) => Type(node.Name);

        public override void Visit(UserDefinedTypeCallTarget node) => Type(node.SchemaObjectName);

        public override void Visit(XmlDataTypeReference node)
        {
            if (node.XmlSchemaCollection is { } collection
                && !Candidates(collection.SchemaIdentifier?.Value, collection.BaseIdentifier.Value, schema).Any(c => model.FindXmlSchemaCollection(c) is not null))
            {
                Note(collection);
            }
        }

        public override void Visit(NamedTableReference node)
        {
            if (node.SchemaObject.ServerIdentifier is not null)
                Note(node.SchemaObject);
        }

        public override void Visit(OpenQueryTableReference node) => First ??= $"OPENQUERY({node.LinkedServer.Value}, …)";

        public override void Visit(OpenRowsetTableReference node) => First ??= "OPENROWSET(…)";

        public override void Visit(AdHocTableReference node) => First ??= "OPENDATASOURCE(…)";

        private void Type(SchemaObjectName name)
        {
            if (name.SchemaIdentifier is null && SystemTypes.Contains(name.BaseIdentifier.Value))
            {
                return;
            }

            if (!Candidates(name.SchemaIdentifier?.Value, name.BaseIdentifier.Value, schema).Any(c => model.FindUserType(c) is not null))
                Note(name);
        }

        private void Note(SchemaObjectName name) => First ??= string.Join('.', name.Identifiers.Select(i => i.Value));
    }

    private sealed class CreateFinder(string temporary) : TSqlFragmentVisitor
    {
        public List<TSqlStatement> Made { get; } = [];

        public override void Visit(CreateTableStatement node)
        {
            if (Is(node.SchemaObjectName, temporary))
                Made.Add(node);
        }

        public override void Visit(SelectStatement node)
        {
            if (node.Into is { } into && Is(into, temporary))
                Made.Add(node);
        }
    }
}
