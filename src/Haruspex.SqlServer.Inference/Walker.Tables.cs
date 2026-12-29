using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using static Haruspex.SqlServer.Inference.Typer;

namespace Haruspex.SqlServer.Inference;

// What writes do to the body's own tables: SELECT … INTO, INSERT, UPDATE and MERGE of a temporary table or a table variable.
// Creating and altering a temporary table is Walker.TableDefinitions.cs. README.md in this folder ("The state", "DML") gives
// the rules and the observations they rest on (StatementFlowObservationTests and DmlObservationTests in the differential tests).
internal sealed partial class Walker
{
    /// <summary>
    /// <c>SELECT … INTO #t</c>: a new table whose columns are the select's, each holding what the select gives, with the
    /// facts and origins of a value that passes through unchanged. JSON is text once stored (observed), unless its SQL type
    /// is json, which is not tracked, so live JSON stored here is unknown.
    /// </summary>
    private FlowState SelectInto(SelectStatement select, FlowState state)
    {
        if (Binder.Temporary(select.Into) is not { } name)
        {
            Blocked(select);
            return state;
        }

        return MadeFrom(select, name, state, "SELECT … INTO");
    }

    /// <summary>
    /// A temporary table made from a query, by <c>SELECT … INTO</c> or <c>CREATE TABLE … AS SELECT</c>, which make the same columns
    /// from the same query: their types, nullability and IDENTITY (observed:
    /// A_temporary_table_made_from_a_query_has_the_columns_select_into_makes).
    /// </summary>
    /// <param name="select">The query, with its WITH.</param>
    /// <param name="name">The table it makes.</param>
    /// <param name="state">The state before it.</param>
    /// <param name="how">The statement, for a message.</param>
    private FlowState MadeFrom(SelectStatement select, LocalName name, FlowState state, string how)
    {
        var at = At(select);
        var table = typer.WithCtes<TempTable>(select.WithCtesAndXmlNamespaces, Reading(state), scope =>
        {
            var row = typer.Outermost(select.QueryExpression, scope);
            if (row.Unlisted is { } unlisted)
                return Unknown(name, unlisted);
            if (row.Columns.Any(c => string.IsNullOrEmpty(c.Name)))
                return Unknown(name, Unsupported(IrUnknownReason.UnnamedColumn, $"{how} {name} has a column without a name, which SQL Server refuses.", at));
            // By the server's collation, as a temporary table's columns are compared.
            if (NotDistinct($"{how} {name}", [.. row.Columns.Select(c => c.Name ?? "")], NameComparison.Server, 2705, at) is { } shared)
                return Unknown(name, shared);

            // Through a set operation SQL Server does not copy IDENTITY (observed: Select_into_from_a_union_does_not_copy_an_identity).
            var identity = select.QueryExpression is QuerySpecification query ? Identities(query, scope) : new bool?[row.Columns.Count];

            // IDENTITY(…) beside a column that inherits the property, or beside another IDENTITY(…), is refused (8108, 8109,
            // observed: The_identity_function_beside_another_identity_column_is_refused), so a column that may be one makes
            // what the statement does unknown.
            if (select.QueryExpression is QuerySpecification made && made.SelectElements.Any(e => e is SelectScalarExpression { Expression: IdentityFunctionCall })
                && identity.Count(i => i != false) > 1)
            {
                // Refused only where the other surely is one: a cast of an identity column may be one here, and the server takes it.
                return Unknown(name, Unsupported(identity.Count(i => i == true) > 1 ? IrUnknownReason.Refused : IrUnknownReason.UnsupportedStatement,
                    $"{how} {name} makes an identity column by IDENTITY() beside another column that may be one, which SQL Server refuses (8108).", at));
            }

            var columns = row.Columns.Select((c, i) => new TempColumn(
                c.Name!, // Never null: a column without a name was refused above.
                c.Expression is IdentityFunctionCall numbered ? typer.IdentityColumn(numbered) : Stored(c.Value, $"{name}.{c.Name}", c.At, c.Expression),
                null,
                identity[i])
            { Widths = c.Widths });
            return new KnownTable(name, [.. columns]) { Held = row.AsHeld() };
        }, why => Unknown(name, why), warned: select);
        return state.WithTemp(name, table);
    }

    private static UnknownTable Unknown(LocalName name, UnknownShape why) => new(why with { Detail = $"{name}: {why.Detail}" });

