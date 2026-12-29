using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// FOR JSON AUTO: the object a row is written as, nested by the sources of the query's FROM. Microsoft's page describes the
// nesting loosely, so every rule here is an observation (ForJsonObservationTests.Auto.cs in the differential tests), and a form
// not observed is unknown. README.md in this folder ("FOR JSON AUTO and ROOT") gives the rules in prose, and
// docs/decisions/0144-for-json-auto-is-typed-from-observed-nesting.md why they are typed so.
internal sealed partial class Typer
{
    /// <summary>An object <c>AUTO</c> nests inside the outermost, as the select list is read.</summary>
    /// <param name="source">The table whose first column opened it, whose name keys its array.</param>
    private sealed class AutoLevel(BoundSource source)
    {
        /// <summary>The table whose first column opened it, whose name keys its array.</summary>
        public BoundSource Source { get; } = source;

        /// <summary>The columns written in it, in order, each with its key.</summary>
        public List<(string Key, RowColumn Column)> Columns { get; } = [];
    }

    /// <summary>What a source is to <c>AUTO</c>.</summary>
    private enum AutoSource
    {
        /// <summary>A table: its bare columns open an object of their own.</summary>
        Table,

        /// <summary>Not a table: its columns are written where they stand, as an expression is.</summary>
        NotTable,

        /// <summary>Not observed, so where its columns go is not known.</summary>
        NotObserved,
    }

