using System.Xml.Linq;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources.Dacpacs;

/// <summary>
/// The statement that would declare an element of a package, so that a reader of a source's statements (<see cref="DatabaseModel.Kept"/>) reads a package as it does
/// a folder. A package keeps an expression as its text and a name in brackets, so each goes into the statement as it is.
/// </summary>
/// <remarks>
/// Only what names another object is given: a statement says that a key, an index or a policy is there, not each of its options. An element that leaves out a name it
/// needs, or whose expression doesn't parse, is recorded as one that isn't kept.
/// </remarks>
/// <param name="keeper">Where each statement goes.</param>
/// <param name="package">The package's file name, for locations.</param>
internal sealed class PackageStatements(StatementKeeper keeper, string package)
{
    /// <summary>The elements that name no object but the table they are on, or only what the graph has no node for, as a service does a contract and its queue.</summary>
    private static readonly HashSet<string> NameNothing = new(StringComparer.Ordinal)
    {
        ModelXml.SqlPrimaryKeyConstraint, ModelXml.SqlUniqueConstraint, ModelXml.SqlFullTextIndex, "SqlXmlIndex", "SqlSelectiveXmlIndex", "SqlSpatialIndex",
        "SqlMessageType", "SqlContract", "SqlService", "SqlBrokerPriority", "SqlSearchPropertyList", "SqlExternalDataSource",
    };

    /// <summary>Keeps what a table's own element and those of its parts declare.</summary>
    /// <param name="table">The table's element.</param>
    /// <param name="parts">The elements of its keys, checks and indexes, in the package's order, whose places are their lines (<see cref="PackageLocation"/>).</param>
    /// <param name="defaults">Its defaults.</param>
    public void Table(XElement table, IReadOnlyList<XElement> parts, IReadOnlyList<XElement> defaults)
    {
        var name = ModelXml.Named(table);
        var file = PackageLocation.File(package, ElementName.Object(name));
        var columns = ModelXml.Elements(table, ModelXml.Columns).ToList();
        for (var i = 0; i < columns.Count; i++)
        {
            if (ModelXml.TypeOf(columns[i]) == ModelXml.SqlComputedColumn && ModelXml.Property(columns[i], ModelXml.GraphType) is null)
                Keep(columns[i], new SourceLocation(file, i + 1, 1), ModelXml.Property(columns[i], ModelXml.ExpressionScript) is { } script ? $"ALTER TABLE {name} ADD {LastOf(columns[i])} AS ({script}\n)" : null);
        }

        if (ModelXml.References(table, ModelXml.TemporalSystemVersioningHistoryTable).FirstOrDefault() is { } history)
            Keep(table, new SourceLocation(file, 1, 1), ModelXml.NameOf(history) is { } past ? $"ALTER TABLE {name} SET (SYSTEM_VERSIONING = ON (HISTORY_TABLE = {past}))" : null);
        for (var i = 0; i < parts.Count; i++)
            Part(parts[i], new SourceLocation(file, columns.Count + i + 1, 1));
        foreach (var each in defaults)
            Part(each, new SourceLocation(file, 1, 1));
    }

    /// <summary>Keeps an element that isn't read with its table: a policy, a queue, an index of a view, a part whose table the package leaves out.</summary>
    /// <param name="element">The element.</param>
    public void Other(XElement element) => Part(element, new SourceLocation(package + "/" + (ModelXml.NameOf(element) ?? ModelXml.TypeOf(element)), 1, 1));