    /// <summary>
    /// Whether each column <c>SELECT … INTO</c> makes is an identity column, which matters to an insert without a column list,
    /// which skips it. The server copies the IDENTITY property of a column that its expression becomes when the query compiles,
    /// as <c>FOR JSON AUTO</c> nests it (<see cref="NeverBecomesAColumn"/>), so this is the same rule (observed:
    /// Select_into_copies_identity_through_a_form_that_becomes_the_column_and_an_insert_without_a_column_list_skips_it,
    /// Select_into_copies_no_identity_through_a_form_auto_keeps_as_an_expression):
    /// <list type="bullet">
    /// <item>a column read unchanged, through parentheses and unary pluses (<see cref="Binder.Reference"/>), is one when it reads an
    /// identity column of the one table in FROM and no other column may become the same one; none when what it reads isn't one;
    /// and may be one otherwise: a join, a derived table, a CTE, a view or a table variable (observed:
    /// Select_into_copies_identity_from_one_table_and_not_through_a_join,
    /// Select_into_copies_identity_listed_twice_to_neither_unless_the_second_stays_an_expression);</item>
    /// <item><c>IDENTITY(…)</c> makes one, in any FROM;</item>
    /// <item>an expression of a form that never becomes a column is none;</item>
    /// <item>any other is none when no column it reads may be one, and may be one otherwise (null), since it may become any of them.</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// A conversion to the column's own type becomes the column, for <c>AUTO</c> and here alike, only when the column may be null.
    /// So a NOT NULL identity column of one table is copied through none, and one an outer join may make null is copied through
    /// it (observed: Select_into_copies_identity_through_a_conversion_of_an_identity_column_that_may_be_null;
    /// <c>AutoPlacement.BecomesTheColumnButCopiesNoIdentity</c>). Neither rule keeps a conversion of a column, so here it may be
    /// one, which claims less where the column is never null.
    /// </remarks>
    /// <param name="query">The SELECT … INTO's query.</param>
    /// <param name="at">The statement's scope, its WITH's CTEs included.</param>
    private bool?[] Identities(QuerySpecification query, ReadScope at)
    {
        var scope = ((BoundSpecification)binder.Bind(query, null, at.Names)).Scope;
        var single = query.FromClause?.TableReferences is [NamedTableReference];

        // Each column the query gives: what it reads when it is a column read unchanged, a star's columns among them (observed:
        // Select_star_into_copies_an_identity_from_one_table), or else its expression, with the columns it may become.
        var columns = new List<(Resolution? Bare, ScalarExpression? Expression, List<Resolution> Becomes)>();
        foreach (var element in query.SelectElements)
        {
            switch (element)
            {
                case SelectScalarExpression scalar when Binder.Reference(scalar.Expression) is { } reference:
                    columns.Add((binder.Resolve(reference, scope), null, []));
                    break;
                case SelectScalarExpression scalar:
                    var becomes = scalar.Expression is IdentityFunctionCall || NeverBecomesAColumn(scalar.Expression, c => Typer.Stored(binder.Resolve(c, scope)))
                        ? []
                        : Read(scalar.Expression).Select(c => binder.Resolve(c, scope)).ToList();
                    columns.Add((null, scalar.Expression, becomes));
                    break;
                case SelectStarExpression star when binder.Star(star, scope) is ExpandedStar { Columns: var expanded }:
                    columns.AddRange(expanded.Select(c => ((Resolution?)c.Column, (ScalarExpression?)null, new List<Resolution>())));
                    break;
            }
        }

        return [.. columns.Select((listed, i) =>
        {
            if (listed.Expression is IdentityFunctionCall)
                return true;
            if (listed.Expression is not null)
                return listed.Becomes.All(c => Identity(c) == false) ? false : null;
            if (listed.Bare is not { } binding)
                return null;
            var identity = Identity(binding);

            // Listed twice, or with another column that may become it, the property is copied to neither.
            var alone = !columns.Where((_, j) => j != i).Any(other => Same(other.Bare, binding) || other.Becomes.Any(c => Same(c, binding)));
            return identity == false ? false : single && alone ? identity : null;
        })];

        bool? Identity(Resolution column) => column switch
        {
            TableColumn table => table.Column.IsIdentity,
            RelationColumn { Relation: TemporaryTable temporary, Ordinal: var ordinal }
                when at.State.Temp(temporary.Local) is KnownTable known => known.Columns[ordinal].Identity,
            _ => null,
        };

        static bool Same(Resolution? a, Resolution b) => (a, b) switch
        {
            (TableColumn x, TableColumn y) => ReferenceEquals(x.Column, y.Column),
            (RelationColumn x, RelationColumn y) => ReferenceEquals(x.Relation, y.Relation) && x.Ordinal == y.Ordinal,
            _ => ReferenceEquals(a, b),
        };
    }

