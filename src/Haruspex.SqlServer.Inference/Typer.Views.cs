using Haruspex.Collections;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// VALUES lists and views. APPLY itself is binding's (Binder.cs) and refinement's (Typer.Refinement.cs, Cardinality.cs);
// README.md in this folder ("APPLY", "Views") gives the rules and the observations they rest on (ApplyViewObservationTests
// in the differential tests). A view's SELECT * is Typer.Star.cs's, as every query's is.
internal sealed partial class Typer
{
    // ---- what the relations a query reads hold ------------------------------------------------------------------------

    /// <summary>
    /// A query's scope with what each of its sources' relations holds attached, in the order the sources are written, so that
    /// an APPLY's right side reads its left input's as they are attached. Binding said which relation each source reads; this
    /// reads it.
    /// </summary>
    internal ReadScope Attach(ReadScope scope)
    {
        foreach (var source in scope.Bound.Sources)
        {
            if (source.Target is RelationTarget { Relation: var relation })
            {
                var holds = MaskedWhereUnknown(relation, Holding(relation, cardinality.HintOn(source, scope), new RowsRead(source.Uncommitted, cardinality.IsScanned(source, scope), source.History, source.HasVersions), scope));
                summaries.HoldsNullColumns |= holds.NullLiterals?.Contains(true) == true;
                scope = scope.Attached(source, holds);
            }
        }

        return scope;
    }

    /// <summary>
    /// The scope of a statement's query, a specification read as the statement's own (not as a subquery), with what its
    /// relations hold attached.
    /// </summary>
    internal ReadScope Enter(QuerySpecification query, ReadScope at)
    {
        var scope = ((BoundSpecification)binder.Bind(query, null, at.Names)).Scope;
        if (!masksOnly)
            summaries.NotFound.Specification(query, scope, binder);
        return Attach(at.In(scope));
    }

    /// <summary>What a relation holds where it is read in <paramref name="scope"/>.</summary>
    /// <param name="relation">The relation.</param>
    /// <param name="hint">The hint a CTE's name is read with, which reaches every table under it.</param>
    /// <param name="hinted">How its hints and its <c>FOR SYSTEM_TIME</c> have it read, which reaches every table under a view or an inline function.</param>
    /// <param name="scope">The scope it is read in.</param>
    internal LocalRelationValues Holding(RelationSymbol relation, NameHint hint, RowsRead hinted, ReadScope scope) => relation switch
    {
        CommonTable or PseudoTable => scope.Named.TryGetValue(relation, out var named)
            ? named.Under(hint).Values
            : throw new InvalidOperationException($"{relation.Name} is bound, but nothing it holds was attached."),
        DerivedTable derived => Derived(derived, scope),
        ValuesTable values => ValuesList(values, scope.In(values.Rows)),
        ViewRelation { View: var masking } when masksOnly => LocalRelationValues.Unknown(MaskOnly(masking.Span.Start)),
        TableFunctionCall masking when masksOnly => ByNameAlone(masking, scope.In(masking.Arguments)),
        ViewRelation { View: var view } => summaries.View(view, ReadAs(scope).With(hinted), source),
        TableFunctionCall { Callee: KnownCallee { Function: InlineFunction } } call => TableFunction(call, scope.In(call.Arguments), hinted),
        TableFunctionCall call => MaskedByArguments(call.Syntax.Parameters, scope.In(call.Arguments), TableFunction(call, scope.In(call.Arguments), hinted), call.Syntax),
        OpenJsonCall openJson => MaskedByArguments([openJson.Syntax.Variable, openJson.Syntax.RowPattern], scope.In(openJson.Arguments), OpenJsonRelation(openJson, scope.In(openJson.Arguments)) with { GivesNoRow = RowsetCalls.HasNoPath(openJson.Syntax.RowPattern) }, openJson.Syntax),
        OpenXmlCall openXml => OpenXmlRelation(openXml),
        SeriesCall series => MaskedByArguments(series.Syntax.Parameters, scope.In(series.Arguments), GenerateSeries(series, scope.In(series.Arguments)), series.Syntax),
        FullTextCall fullText => FullText(fullText),
        ChunksCall chunks => MaskedByArguments(chunks.Read, scope.In(chunks.Arguments), Chunks(chunks, scope.In(chunks.Arguments)), chunks.Syntax),
        XmlNodesCall nodes => MaskedByArguments([nodes.Target], scope.In(nodes.Arguments), XmlNodes(nodes, scope.In(nodes.Arguments)), nodes.Syntax),
        SplitCall split => MaskedByArguments(split.Syntax.Parameters, scope.In(split.Arguments), StringSplit(split, scope.In(split.Arguments)), split.Syntax),
        RegexpTableCall regexp => MaskedByArguments(regexp.Syntax.Parameters, scope.In(regexp.Arguments), RegexpTable(regexp, scope.In(regexp.Arguments)), regexp.Syntax),
        SystemRowsetCall system => MaskedByArguments(system.Syntax.Parameters, scope.In(system.Arguments), SystemRowset(system, scope.In(system.Arguments)), system.Syntax),
        TemporaryTable temporary => Temporary(temporary.Local, scope.State),
        TableVariable variable => AsWritten(variable.Local, TableVariableValues(variable.Declaration), scope.State, variable.Declaration),
        PivotTable pivot => Pivot(pivot, scope),
        UnpivotTable unpivot => Unpivot(unpivot, scope),
    };