    /// <summary>
    /// The object <c>FOR JSON AUTO</c> writes a row as. Each source in the FROM that is a table (<see cref="SourceKind"/>) and whose
    /// bare column the select list holds gets an object of its own, and they nest in a chain, each inside the one before it,
    /// in the order their first columns stand, whatever the FROM's order or its joins (observed:
    /// For_json_auto_nests_tables_in_a_chain_in_the_order_their_first_columns_are_selected). A table's columns all go in its
    /// object, wherever they stand (For_json_auto_gathers_a_tables_columns_wherever_they_stand_and_writes_the_nested_array_last).
    /// A column of no table (an enclosing query's, a built-in rowset function's, an expression) goes in the deepest object opened
    /// before it, or the outermost (A_column_of_no_table_joins_the_deepest_object_opened_before_it). The server tells an
    /// expression from a column by what it simplifies to, so over more than one table only an expression of a form that never
    /// becomes a column is placed (<see cref="NeverBecomesAColumn"/>). Each inner object is in an array under its source's key,
    /// written last in the object around it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Rows are merged into one object while the outer object's values repeat in adjacent rows, so how many objects an array has
    /// depends on the rows' order: a parent whose rows are apart is written twice (observed:
    /// For_json_auto_starts_a_new_object_for_a_parent_whose_rows_are_not_adjacent). So nothing is claimed of how many there are,
    /// beyond that every object comes from a row, and every row writes an object at every level, even one of no keys for the
    /// unmatched side of an outer join (<c>"l":[{}]</c>,
    /// An_unmatched_child_is_one_object_with_its_keys_left_out_or_with_include_null_values_null). So an inner array has at least
    /// one item, and exactly one when the query returns at most one row; an object is never left out, as <c>PATH</c>'s all-null
    /// one is; and a key is left out when null by the rule both modes share (<see cref="JsonLeaf"/>), so the outer join's
    /// nullable columns make its keys optional. A merged object's values are a row's, whichever row, so they keep their types.
    /// </para>
    /// <para>
    /// A dotted alias is one key, never a path (For_json_auto_writes_a_dotted_alias_as_one_key). A key written twice in one
    /// object, which <c>AUTO</c> does where <c>PATH</c> refuses it (For_json_auto_writes_a_repeated_key_twice), is JSON whose
    /// value a parser picks, so it is <c>duplicate-column</c>.
    /// </para>
    /// </remarks>
    /// <param name="row">The query's row.</param>
    /// <param name="includeNulls">Whether <c>INCLUDE_NULL_VALUES</c> is given.</param>
    /// <param name="at">Where the FOR clause is.</param>
    private Shape AutoObject(Row row, bool includeNulls, SourceLocation at)
    {
        // A set operation's row has no sources: which query's FROM AUTO nests by was not observed.
        if (row.Sources is not { } sources)
            return Unsupported(IrUnknownReason.UnsupportedQuery, "FOR JSON AUTO over a set operation is not modelled.", at);

        // Over a SHORTEST_PATH it nests an aggregate of the path's steps under the FOR PATH table's alias, in an array, as though it
        // were that table's column (observed: For_json_auto_nests_a_graph_path_aggregate_under_its_for_path_table), which no rule
        // here follows.
        if (sources.FirstOrDefault(OnPath) is { } path)
            return Unsupported(IrUnknownReason.UnsupportedQuery, $"FOR JSON AUTO's nesting of the FOR PATH table {Text(path.Syntax)} was not observed to follow a rule.", at);

        // With no table in its FROM, AUTO is refused (observed: For_json_auto_refuses_a_query_whose_from_has_no_table); a table
        // no column reads is enough (A_from_with_a_table_is_enough_though_no_column_reads_it).
        if (!sources.Any(s => SourceKind(s) == AutoSource.Table))
        {
            return sources.FirstOrDefault(s => SourceKind(s) == AutoSource.NotObserved) is { } unknown
                ? NotObserved(unknown, at)
                : Unsupported(IrUnknownReason.Refused, "FOR JSON AUTO refuses a query whose FROM has no table (13600), so the query fails.", at);
        }

        // The outermost object takes the first table's columns and every column of no table before any table's; each table after
        // it opens an object inside the deepest so far.
        BoundSource? outermost = null;
        List<(string Key, RowColumn Column)> outer = [];
        List<AutoLevel> nested = [];
        foreach (var column in row.Columns)
        {
            if (column.Name is not { Length: > 0 } key)
                return Unsupported(IrUnknownReason.UnnamedColumn, Unnamed(column), column.At);
            if (ReplacedKey(column) is { } replaced)
                return replaced;

            var (source, why) = Placed(column, sources);
            if (why is not null)
                return why;

            List<(string Key, RowColumn Column)> columns;
            if (source is null)
            {
                columns = nested.Count > 0 ? nested[^1].Columns : outer;
            }
            else if (outermost is null || Equals(source, outermost))
            {
                outermost = source;
                columns = outer;
            }
            else if (nested.Find(l => Equals(l.Source, source)) is { } level)
            {
                columns = level.Columns;
            }
            else
            {
                nested.Add(new AutoLevel(source));
                columns = nested[^1].Columns;
            }

            columns.Add((key, column));
        }

        return Level(0);

        // The object at a depth, holding the array of the one inside it as its last key.
        Shape Level(int depth)
        {
            var fields = (depth == 0 ? outer : nested[depth - 1].Columns).Select(c => JsonLeaf(c.Key, c.Column, includeNulls)).ToList();
            if (depth < nested.Count)
            {
                var source = nested[depth].Source;
                if (source.WrittenName is not { } key)
                    return Unsupported(IrUnknownReason.UnsupportedQuery, $"FOR JSON AUTO's key for {Text(source.Syntax)} was not observed.", at);
                var deeper = Level(depth + 1);
                if (deeper is not ObjectShape inner)
                    return deeper;
                fields.Add(new FieldShape(key, Rows(inner, row), IrPresence.Always, []));
            }

            if (fields.GroupBy(f => f.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } repeated)
            {
                return Unsupported(
                    IrUnknownReason.DuplicateColumn,
                    $"FOR JSON AUTO writes the key '{repeated.Key}' twice in one object, so a parser keeps one of its values.",
                    at);
            }

            return new ObjectShape([.. fields]) { Writers = KeyWriters.SqlServer };
        }
    }

    /// <summary>
    /// The source whose object a column goes in: the source of the query's own FROM its bare reference reads, when that is a table;
    /// neither a source nor a reason when it goes where it stands; or why where it goes is not known.
    /// </summary>
    private static (BoundSource? In, UnknownShape? Why) Placed(RowColumn column, IReadOnlyList<BoundSource> sources)
    {
        // $IDENTITY, $ROWGUID and the rest name a table's column, but were not observed under AUTO.
        if (Binder.Reference(column.Expression) is { ColumnType: not ColumnType.Regular } pseudo)
            return (null, Unsupported(IrUnknownReason.UnsupportedQuery, $"FOR JSON AUTO's nesting of {Text(pseudo)} was not observed.", column.At));

        return column.Bare switch
        {
            // With one table there is one object, whatever the expression becomes (observed:
            // With_one_table_every_expression_is_in_the_one_object).
            null when sources.Count(s => SourceKind(s) != AutoSource.NotTable) <= 1 || column.StaysAnExpression => (null, null),
            null => (null, Unsupported(
                IrUnknownReason.UnsupportedQuery,
                $"FOR JSON AUTO nests the column {Text(column.At)} by what the server simplifies its expression to, which may be a column of one of the query's tables.",
                column.At)),
            TableColumn table => Of(table.Source),
            RelationColumn relation => Of(relation.Source),
            UnlistedColumn unlisted => Of(unlisted.Source),

            // Pseudo-columns are refused above.
            GraphColumn => (null, Unsupported(IrUnknownReason.UnsupportedQuery, $"FOR JSON AUTO's nesting of {Text(column.At)} was not observed.", column.At)),

            // A column binding can't resolve may be a table's, which would open an object.
            Unresolved => (null, Unsupported(IrUnknownReason.UnsupportedQuery, $"FOR JSON AUTO nests by the table a column reads, and the column {Text(column.At)} can't be bound.", column.At)),
        };

        // An enclosing query's column is no table's here (observed: A_column_of_the_enclosing_query_is_a_column_of_no_table).
        (BoundSource?, UnknownShape?) Of(BoundSource source) => !sources.Contains(source) ? (null, null) : SourceKind(source) switch
        {
            AutoSource.Table => (source, null),
            AutoSource.NotTable => (null, null),
            AutoSource.NotObserved => (null, NotObserved(source, column.At)),
        };
    }

