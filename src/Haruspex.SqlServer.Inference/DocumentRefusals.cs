using Haruspex.Diagnostics;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server refuses a module for because of the columns a <c>FOR XML</c> writes its document from, where it checks that at CREATE
/// (<see cref="ForQueries"/>; observed: <c>RefusedXmlDocumentObservationTests</c>). <see cref="ExpressionsAtCreate"/> gives it each query once
/// all that it holds has been gone through.
/// </summary>
/// <remarks>
/// <c>RAW</c> and <c>AUTO</c> write each column as an attribute, so each needs a name of its own, unless <c>ELEMENTS</c> writes them as elements; an <c>xml</c> is
/// always an element. <c>PATH</c> reads the names as paths (<see cref="XmlPathElements"/>). Nothing is said where a column's name or type isn't known: the server may write that column
/// otherwise, or refuse it for its type first (6865). Nor is anything said of a row's or a root's name that is no XML name, which it refuses first (6850, 6861, 6846).
/// </remarks>
/// <param name="types">The types of expressions.</param>
/// <param name="binder">The binder of the module.</param>
/// <param name="span">The module's place in its file.</param>
/// <param name="level">The declared level, or null when none is known.</param>
internal sealed class DocumentRefusals(OperandTypes types, Binder binder, SourceSpan span, int? level)
{
    private readonly Dictionary<QueryExpression, ForQuery> documents = [];

    /// <summary>Notes which queries of a module's text have a document the server checks at CREATE.</summary>
    /// <param name="definition">A module's statements, or a view's or inline function's query.</param>
    /// <param name="own">Whether to note a statement's own document too, as in a query file.</param>
    public void Read(TSqlFragment definition, bool own = false)
    {
        if (!ModuleRefusal.ObservedAt(level))
            return;
        foreach (var document in ForQueries.Of(definition, own).Where(d => d.Clause is XmlForClause))
            documents[document.Syntax] = document;
    }

    /// <summary>What refuses the document of one query, if it has one.</summary>
    /// <param name="query">The query, a set operation or one in parentheses included.</param>
    /// <param name="found">What is found so far.</param>
    public void Query(BoundQuery query, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(found);
        if (!documents.TryGetValue(query.Syntax, out var document)
            || Binder.KnownNames(query) is not { } names || types.Selected(query, binder) is not { } given || given.Count != names.Count
            || names.Any(n => n is not null && SqlcmdVariableReference.FirstIn(n) is not null))
        {
            return;
        }

        List<Column> columns = [.. names.Zip(given, (name, type) => new Column(name, type))];
        if (columns.All(c => c.Type is not null) && Of(document, columns) is var (what, error, remedy))
        {
            found.Add(new PlacedRefusal(query.Syntax, query.Syntax.StartOffset + query.Syntax.FragmentLength, new ModuleRefusal(
                $"{document.Shown(span.At(query.Syntax))} {what}, which SQL Server refuses (error {error})", remedy)));
        }
    }

    private static (string What, int Error, string Remedy)? Of(ForQuery document, List<Column> columns)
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
        if ((row is { Length: > 0 } && !XmlPathElements.IsName(row)) || (Named(XmlForClauseOptions.Root) is { } root && !XmlPathElements.IsName(root)))
            return null;

        var elements = Has(XmlForClauseOptions.Elements, XmlForClauseOptions.ElementsXsiNil, XmlForClauseOptions.ElementsAbsent);
        var binary = !Has(XmlForClauseOptions.BinaryBase64);