    /// <summary>What a temporary table holds in <paramref name="state"/>, or why it is not known there.</summary>
    private static LocalRelationValues Temporary(LocalName name, FlowState state)
    {
        // A global temporary table (##t) is shared with every session, which may change it at any time.
        if (name.Text.StartsWith("##", StringComparison.Ordinal))
            return LocalRelationValues.Unknown(new UnknownShape(IrUnknownReason.UnsupportedSource, $"{name} is a global temporary table, which any session may change.", Nowhere));

        return state.Temp(name) switch
        {
            KnownTable known => new LocalRelationValues([.. known.Columns.Select(c => c.Name)], [.. known.Columns.Select(c => c.Read)], null) { Widths = [.. known.Columns.Select(c => c.Widths)], Keys = [.. TemporaryKeys(known)], Rows = known.Held.AsRead(), CommittedRows = known.Held.AsCommitted(), KeylessRows = known.Held.AsRead(), KeylessRowsForEachRow = known.Held.AsRead() },
            UnknownTable unknown => LocalRelationValues.Unknown(unknown.Why),
            AbsentTable absent => LocalRelationValues.Unknown(new UnknownShape(IrUnknownReason.UnresolvedTable, $"{name} was dropped at {absent.At}, so it is not there to read.", absent.At)),

            // Not in the state at all: the procedure has not created it on this path.
            null => LocalRelationValues.Unknown(new UnknownShape(
                IrUnknownReason.CallerTempTable,
                $"{name} is not created by the procedure before this, so it is the caller's, whose shape depends on who calls.",
                Nowhere)),
        };
    }

    /// <summary>
    /// A temporary table's keys that hold where it is read, each typed for comparing it with a value in its column's type. A key
    /// over a column whose type isn't known (one of an alias type, which tempdb lacks) is left out. A string column takes tempdb's
    /// collation, which the project doesn't give, but that doesn't matter here: a comparison with a variable, a literal or a
    /// column of the same collation is made under the key column's own, and one with a column of another is refused (468), so
    /// <see cref="Cardinality"/>'s rule holds as for a table (observed: A_temporary_table_s_string_key_compares_under_its_own_collation).
    /// </summary>
    private static IEnumerable<RelationKey> TemporaryKeys(KnownTable table)
    {
        foreach (var key in table.Keys.Where(k => k.DisabledAt is null))
        {
            var ordinals = key.Columns.Select(table.IndexOf).ToList();
            var types = ordinals.Select(o => o < 0 ? null : (table.Columns[o].Value.Shape as ScalarShape)?.BuiltIn?.Type).ToList();
            if (ordinals.All(o => o >= 0) && types.All(t => t is not null))
                yield return new RelationKey([.. ordinals], [.. types.OfType<BuiltInType>()]);
        }
    }