    /// <summary>
    /// Whether a select-list expression that is no bare column is of a form observed never to become one when the query
    /// compiles, so that <c>AUTO</c> places it as a column of no table: a literal or a variable, an operator (no identity
    /// folds, not <c>n + 0</c> nor <c>-(-n)</c>), a scalar subquery, an aggregate, a window function, a function of the catalogue,
    /// an <c>xml</c> method, <c>COALESCE</c> whose first argument is a bare column of a stored table (<paramref name="stored"/>),
    /// and a conversion, <c>COLLATE</c> or conditional all of whose results are such forms (observed:
    /// An_expression_of_a_kept_form_is_a_column_of_no_table_with_operands_from_one_table_or_both,
    /// An_aggregate_is_a_column_of_no_table).
    /// </summary>
    /// <remarks>
    /// A conversion to the column's own type, <c>COLLATE</c> with its own collation, and a conditional whose condition is constant
    /// are the column once simplified, and nest with it. A condition that reads a column may be constant too (<c>n = NULL</c>,
    /// <c>1 = 1 OR n &gt; 0</c>), so <c>CAST</c>, <c>COLLATE</c>, <c>CASE</c> and their kin over a column are never placed (An_expression_the_server_simplifies_to_a_column_is_placed_as_that_column), though the same forms are
    /// columns of no table where they change the value (The_same_forms_are_columns_of_no_table_where_they_change_the_value). A
    /// form not listed here was not observed. The probes are <c>AutoPlacement</c>'s, in <c>tests/Shared</c>.
    /// </remarks>
    /// <param name="expression">The select-list expression.</param>
    /// <param name="stored">
    /// Whether a column reference reads a table's, a temporary table's or a table variable's column. Any other source's column
    /// may be a NULL literal, which <c>COALESCE</c> drops (Coalesce_of_a_column_that_is_a_null_literal_is_placed_as_its_next_argument);
    /// a stored column never is one. No other kept form folds through a constant
    /// (An_expression_of_a_kept_form_is_a_column_of_no_table_over_a_column_that_is_a_constant).
    /// </param>
    internal static bool NeverBecomesAColumn(ScalarExpression? expression, Func<ColumnReferenceExpression, bool> stored)
    {
        return Kept(expression);

        bool Kept(ScalarExpression? expression) => expression switch
        {
            Literal or VariableReference or GlobalVariableExpression => true,
            BinaryExpression or ScalarSubquery => true,
            UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive } plus => Kept(plus.Expression),
            UnaryExpression => true,
            ParenthesisExpression parenthesis => Kept(parenthesis.Expression),
            CastCall cast => Kept(cast.Parameter),
            TryCastCall cast => Kept(cast.Parameter),
            ConvertCall convert => Kept(convert.Parameter),
            TryConvertCall convert => Kept(convert.Parameter),
            CaseExpression @case => (@case.ElseExpression is null || Kept(@case.ElseExpression)) && @case switch
            {
                SearchedCaseExpression searched => searched.WhenClauses.All(w => Kept(w.ThenExpression)),
                SimpleCaseExpression simple => simple.WhenClauses.All(w => Kept(w.ThenExpression)),
                _ => false,
            },
            IIfCall iif => Kept(iif.ThenExpression) && Kept(iif.ElseExpression),
            NullIfExpression nullIf => Kept(nullIf.FirstExpression),
            // A stored column is never a constant NULL, the one thing COALESCE drops, so with one first it stays a choice.
            CoalesceExpression coalesce => (Binder.Reference(coalesce.Expressions[0]) is { } first && stored(first)) || coalesce.Expressions.All(Kept),
            LeftFunctionCall or RightFunctionCall or AtTimeZoneCall or ParseCall or TryParseCall => true,
            ParameterlessCall { ParameterlessCallType: ParameterlessCallType.CurrentTimestamp or ParameterlessCallType.CurrentDate or ParameterlessCallType.CurrentUser or ParameterlessCallType.SessionUser or ParameterlessCallType.SystemUser or ParameterlessCallType.User } => true,
            FunctionCall { CallTarget: not null } method => XmlMethods.Named(method.FunctionName.Value) is not null,
            FunctionCall { OverClause: not null } call => BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Window) is not null,

