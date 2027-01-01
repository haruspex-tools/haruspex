using Haruspex.Collections;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// What a statement that writes a table is aimed at, as written: the permanent tables or views it may change (through an
/// alias in FROM, a CTE or a derived table, each name it reads, which is more than it changes and so claims less), the
/// temporary tables it changes through a CTE, and the temporary table or table variable it writes directly.
/// </summary>
/// <param name="Objects">The permanent objects it may change, as written.</param>
/// <param name="Temps">Temporary tables it may change through a CTE or derived table, which then hold what is not followed.</param>
/// <param name="Direct">The temporary table (<c>#t</c>) or table variable (<c>@t</c>) it writes directly, if it does.</param>
/// <param name="Unmodelled">Why the target is of a form not modelled (<c>OPENROWSET</c>, <c>OPENQUERY</c>, …), if it is.</param>
public sealed record DmlTarget(EquatableArray<SchemaObjectName> Objects, EquatableArray<LocalName> Temps, LocalName? Direct, string? Unmodelled)
{
    /// <summary>
    /// The permanent object the write changes when it names one, directly or through an alias in FROM, rather than through a
    /// CTE or derived table, whose columns are not its object's: what <c>inserted</c> and <c>deleted</c> are rows of.
    /// </summary>
    public SchemaObjectName? Named { get; init; }

    /// <summary>
    /// Those of <see cref="Objects"/> that the collation only may take for an alias or a CTE of the write, so that the write may name no object by them:
    /// <c>Cafe</c> in <c>UPDATE [Cafe] … FROM dbo.t AS [Café]</c>.
    /// </summary>
    public EquatableArray<SchemaObjectName> MayBeAlias { get; init; } = [];

    /// <summary>The name the write's columns are qualified by (<see cref="KnownAs(TableReference, FromClause?, NameComparison)"/>), but for a <c>MERGE</c>'s alias.</summary>
    public string? Known { get; init; }

    /// <summary>The schema the write's columns may be qualified by before that name: the one its target is written with, where it has no alias; null where there is none.</summary>
    public string? Schema { get; init; }

    /// <summary>Whether the target has an alias, which no schema stands before.</summary>
    public bool HasAlias { get; init; }

    /// <summary>The name of the inline function the write is through, where that is what is written and has no alias; null for any other target.</summary>
    public string? FunctionName { get; init; }

    /// <summary>
    /// Whether a column a <c>SET</c> names is surely looked for in the target: one by its name alone, or by the name the target is known by, with its schema's or without. The server refuses a
    /// variable set beside a column of any other name (107; observed: <c>RefusedVariableBesideColumnObservationTests</c>).
    /// </summary>
    /// <param name="column">The column as written.</param>
    /// <param name="names">How the database compares names.</param>
    public bool Holds(ColumnReferenceExpression column, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(names);
        var known = Known ?? (Direct is { IsVariable: true } variable ? variable.Text : null);
        return column.MultiPartIdentifier?.Identifiers switch
        {
            [_] => true,
            [var source, _] => IsKnownAs(source),
            [var schema, var source, _] => IsKnownAs(source) && Schema is { } its && names.Compare(its, schema.Value) == NameMatch.Same,
            _ => false,
        };

        bool IsKnownAs(Identifier source) => known is not null && names.Compare(known, source.Value) == NameMatch.Same;
    }

    /// <summary>
    /// Whether a column a <c>SET</c> names is surely of another source than the target, or of none, which the server refuses (4104; observed: <c>SetOfAnotherSourceObservationTests</c>). False where
    /// the first of its names may be a column's, whose property the last then is (227, 6592), and for a name of four parts, whose first may be the database's own.
    /// </summary>
    /// <param name="column">The column as written.</param>
    /// <param name="columns">The names of the target's columns.</param>
    /// <param name="names">How the database compares names.</param>
    public bool SurelyLacks(ColumnReferenceExpression column, IEnumerable<string> columns, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(names);
        var isVariable = Direct is { IsVariable: true } && Known is null;
        if ((Known ?? Direct?.Text ?? FunctionName) is not { } known || column.MultiPartIdentifier?.Identifiers is not { Count: 2 or 3 } parts || columns.Any(c => names.May(c, parts[0].Value)))
            return false;
        if (!(isVariable ? NameComparison.Server : names).May(known, parts[^2].Value))
            return true;

        // A schema stands only before an object's own name: not before an alias or a CTE's. One the target isn't written with isn't known here, and an empty one is none.
        var isCte = this is { Named: null, Direct: null, FunctionName: null, Unmodelled: null, MayBeAlias.Count: 0 };
        return parts.Count == 3 && (HasAlias || isCte || (Schema is { } schema && parts[0].Value.Length > 0 && !names.May(schema, parts[0].Value)));
    }

