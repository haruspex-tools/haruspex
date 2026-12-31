using Haruspex.Diagnostics;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server refuses a module for because of the columns a <c>FOR XML</c> writes its document from, or because of their types a <c>FOR JSON</c>, where it checks that at CREATE
/// (<see cref="ForQueries"/>; observed: <c>RefusedXmlDocumentObservationTests</c>, <c>ClrValueObservationTests</c>). <see cref="ExpressionsAtCreate"/> gives it each query once
/// all that it holds has been gone through.
/// </summary>
/// <remarks>
/// <c>RAW</c> and <c>AUTO</c> write each column as an attribute, so each needs a name of its own, unless <c>ELEMENTS</c> writes them as elements; an <c>xml</c> is
/// always an element. <c>PATH</c> reads the names as paths (<see cref="XmlPathElements"/>), and <c>EXPLICIT</c> as an element and its tag (<see cref="ExplicitNames"/>). Nothing is said where a
/// column's name or type isn't known: the server may write that column otherwise, or refuse it for its type first. Nor is anything said where it isn't known whether the server takes
/// a row's or a root's name (<see cref="XmlNames"/>). What each mode is refused for comes in an order of its own (observed: <c>Which_fault_of_a_document_comes_first</c>).
/// </remarks>
/// <param name="types">The types of expressions.</param>
/// <param name="binder">The binder of the module.</param>
/// <param name="span">The module's place in its file.</param>
/// <param name="level">The declared level, or null when none is known.</param>
internal sealed class DocumentRefusals(OperandTypes types, Binder binder, SourceSpan span, int? level)
{
    /// <summary>What creates a document with a prefix.</summary>
    private const string Declared = "declare the prefix in a WITH XMLNAMESPACES before the statement, or leave it out";

    private readonly Dictionary<QueryExpression, ForQuery> documents = [];
    private readonly Inserts inserts = new();

    /// <summary>Whether a document gone through so far wasn't read to its end, so that the server may refuse the module for that one first.</summary>
    private bool passed;

    /// <summary>Notes which queries of a module's text have a document the server checks at CREATE.</summary>
    /// <param name="definition">A module's statements, or a view's or inline function's query.</param>
    /// <param name="own">Whether to note a statement's own document too, as in a query file.</param>
    public void Read(TSqlFragment definition, bool own = false)
    {
        if (!ModuleRefusal.ObservedAt(level))
            return;
        definition.Accept(inserts);
        foreach (var document in ForQueries.Of(definition, own))
            documents[document.Syntax] = document;
    }

    /// <summary>What refuses the document of one query, if it has one.</summary>
    /// <param name="query">The query, a set operation or one in parentheses included.</param>
    /// <param name="found">What is found so far.</param>
    public void Query(BoundQuery query, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(found);
        if (!documents.TryGetValue(query.Syntax, out var document))
            return;
        if (document.Clause is JsonForClause)
        {
            Json(query, document, found);
            return;
        }

        var before = passed;
        if (Binder.KnownNames(query) is not { } names || types.Selected(query, binder) is not { } given || given.Count != names.Count
            || names.Any(n => n is not null && SqlcmdVariableReference.FirstIn(n) is not null))
        {
            passed = true;
            return;
        }

        List<Column> columns = [.. names.Zip(given, (name, type) => new Column(name, type))];
        if ((columns.All(c => c.Type is not null) ? Of(document, columns) : Unread()) is var (what, error, remedy))
        {
            found.Add(new PlacedRefusal(query.Syntax, query.Syntax.StartOffset + query.Syntax.FragmentLength, new ModuleRefusal(
                $"{document.Shown(span.At(query.Syntax))} {what}, which SQL Server refuses (error {error}{(before ? ", unless it finds another error first" : "")})", remedy)));
        }
    }