    private void Part(XElement element, SourceLocation at)
    {
        switch (ModelXml.TypeOf(element))
        {
            case ModelXml.SqlForeignKeyConstraint:
                Keep(element, at, Reference(element, ModelXml.DefiningTable) is { } child && Reference(element, ModelXml.ForeignTable) is { } parent
                    ? $"ALTER TABLE {child} ADD{Named(element)} FOREIGN KEY ({Columns(element, ModelXml.Columns)}) REFERENCES {parent}{Action("DELETE", element, ModelXml.OnDeleteAction)}{Action("UPDATE", element, ModelXml.OnUpdateAction)}" : null);
                break;
            case ModelXml.SqlEdgeConstraint:
                var clauses = ModelXml.Elements(element, ModelXml.Clauses).Select(c => (From: Reference(c, ModelXml.FromTable), To: Reference(c, ModelXml.ToTable))).ToList();
                Keep(element, at, Reference(element, ModelXml.DefiningTable) is { } edge && clauses.Count > 0 && clauses.TrueForAll(c => c is { From: not null, To: not null })
                    ? $"ALTER TABLE {edge} ADD{Named(element)} CONNECTION ({string.Join(", ", clauses.Select(c => $"{c.From} TO {c.To}"))}){Action("DELETE", element, ModelXml.OnDeleteAction)}" : null);
                break;
            case ModelXml.SqlCheckConstraint:
                Keep(element, at, Reference(element, ModelXml.DefiningTable) is { } checkedTable && ModelXml.Property(element, ModelXml.CheckExpressionScript) is { } condition
                    ? $"ALTER TABLE {checkedTable} ADD{Named(element)} CHECK ({condition}\n)" : null);
                break;
            case ModelXml.SqlDefaultConstraint:
                Keep(element, at, Reference(element, ModelXml.DefiningTable) is { } defaulted && ModelXml.Property(element, ModelXml.DefaultExpressionScript) is { } value && ModelXml.References(element, ModelXml.ForColumn).FirstOrDefault() is { } column
                    ? $"ALTER TABLE {defaulted} ADD{Named(element)} DEFAULT {value}\nFOR {LastOf(column)}" : null);
                break;
            case ModelXml.SqlIndex:
                Keep(element, at, On(element) is { } indexed
                    ? $"CREATE{(ModelXml.IsTrue(element, ModelXml.IsUnique) ? " UNIQUE" : "")}{(ModelXml.IsTrue(element, ModelXml.IsClustered) ? " CLUSTERED" : "")} INDEX {LastOf(element)} ON {indexed} ({KeyColumns(element)})"
                        + (ModelXml.Property(element, ModelXml.FilterPredicate) is { } filter ? $" WHERE {filter}" : "") : null);
                break;
            case ModelXml.SqlSecurityPolicy:
                var predicates = ModelXml.Elements(element, ModelXml.Predicates)
                    .Select(p => (Block: ModelXml.Property(p, ModelXml.PredicateType) == "1", Call: ModelXml.Property(p, ModelXml.BodyScript), On: Reference(p, ModelXml.TargetObject))).ToList();
                Keep(element, at, predicates.TrueForAll(p => p is { Call: not null, On: not null })
                    ? $"CREATE SECURITY POLICY {ModelXml.Named(element)} {string.Join(",\n", predicates.Select(p => $"ADD {(p.Block ? "BLOCK" : "FILTER")} PREDICATE {p.Call}\nON {p.On}"))}" : null);
                break;
            case ModelXml.SqlQueue:
                Keep(element, at, $"CREATE QUEUE {ModelXml.Named(element)}"
                    + (Reference(element, ModelXml.ActivationProcedure) is { } activated ? $" WITH ACTIVATION (PROCEDURE_NAME = {activated}, MAX_QUEUE_READERS = 1, EXECUTE AS SELF)" : ""));
                break;
            case ModelXml.SqlRule:
                Keep(element, at, ModelXml.Property(element, ModelXml.ExpressionScript) is { } rule ? $"CREATE RULE {ModelXml.Named(element)} AS {rule}" : null);
                Bound(element, at, "sp_bindrule");
                break;
            case ModelXml.SqlDefault:
                Keep(element, at, ModelXml.Property(element, ModelXml.ExpressionScript) is { } given ? $"CREATE DEFAULT {ModelXml.Named(element)} AS {given}" : null);
                Bound(element, at, "sp_bindefault");
                break;
            case var type when NameNothing.Contains(type):
                break;
            default:
                keeper.Miss(ModelXml.TypeOf(element), at);
                break;
        }
    }

    /// <summary>Keeps the call that binds a rule or a default to each type and column it is bound to, as a script does.</summary>
    private void Bound(XElement element, SourceLocation at, string procedure)
    {
        foreach (var target in ModelXml.References(element, ModelXml.BoundTargets))
            Keep(element, at, $"EXEC {procedure} {Text(ModelXml.Named(element))}, {Text(ModelXml.Named(target))}");
        static string Text(string name) => "N'" + name.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    /// <summary>Keeps the statement of an element, parsed so that it starts where the element is; or records that there is none.</summary>
    private void Keep(XElement element, SourceLocation at, string? sql)
    {
        IList<ParseError> errors = [];
        var script = sql is null ? null : new SqlParser(quotedIdentifier: true).Parse(new StringReader(new string('\n', at.Line - 1) + sql), out errors) as TSqlScript;
        if (errors.Count == 0 && ServerReading.AsServer(script) is { Batches: [{ Statements: [var statement] }] })
            keeper.Add(statement, at.File, isElement: true);
        else
            keeper.Miss(ModelXml.TypeOf(element), at);
    }

    private static string? Reference(XElement element, string relationship) => ModelXml.References(element, relationship).Select(ModelXml.NameOf).FirstOrDefault(n => ElementName.ObjectOrNull(n) is not null);

    /// <summary>The table or view an index is on; an index's own name begins with it where the package leaves it out.</summary>
    private static string? On(XElement index) => Reference(index, ModelXml.IndexedObject) ?? (ModelXml.NameOf(index) is { } name && ElementName.Parts(name).Count > 2 ? ElementName.Quoted(ElementName.Object(name)) : null);

    private static string LastOf(XElement named) => ElementName.Quoted(ElementName.Last(ModelXml.Named(named)));

    private static string Named(XElement constraint) => ModelXml.NameOf(constraint) is null ? "" : $" CONSTRAINT {LastOf(constraint)}";

    private static string Columns(XElement element, string relationship) => string.Join(", ", ModelXml.References(element, relationship).Select(LastOf));

    private static string KeyColumns(XElement index) => string.Join(", ", ModelXml.Elements(index, ModelXml.ColumnSpecifications).Select(c => Columns(c, ModelXml.Column)));

    /// <summary>What a key does to the rows that refer to a changed one, as DacFx numbers it (observed: <c>apiary.dacpac</c>).</summary>
    private static string Action(string on, XElement key, string property) => ModelXml.Property(key, property) switch
    {
        "1" => $" ON {on} CASCADE",
        "2" => $" ON {on} SET NULL",
        "3" => $" ON {on} SET DEFAULT",
        _ => "",
    };
}