    /// <summary>
    /// A table variable's columns as they stand in <paramref name="state"/>: each its declaration met with what the body stored in it
    /// (<see cref="Value.Held"/>; a computed column is computed when it is read), holding the JSON written to it.
    /// </summary>
    private static LocalRelationValues AsWritten(LocalName name, LocalRelationValues declared, FlowState state, DeclaredTable table) =>
        declared is not { Names: { } columns, Values: { } values } ? declared : declared with
        {
            Rows = state.HeldBy(name).AsRead(),
            CommittedRows = state.HeldBy(name).AsCommitted(),
            KeylessRows = state.HeldBy(name).AsRead(),
            KeylessRowsForEachRow = state.HeldBy(name).AsRead(),
            Values = [.. columns.Select((c, i) =>
            {
                var key = new ColumnSlot(name, c);

                // What is stored is text, which SQL Server never takes for JSON (TempColumn.Read).
                var held = table.Column(c) is { IsComputed: false }
                    ? Value.Held(values[i], state.Stored.GetValueOrDefault(key)).Marked(neverRaw: true, surelyJson: false)
                    : values[i];
                return state.Json.TryGetValue(key, out var slot) ? slot.Read(held) : held;
            })],
        };

    /// <summary>A placeholder location for an unknown that has none of its own; each read reports its own location instead.</summary>
    private static readonly Diagnostics.SourceLocation Nowhere = new("", 0, 0);

    /// <summary>
    /// Whether a source on an OUTER APPLY's right side is never null-extended: when it is the whole right side and always
    /// has a row (observed: An_ungrouped_aggregate_applied_gives_one_row_for_every_outer_row,
    /// A_for_json_subquery_applied_without_from_is_one_row_whose_json_is_null_when_there_are_no_rows,
    /// A_values_list_gives_one_row_for_each_of_its_rows_for_every_outer_row). A relation joined inside the right side is
    /// not enough: the join may still leave the side without a row.
    /// </summary>
    private static bool AlwaysApplied(BoundSource source, ReadScope scope) =>
        source.Optional?.Kind == OptionalSideKind.WholeApplied && scope.Of(source).AtLeastOne;