    /// <summary>
    /// The first column of a <c>FOR JSON</c> that is a <c>geography</c> or a <c>geometry</c> (13604), unless one before it has no name (13605): the server goes through the columns for both, before it looks at the names
    /// for what they are (13601, 13603), and after it has seen that <c>AUTO</c> has a table (13600). Those are the binder's (<see cref="ModuleRefusal.OfJson"/>), at the end of the query, so this one is placed before them.
    /// </summary>
    private void Json(BoundQuery query, ForQuery document, List<PlacedRefusal> found)
    {
        // What the whole query is refused for, a DISTINCT's comparison for example (421, 145), is found at its end too, and comes before anything of its document.
        var at = query.Syntax.StartOffset + query.Syntax.FragmentLength - 1;
        for (var i = 0; i < found.Count; i++)
        {
            if (ReferenceEquals(found[i].At, query.Syntax) && found[i].Offset > at)
                found[i] = found[i] with { Offset = at };
        }

        var auto = ForQueries.IsAuto(document.Clause);
        if (auto && !document.Combined && ForQueries.NoTables(document.Query) is not null)
            return;

        // What an INSERT with a list of columns selects is counted before its documents are looked at (120, 121), and so is whether a set operation's first query has a table for AUTO (13600).
        if ((auto && document.Combined) || inserts.MayBeMiscounted(query.Syntax) || Binder.KnownNames(query) is not { } names || types.Selected(query, binder) is not { } given || given.Count != names.Count)
        {
            found.Add(PlacedRefusal.MayBe(query.Syntax, at));
            return;
        }

        var written = document is { Combined: false, Query.SelectElements: var elements } && elements.All(e => e is SelectScalarExpression) ? elements.Cast<SelectScalarExpression>().Select(e => e.Expression).ToList() : null;
        for (var i = 0; i < given.Count && !string.IsNullOrEmpty(names[i]); i++)
        {
            var column = new Column(names[i], given[i]);
            if (column.IsSpatial)
            {
                found.Add(new PlacedRefusal(query.Syntax, at, new ModuleRefusal(
                    $"{document.Shown(span.At(query.Syntax))} has the column {column.Shown}, which is {column.Kind} and SQL Server refuses (error 13604)", "select it as text, with its method STAsText()")));
                return;
            }

            if (given[i] is null && (written is null || (MayBeSpatial(written[i]) && !IsOfNoSource(written[i]))))
            {
                found.Add(PlacedRefusal.MayBe(query.Syntax, at));
                return;
            }
        }

        // A column of what isn't there is refused for that, or the statement waits for it, whichever type it would be of.
        bool IsOfNoSource(ScalarExpression value) =>
            value is ColumnReferenceExpression column && query is BoundSpecification { Scope: var scope } && ColumnReads.SourceOf(binder.Resolve(column, scope)) is null;
    }

    /// <summary>Whether a value of no known type may be spatial: anything but what a built-in function makes, where it doesn't give one of its arguments as it is.</summary>
    private static bool MayBeSpatial(ScalarExpression value) => value switch
    {
        ParenthesisExpression { Expression: var inner } => MayBeSpatial(inner),
        FunctionCall { CallTarget: null } call => BuiltInFunctions.Named(call.FunctionName.Value) is not { } function || GivesItsArgument.Contains(function),
        BinaryExpression or UnaryExpression or Literal or GlobalVariableExpression or ParameterlessCall or LeftFunctionCall or RightFunctionCall or AtTimeZoneCall => false,
        ScalarSubquery { QueryExpression: var query } => ForClauses.Of(query) is null,
        _ => true,
    };

    /// <summary>The built-in functions that give a value of an argument's own type, whatever type that is.</summary>
    private static readonly HashSet<BuiltInFunction> GivesItsArgument =
    [
        ScalarFunctions.IsNull, ScalarFunctions.Choose, ScalarFunctions.Greatest, ScalarFunctions.Least, WindowFunctions.Lag, WindowFunctions.Lead, WindowFunctions.FirstValue, WindowFunctions.LastValue,
    ];

    /// <summary>Gives no refusal for a document, which may have one that isn't read here.</summary>
    private (string What, int Error, string Remedy)? Unread()
    {
        passed = true;
        return null;
    }