    /// <summary>
    /// The target of a write: <paramref name="target"/> as written, an alias of a source in <paramref name="from"/>
    /// (<c>UPDATE x … FROM t AS x</c>), or a CTE of <paramref name="with"/>.
    /// </summary>
    /// <remarks>
    /// An alias or a CTE is the target where the collation surely takes the name for it. Where it only may, the target is each
    /// it may be and the name itself, which is more than the write changes and so claims less.
    /// </remarks>
    /// <param name="target">The target as written.</param>
    /// <param name="from">The write's FROM, if it has one.</param>
    /// <param name="with">The write's CTEs, if it has any.</param>
    /// <param name="names">How the database compares names.</param>
    /// <param name="throughVariables">Whether a name with a SQLCMD variable in it may be any other (<see cref="NameResolver.IsOpen"/>), as the values may make it.</param>
    public static DmlTarget Of(TableReference target, FromClause? from, WithCtesAndXmlNamespaces? with, NameComparison names, bool throughVariables = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(names);
        var objects = new List<SchemaObjectName>();
        var mayBeAlias = new List<SchemaObjectName>();
        var temps = new List<LocalName>();
        LocalName? direct = null;
        string? unmodelled = null;
        SchemaObjectName? namedObject = null;
        // A WITH that names a CTE twice is refused by the server, so nothing such a write aims at is modelled.
        if (CommonTables.Repeated(with, names) is var (repeated, _))
            unmodelled = $"A write whose WITH names the CTE {repeated.ExpressionName.Value} after one whose name it may share is not modelled.";
        var ctes = with?.CommonTableExpressions.ToList() ?? [];
        Resolve(target, aliases: true, []);
        return new DmlTarget([.. objects], [.. temps], direct, unmodelled) { Named = objects.Count == 1 && temps.Count == 0 && direct is null ? namedObject : null, Known = KnownAs(target, from, names), Schema = SchemaOf(target, from, names), HasAlias = Source(target, from, names) is TableReferenceWithAlias { Alias: not null }, FunctionName = Source(target, from, names) is SchemaObjectFunctionTableReference { Alias: null, SchemaObject.BaseIdentifier.Value: var function } ? function : null, MayBeAlias = [.. mayBeAlias] };

        // The CTEs a name surely means, or else every one it may mean, and whether it may mean none of them.
        (List<CommonTableExpression> Ctes, bool OrNone) CtesNamed(string one)
        {
            var same = ctes.Where(c => Compare(c.ExpressionName.Value, one, names, throughVariables) == NameMatch.Same).ToList();
            return same.Count > 0 ? (same, false) : ([.. ctes.Where(c => Compare(c.ExpressionName.Value, one, names, throughVariables) == NameMatch.Unsure)], true);
        }

        void ReadCtes(List<CommonTableExpression> named, HashSet<CommonTableExpression> seen)
        {
            foreach (var cte in named)
            {
                if (seen.Add(cte))
                    Read(cte.QueryExpression, seen);
            }
        }

        void Resolve(TableReference reference, bool aliases, HashSet<CommonTableExpression> seen)
        {
            switch (reference)
            {
                case VariableTableReference variable:
                    direct ??= new LocalName(variable.Variable.Name);
                    break;

                // A temporary table named with a schema, a database or a server: no alias or CTE has such a name.
                case NamedTableReference { SchemaObject: { SchemaIdentifier: not null } or { DatabaseIdentifier: not null } or { ServerIdentifier: not null } } qualified
                    when Binder.Temporary(qualified.SchemaObject) is { } qualifiedTemporary:
                    direct ??= qualifiedTemporary;
                    break;
                case NamedTableReference { SchemaObject: { SchemaIdentifier: null, DatabaseIdentifier: null, ServerIdentifier: null } name } named:
                    var one = name.BaseIdentifier.Value;
                    var isMaybeAlias = false;

                    // UPDATE x … FROM t AS x: the target is the source of that alias. A source without an alias is its own name.
                    if (aliases && from is not null)
                    {
                        var sources = Sources(from.TableReferences).Where(s => !ReferenceEquals(s, named)).ToList();
                        if (sources.FirstOrDefault(s => Alias(s) is { } alias && Compare(alias, one, names, throughVariables) == NameMatch.Same) is { } aliased)
                        {
                            Resolve(aliased, aliases: false, seen);
                            break;
                        }

                        foreach (var mayBe in sources.Where(s => Alias(s) is { } alias && Compare(alias, one, names, throughVariables) == NameMatch.Unsure))
                        {
                            isMaybeAlias = true;
                            Resolve(mayBe, aliases: false, seen);
                        }
                    }

                    var (mayMean, orNone) = CtesNamed(one);
                    ReadCtes(mayMean, seen);
                    if (!orNone)
                        break;

                    if (Binder.Temporary(name) is { } temporary)
                    {
                        direct ??= temporary;
                    }
                    else
                    {
                        objects.Add(name);
                        namedObject ??= name;
                        if (isMaybeAlias || mayMean.Count > 0)
                            mayBeAlias.Add(name);
                    }

                    break;
                case NamedTableReference other:
                    objects.Add(other.SchemaObject);
                    namedObject ??= other.SchemaObject;
                    break;
                case QueryDerivedTable derived:
                    Read(derived.QueryExpression, seen);
                    break;
                default:
                    unmodelled ??= $"A write to {FragmentText.OneLine(reference)} is not modelled yet.";
                    break;
            }
        }

        // Every table a CTE's or derived table's query names: one of them is the table the write changes underneath.
        void Read(QueryExpression query, HashSet<CommonTableExpression> seen)
        {
            foreach (var name in NamesRead(query))
            {
                var isMaybeCte = false;
                if (name is { SchemaIdentifier: null, DatabaseIdentifier: null, ServerIdentifier: null })
                {
                    var (mayMean, orNone) = CtesNamed(name.BaseIdentifier.Value);
                    ReadCtes(mayMean, seen);
                    if (!orNone)
                        continue;
                    isMaybeCte = mayMean.Count > 0;
                }

                if (Binder.Temporary(name) is { } temporary)
                {
                    temps.Add(temporary);
                }
                else
                {
                    objects.Add(name);
                    if (isMaybeCte)
                        mayBeAlias.Add(name);
                }
            }
        }
    }