    /// <summary>
    /// The column references of an expression outside its scalar subqueries: the columns it may become when it compiles, since a
    /// scalar subquery never becomes one (<see cref="NeverBecomesAColumn"/>).
    /// </summary>
    private static List<ColumnReferenceExpression> Read(ScalarExpression expression)
    {
        var finder = new ColumnsRead();
        expression.Accept(finder);
        return finder.Found;
    }

    private sealed class ColumnsRead : TSqlFragmentVisitor
    {
        public List<ColumnReferenceExpression> Found { get; } = [];

        public override void Visit(ColumnReferenceExpression node) => Found.Add(node);

        public override void ExplicitVisit(ScalarSubquery node)
        {
        }
    }

    /// <param name="expression">
    /// The expression stored, when <c>SELECT … INTO</c> makes the column from it: a FOR JSON subquery or a constructor not
    /// of the type <c>json</c> makes an <c>nvarchar(max)</c> column, holding the JSON as text (observed:
    /// Select_into_makes_nvarchar_max_of_built_json_and_json_of_returning_json).
    /// </param>
    /// <remarks>
    /// A <c>char(n)</c> or <c>binary(n)</c> value stored here is at most its length: the column the statement makes may be
    /// nullable whatever the value (the server decides), and a nullable column of either type, of a temporary table made while
    /// the caller's session has ANSI_PADDING off, may keep its values with their padding cut
    /// (<see cref="ScalarType.IsPaddingCutWithoutAnsiPadding"/>). For the same reason a value set of
    /// strings stored in a <c>char</c> or <c>varchar</c> holds each item with and without its trailing spaces
    /// (<see cref="WithAndWithoutTrailingSpaces"/>).
    /// </remarks>
    private static Value Stored(Value value, string column, SourceLocation at, ScalarExpression? expression = null) => value.IsLiveJson
        ? expression is not null && BuiltAsText(value, expression) && value.Why is null
            ? new Value(new JsonTextShape(value.Shape), value.NullableBecause)
            : Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"JSON stored in {column} is text unless its SQL type is json, which is not tracked yet.", at))
        : SpacesCut(Unfixed(value));

    /// <summary>A <c>char(n)</c> or <c>binary(n)</c> value, whose padding a temporary table's column may cut: at most its length.</summary>
    private static Value Unfixed(Value value) =>
        value.Shape is ScalarShape { BuiltIn.IsPaddingCutWithoutAnsiPadding: true, Type.Facets: { Length: { IsFixed: true } length } facets } padded
            ? value with { Shape = padded.WithFacets(facets with { Length = length with { IsFixed = false } }) }
            : value;

    /// <summary>A set of strings stored in a <c>char</c> or <c>varchar</c>, each item with and without its trailing spaces.</summary>
    private static Value SpacesCut(Value value) =>
        value.Shape is ScalarShape { BuiltIn: { IsString: true, IsNational: false }, Type.Facets: { Values.Match: IrExactMatch or IrPaddedMatch } spaced } scalar
            ? value with { Shape = scalar.WithFacets(spaced with { Values = WithAndWithoutTrailingSpaces(spaced.Values) }) }
            : value;

    // ---- writes to temporary tables -------------------------------------------------------------------------------

    /// <summary>
    /// What an INSERT does to the temporary table it writes directly: a declared column is unchanged by it, and a column
    /// SELECT … INTO made takes each value converted to its type, and null when the insert leaves it out. A table variable
    /// is its declaration, and any other target holds no state here: what is written there is read only for the warning of JSON that may be
    /// several objects (<see cref="SeveralObjects"/>).
    /// </summary>
    private FlowState Insert(InsertStatement insert, DmlTarget target, FlowState state)
    {
        var spec = insert.InsertSpecification;
        if (target.Direct is { IsVariable: true } variable)
            return TableVariableInsert(insert, variable, state);
        var at = At(insert);
        if (target.Direct is not { IsTemporary: true } name || state.Temp(name) is not KnownTable table)
        {
            if (SeveralObjects.IsIn(spec.InsertSource))
                _ = typer.WithCtes(insert.WithCtesAndXmlNamespaces, Reading(state), scope => InsertedRows(spec.InsertSource, spec.Columns.Count, at, scope), _ => default, warned: insert);
            return state;
        }

        if (InsertTargets(table, spec.Columns, spec.InsertSource) is not { } targets)
            return state.WithTemp(name, MayBeIdentity(table, name, at));
        if (targets.Any(i => i < 0))
            return state.WithTemp(name, Unknown(name, Unsupported(IrUnknownReason.UnresolvedColumn, "The insert names a column the table does not have.", at)));

        var (rows, count) = typer.WithCtes(insert.WithCtesAndXmlNamespaces, Reading(state), scope => InsertedRows(spec.InsertSource, targets.Count, at, scope), why => ([[.. targets.Select(_ => Value.Unknown(why))]], HeldRows.Many), warned: insert);
        if (rows is null)
            return state.WithTemp(name, Unknown(name, Unsupported(IrUnknownReason.UnsupportedStatement, "The insert's values do not match its columns one to one.", at)));

        return state.WithTemp(name, Written(table, targets, rows, at, state, InsertedExpressions(spec.InsertSource, rows)) with { Held = table.Held.Plus(count.Limited(spec.TopRowFilter)) });
    }

    /// <summary>
    /// The column of the table each value of an inserted row goes to, by position, -1 for a name it doesn't have. DEFAULT VALUES
    /// writes no column: each gets its default, or null, and a column SELECT … INTO made has no default. Without a column list
    /// the values go into every column but an identity or computed column (observed:
    /// An_insert_without_a_column_list_skips_an_identity_and_a_computed_column), so null when a column may be an identity
    /// column: which columns they go into is not known (<see cref="MayBeIdentity"/>).
    /// </summary>
    private static List<int>? InsertTargets(KnownTable table, IList<ColumnReferenceExpression> columns, InsertSource source) =>
        source is ValuesInsertSource { IsDefaultValues: true } ? []
            : columns.Count > 0 ? [.. Binder.Written(columns, [.. table.Columns.Select(c => c.Name)])]
            : table.Columns.Any(c => c.Identity is null) ? null
            : [.. Enumerable.Range(0, table.Columns.Count).Where(i => table.Columns[i].Identity != true && !table.Columns[i].IsComputed)];

    /// <summary>The table after an insert without a column list into it, when one of its columns may be an identity column.</summary>
    private static UnknownTable MayBeIdentity(KnownTable table, LocalName name, SourceLocation at) => Unknown(name, Unsupported(IrUnknownReason.UnsupportedStatement,
        $"{table.Columns.First(c => c.Identity is null).Name} may be an identity column SELECT … INTO copied, which the insert at {at} skips without a column list, so which columns its rows go into is not known.", at));

    /// <summary>
    /// The table after rows are inserted into it. A declared column stores each value converted to its type (<see cref="Typer.AsStored"/>),
    /// and what one the insert leaves out takes (<see cref="Omitted"/>); a column SELECT … INTO made joins with each value, and with
    /// null when the insert leaves it out, unless it is an identity column, which takes its next value.
    /// </summary>
    /// <remarks>It may hold any number of rows after it: an INSERT, which knows how many it adds, counts them itself (<see cref="KnownTable.Held"/>).</remarks>
    /// <param name="targets">The table's column each value of a row goes to, by position.</param>
    /// <param name="state">The state the insert reads in, for a default's value.</param>
    /// <param name="expressions">Each row's expressions, by the same positions, when the rows are written from the source.</param>
    /// <param name="received">Whether the rows are <c>INSERT … EXEC</c>'s, which converts as an insert does but never makes NULL of an overflow.</param>
    private KnownTable Written(KnownTable table, List<int> targets, IEnumerable<IReadOnlyList<Value>> rows, SourceLocation at, FlowState state, IReadOnlyList<IReadOnlyList<ScalarExpression?>>? expressions = null, bool received = false)
    {
        var all = rows.ToList();
        var columns = table.Columns.ToList();
        for (var i = 0; i < columns.Count; i++)
        {
            var column = columns[i];
            var where = $"{table.Name}.{column.Name}";
            var position = targets.IndexOf(i);
            if (column.Declaration is not null)
            {
                // What it holds as JSON is what is written. One the insert leaves out takes its default, which is not read as JSON.
                if (column.Json is { } slot)
                    column = column with { Json = JsonSlot.Join(slot, JsonRows(all, expressions, position, at, where)) };
                if (!column.IsComputed)
                {
                    var declared = column.Declaration.Column(column.Name);
                    var cuts = CutsPadding(column.Value, temporary: true);
                    var stored = position < 0
                        ? [Omitted(column.Value, declared, column.Identity == true, cuts, state, at, where)]
                        : all.Select((r, n) => typer.AsStored(r[position], expressions?[n][position], column.Value, cuts, received, at));
                    column = column with { Stored = stored.Aggregate(column.Stored, (held, value) => Value.JoinStored(held, value, at, where)) };
                }

                columns[i] = column;
                continue;
            }

            // An identity column the insert leaves out gets its next value, never null.
            if (position < 0 && column.Identity == true)
                continue;
            var written = position < 0
                ? [Value.Computed(column.Value.Shape, [new IrNullReason(IrNullRule.NullableColumn, where)])]
                : all.Select(r => Stored(r[position], where, at));
            columns[i] = column with { Value = written.Aggregate(column.Value, (all, value) => Value.JoinConverted(all, value, at, where, summaries.Assigned)) };
        }

        return table with { Columns = [.. columns], Held = HeldRows.Many };
    }

    /// <summary>
    /// What an insert stores in a declared column it leaves out (observed: An_omitted_column_stores_its_default_or_null): an
    /// identity column its next value, never null, of its type; a column with a <c>DEFAULT</c> the default, converted as a value
    /// written is (a literal its own value, an expression what it computes); a column of a table type that declares a default not
    /// read here, its declaration; any other NULL.
    /// </summary>
    /// <param name="declared">The column's declared value.</param>
    /// <param name="column">The column as declared, for its default; null when it is not found.</param>
    private Value Omitted(Value declared, Column? column, bool identity, bool cutsPadding, FlowState state, SourceLocation at, string where)
    {
        var typeOnly = declared.Shape is ScalarShape scalar ? scalar.WithFacets(ScalarFacets.TypeOnly(scalar.Type.Facets)) : null;
        if (identity && typeOnly is not null)
            return Value.Computed(typeOnly, []);
        if (column?.Default is { } expression)
            return typer.AsStored(typer.Expression(expression, Reading(state)), expression, declared, cutsPadding, received: false, at);
        if (column is null || column.HasDefault || typeOnly is null)
            return declared;
        return Value.StoredNull([new IrNullReason(IrNullRule.NullableColumn, where)], at);
    }

    /// <summary>
    /// Whether a declared column may lose a value's trailing spaces: a temporary table's <c>char</c> or <c>varchar</c> (not a
    /// national one), its <c>char</c> only when nullable, under the caller's <c>ANSI_PADDING</c> off when the body created it,
    /// which haruspex doesn't see (observed:
    /// A_temporary_tables_varchar_and_nullable_char_lose_trailing_spaces_under_the_callers_ansi_padding_off). A table variable pads
    /// whatever the setting.
    /// </summary>
    private static bool CutsPadding(Value declared, bool temporary) =>
        temporary && declared.Shape is ScalarShape { BuiltIn: { IsString: true, IsNational: false } type } && (type.IsVarying || declared.NullableBecause.Count > 0);

    /// <summary>
    /// What rows written put in a traced column as JSON (<see cref="JsonSlot"/>): the join of each row's value at
    /// <paramref name="position"/>, or, when the write leaves the column out (a negative position), its default, which is not read.
    /// </summary>
    private JsonSlot JsonRows(IReadOnlyList<IReadOnlyList<Value>> rows, IReadOnlyList<IReadOnlyList<ScalarExpression?>>? expressions, int position, SourceLocation at, string where)
    {
        if (position < 0)
            return JsonSlot.Text(Unsupported(IrUnknownReason.JsonShapeUnknown, $"{where} is left out by the write {Text(at)}, so it takes its default, which is not read.", at));
        return rows.Select((r, n) => JsonWritten(r[position], expressions?[n][position], at, where)).Aggregate(JsonSlot.Empty, JsonSlot.Join);
    }

    /// <summary>
    /// The expressions each row of an insert writes, by position, where the source has them as written: a VALUES list's, or a
    /// query's select list (a set operation's are not read). Null otherwise; a value is then read as JSON by its shape alone. So is a
    /// row's value that may be cut before it is stored (<see cref="CutsBesideNational"/>), as what is stored isn't what is written.
    /// </summary>
    private static IReadOnlyList<IReadOnlyList<ScalarExpression?>>? InsertedExpressions(InsertSource source, List<IReadOnlyList<Value>> rows) => source switch
    {
        ValuesInsertSource { IsDefaultValues: false } values when values.RowValues.Count == rows.Count =>
            [.. values.RowValues.Select((r, n) => (IReadOnlyList<ScalarExpression?>)[.. r.ColumnValues.Select((v, i) => CutsBesideNational(rows, n, i) ? null : v)])],
        SelectInsertSource { Select: QuerySpecification query } when rows.Count == 1 && query.SelectElements.All(e => e is SelectScalarExpression) =>
            [[.. query.SelectElements.Cast<SelectScalarExpression>().Select(e => (ScalarExpression?)e.Expression)]],
        _ => null,
    };

    /// <summary>The values each row of an insert writes, by the insert's column positions; null when a row has the wrong number.</summary>
    /// <param name="source">The insert's source.</param>
    /// <param name="count">How many columns it writes.</param>
    /// <param name="at">Where the insert is.</param>
    /// <param name="scope">The statement's scope, its WITH's CTEs included.</param>
    private (List<IReadOnlyList<Value>>? Values, HeldRows Count) InsertedRows(InsertSource source, int count, SourceLocation at, ReadScope scope)
    {
        switch (source)
        {
            case ValuesInsertSource { IsDefaultValues: true }:
                return ([], HeldRows.AtMostOne);
            case ValuesInsertSource values:
                var rows = values.RowValues.Select(r => (IReadOnlyList<Value>)[.. r.ColumnValues.Select(v => typer.Expression(v, scope))]).ToList();
                return (rows.All(r => r.Count == count) ? CutBesideNational(rows) : null, rows.Count == 1 ? HeldRows.AtMostOne : HeldRows.Many);
            case SelectInsertSource { Select: { } query }:
                var row = typer.Outermost(query, scope);
                if (row.Unlisted is { } unlisted)
                    return ([[.. Enumerable.Range(0, count).Select(_ => Value.Unknown(unlisted))]], HeldRows.Many);
                return (row.Columns.Count == count ? [[.. row.Columns.Select(c => c.Value)]] : null, row.AsHeld());
            default:
                return ([[.. Enumerable.Range(0, count).Select(_ => Value.Unknown(Unsupported(IrUnknownReason.UnsupportedQuery, "This insert's source is not modelled yet.", at)))]], HeldRows.Many);
        }
    }

    /// <summary>
    /// What an UPDATE does: to the temporary table it writes directly, a column SELECT … INTO made joins with each value
    /// written to it, and a declared one is unchanged. A variable set by it, whatever its target, may not be (no rows), so
    /// it joins with its value before.
    /// </summary>
    private FlowState Update(UpdateStatement update, DmlTarget written, FlowState state)
    {
        var spec = update.UpdateSpecification;
        var target = written.Direct;

        return typer.WithCtes(update.WithCtesAndXmlNamespaces, Reading(state), statement =>
            Set(spec.SetClauses, written, typer.Attach(statement.In(binder.BindUpdate(spec, statement.Names).Scope)), state, At(update), Binder.WrittenSource(spec.Target, null, alone: spec.FromClause is null), DmlTarget.KnownAs(spec, model.Names)),
            why => Unread(spec.SetClauses, target, why, state, At(update)),
            warned: update);
    }

    /// <summary>
    /// What an UPDATE's SET clauses do, an UPDATE's or a MERGE's: each variable they set may be set; each value written to a
    /// column SELECT … INTO made of the temporary table written directly joins with it, and a declared column is unchanged
    /// but for the JSON it holds; a table variable's traced column joins with the JSON written.
    /// </summary>
    /// <param name="clauses">The SET clauses.</param>
    /// <param name="written">The write's target.</param>
    /// <param name="scope">The scope their values are read in.</param>
    /// <param name="state">The state before them.</param>
    /// <param name="at">Where the statement is.</param>
    /// <param name="source">The name the scope knows the target by, for a compound assignment's column (<see cref="Binder.WrittenSource"/>).</param>
    /// <param name="known">The name the target is known by, which tells a column's property from a column (<see cref="SetColumns"/>).</param>
    private FlowState Set(IEnumerable<SetClause> clauses, DmlTarget written, ReadScope scope, FlowState state, SourceLocation at, IList<Identifier>? source, string? known)
    {
        var target = written.Direct;
        var table = target is { IsTemporary: true } temporary ? state.Temp(temporary) as KnownTable : null;
        var columns = table?.Columns.ToList();
        foreach (var clause in clauses)
        {
            if (clause is FunctionCallSetClause mutation && Binder.MutatedColumn(mutation) is { } mutated)
            {
                if (target is { IsVariable: true } changed && new ColumnSlot(changed, mutated) is var slotKey)
                {
                    if (state.Json.TryGetValue(slotKey, out var held))
                        state = state.WithJson(slotKey, JsonSlot.Join(held, Rewritten(mutation, slotKey.ToString())));
                    if (state.Stored.TryGetValue(slotKey, out var stored))
                        state = state.WithStored(slotKey, Rewritten(stored, slotKey.ToString(), At(mutation)));
                }

                if (table is null || columns is null)
                    continue;
                var m = table.IndexOf(mutated);
                if (m < 0)
                    return state.WithTemp(table.Name, Unknown(table.Name, Unsupported(IrUnknownReason.UnresolvedColumn, $"The update changes {mutated}, which {table.Name} does not have.", At(mutation))));
                var where = $"{table.Name}.{columns[m].Name}";
                columns[m] = columns[m].Declaration is null
                    ? columns[m] with { Value = Rewritten(columns[m].Value, where, At(mutation)) }
                    : columns[m] with
                    {
                        Json = columns[m].Json is { } slot ? JsonSlot.Join(slot, Rewritten(mutation, where)) : null,
                        Stored = columns[m].Stored is { } rows ? Rewritten(rows, where, At(mutation)) : null,
                    };
                continue;
            }

            if (clause is not AssignmentSetClause set)
                return table is null ? state : state.WithTemp(table.Name, Unknown(table.Name, Unsupported(IrUnknownReason.UnsupportedStatement, $"The update {Text(clause)} is not modelled yet.", At(clause))));

            var (value, assigned) = typer.AssignedValue(set.AssignmentKind, set.Variable, set.Column, set.NewValue, scope, set, source);

            // What is written is read from the expression assigned: for c op= e the operation c op (e), so that e alone, a literal
            // say, is never read as the whole value. Beside a column, the variable takes the value the column stores (Received).
            if (set.Variable is { } variable)
            {
                state = set.Column is null
                    ? Assign(state, Resolved(variable).Name, value, definitely: false, At(set), assigned)
                    : Assign(state, Resolved(variable).Name, Received(set, value, assigned, written, state, At(set)), definitely: false, At(set));
            }

            // A property of a column changes no more of it than its value: its type stands, and a NULL's can't be set (5302).
            if (set.Column is { } property && SetColumns.OfProperty(property, known, [.. target is { IsVariable: true } declaring ? names.TableVariable(declaring)?.Declaration?.Columns.Select(c => c.Name) ?? [] : columns?.Select(c => c.Name) ?? []], model.Names) is not null)
                continue;

            if (set.Column is not null && Binder.IsNamed(set.Column) && target is { IsVariable: true } tableVariable && new ColumnSlot(tableVariable, Binder.WrittenColumn(set.Column)) is var key)
            {
                if (state.Json.TryGetValue(key, out var traced))
                    state = state.WithJson(key, JsonSlot.Join(traced, JsonWritten(value, assigned, At(set), key.ToString())));

                // A column that holds a row joins what the update stores in it; one of a table variable with no row changes none.
                if (state.Stored.TryGetValue(key, out var stored) && TableVariableColumn(tableVariable, key.Column) is { } declared)
                    state = state.WithStored(key, Value.JoinStored(stored, typer.AsStored(value, assigned, declared, cutsPadding: false, received: false, at), at, key.ToString()));
                else if (TableVariableColumn(tableVariable, key.Column) is null)
                    state = TableVariableWritten(state, tableVariable, null, null, null, at, $"by an update of {Text(set.Column)}, which may name it another way");
            }

            if (set.Column is null || table is null || columns is null)
                continue;

            var i = Binder.Written([set.Column], [.. table.Columns.Select(c => c.Name)])[0];
            if (i < 0)
                return state.WithTemp(table.Name, Unknown(table.Name, Unsupported(IrUnknownReason.UnresolvedColumn, $"The update sets {Text(set.Column)}, which {table.Name} does not have.", At(set))));
            var named = $"{table.Name}.{columns[i].Name}";
            if (columns[i].Declaration is null)
            {
                columns[i] = columns[i] with { Value = Value.JoinConverted(columns[i].Value, Stored(value, named, at), at, named, summaries.Assigned) };
                continue;
            }

            // A declared column joins what the update stores in each row it changes, if it holds any: in a table with no row it
            // changes none.
            if (columns[i].Json is { } json)
                columns[i] = columns[i] with { Json = JsonSlot.Join(json, JsonWritten(value, assigned, At(set), named)) };
            if (columns[i] is { Stored: { } before, IsComputed: false } column)
                columns[i] = column with { Stored = Value.JoinStored(before, typer.AsStored(value, assigned, column.Value, CutsPadding(column.Value, temporary: true), received: false, at), at, named) };
        }

        return table is null || columns is null ? state : state.WithTemp(table.Name, table with { Columns = [.. columns] });
    }

    /// <summary>
    /// A column after <c>SET c.WRITE(…)</c> changes part of each value in place (observed:
    /// Write_changes_part_of_a_value_in_place_keeping_its_type_and_fails_on_null): of its type still, which must be a max type
    /// (258), and null exactly where it was, since a NULL is an error (5302); but its content is any string of the type, so
    /// only the type's facets hold, and text that held JSON built here is a string that may not.
    /// </summary>
    private static Value Rewritten(Value column, string where, SourceLocation at) => OfTypeAlone(column.Shape, at) is { } shape
        ? column with { Shape = shape }
        : Value.Unknown(Unsupported(IrUnknownReason.UnsupportedStatement, $"{where} is changed in place by .WRITE, which is not modelled for what it holds.", at));

    /// <summary>What a place that held JSON built here holds after <c>SET c.WRITE(…)</c>: text that may not be JSON.</summary>
    private JsonSlot Rewritten(FunctionCallSetClause mutation, string where) =>
        JsonSlot.Text(Unsupported(IrUnknownReason.JsonShapeUnknown, $"{where} is changed in place by {Text(mutation)}, which is not JSON built here.", At(mutation)));

    /// <summary>
    /// What a MERGE does: each action writes as the statement it holds does, an INSERT its row (<see cref="Inserted"/>), an
    /// UPDATE its SET clauses (<see cref="Set"/>), a DELETE nothing a column may hold. Each action writes rows of its own, and
    /// a write only joins into what a column may hold, so the order they are read in doesn't matter. So into a temporary table
    /// or a table variable, as into a permanent one, and a variable an UPDATE sets may be set whatever the target (observed:
    /// Merge_into_a_temporary_table_writes_each_actions_rows_and_may_set_a_variable).
    /// </summary>
    private FlowState Merge(MergeStatement merge, DmlTarget written, FlowState state)
    {
        var spec = merge.MergeSpecification;
        var at = At(merge);
        return typer.WithCtes(merge.WithCtesAndXmlNamespaces, Reading(state), statement =>
        {
            var scope = typer.Attach(statement.In(binder.BindMerge(spec, statement.Names).Scope));
            var after = state;
            foreach (var clause in spec.ActionClauses)
            {
                after = clause.Action switch
                {
                    UpdateMergeAction update => Set(update.SetClauses, written, scope, after, at, Binder.WrittenSource(spec.Target, spec.TableAlias, alone: false), DmlTarget.KnownAs(spec, model.Names)),
                    InsertMergeAction insert => Inserted(insert, written, scope, after, at),
                    _ => after,
                };
            }

            return after;
        }, why => Unread([.. spec.ActionClauses.Select(c => c.Action).OfType<UpdateMergeAction>().SelectMany(u => u.SetClauses)], written.Direct, why, state, at), warned: merge);
    }

    /// <summary>
    /// A MERGE's INSERT action: its row written to a temporary table, as an INSERT's (<see cref="Written"/>), or to a table
    /// variable's traced columns.
    /// </summary>
    private FlowState Inserted(InsertMergeAction insert, DmlTarget written, ReadScope scope, FlowState state, SourceLocation at)
    {
        if (written.Direct is { IsVariable: true } variable)
        {
            var into = insert.Source is { IsDefaultValues: true } ? [] : TableVariableTargets(variable, insert.Columns);
            var values = into is null ? null : InsertedRows(insert.Source, into.Count, at, scope).Values;
            return TableVariableWritten(state, variable, into, values, values is null ? null : InsertedExpressions(insert.Source, values), at);
        }

        if (written.Direct is not { IsTemporary: true } name || state.Temp(name) is not KnownTable table)
        {
            if (SeveralObjects.IsIn(insert.Source))
                _ = InsertedRows(insert.Source, insert.Columns.Count, at, scope);
            return state;
        }
        if (InsertTargets(table, insert.Columns, insert.Source) is not { } targets)
            return state.WithTemp(name, MayBeIdentity(table, name, at));
        if (targets.Any(i => i < 0))
            return state.WithTemp(name, Unknown(name, Unsupported(IrUnknownReason.UnresolvedColumn, "The merge's insert names a column the table does not have.", at)));
        var rows = InsertedRows(insert.Source, targets.Count, at, scope).Values;
        return rows is null
            ? state.WithTemp(name, Unknown(name, Unsupported(IrUnknownReason.UnsupportedStatement, "The merge's insert values do not match its columns one to one.", at)))
            : state.WithTemp(name, Written(table, targets, rows, at, state, InsertedExpressions(insert.Source, rows)));
    }

    /// <summary>
    /// An UPDATE or a MERGE whose values can't be read (a WITH that isn't modelled): the temporary table it writes is unknown, a
    /// table variable's traced columns are, and each variable its SET clauses set may be set to a value not known (observed:
    /// An_update_under_with_xmlnamespaces_sets_its_variables).
    /// </summary>
    /// <param name="clauses">Its SET clauses: an UPDATE's, or those of a MERGE's UPDATE actions.</param>
    private FlowState Unread(IEnumerable<SetClause> clauses, LocalName? target, UnknownShape why, FlowState state, SourceLocation at)
    {
        if (target is { IsTemporary: true } temporary)
            state = state.WithTemp(temporary, Unknown(temporary, why));
        else if (target is { IsVariable: true } variable)
            state = TableVariableWritten(state, variable, null, null, null, at);
        foreach (var assignment in clauses.OfType<AssignmentSetClause>().Where(a => a.Variable is not null))
            state = Assign(state, Resolved(assignment.Variable).Name, Value.Unknown(why), definitely: false, At(assignment));
        return state;
    }
}