    private (string What, int Error, string Remedy)? Of(ForQuery document, List<Column> columns)
    {
        var options = ((XmlForClause)document.Clause).Options;
        bool Has(params ReadOnlySpan<XmlForClauseOptions> kinds)
        {
            foreach (var option in options)
            {
                if (kinds.Contains(option.OptionKind))
                    return true;
            }

            return false;
        }

        string? Named(XmlForClauseOptions kind) => options.FirstOrDefault(o => o.OptionKind == kind)?.Value?.Value;
        var row = Named(XmlForClauseOptions.Raw) ?? Named(XmlForClauseOptions.Path);
        var root = Named(XmlForClauseOptions.Root);
        var names = new XmlNames(document.Namespaces, Has(XmlForClauseOptions.ElementsXsiNil));
        if (IsUnread(row, names) || IsUnread(root, names) || (Has(XmlForClauseOptions.XmlData) && (row ?? root) is not null))
            return Unread();

        var elements = Has(XmlForClauseOptions.Elements, XmlForClauseOptions.ElementsXsiNil, XmlForClauseOptions.ElementsAbsent);
        var binary = !Has(XmlForClauseOptions.BinaryBase64);

        // An inline schema is refused in PATH (6855) and with RAW('') (6863), and has no type for a sql_variant (6847), each in a place of its own among these.
        var schema = Has(XmlForClauseOptions.XmlSchema);
        if (schema && columns.Any(c => c.Type?.Type?.Type == BuiltInType.SqlVariant))
            return Unread();
        if (Has(XmlForClauseOptions.Path))
        {
            // The one mode that looks at every column's type before a name.
            if (columns.FindIndex(c => c.IsSpatial) is >= 0 and var spatial)
                return Spatial("PATH", columns[spatial], spatial);
            return schema || Has(XmlForClauseOptions.XmlData) ? Unread() : Element("row", row, names) ?? Root(root, names) ?? Path(columns, row, names);
        }

        if (Has(XmlForClauseOptions.Explicit))
            return Explicit(document, columns, elements, binary, root, names);
        if (Has(XmlForClauseOptions.Raw))
            return Raw(document, columns, elements, binary, row, root, names, schema);
        return ForQueries.NoTables(document.Query) is null ? Auto(document, columns, elements, binary, root, names) : null;
    }

    /// <summary>Whether it isn't known what the server makes of a row's or a root's name, a SQLCMD variable's value among them.</summary>
    private static bool IsUnread(string? name, XmlNames names) =>
        name is { Length: > 0 } && (SqlcmdVariableReference.FirstIn(name) is not null || names.Read(name) == XmlNameKind.Unknown);

    private static (string What, int Error, string Remedy)? Root(string? name, XmlNames names) =>
        name is "" ? ("has ROOT(''), which names no element", 6861, "name the root's element, or leave ROOT out") : Element("root", name, names);

    /// <summary>What a row's or a root's name is refused for. A row's can be empty, for no element.</summary>
    private static (string What, int Error, string Remedy)? Element(string of, string? name, XmlNames names) => name is null or "" ? null : names.Read(name) switch
    {
        XmlNameKind.None => ($"names its {of}'s element {ModuleRefusal.Shown(name)}, which is no XML name", 6850, "start it with a letter or an underscore, and use only letters, digits, and the characters _ - . after it"),
        XmlNameKind.Undeclared => ($"names its {of}'s element {ModuleRefusal.Shown(name)}, whose prefix nothing declares", 6846, Declared),
        XmlNameKind.IsXmlns => ($"names its {of}'s element {ModuleRefusal.Shown(name)}, and xmlns is reserved", 6867, "give the element another name"),
        _ => null,
    };