    /// <summary>
    /// Whether an <c>UPDATE</c>'s or <c>DELETE</c>'s target is surely a source of its own FROM, by its alias, or by its own name where it has none
    /// (<c>DELETE t FROM s.t</c>), and so names no other object. A source with an alias is not known by its own name, and one in a derived
    /// table, a CTE, what an <c>APPLY</c> reads or a subquery is out of the target's reach: the server then looks for an object of the name (observed:
    /// A_target_that_is_an_alias_of_its_from_names_no_table, A_target_that_is_a_source_s_own_name_is_that_source,
    /// An_alias_out_of_a_target_s_reach_leaves_it_a_table_not_there).
    /// </summary>
    /// <param name="from">The write's FROM, if it has one.</param>
    /// <param name="target">The target as written.</param>
    /// <param name="names">How the database compares names.</param>
    public static bool IsSourceOf(FromClause? from, TableReference target, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return target is NamedTableReference { SchemaObject: { Identifiers.Count: 1, BaseIdentifier.Value: var one } }
            && Sources(from?.TableReferences ?? []).Any(s => Known(s) is { } known && names.Compare(known, one) == NameMatch.Same);

        // A function's call is known by the function's name too.
        static string? Known(TableReferenceWithAlias source) =>
            Alias(source) ?? (source as SchemaObjectFunctionTableReference)?.SchemaObject.BaseIdentifier.Value;
    }

    /// <summary>
    /// The body's own table a reference names directly as a table, as written: <c>#t</c> (not a global <c>##t</c>) or
    /// <c>@t</c>, a name of one part; null for any other. <c>OUTPUT … INTO</c> names its table so.
    /// </summary>
    /// <param name="target">The reference.</param>
    public static LocalName? Local(TableReference target) => target switch
    {
        NamedTableReference { SchemaObject: var name } when Binder.Temporary(name) is { } temporary => temporary,
        NamedTableReference { SchemaObject: { SchemaIdentifier: null, DatabaseIdentifier: null, ServerIdentifier: null, BaseIdentifier.Value: var variable } }
            when variable.StartsWith('@') => new LocalName(variable),

        // ScriptDom reads OUTPUT … INTO @t as a variable's reference, not a name.
        VariableTableReference { Variable.Name: var name } => new LocalName(name),
        _ => null,
    };