        // An inline schema is refused in PATH (6855) and with RAW('') (6863), and has no type for a sql_variant (6847), each in a place of its own among these.
        var schema = Has(XmlForClauseOptions.XmlSchema);
        if (schema && columns.Any(c => c.Type?.Type?.Type == BuiltInType.SqlVariant))
            return null;
        if (Has(XmlForClauseOptions.Path))
            return schema || Has(XmlForClauseOptions.XmlData) ? null : Path(columns, row);
        if (Has(XmlForClauseOptions.Explicit))
            return Explicit(columns, binary);
        if (Has(XmlForClauseOptions.Raw))
            return Raw(columns, elements, binary, row is "", schema);
        return ForQueries.NoTables(document.Query) is null && !elements ? Auto(document, columns, binary) : null;
    }

    private static (string What, int Error, string Remedy)? Raw(List<Column> columns, bool elements, bool binary, bool unnamedRow, bool schema)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            if (!elements && columns[i] is { Name: null, IsXml: false })
                return Unnamed(i);
            if (binary && columns[i].IsBinary)
                return Binary("RAW", columns[i], i);
        }

        if (elements)
            return null;
        if (unnamedRow)
            return schema ? null : ("has RAW('') without ELEMENTS, which gives its rows no element", 6864, "add ELEMENTS, or name the rows' element");
        return Twice(columns);
    }

    /// <summary>
    /// <c>AUTO</c> gives each table's columns an element of their own, so a name twice counts only where one table is read, or a set operation, which reads none as <c>AUTO</c> sees it.
    /// A binary column it may refuse for its table's key, or for having no table (6831, 6830), so one ends the reading.
    /// </summary>
    private static (string What, int Error, string Remedy)? Auto(ForQuery document, List<Column> columns, bool binary)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            if (columns[i] is { Name: null, IsXml: false })
                return Unnamed(i);
            if (binary && columns[i].IsBinary)
                return null;
        }

        var single = document.Query.FromClause?.TableReferences is [NamedTableReference or VariableTableReference or QueryDerivedTable or InlineDerivedTable or SchemaObjectFunctionTableReference];
        return single || document.Combined ? Twice(columns) : null;
    }

    private static (string What, int Error, string Remedy)? Explicit(List<Column> columns, bool binary)
    {
        var held = columns.FindIndex(c => c.IsBinary);
        if (binary && held >= 0)
            return Binary("EXPLICIT", columns[held], held);
        return columns.Count < 3
            ? ($"is EXPLICIT over {(columns.Count == 1 ? "1 column" : $"{columns.Count} columns")}", 6801, "select a Tag, a Parent and a column named as in [item!1!id], or write it as PATH")
            : null;
    }

    private static (string What, int Error, string Remedy)? Path(List<Column> columns, string? row)
    {
        var written = new XmlPathElements();
        foreach (var column in columns)
        {
            if (row is "" && XmlPathElements.IsOfRow(column.Name))
                return ($"has the attribute {column.Shown}, and PATH('') gives its rows no element", 6864, "name the rows' element, or write the column as an element, without the @");
            if (column.IsXml && XmlPathElements.IsAttribute(column.Name))
                return ($"has the attribute {column.Shown}, which is of type xml", 6851, "write it as an element, without the @, or convert it to a string");
            switch (written.Add(column.Name))
            {
                case XmlPathName.AttributeAfterContent:
                    return ($"has the attribute {column.Shown} after content of the same element", 6852, "select an element's attributes before what it holds");
                case XmlPathName.AttributeTwice:
                    return ($"names the attribute {column.Shown} twice", 6810, "give one of the two another name with AS");
                case XmlPathName.NotRead:
                    return null;
            }
        }

        return null;
    }

    private static (string What, int Error, string Remedy) Unnamed(int index) => ($"has no name for column {index + 1}", 6809, "name it with AS, or add ELEMENTS");

    private static (string What, int Error, string Remedy) Binary(string mode, Column column, int index) =>
        ($"is {mode}, and its column {(column.Name is null ? index + 1 : column.Shown)} is binary", 6829, "add BINARY BASE64");

    /// <summary>A name two attributes have, compared exactly, trailing spaces too.</summary>
    private static (string What, int Error, string Remedy)? Twice(List<Column> columns)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return columns.Find(c => c is { Name: { } name, IsXml: false } && !seen.Add(name)) is { } twice
            ? ($"names {twice.Shown} twice", 6810, "give one of the two another name with AS, or add ELEMENTS")
            : null;
    }

    private sealed record Column(string? Name, OperandType? Type)
    {
        public bool IsXml => Type?.Type?.Type == BuiltInType.Xml;

        public bool IsBinary => Type?.Type?.Type.IsAnyOf(BuiltInType.Binary, BuiltInType.VarBinary, BuiltInType.Image) == true;

        public string Shown => ModuleRefusal.Shown(Name ?? "");
    }
}