    private (string What, int Error, string Remedy)? Raw(ForQuery document, List<Column> columns, bool elements, bool binary, string? row, string? root, XmlNames names, bool schema)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            if (columns[i].IsSpatial)
                return Spatial("RAW", columns[i], i);
            if (!elements && columns[i] is { Name: null, IsXml: false })
                return Unnamed(i);
            if (binary && columns[i].IsBinary)
                return Binary("RAW", columns[i], i);
        }

        if (row is "" && schema)
            return Unread();
        if (row is "" && !elements)
            return ("has RAW('') without ELEMENTS, which gives its rows no element", 6864, "add ELEMENTS, or name the rows' element");
        if ((Element("row", row, names) ?? Root(root, names)) is { } refused)
            return refused;

        // The server may refuse a name with a prefix, or xmlns (6846, 6867): with a WITH XMLNAMESPACES before one named twice, and otherwise after.
        var prefixed = HasPrefix(columns);
        return document.Namespaces && prefixed ? Unread() : (elements ? null : Twice(columns)) ?? (prefixed ? Unread() : null);
    }

    /// <summary>
    /// <c>AUTO</c> gives each table's columns an element of their own, so a name twice counts only where one table is read, or a set operation, which reads none as <c>AUTO</c> sees it.
    /// A binary column it may refuse for its table's key, or for having no table (6831, 6830), so one ends the reading.
    /// </summary>
    private (string What, int Error, string Remedy)? Auto(ForQuery document, List<Column> columns, bool elements, bool binary, string? root, XmlNames names)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            if (columns[i].IsSpatial)
                return Spatial("AUTO", columns[i], i);
            if (!elements && columns[i] is { Name: null, IsXml: false })
                return Unnamed(i);
            if (binary && columns[i].IsBinary)
                return Unread();
        }

        if (Root(root, names) is { } refused)
            return refused;
        var single = document.Query.FromClause?.TableReferences is [NamedTableReference or VariableTableReference or QueryDerivedTable or InlineDerivedTable or SchemaObjectFunctionTableReference];

        // As in Raw, but with a WITH XMLNAMESPACES it looks at the tables' names too.
        var twice = elements ? null : Twice(columns);
        return document.Namespaces || (twice is not null && !(single || document.Combined)) ? Unread() : twice ?? (HasPrefix(columns) ? Unread() : null);
    }

    private (string What, int Error, string Remedy)? Explicit(ForQuery document, List<Column> columns, bool elements, bool binary, string? root, XmlNames names)
    {
        if (elements)
            return ("is EXPLICIT with ELEMENTS", 6825, "leave ELEMENTS out, and end a column's name in !element to write it as one");
        if (document.Namespaces)
            return ("is EXPLICIT in a statement with WITH XMLNAMESPACES", 6868, "write it as PATH, or select the namespaces as columns of the document");
        if (columns.FindIndex(c => c.IsSpatial || (binary && c.IsBinary)) is >= 0 and var held)
            return columns[held].IsSpatial ? Spatial("EXPLICIT", columns[held], held) : Binary("EXPLICIT", columns[held], held);
        if (Root(root, names) is { } refused)
            return refused;
        if (columns.Count < 3)
            return ($"is EXPLICIT over {(columns.Count == 1 ? "1 column" : $"{columns.Count} columns")}", 6801, "select a Tag, a Parent and a column named as in [item!1!id], or write it as PATH");

        // What a query file sends is checked for a NULL as each row comes, and one with no rows is sent.
        if (columns[0].Type?.Type?.Type != BuiltInType.Int && !(document.Sent && columns[0].Type?.Type is null))
            return ($"is EXPLICIT, and its first column, the Tag, is {columns[0].Kind}", 6803, "select the tag's number as an int, 1 AS Tag");
        if (columns[1].Type is { Type: { } parent } && parent.Type != BuiltInType.Int)
            return ($"is EXPLICIT, and its second column, the Parent, is {columns[1].Kind}", 6804, "select the parent's tag as an int, or NULL AS Parent");
        if (!Is(columns[0], "Tag") || !Is(columns[1], "Parent"))
            return ("is EXPLICIT, and its first two columns aren't named Tag and Parent", 6820, "name the first Tag and the second Parent");
        var written = new ExplicitNames();
        for (var i = 2; i < columns.Count; i++)
        {
            switch (written.Add(columns[i].Name))
            {
                case ExplicitName.NoTag:
                    return ($"is EXPLICIT, and its column {(columns[i].Name is null ? i + 1 : columns[i].Shown)} doesn't name an element and its tag", 6802, "name it as in [item!1!id]");
                case ExplicitName.NoDirective:
                    return ($"is EXPLICIT, and its column {columns[i].Shown} ends in no directive", 6824, "end it with one, such as element or cdata, as in [item!1!id!element]");
                case ExplicitName.OtherElement:
                    return ($"is EXPLICIT, and its column {columns[i].Shown} names another element than a column before it does for the same tag", 6812, "name one element for each tag, or give this one a tag of its own");
                case ExplicitName.Unknown:
                    return Unread();
            }
        }

        return null;

        static bool Is(Column column, string name) => name.Equals(column.Name, StringComparison.OrdinalIgnoreCase);
    }

    private (string What, int Error, string Remedy)? Path(List<Column> columns, string? row, XmlNames names)
    {
        var written = new XmlPathElements(names);
        foreach (var column in columns)
        {
            if (row is "" && XmlPathElements.IsOfRow(column.Name))
                return ($"has the attribute {column.Shown}, and PATH('') gives its rows no element", 6864, "name the rows' element, or write the column as an element, without the @");
            if (column.IsXml && written.IsAttribute(column.Name))
                return ($"has the attribute {column.Shown}, which is of type xml", 6851, "write it as an element, without the @, or convert it to a string");
            if (column.IsXml && written.IsText(column.Name))
                return ($"names its column {column.Shown}, which is of type xml", 6853, "write it as an element or as [*], or convert it to a string");
            switch (written.Add(column.Name))
            {
                case XmlPathName.AttributeAfterContent:
                    return ($"has the attribute {column.Shown} after content of the same element", 6852, "select an element's attributes before what it holds");
                case XmlPathName.AttributeTwice:
                    return ($"names the attribute {column.Shown} twice", 6810, "give one of the two another name with AS");
                case XmlPathName.EmptyStep:
                    return ($"names its column {column.Shown}, a path with a step missing", 6849, "name it as in [a/b], with a name on each side of a slash");
                case XmlPathName.NoName:
                    return ($"names its column {column.Shown}, which is no path of XML names", 6850, "name each step with letters, digits, and the characters _ - . as in [a/b], or [a/@b] for an attribute");
                case XmlPathName.Undeclared:
                    return ($"names its column {column.Shown}, with a prefix that nothing declares", 6846, Declared);
                case XmlPathName.IsXmlns:
                    return ($"names its column {column.Shown}, and xmlns is reserved", 6867, "give the column another name");
                case XmlPathName.NotRead:
                    return Unread();
            }
        }

        return null;
    }

    private static (string What, int Error, string Remedy) Unnamed(int index) => ($"has no name for column {index + 1}", 6809, "name it with AS, or add ELEMENTS");

    private static (string What, int Error, string Remedy) Binary(string mode, Column column, int index) =>
        ($"is {mode}, and its column {(column.Name is null ? index + 1 : column.Shown)} is binary", 6829, "add BINARY BASE64");

    private static (string What, int Error, string Remedy) Spatial(string mode, Column column, int index) =>
        ($"is {mode}, and its column {(column.Name is null ? index + 1 : column.Shown)} is {column.Kind}", 6865, "select it as text, with its method STAsText()");

    /// <summary>Whether a column's name has a prefix or is <c>xmlns</c>, which <c>RAW</c> and <c>AUTO</c> may be refused for (6846, 6850, 6867).</summary>
    private static bool HasPrefix(List<Column> columns) => columns.Any(c => c.Name is "xmlns" || c.Name?.Contains(':', StringComparison.Ordinal) == true);

    /// <summary>A name two attributes have, compared exactly, trailing spaces too.</summary>
    private static (string What, int Error, string Remedy)? Twice(List<Column> columns)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return columns.Find(c => c is { Name: { } name, IsXml: false } && !seen.Add(name)) is { } twice
            ? ($"names {twice.Shown} twice", 6810, "give one of the two another name with AS, or add ELEMENTS")
            : null;
    }

    /// <summary>The queries of each <c>INSERT</c> with a list of columns that may give another number of values.</summary>
    private sealed class Inserts : TSqlFragmentVisitor
    {
        private readonly List<QueryExpression> miscounted = [];

        public bool MayBeMiscounted(QueryExpression query) => miscounted.Exists(m => m.StartOffset <= query.StartOffset && query.StartOffset < m.StartOffset + m.FragmentLength);

        public override void Visit(InsertSpecification node)
        {
            if (node is { Columns.Count: > 0 and var columns, InsertSource: SelectInsertSource { Select: { } select } } && Width(select) != columns)
                miscounted.Add(select);
        }

        private static int? Width(QueryExpression query) => query switch
        {
            QueryParenthesisExpression inner => Width(inner.QueryExpression),
            BinaryQueryExpression set => Width(set.FirstQueryExpression),
            QuerySpecification { SelectElements: var elements } => elements.All(e => e is SelectScalarExpression) ? elements.Count : null,
            _ => null,
        };
    }

    private sealed record Column(string? Name, OperandType? Type)
    {
        public bool IsXml => Type?.Type?.Type == BuiltInType.Xml;

        public bool IsBinary => Type?.Type?.Type.IsAnyOf(BuiltInType.Binary, BuiltInType.VarBinary, BuiltInType.Image) == true;

        /// <summary>Whether it is a <c>geography</c> or a <c>geometry</c>, which no mode writes. Each writes a <c>hierarchyid</c>.</summary>
        public bool IsSpatial => Type?.Type?.Type.IsAnyOf(BuiltInType.Geography, BuiltInType.Geometry) == true;

        /// <summary>What a column that should be an <c>int</c> is instead.</summary>
        public string Kind => Type?.Type is { } type ? $"of type {type}" : "NULL";

        public string Shown => ModuleRefusal.Shown(Name ?? "");
    }
}