    // ---- VALUES ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A VALUES list, <c>(VALUES (a, b), (c, d)) AS v (x, y)</c>: as many rows as it lists, each time it is read (for an APPLY's
    /// right side, for each outer row), so always at least one. A column holds its rows' values, null when any may be. Its
    /// type is the one of highest precedence among its rows', to which every value is converted (observed:
    /// A_values_column_takes_the_type_of_highest_precedence_among_its_rows): rows whose values all have the same shape keep
    /// it, whose claims then hold of each value; a column of string literals is the longest (<see cref="Literals"/>); rows of
    /// different types are typed as a set operation's column is (<see cref="SetColumn"/>). JSON passes through as JSON
    /// (observed: Json_passes_through_a_values_list_as_json).
    /// </summary>
    /// <param name="symbol">The list, bound.</param>
    /// <param name="scope">The scope its rows are read in: no FROM of their own, an enclosing query's or an APPLY's left input's beyond.</param>
    private LocalRelationValues ValuesList(ValuesTable symbol, ReadScope scope)
    {
        var table = symbol.Syntax;
        var at = At(table);
        var name = symbol.Name.Length > 0 ? symbol.Name : "(VALUES)";
        LocalRelationValues Refuses(string detail) => LocalRelationValues.Unknown(Unsupported(IrUnknownReason.Refused, $"{name}: {detail}", at));

        // SQL Server requires a name for every column (8155) and the same number of values in every row (10709).
        if (table.Columns.Count == 0 || table.RowValues.Any(r => r.ColumnValues.Count != table.Columns.Count))
            return Refuses("a VALUES list needs a name for each column and as many values in each row.");
        var names = table.Columns.Select(c => c.Value).ToList();
        if (NotDistinct(name, names, 8156, at) is { } shared)
            return LocalRelationValues.Unknown(shared);

        // Its rows are read with no FROM of their own: an enclosing query's columns, or an APPLY's left input's.
        // Each is a select list's column, so it carries what the server may compute again (Projected).
        var rows = table.RowValues.Select(r => r.ColumnValues.Select(v => Projected(Selected(v, scope), v, scope, readsNothing: true))
            .Select(v => table.RowValues.Count > 1 ? Listed(v) : v).ToList()).ToList();
        var values = new List<Value>();
        for (var i = 0; i < names.Count; i++)
        {
            var column = rows.Select(r => r[i]).ToList();
            var given = column.Where((_, r) => !IsNullLiteral(table.RowValues[r].ColumnValues[i])).ToList();
            if (Literals([.. table.RowValues.Select(r => r.ColumnValues[i])], at) is { } literals)
            {
                values.Add(literals);
                continue;
            }

            if (column.Select(v => v.AsOperand()).FirstOrDefault(v => v.Shape is UnknownShape) is { } unknown && column.Count > 1)
            {
                values.Add(unknown.MarkedAsEach(given));
                continue;
            }

            // Rows of one type hold what any of them holds (the knowledge join). The server folds the column to its literal
            // only when there is one row: of several, even the same literal, it counts the type's digits (observed:
            // A_values_lists_int_column_is_a_constant_in_one_row_only). JSON text of two collations may change, though its type
            // is one (OneCollation), so it is combined as a set operation's is, below.
            var first = column[0];
            if (column.All(v => v.IsLiveJson == first.IsLiveJson && v.Shape == first.Shape) && (first.IsLiveJson || !IsJson(first)))
            {
                values.Add(column.Count == 1 ? first : Value.JoinAll(column, at, $"{name}.{names[i]}") with { Digits = IntDigits.OfType });
                continue;
            }

            // Rows of different types are typed as a UNION ALL of the rows is, by the one rule for combining types, each value
            // converted to the type of highest precedence and a NULL adding only its null (observed:
            // A_values_column_takes_the_type_of_highest_precedence_among_its_rows, and every pair and triple of
            // SetTypeGridTests' grid in its values form). Live JSON beside another kind is not: whether it comes out as JSON
            // or text depends on how it was made.
            values.Add(column.Any(v => v.IsLiveJson)
                ? Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"{name}.{names[i]}: JSON beside values of another kind is not modelled.", at))
                : SetColumn(
                    [.. column.Select((v, r) => new RowColumn(names[i], v, At(table.RowValues[r].ColumnValues[i]), Origin(table.RowValues[r].ColumnValues[i], scope), table.RowValues[r].ColumnValues[i])
                    {
                        HasPlainCollation = PlainCollation(table.RowValues[r].ColumnValues[i], scope),
                        IsNullLiteral = IsNullLiteral(table.RowValues[r].ColumnValues[i]),
                    })],
                    UnionAll(column.Count),
                    at,
                    column: $"{name}.{names[i]}"));
        }

        // A row whose expression may lose it is left out, and the others stay (observed: A_values_list_loses_the_row_alone).
        var kept = table.RowValues.Any(r => MayLoseRow(r, scope) is null);
        return new LocalRelationValues([.. names], [.. values], null)
        {
            Rows = rows.Count > 1 ? IrCardinality.Many : kept ? IrCardinality.One : IrCardinality.AtMostOne,
            AtLeastOne = kept,
            Widths = [.. names.Select((_, i) => table.RowValues.Select(r => WidthsOf(r.ColumnValues[i], scope)).Aggregate((all, one) => all.Meet(one)))],
            Untyped = [.. names.Select((_, i) => table.RowValues.All(r => IsUntyped(r.ColumnValues[i], scope)))],
            NullLiterals = [.. names.Select((_, i) => table.RowValues.All(r => IsNullLiteral(r.ColumnValues[i])))],
        };
    }

    /// <summary>
    /// A VALUES column whose every row is a string literal (the label of the unpivot idiom): never null, of type varchar of
    /// the longest literal, at least 1, or nvarchar when any is <c>N'…'</c>, and max when any is of max (observed:
    /// A_values_column_of_string_literals_is_a_string_of_the_longest,
    /// A_values_column_of_long_string_literals_is_max_when_any_is_and_else_cut_beside_a_national_one). A varchar
    /// literal's length counts bytes of the database's code page, which the project does not show, so one with a character beyond
    /// ASCII is left out, and so is one holding a SQLCMD variable, whose text is not its value, and one with COLLATE, which
    /// <see cref="Collated"/> reads (decision 0300). Its set is the literals as they are
    /// returned (decision 0229): each unchanged, except that beside an nvarchar one, where none is of max, a varchar one over 4000
    /// characters is cut to 4000, and a shorter one's trailing spaces may be cut (<see cref="ConversionCuts"/>). Null when the column is anything else.
    /// </summary>
    private static Value? Literals(List<ScalarExpression> column, Diagnostics.SourceLocation at)
    {
        var literals = column.Select(Strip).OfType<StringLiteral>().Where(l => l.Collation is null).ToList();
        var types = literals.Select(LiteralType).OfType<ScalarType>().ToList();
        if (types.Count != column.Count || literals.Any(SqlcmdVariableReference.IsIn))
            return null;
        var type = ScalarType.CharacterString(types.Any(t => t.IsNational), varying: true, types.Any(t => t.IsMax) ? -1 : types.Max(t => t.Length));
        var items = literals
            .Select((l, i) => (Text: type.IsMax || l.Value.Length <= type.Length ? l.Value : l.Value[..type.Length], Cuts: ConversionCuts(types[i], type)))
            .SelectMany(l => l.Cuts ? new[] { l.Text, Cut(l.Text) } : [l.Text])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(t => new IrValue(t, IsString: true));
        return WithSet(
            new Value(SqlTypes.ToConvertedShape(type, at), []),
            new IrValueSet([.. items], IrValueMatch.Exact, [new IrFactSource(IrFactSourceKind.Expression, at.ToString())]));
    }

    /// <summary>
    /// Why the columns of a <c>VALUES</c> list (8156) or <c>OPENXML</c> (492) aren't read: two have one name, which SQL Server refuses,
    /// or may have one, by how the database compares names (observed: NameCollationObservationTests). Null where each name is surely distinct, as <c>a</c>
    /// and <c>A</c> are under a collation that tells case apart.
    /// </summary>
    private UnknownShape? NotDistinct(string relation, IReadOnlyList<string> names, int error, Diagnostics.SourceLocation at) => NotDistinct(relation, names, model.Names, error, at);

    /// <summary>Why a relation whose names must each be given once is unknown; null where each is surely distinct.</summary>
    /// <param name="relation">What has the names, to begin the sentence.</param>
    /// <param name="names">The names, in order.</param>
    /// <param name="compared">How SQL Server compares them.</param>
    /// <param name="error">The error it gives for two of one name.</param>
    /// <param name="at">Where the relation is.</param>
    internal static UnknownShape? NotDistinct(string relation, IReadOnlyList<string> names, NameComparison compared, int error, Diagnostics.SourceLocation at) => NamePair.In(names, compared) switch
    {
        null => null,
        { IsOne: true } one => Unsupported(IrUnknownReason.Refused, $"{relation} has two columns named {one.Second}, which SQL Server refuses ({error}).", at),
        { } two => Unsupported(
            IrUnknownReason.Refused,
            $"{relation} has columns named {two.First} and {two.Second}, which SQL Server refuses if it takes the names for one: which depends on how {compared.Describe} compares names, which haruspex can't tell."
                + (compared.DiffersOnlyInCase(two.First, two.Second) && !ReferenceEquals(compared, NameComparison.Server)
                    ? " The config file's collation and catalogCollation can settle it."
                    : ""),
            at),
    };

    // ---- views --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A view's columns, read from its definition as a derived table would be, with its own file, its own ANSI_NULLS (observed:
    /// A_view_keeps_ansi_nulls_as_it_was_when_it_was_created) and none of the reader's relations. Its column list names its
    /// columns (observed: A_view_column_list_names_every_column_and_no_more). Table hints such as NOEXPAND change how it is
    /// read, not what it returns (observed: Noexpand_is_refused_on_a_view_without_an_index_and_on_one_with_it_returns_the_same_rows),
    /// and SCHEMABINDING only stops its tables changing under it.
    /// </summary>
    /// <remarks>
    /// <c>SELECT *</c> in a view is bound when the view is created, and stays so until the view is refreshed (observed:
    /// A_view_binds_select_star_when_it_is_created). The project shows each table as it is after deployment, and haruspex
    /// assumes each view is bound against that: created after its tables reached their final form, or refreshed since, which
    /// is what a deployment tool that recreates or refreshes dependent views gives. A view left bound to an older form of a
    /// table is not described.
    /// </remarks>
    public LocalRelationValues ReadView(View view)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (view.Redefinition is not null)
            throw new ArgumentException("The view has no single definition.", nameof(view));
        var at = view.Span.Start;
        LocalRelationValues Fails(string detail) => LocalRelationValues.Unknown(Unsupported(IrUnknownReason.UnsupportedQuery, $"{view.Name}: {detail}", at));

        // A view whose text the source lacks: its columns are known by name, their values not at all. An encrypted one's text is
        // withheld by the server; a system view's columns are untyped in master.dacpac (SystemViews).
        if (view.Query is not { } select)
        {
            return LocalRelationValues.Unknown(view.IsEncrypted
                ? Unsupported(IrUnknownReason.EncryptedDefinition, $"{view.Name} is encrypted, and the source holds a placeholder, not its text, so what its columns hold is unknown.", at)
                : Unsupported(IrUnknownReason.UnsupportedSource, $"{view.Name} is a system view, whose columns master.dacpac lists without their types.", at));
        }

        var refused = NotCreated(view, select, resolvedAtCreate: true);
        if (refused is not null && !IsReadAllTheSame(view))
            return refused;

        // Its stars are expanded, as SQL Server bound them when it created the view.
        var read = WithCtes(
            select.WithCtesAndXmlNamespaces,
            ReadScope.Statement(NameEnvironment.Empty, FlowState.Start([])),
            scope =>
            {
                if (select.QueryExpression is not { } query || ForOf(query) is not null)
                    return Fails("a view whose query is FOR XML or FOR JSON is not modelled yet.");
                var bound = binder.Bind(query, null, scope.Names);
                var row = Query(bound, scope);
                return Holds(bound.Listed(view.Columns, model.Names), row) is { } relation
                    ? WithPlain(row, r => relation with
                    {
                        Rows = r.Rows,
                        CommittedRows = r.CommittedRows,
                        GivesNoRow = r.GivesNoRow,
                        CommittedKeys = r.CommittedKeys,
                        SoughtRows = r.SoughtRows,
                        KeylessRows = r.KeylessRows,
                        KeylessRowsForEachRow = r.KeylessRowsForEachRow,
                        LookedUp = r.LookedUp,
                        LookedUpInTest = r.LookedUpInTest,
                        AtLeastOne = r.AtLeastOne,
                        Keys = Keys(query, r, scope, ReferenceEquals(r, row) ? CountedAs.Claimed : CountedAs.Plain),
                        SoughtKeys = Keys(query, r, scope, CountedAs.Sought),

                        // The view's own description of a column replaces the one it keeps from the table underneath.
                        Descriptions = relation.Names is { } names
                            ? [.. names.Select((name, i) => model.Descriptions.Of(view.Name, name) ?? relation.Descriptions?[i])]
                            : relation.Descriptions,
                    })
                    : Unlisted(view.Name.ToString(), row, at);
            },
            LocalRelationValues.Unknown,
            warned: select);
        return refused ?? read;
    }

    /// <summary>
    /// What a view or function SQL Server refuses to create, or may, for its own text holds: unknown, with its columns unlisted.
    /// The first refusal in the server's order, sure or not, gives the reason (<see cref="ModuleRefusals"/>, decision 0232); a
    /// definition that repeats a CTE name the collation only may take for another's (<see cref="RepeatedCte"/>) gives that.
    /// Null when nothing refuses it.
    /// </summary>
    /// <param name="module">The view or function.</param>
    /// <param name="definition">The view's query or the function's body.</param>
    /// <param name="resolvedAtCreate">Whether it is a view or inline function, whose names the server resolves at CREATE.</param>
    internal LocalRelationValues? NotCreated(SchemaObject module, TSqlFragment definition, bool resolvedAtCreate)
    {
        var name = module.Name.ToString();
        var kind = module is View ? "view" : "function";
        if (ModuleRefusals.Of(summaries, module) is { } found)
        {
            var detail = found.Sure ? found.Why.Detail(name, kind) : found.Why.Either(name, kind, resolvedAtCreate);
            return LocalRelationValues.Unknown(Unsupported(IrUnknownReason.Refused, detail, module.Span.Start));
        }

        return RepeatedCte.In(definition, model.Names) is { } repeated
            ? LocalRelationValues.Unknown(Unsupported(IrUnknownReason.Refused, repeated.Detail(name, $"the {kind} cannot be created", model.Names), At(repeated.At)))
            : null;
    }

    /// <summary>
    /// Whether a view or function that isn't created is read all the same, for a column in it that the server can't find: one refused only for a type
    /// has no warning of its own, and correcting the type leaves the column missing.
    /// </summary>
    /// <param name="module">The view or function.</param>
    internal bool IsReadAllTheSame(SchemaObject module) => ModuleRefusals.Of(summaries, module) is { IsForAnother: true };

    /// <summary>A set operation keeps no key (UNION ALL repeats one); a query specification's are <see cref="ViewKeys"/>.</summary>
    private EquatableArray<RelationKey> Keys(QueryExpression query, Row row, ReadScope scope, CountedAs counted) =>
        query is QuerySpecification specification ? [.. ViewKeys(specification, row, scope, counted)] : [];

    /// <summary>
    /// The keys a view has: those of its one table that it selects whole, unchanged. A view that reads one table, without a
    /// join, APPLY or GROUP BY, returns some of the table's rows, each once (observed:
    /// A_view_over_one_table_returns_each_of_its_rows_at_most_once), so no two of its rows share a key the table enforces.
    /// WHERE and DISTINCT only drop rows. So does TOP, or OFFSET, but it has the view read in its own order before the filter on it, by a
    /// scan that can return a row twice (observed: A_view_with_top_is_read_by_a_scan_that_returns_a_row_twice), so such a view has none;
    /// <c>TOP (100) PERCENT</c> changes nothing. Nor has one with a window function, which reads the rows the filter would drop
    /// (observed: A_view_with_a_window_function_is_read_by_a_scan_that_returns_a_row_twice). Nor has one whose own hint scans its table. GROUP BY is left out, though grouping by a whole key keeps it, since ROLLUP and
    /// its kind add rows that would share it; a join is left out, though one that matches at most one row keeps the other
    /// side's keys, because proving that needs the joined side's key fixed by the ON, and views rarely need it.
    /// </summary>
    /// <param name="query">The view's query.</param>
    /// <param name="row">Its row.</param>
    /// <param name="scope">Its scope.</param>
    /// <param name="counted">What to take the server to do with a key: for <see cref="CountedAs.Sought"/>, the keys it would have if no scan repeated a row.</param>
    private List<RelationKey> ViewKeys(QuerySpecification query, Row row, ReadScope scope, CountedAs counted)
    {
        var sought = counted == CountedAs.Sought;

        // A view under a hint that scans is read as one read uncommitted is; what reads a view uncommitted takes no key from it, sought or not.
        if (query.GroupByClause is not null
            || BodyRead.History
            || (!sought && (MayRepeat(scope) || row.Repeated))
            || row.Sources is not [{ Target: TableTarget { Table: var table }, Optional: null, History: false, Uncommitted: false } source]
            || (!sought && (cardinality.IsScanned(source, scope) || (ReadInItsOwnOrder(query) && cardinality.RowsMayMove(source, scope)))))
        {
            return [];
        }

        var keys = new List<RelationKey>();
        foreach (var key in SchemaRules.EnforcedKeys(table).Where(k => sought || source.Scan?.Index is not { } index || !cardinality.RowsMayMove(source, scope) || cardinality.IsNamed(k, index))
            .Where(k => sought || !cardinality.MayBeScannedForAKey(source, k, counted == CountedAs.Plain, scope)))
        {
            var ordinals = new List<int>();
            var types = new List<BuiltInType>();
            foreach (var name in key.Columns)
            {
                var ordinal = row.Columns.ToList().FindIndex(c => c.Origin is { } origin && ReferenceEquals(origin.Source, source)
                    && NameComparison.Folds(origin.Column.Name, name));
                if (ordinal < 0 || SchemaRules.ResolveType(model, table.Column(name)?.Type)?.Type is not { } type)
                    break;
                ordinals.Add(ordinal);
                types.Add(type);
            }

            if (ordinals.Count == key.Columns.Count)
                keys.Add(new RelationKey([.. ordinals], [.. types]));
        }

        return keys;
    }

    /// <summary>Whether a view's <c>OFFSET</c>, <c>TOP</c> or window function has its rows read before anything filters them; <c>TOP (100) PERCENT</c> doesn't.</summary>
    private static bool ReadInItsOwnOrder(QuerySpecification query) =>
        query.OffsetClause is not null || (query.TopRowFilter is { } top && !(top.Percent && Strip(top.Expression) is IntegerLiteral { Value: "100" })) || HasWindow(query);

    /// <summary>Whether a query selects a window function, whatever its <c>OVER</c> says: one that partitions by the key filtered on was sought, and isn't told apart.</summary>
    private static bool HasWindow(QuerySpecification query)
    {
        var windows = new WindowFinder();
        foreach (var element in query.SelectElements)
            element.Accept(windows);
        return windows.Found;
    }

    private sealed class WindowFinder : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(OverClause node) => Found = true;
    }
}