            // GET_FILESTREAM_TRANSACTION_CONTEXT is refused wherever it could be observed, and TEXTPTR over any source but a table, so
            // their place was not.
            FunctionCall call => (BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) is { } scalar
                    && scalar != ScalarFunctions.GetFilestreamTransactionContext && scalar != ScalarFunctions.TextPtr)
                || BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Aggregate) is not null,
            _ => false,
        };
    }

    private static UnknownShape NotObserved(BoundSource source, SourceLocation at) =>
        Unsupported(IrUnknownReason.UnsupportedQuery, $"FOR JSON AUTO's nesting of {Text(source.Syntax)} was not observed.", at);

    /// <summary>
    /// What a source is to <c>AUTO</c>. A table, a view (a system view too), a derived table, <c>VALUES</c>, a CTE, a T-SQL
    /// function of the project (inline or multi-statement), a temporary table, a table variable, <c>OPENXML</c> and <c>nodes()</c>
    /// are tables (observed: Derived_tables_and_values_are_tables_to_for_json_auto_and_built_in_rowset_functions_are_not,
    /// A_cte_and_a_table_variable_are_tables_to_for_json_auto, Openxml_and_a_system_view_are_tables_to_for_json_auto,
    /// An_xml_nodes_source_is_a_table_to_for_json_auto_whose_column_is_never_bare,
    /// A_source_without_an_alias_is_keyed_by_its_name_as_the_from_clause_writes_it); <c>OPENJSON</c>, <c>STRING_SPLIT</c>,
    /// <c>GENERATE_SERIES</c>, <c>REGEXP_MATCHES</c>, <c>REGEXP_SPLIT_TO_TABLE</c> and a CLR table function are not, so a CLR function's columns go where they stand, and alone in the
    /// FROM it is refused (For_json_auto_takes_a_clr_table_function_for_no_table_and_a_t_sql_one_for_a_table). The full-text
    /// functions, <c>inserted</c> and <c>deleted</c>, <c>PIVOT</c>, <c>UNPIVOT</c>, and a source or function binding can't resolve were
    /// not observed.
    /// </summary>
    private static AutoSource SourceKind(BoundSource source) => source.Target switch
    {
        TableTarget => AutoSource.Table,
        RelationTarget { Relation: var relation } => relation switch
        {
            TableFunctionCall { Callee: KnownCallee { Function: TableFunction { Body: ClrBody } } } => AutoSource.NotTable,
            CommonTable or DerivedTable or ValuesTable or ViewRelation or TableFunctionCall { Callee: KnownCallee } or TableVariable
                or TemporaryTable or OpenXmlCall or XmlNodesCall => AutoSource.Table,

            // A call binding can't resolve (a synonym for a function among them) was not observed.
            TableFunctionCall => AutoSource.NotObserved,
            OpenJsonCall or SplitCall or SeriesCall or RegexpTableCall => AutoSource.NotTable,
            FullTextCall or ChunksCall or SystemRowsetCall or PseudoTable or PivotTable or UnpivotTable => AutoSource.NotObserved,
        },
        UnresolvedTarget => AutoSource.NotObserved,
    };

    /// <summary>
    /// Whether <c>AUTO</c> refuses a row's query because its <c>FROM</c> has no table (13600). A set operation's first query decides, whatever the others
    /// read (observed: For_json_refuses_what_it_can_t_write).
    /// </summary>
    private static bool ReadsNoTable(Row row) => row.Sources is { } sources ? HasNoTable(sources) : row.FirstReadsNoTable;

    /// <summary>Whether none of a query's sources is a table to <c>AUTO</c>, or may be one.</summary>
    private static bool HasNoTable(IEnumerable<BoundSource> sources) => sources.All(s => SourceKind(s) == AutoSource.NotTable);
}