    /// <summary>
    /// The one source a write's target is: that of its <c>FROM</c> it is the alias of, or the target itself; null where the database's collation only may take the
    /// name for an alias, or takes it for two.
    /// </summary>
    /// <param name="target">The target as written.</param>
    /// <param name="from">The write's FROM, if it has one.</param>
    /// <param name="names">How the database compares names.</param>
    /// <param name="throughVariables">Whether a name with a SQLCMD variable in it may be any other, as for <see cref="Of"/>.</param>
    public static TableReference? Source(TableReference target, FromClause? from, NameComparison names, bool throughVariables = false)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (from is null || target is not NamedTableReference { SchemaObject: { SchemaIdentifier: null, DatabaseIdentifier: null, ServerIdentifier: null, BaseIdentifier.Value: var one } })
            return target;
        var sources = Sources(from.TableReferences).Select(s => (Source: s, Match: Alias(s) is { } alias ? Compare(alias, one, names, throughVariables) : NameMatch.Different)).Where(s => s.Match != NameMatch.Different).ToList();
        return sources switch
        {
            [] => target,
            [(var only, NameMatch.Same)] => only,
            _ => null,
        };
    }

    private static NameMatch Compare(string a, string b, NameComparison names, bool throughVariables) =>
        names.Compare(a, b) is var match && match == NameMatch.Different && throughVariables && (NameResolver.IsOpen(a) || NameResolver.IsOpen(b)) ? NameMatch.Unsure : match;

    /// <summary>The name a write's target is known by in it: the alias it has there, or its own name without one; null where it has none, or which it is isn't sure.</summary>
    /// <param name="target">The target as written.</param>
    /// <param name="from">The write's FROM, if it has one.</param>
    /// <param name="names">How the database compares names.</param>
    public static string? KnownAs(TableReference target, FromClause? from, NameComparison names) =>
        Source(target, from, names) is TableReferenceWithAlias source ? Alias(source) : null;

    private static string? SchemaOf(TableReference target, FromClause? from, NameComparison names) =>
        Source(target, from, names) is NamedTableReference { Alias: null, SchemaObject.SchemaIdentifier.Value: var schema } ? schema : null;

    /// <summary>The name a write's target is known by in it, a <c>MERGE</c>'s alias included.</summary>
    /// <param name="write">The write.</param>
    /// <param name="names">How the database compares names.</param>
    public static string? KnownAs(DataModificationSpecification write, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(write);
        return write is MergeSpecification { TableAlias.Value: var alias } ? alias : KnownAs(write.Target, (write as UpdateSpecification)?.FromClause, names);
    }

    /// <summary>
    /// Whether a write is surely of a temporary table itself, by its name or an alias in its <c>FROM</c>. A CTE may have such a name, <c>#t</c>, and is then what is
    /// written, whether or not there is a table of the name (observed: <c>UnreadAssignmentObservationTests</c>).
    /// </summary>
    /// <param name="target">The target as written.</param>
    /// <param name="from">The write's FROM, if it has one.</param>
    /// <param name="inForce">The names in force, the write's CTEs included.</param>
    /// <param name="names">How the database compares names.</param>
    public static bool IsTemporary(TableReference target, FromClause? from, NameEnvironment inForce, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(inForce);
        return Source(target, from, names) is NamedTableReference { SchemaObject: var name }
            && Binder.Temporary(name) is not null
            && inForce.Find(name.BaseIdentifier.Value, names) is not CommonTable
            && inForce.MayBeCtes(name.BaseIdentifier.Value, names).Count == 0;
    }

    /// <summary>The name a source's columns are qualified by: its alias, or its own name without one.</summary>
    public static string? Alias(TableReferenceWithAlias source) =>
        source is null ? throw new ArgumentNullException(nameof(source)) : source.Alias?.Value ?? source switch
        {
            NamedTableReference named => named.SchemaObject.BaseIdentifier.Value,
            VariableTableReference variable => variable.Variable.Name,

            // ::fn_name(…) is known by its function's name (observed: A_source_not_modelled_has_the_names_it_puts_in_scope).
            // A table of OPENDATASOURCE and a semantic search were not observed, since neither runs on the servers the tests use. They
            // are named as a linked server's table and a full-text search are, which only makes unknown what would else be read beyond them.
            BuiltInFunctionTableReference function => function.Name.Value,
            AdHocTableReference adHoc => adHoc.Object?.SchemaObjectName?.BaseIdentifier?.Value,
            SemanticTableReference semantic => semantic.TableName.BaseIdentifier.Value,
            _ => null,
        };

    /// <summary>
    /// The table references written inside a source of another kind whose names the query can use, as it can a join's sides: the
    /// join in <c>{oj …}</c>, and the table <c>PREDICT</c> and <c>VECTOR_SEARCH</c> read. One left out would have its columns read from
    /// an enclosing query's source of the same name (observed: A_source_not_modelled_has_the_names_it_puts_in_scope). The other
    /// sources that hold a table hide its name: <c>PIVOT</c>, <c>UNPIVOT</c>, <c>CHANGETABLE</c> and a derived table.
    /// </summary>
    /// <param name="reference">The source.</param>
    public static IReadOnlyList<TableReference> NamedInside(TableReference reference) => reference switch
    {
        OdbcQualifiedJoinTableReference odbc => [odbc.TableReference],
        PredictTableReference predict => [predict.DataSource],
        VectorSearchTableReference search => [search.Table],
        _ => [],
    };

    /// <summary>
    /// The sources of a FROM clause a write's target can name, through its joins and those that hold another
    /// (<see cref="NamedInside"/>). The table <c>PREDICT</c> reads is left out: a column can be read through its name, but a write to
    /// that name is to the CTE or the table called so, not to what <c>PREDICT</c> reads (observed:
    /// A_write_names_a_source_inside_an_odbc_join_or_a_vector_search_and_never_the_table_predict_reads).
    /// </summary>
    public static IEnumerable<TableReferenceWithAlias> Sources(IEnumerable<TableReference> references)
    {
        ArgumentNullException.ThrowIfNull(references);
        foreach (var reference in references)
        {
            switch (reference)
            {
                case JoinTableReference join:
                    foreach (var source in Sources([join.FirstTableReference, join.SecondTableReference]))
                        yield return source;
                    break;
                case JoinParenthesisTableReference parenthesis:
                    foreach (var source in Sources([parenthesis.Join]))
                        yield return source;
                    break;
                default:
                    foreach (var source in reference is PredictTableReference ? [] : Sources(NamedInside(reference)))
                        yield return source;
                    if (reference is TableReferenceWithAlias aliased)
                        yield return aliased;
                    break;
            }
        }
    }

    /// <summary>
    /// The names a view's query reads that are tables or views of the schema, not CTEs of its own: those a write through the
    /// view may change underneath, more than it does (which only claims less).
    /// </summary>
    /// <param name="query">The view's definition.</param>
    /// <param name="names">How the database compares names: a name the collation only may take for a CTE counts too.</param>
    public static IReadOnlyList<SchemaObjectName> Underneath(SelectStatement query, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(names);
        var own = query.WithCtesAndXmlNamespaces?.CommonTableExpressions.Select(c => c.ExpressionName.Value).ToList() ?? [];
        return [.. NamesRead(query).Where(n => n.SchemaIdentifier is not null || !own.Any(c => names.Compare(c, n.BaseIdentifier.Value) == NameMatch.Same))];
    }

    /// <summary>
    /// The CTE a write's target surely is, where the CTE surely reads itself, or null. One read through another CTE isn't the target (observed: <c>RecursiveTargetObservationTests</c>).
    /// </summary>
    /// <param name="target">What the write writes.</param>
    /// <param name="with">The write's <c>WITH</c>.</param>
    /// <param name="names">How the database compares names.</param>
    public static CommonTableExpression? Recursive(TableReference target, WithCtesAndXmlNamespaces? with, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (with is null || target is not NamedTableReference { SchemaObject: { Count: 1, BaseIdentifier.Value: var name } })
            return null;
        return with.CommonTableExpressions.Where(c => names.May(c.ExpressionName.Value, name)).ToList() is [var cte] && names.Is(cte.ExpressionName.Value, name)
            && NamesRead(cte.QueryExpression).Any(n => n.Count == 1 && names.Is(n.BaseIdentifier.Value, cte.ExpressionName.Value)) ? cte : null;
    }

    /// <summary>Every table name a fragment reads, at any depth, in the order they are written.</summary>
    /// <param name="fragment">The fragment: a query, a view's definition, a statement.</param>
    public static IReadOnlyList<SchemaObjectName> NamesRead(TSqlFragment fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        var names = new NamedTables();
        fragment.Accept(names);
        return names.Found;
    }

    private sealed class NamedTables : TSqlFragmentVisitor
    {
        public List<SchemaObjectName> Found { get; } = [];

        public override void Visit(NamedTableReference node) => Found.Add(node.SchemaObject);
    }
}
