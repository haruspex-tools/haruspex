using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// What a query read for each row of another looks up by a whole key, wherever in it (Cardinality.Lookups.cs).
internal sealed partial class Cardinality
{
    /// <summary>What a query nested in another gives the row it is read for.</summary>
    private enum Reading
    {
        /// <summary>Its rows, which the server joins to the outer row, so one it repeats repeats that.</summary>
        Rows,

        /// <summary>
        /// Whether it has any (<c>EXISTS</c>, <c>IN</c>, <c>ANY</c>, <c>ALL</c>). A second match of a table it reads adds nothing, but a query nested in it may still repeat the
        /// outer row, since the server may read that one outside the test (observed: A_lookup_nested_in_exists_or_in_gives_the_outer_row_twice).
        /// That was seen only where a hint had the lookup scan, and never with the plan the server chose.
        /// </summary>
        Test,

        /// <summary>One value or one row, however many it reads: <c>FOR JSON</c>, <c>FOR XML</c>, <c>TOP (1)</c> or <c>FETCH NEXT 1 ROW</c>.</summary>
        One,
    }

    /// <summary>One query specification of those walked, and what it reads from outside.</summary>
    /// <param name="scope">Its scope.</param>
    /// <param name="parent">The one it is nested in.</param>
    /// <param name="reading">What it gives that one.</param>
    /// <param name="isInSelect">Whether it is outside that one's <c>FROM</c> and <c>WHERE</c>, so computed after an aggregate of it.</param>
    /// <param name="isAggregate">Whether it is one aggregate over all it reads.</param>
    /// <param name="isRelation">Whether it is a relation, which a condition of the query that names it may filter.</param>
    private sealed class Nested(QueryScope scope, Nested? parent, Reading reading, bool isInSelect, bool isAggregate, bool isRelation)
    {
        public QueryScope Scope { get; } = scope;

        public Nested? Parent { get; } = parent;

        /// <summary>Whether another query reads it by a name, so that a condition there may fix a row of any table in it (observed: A_relation_whose_row_the_caller_fixes_gives_the_outer_row_twice).</summary>
        public bool IsRelation { get; } = isRelation;

        public Reading Reading { get; } = reading;

        public bool IsInSelect { get; } = isInSelect;

        /// <summary>Whether an aggregate, its own or of one it is read by, comes after its rows and before the outer row.</summary>
        public bool IsSummed => isAggregate || IsSummedByParent;

        private bool IsSummedByParent => Parent is { IsSummed: true } && !IsInSelect;

        /// <summary>The most that what its <c>FROM</c> and <c>WHERE</c> read from outside it varies by: a row that an aggregate sums up, by no more than what its query reads.</summary>
        public KeyedBy Reads => summedReads.Select(o => o.Reads).Append(reads).Max();

        private readonly HashSet<Nested> summedReads = new(ReferenceEqualityComparer.Instance);
        private KeyedBy reads;

        /// <summary>Whether it, or one it is nested in, reads a column of the outer row.</summary>
        public bool IsForEachOuterRow => Reads == KeyedBy.Column || Parent is { IsForEachOuterRow: true };

        /// <summary>Counts a column of <paramref name="owner"/>, a query this one is nested in, or of the outer row for null.</summary>
        public void ReadsColumnOf(Nested? owner)
        {
            if (owner is not null && IsSummedBefore(owner, this))
                summedReads.Add(owner);
            else
                reads = KeyedBy.Column;
        }

        public void ReadsVariable() => reads = reads == KeyedBy.Column ? reads : KeyedBy.Variable;

        /// <summary>Whether an aggregate over the rows of <paramref name="owner"/> comes after what <paramref name="within"/>, it or a query nested in it, does with them.</summary>
        public static bool IsSummedBefore(Nested owner, Nested within)
        {
            var nested = within;
            while (!ReferenceEquals(nested, owner) && !ReferenceEquals(nested.Parent, owner) && nested.Parent is { } parent)
                nested = parent;
            return ReferenceEquals(nested, owner) || !nested.IsInSelect ? owner.IsSummed : owner.IsSummedByParent;
        }
    }

    /// <summary>
    /// The lookups by a whole key in a query read for each row of another, by a value from outside that query or from another source of it. What is safe is listed, each form observed:
    /// <list type="bullet">
    /// <item><c>TOP (1)</c> and <c>FETCH NEXT 1 ROW</c>, which stop at the first match (Top_1_and_fetch_next_1_stop_at_the_first_match_of_a_scan), but not in a test, where the
    /// server drops them;</item>
    /// <item>the tables an <c>EXISTS</c> or <c>IN</c> itself reads (Exists_and_in_stop_at_the_first_match_of_a_scan);</item>
    /// <item><c>FOR JSON</c> and <c>FOR XML</c>, for the outer row (A_subquery_for_json_or_xml_gives_the_outer_row_once);</item>
    /// <item>a table whose rows no other session can move (<see cref="RowsMayMove"/>);</item>
    /// <item>a key compared with a variable or a literal, where no hint, columnstore index or indexed view has it scanned (A_key_compared_with_a_variable_or_a_literal_is_sought_whatever_the_table), or with a column of rows an aggregate sums up, of
    /// which there may be many.</item>
    /// </list>
    /// Anything else is a lookup. It is asked to drop a claim, so it errs the other way from <see cref="Fixed"/>: a table is looked up when each column of a key is named in a condition, whatever the
    /// comparison and whether or not the key is enforced (observed: A_key_named_in_any_condition_gives_the_outer_row_twice). A view, a CTE, a derived table or a function has no key known here, so it is looked up
    /// when its query has another source, or when a condition names any column of it (observed: A_lookup_behind_a_name_gives_the_outer_row_twice_as_it_does_written_out). It is also asked what its own
    /// query looks up, and one that can't be read is taken to look a row up by a column. A table whose key no condition names, and one whose key is compared with a column of which there may be many
    /// rows, are the two that keep a bound without being listed as safe.
    /// </summary>
    private sealed class OutsideLookups(Cardinality cardinality, ReadScope statement, bool isPlain) : TSqlFragmentVisitor
    {
        // More than any query needs to settle, each pass carrying a level one source further.
        private const int MostPasses = 50;

        private readonly Dictionary<BoundSource, Nested> owners = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<QuerySpecification, Nested> bySyntax = new(ReferenceEqualityComparer.Instance);
        private readonly List<(BooleanExpression Condition, Nested In)> conditions = [];

        // Each FROM, which may hand a column on by another name; and the queries of each INTERSECT and EXCEPT, whose select lists are compared.
        private readonly List<(TSqlFragment Read, Nested In)> mentions = [];
        private readonly List<List<Nested>> compared = [];
        private readonly List<(FunctionCall Call, Nested In)> calls = [];
        private readonly Dictionary<ScalarSubquery, List<Nested>> subqueries = new(ReferenceEqualityComparer.Instance);

        // What each column that fixes or is named, and each source by a whole key of its own, is known by; computed anew from the pass before until nothing changes.
        private Dictionary<(BoundSource Source, string Column), KeyedBy> columns = [];
        private Dictionary<BoundSource, KeyedBy> found = new(ReferenceEqualityComparer.Instance);

        private Nested? current;
        private bool isInSelect;

        public KeyedBy Of(BoundQuery query, bool isTest, bool isRelation)
        {
            Enter(query, isTest ? Reading.Test : Reading.Rows, isRelation);
            for (var pass = 0; ; pass++)
            {
                if (pass > MostPasses)
                    return KeyedBy.Column;
                var fixes = new Dictionary<(BoundSource, string), KeyedBy>();
                var names = new Dictionary<(BoundSource, string), KeyedBy>();
                foreach (var (condition, within) in conditions)
                {
                    Fixes(condition, within, fixes);
                    Names(condition, within, names, isWhole: false);
                }

                foreach (var source in owners.Keys)
                {
                    foreach (var column in Pinned(source))
                        fixes[Key(source, column)] = KeyedBy.Nothing;
                }

                foreach (var (read, within) in mentions)
                    Names(read, within, names, isWhole: true);
                foreach (var members in compared)
                {
                    foreach (var member in members)
                    {
                        var others = members.Where(m => !ReferenceEquals(m, member)).Max(Selects);
                        foreach (var element in Selected(member))
                            Names(element, member, names, isWhole: true, others);
                    }
                }

                foreach (var (key, by) in names)
                    fixes.TryAdd(key, by);
                var next = new Dictionary<BoundSource, KeyedBy>(ReferenceEqualityComparer.Instance);
                foreach (var (source, within) in owners)
                {
                    if (Finds(source, within, fixes) is { } by)
                        next[source] = by;
                }

                var same = fixes.Count == columns.Count && fixes.All(f => columns.TryGetValue(f.Key, out var was) && was == f.Value)
                    && next.Count == found.Count && next.All(f => found.TryGetValue(f.Key, out var was) && was == f.Value);
                (columns, found) = (fixes, next);
                if (same)
                    break;
            }

            return owners.Select(o => Repeats(o.Key, o.Value))
                .Concat(calls.Select(c => Repeats(c.Call, c.In)))
                .DefaultIfEmpty(KeyedBy.Nothing).Max();
        }

        private IList<SelectElement> Selected(Nested member) => bySyntax.First(e => ReferenceEquals(e.Value, member)).Key.SelectElements;

        /// <summary>What a query of an <c>INTERSECT</c> or an <c>EXCEPT</c> compares the other's columns with: any column of its own select list counts as varying.</summary>
        private KeyedBy Selects(Nested member)
        {
            var reads = new ValueReads();
            foreach (var element in Selected(member))
                element.Accept(reads);
            return reads.Columns.Count > 0 || reads.Subqueries.Count > 0 || Selected(member).Any(e => e is SelectStarExpression) ? KeyedBy.Column : reads.HasVariable && member.Reads == KeyedBy.Nothing ? KeyedBy.Variable : member.Reads;
        }

        /// <summary>What a scalar function's call looks up by: what it is given, where its body looks a row up by a parameter alone.</summary>
        private KeyedBy Repeats(FunctionCall call, Nested within) =>
            cardinality.LookedUpBy(call, statement, within.Scope) is var by && by != KeyedBy.Variable
                ? by
                : call.Parameters.Select(p => Level(p, within, of: null) ?? KeyedBy.Nothing).DefaultIfEmpty(KeyedBy.Nothing).Max();

        /// <summary>What a source that a scan may meet twice is looked up by; nothing for one that repeats nothing.</summary>
        private KeyedBy Repeats(BoundSource source, Nested within)
        {
            if (within.Reading == Reading.One || IsHeld(source, statement) || HoldsNoRows(source))
                return KeyedBy.Nothing;

            // Assumed to meet each key once, it repeats nothing, unless what is under it can't be read, or repeats a row itself.
            if (!cardinality.RowsMayMove(source, statement) && Holds(source, isTest: false) == KeyedBy.Nothing)
                return KeyedBy.Nothing;
            var held = Holds(source, within.Reading == Reading.Test);
            var counts = within.Reading == Reading.Rows || source.Target is RelationTarget { Relation: TableFunctionCall } or UnresolvedTarget;
            if (!counts)
                return held;
            if (!found.TryGetValue(source, out var by))
            {
                // In a relation, a condition of the query that names it may fix the key, which isn't seen from here.
                if (!within.IsRelation || !(IsHinted(source) || MayScanForAKey(source)))
                    return held;
                by = KeyedBy.Column;
            }

            // A hint has it scanned whatever its key is compared with (observed: A_nested_lookup_that_a_hint_has_scanned_gives_the_outer_row_twice), unless it names the index of a key that is
            // fixed. Read uncommitted counts as a scan too: a page split may show a row twice, by what is documented and not observed (decision 0016).
            if (IsHinted(source))
                return KeyedBy.Column;

            // So does an indexed view of the table (observed: An_indexed_view_has_a_nested_lookup_by_a_variable_give_the_outer_row_twice). A columnstore index wasn't seen to repeat the outer row, only to have
            // the table scanned, and is given up with it.
            if (MayScanForAKey(source))
                return KeyedBy.Column;

            // Where every table of the query is looked up so, whatever else it reads from outside counts too.
            var whole = within.Scope.Sources.All(s => s.Target is not TableTarget || found.ContainsKey(s));
            return new[] { held, by, whole ? within.Reads : by }.Max();
        }

        private bool IsHinted(BoundSource source) =>
            IsUncommitted(source) || cardinality.IsScanned(source, statement) || (source.Scan?.Index is { } index && !NamesAFixedKey(source, index));

        /// <summary>Whether the server may scan a table for a key (<see cref="MayBeScannedForAKey"/>), its query giving it no clustered key that it is sure to seek, and no hint the index of a key to read it by.</summary>
        private bool MayScanForAKey(BoundSource source) =>
            source.Target is TableTarget { Table: var table }
            && !(source.Scan?.Index is { } index && NamesAFixedKey(source, index))
            && table.UniqueKeys.Any(k => cardinality.MayBeScannedForAKey(source, k, isPlain, statement))
            && !SchemaRules.EnforcedKeys(table).Any(k => k.IsClustered && !cardinality.MayBeScannedForAKey(source, k, isPlain, statement) && IsSoughtBy(source, table, k));

        /// <summary>
        /// Whether the query's own <c>WHERE</c> compares each column of a key with a variable or a literal of the key's type. Not a list, nor the <c>ON</c> of an outer join, which may leave
        /// rows of the table that it doesn't match; nor a value that converts the key, by which the server can't seek it.
        /// </summary>
        private bool IsSoughtBy(BoundSource source, Table table, UniqueKey key)
        {
            var query = bySyntax.First(e => ReferenceEquals(e.Value, owners[source])).Key;
            if (query.WhereClause?.SearchCondition is not { } where)
                return false;
            var scope = statement.In(owners[source].Scope);
            var equalities = Conjuncts(where).OfType<BooleanComparisonExpression>()
                .Where(c => IsGiven(c.FirstExpression) || IsGiven(c.SecondExpression)).Select(c => new Fixing(c, null)).ToList();
            return key.Columns.Select(c => new KeyColumn(c, -1, SchemaRules.ResolveType(cardinality.model, table.Column(c)?.Type)?.Type))
                .All(c => equalities.Exists(e => cardinality.Fixes(e, source, c, scope, [], committed: false)));

            static bool IsGiven(ScalarExpression value) => Typer.Strip(value) is Microsoft.SqlServer.TransactSql.ScriptDom.Literal or VariableReference;
        }

        private bool IsUncommitted(BoundSource source) => source.Uncommitted || cardinality.ReadsUncommitted(statement);

        private bool NamesAFixedKey(BoundSource source, string index) =>
            source.Target is TableTarget { Table: var table }
            && table.UniqueKeys.Any(k => cardinality.IsNamed(k, index) && k.Columns.All(c => columns.ContainsKey(Key(source, c))));

        /// <summary>Whether it is made of values the query already has, and reads no table that a scan could meet a row of twice.</summary>
        private static bool HoldsNoRows(BoundSource source) =>
            source.Target is RelationTarget { Relation: ValuesTable or OpenJsonCall or OpenXmlCall or XmlNodesCall or SplitCall or SeriesCall or RegexpTableCall or ChunksCall or PseudoTable };

        /// <summary>What a relation's own query looks up, whatever it is given; what can't be told is by a column.</summary>
        private KeyedBy Holds(BoundSource source, bool isTest)
        {
            // As Typer.Attach reads it: a hint on a view reaches every table under it. History changes nothing here, since what it reads has no key by the source's own rule.
            var how = cardinality.read.With(new RowsRead(source.Uncommitted || statement.State.ReadUncommitted, cardinality.IsScanned(source, statement), source.History, source.HasVersions));
            KeyedBy By(LocalRelationValues values)
            {
                var read = isPlain ? values.AsPlain ?? values : values;
                return isTest ? read.LookedUpInTest : read.LookedUp;
            }

            return source.Target switch
            {
                TableTarget => KeyedBy.Nothing,
                RelationTarget { Relation: DerivedTable } => KeyedBy.Nothing, // Walked in its place.
                RelationTarget { Relation: CommonTable cte } => statement.Named.TryGetValue(cte, out var named) ? By(named.Under(cardinality.HintOn(source, statement)).Values) : KeyedBy.Nothing, // None for the one being read, whose members are walked.
                RelationTarget { Relation: ViewRelation { View: var view } } => By(cardinality.summaries.View(view, how, cardinality.source)),

                // What it looks up by a parameter is by what this query gives it, which Reads counts.
                RelationTarget { Relation: TableFunctionCall { Callee: KnownCallee { Function: InlineFunction { Redefinition: null } inline } } } =>
                    By(cardinality.summaries.TableFunction(inline, [], how, cardinality.source)) == KeyedBy.Column ? KeyedBy.Column : KeyedBy.Nothing,
                RelationTarget { Relation: TableFunctionCall { Callee: KnownCallee { Function: TableFunction { Redefinition: null } } } } => KeyedBy.Nothing, // Its rows are kept in a table of its own.
                _ => KeyedBy.Column,
            };
        }

        /// <summary>
        /// What a source is looked up by a whole key of its own with; null when no key of it is named. One whose keys aren't known here is by a column where its query has another source, which
        /// a key of it may be compared with, and otherwise by the most that a condition naming any column of it varies by.
        /// </summary>
        private static KeyedBy? Finds(BoundSource source, Nested within, Dictionary<(BoundSource Source, string Column), KeyedBy> known)
        {
            // The server knows keys of a derived table or a view that aren't known here (observed: A_scalar_subquery_by_a_key_only_the_server_knows_returns_the_outer_row_twice), and a graph table's keys
            // are over columns the project doesn't list.
            if (source.Target is not TableTarget { Table: var table } || table is Table { IsGraph: true })
                return within.Scope.Sources.Count > 1 ? KeyedBy.Column : new[] { within.Reads, known.GetValueOrDefault(Key(source, AnyColumn)) }.Max();
            KeyedBy? Of(string column) => known.TryGetValue(Key(source, column), out var by) ? by : table.Column(column) is { IsComputed: true } ? within.Reads : null;
            return table.UniqueKeys.Min(k => k.Columns.Select(Of).Aggregate((KeyedBy?)KeyedBy.Nothing, Most));
        }

        // The name that stands for any column of a source; no column has it.
        private const string AnyColumn = "";

        // The model folds names as the server does, and this only has to give one key for one column.
        private static (BoundSource Source, string Column) Key(BoundSource source, string column) => (source, column.ToUpperInvariant());

        private static KeyedBy? Most(KeyedBy? a, KeyedBy? b) => a is null || b is null ? null : a > b ? a : b;

        // The equalities that fix a column to one value, whatever else names it.
        private void Fixes(BooleanExpression condition, Nested within, Dictionary<(BoundSource, string), KeyedBy> known)
        {
            void Fix(ScalarExpression? key, params ScalarExpression?[] values)
            {
                if (key is not null && Typer.Strip(key) is ColumnReferenceExpression reference
                    && cardinality.binder.Resolve(reference, within.Scope) is TableColumn { Source: var source } column && owners.ContainsKey(source)
                    && values.OfType<ScalarExpression>().Select(v => Level(v, within, (source, column.Column.Name))).Aggregate((KeyedBy?)KeyedBy.Nothing, Most) is { } by
                    && (!known.TryGetValue(Key(source, column.Column.Name), out var before) || by < before))
                {
                    known[Key(source, column.Column.Name)] = by;
                }
            }

            switch (condition)
            {
                case BooleanComparisonExpression { ComparisonType: BooleanComparisonType.Equals } equals:
                    Fix(equals.FirstExpression, equals.SecondExpression);
                    Fix(equals.SecondExpression, equals.FirstExpression);
                    break;
                case BooleanIsNullExpression { IsNot: false } isNull:
                    Fix(isNull.Expression);
                    break;
                case InPredicate { NotDefined: false, Subquery: null } among:
                    Fix(among.Expression, [.. among.Values]);
                    break;
                case DistinctPredicate { IsNot: true } distinct:
                    Fix(distinct.FirstExpression, distinct.SecondExpression);
                    Fix(distinct.SecondExpression, distinct.FirstExpression);
                    break;
            }
        }

        /// <summary>
        /// The columns of a table that a <c>CHECK</c> may hold to one value, so that the server knows of one row by a key of them (observed:
        /// A_lookup_by_a_column_of_a_source_of_one_row_gives_the_outer_row_twice_under_an_aggregate): any it constrains by more than one bound, one inequality or a list of several.
        /// </summary>
        private IEnumerable<string> Pinned(BoundSource source)
        {
            if (source.Target is not TableTarget { Table: var table })
                return [];
            return table.Checks.SelectMany(c => Conjuncts(c.Expression)).Select(c => (Columns: NamedInRow(source, c), IsLoose: IsLoose(c)))
                .Where(c => c.Columns is [_]).GroupBy(c => c.Columns[0])
                .Where(c => c.Count() > 1 || !c.First().IsLoose).Select(c => c.Key);

            static bool IsLoose(BooleanExpression condition) => condition switch
            {
                BooleanComparisonExpression comparison => comparison.ComparisonType != BooleanComparisonType.Equals,
                BooleanIsNullExpression isNull => isNull.IsNot,
                InPredicate among => among.Values.Count > 1,
                LikePredicate => true,
                _ => false,
            };
        }

        /// <summary>The columns of its own table that a <c>CHECK</c> or a computed column reads.</summary>
        private List<string> NamedInRow(BoundSource source, TSqlFragment read)
        {
            var reads = new ValueReads();
            read.Accept(reads);
            var row = QueryScope.OfRow(source with { Optional = null }, NameEnvironment.Empty);
            return [.. reads.Columns.Select(c => cardinality.binder.Resolve(c, row)).OfType<TableColumn>().Select(c => c.Column.Name).Distinct()];
        }

        // Every column a condition names, which the server may find fixed by it in a way that isn't known here: by the most that what is named beside it varies by. A FROM or a select list
        // that is compared (isWhole) shows nothing beside it, so there it is what the queries read, and `least` at least.
        private void Names(TSqlFragment read, Nested within, Dictionary<(BoundSource, string), KeyedBy> known, bool isWhole, KeyedBy least = KeyedBy.Nothing)
        {
            var reads = new NamedColumns();
            read.Accept(reads);
            var resolved = reads.Columns.Select(c => (Column: c, In: c.In is { } query && bySyntax.TryGetValue(query, out var nested) ? nested : within))
                .Select(c => (c.In, Of: cardinality.binder.Resolve(c.Column.Reference, c.In.Scope))).ToList();
            foreach (var (_, of) in resolved)
            {
                var source = SourceOf(of);
                if (source is null || !owners.TryGetValue(source, out var owner))
                    continue;
                var column = (of as TableColumn)?.Column;
                KeyedBy? by;
                if (isWhole)
                {
                    // A relation of the FROM may be what it is handed on to, so what that one's columns are named beside counts for it too.
                    by = within.Scope.Sources.Where(s => !ReferenceEquals(s, source) && s.Target is not TableTarget)
                        .Select(s => columns.GetValueOrDefault(Key(s, AnyColumn))).Concat([least, owner.Reads, within.Reads]).Max();
                }
                else
                {
                    var levels = resolved.Where(o => !ReferenceEquals(SourceOf(o.Of), source) || (column is not null && (o.Of as TableColumn)?.Column != column))
                        .Select(o => LevelOf(o.Of, o.In, (source, column?.Name ?? AnyColumn))).ToList();
                    levels.AddRange(reads.Subqueries.SelectMany(s => subqueries.GetValueOrDefault(s) ?? []).Select(n => (KeyedBy?)n.Reads));
                    var most = levels.Max() ?? KeyedBy.Nothing;
                    if (reads.HasVariable && most == KeyedBy.Nothing)
                        most = KeyedBy.Variable;
                    by = levels.Count == 0 ? new[] { owner.Reads, within.Reads }.Max() : levels.Contains(null) && most == KeyedBy.Nothing ? null : most;
                }

                if (by is not { } level)
                    continue;
                Raise(AnyColumn);
                if (column is null)
                    continue;
                Raise(column.Name);
                if (column.ComputedExpression is { } expression)
                {
                    foreach (var name in NamedInRow(source, expression))
                        Raise(name);
                }

                void Raise(string name) => known[Key(source, name)] = known.TryGetValue(Key(source, name), out var before) && before > level ? before : level;
            }
        }

        /// <summary>The source a column is read from; null for one that can't be told.</summary>
        private static BoundSource? SourceOf(Resolution read) => read switch
        {
            TableColumn table => table.Source,
            RelationColumn relation => relation.Source,
            UnlistedColumn unlisted => unlisted.Source,
            _ => null,
        };

        /// <summary>What a value varies by, for each outer row; null when it may be many there.</summary>
        private KeyedBy? Level(ScalarExpression value, Nested within, (BoundSource Source, string Column)? of)
        {
            var reads = new ValueReads();
            value.Accept(reads);
            KeyedBy? level = reads.HasVariable ? KeyedBy.Variable : KeyedBy.Nothing;
            foreach (var nested in reads.Subqueries.SelectMany(s => subqueries.GetValueOrDefault(s) ?? []))
                level = Most(level, nested.Reads);
            foreach (var column in reads.Columns)
                level = Most(level, LevelOf(cardinality.binder.Resolve(column, within.Scope), within, of));
            return level;
        }

        private KeyedBy? LevelOf(Resolution read, Nested within, (BoundSource Source, string Column)? of) => read switch
        {
            TableColumn table when of is { } self && ReferenceEquals(table.Source, self.Source) =>
                !NameComparison.Folds(table.Column.Name, self.Column) && columns.TryGetValue(Key(table.Source, table.Column.Name), out var other) ? other : null,
            TableColumn table when owners.TryGetValue(table.Source, out var owner) => Own(table.Source, table.Column.Name, owner, within),
            RelationColumn relation when owners.TryGetValue(relation.Source, out var owner) => Own(relation.Source, null, owner, within),
            _ => KeyedBy.Column,
        };

        private KeyedBy? Own(BoundSource source, string? column, Nested owner, Nested within)
        {
            KeyedBy? level = found.TryGetValue(source, out var whole) ? whole : null;
            if (column is not null && columns.TryGetValue(Key(source, column), out var one) && (level is null || one < level))
                level = one;

            // The rows an aggregate sums up are read before it, so only what they are fixed by counts, unless the aggregate itself is for each outer row: the server then moves a lookup out
            // of it (observed: An_aggregate_that_runs_for_an_outer_row_gives_that_row_twice). Others are joined to the lookup as the outer row is.
            if (Nested.IsSummedBefore(owner, within))
                return level is not null && within.IsForEachOuterRow ? KeyedBy.Column : level;
            return level is not null || owner.IsRelation || (!ReferenceEquals(owner, within) && owner.Reading == Reading.Rows) ? KeyedBy.Column : null;
        }

        // ---- the walk --------------------------------------------------------------------------------------------

        private Nested Enter(BoundSpecification bound, Reading reading, bool isRelation)
        {
            var query = bound.Query;
            if (reading == Reading.Rows && Limited(Limited(IrCardinality.Many, query.TopRowFilter), query.OffsetClause) != IrCardinality.Many)
                reading = Reading.One;

            var (outer, wasInSelect) = (current, isInSelect);
            var entered = new Nested(bound.Scope, outer, reading, wasInSelect, query.GroupByClause is null && query.SelectElements.Any(HasAnyAggregate), isRelation);
            (current, isInSelect) = (entered, false);
            bySyntax[query] = entered;
            foreach (var source in bound.Scope.Sources)
                owners[source] = entered;
            if (query.WhereClause?.SearchCondition is { } where)
                conditions.AddRange(Conjuncts(where).Select(c => (c, entered)));
            if (query.HavingClause?.SearchCondition is { } having)
                conditions.AddRange(Conjuncts(having).Select(c => (c, entered)));
            if (query.FromClause is { } from)
                mentions.Add((from, entered));
            query.FromClause?.Accept(this);
            query.WhereClause?.Accept(this);

            isInSelect = true;
            foreach (var element in query.SelectElements)
                element.Accept(this);
            query.GroupByClause?.Accept(this);
            query.HavingClause?.Accept(this);
            query.OrderByClause?.Accept(this);
            (current, isInSelect) = (outer, wasInSelect);
            return entered;
        }

        // INTERSECT and EXCEPT compare what their queries select.
        private static bool Compares(BoundQuery query) => query switch
        {
            BoundSetOperation set => set.Operation.BinaryQueryExpressionType != BinaryQueryExpressionType.Union || Compares(set.First) || Compares(set.Second),
            BoundParenthesis parenthesis => Compares(parenthesis.Inner),
            _ => false,
        };

        private List<Nested> Enter(BoundQuery query, Reading reading, bool isRelation = false)
        {
            List<Nested> members = [.. Specifications(query).Select(s => Enter(s, reading, isRelation))];
            if (Compares(query))
                compared.Add(members);
            return members;
        }

        /// <summary>Counts a read for each query from the one it is written in out to <paramref name="owner"/>, which it is from outside; null for the outer row.</summary>
        private void Read(Nested? owner, Action<Nested> count)
        {
            var selected = isInSelect;
            for (var nested = current; nested is not null && !ReferenceEquals(nested, owner); nested = nested.Parent)
            {
                if (!selected)
                    count(nested);
                selected = nested.IsInSelect;
            }
        }

        public override void Visit(ColumnReferenceExpression node)
        {
            if (node.ColumnType == ColumnType.Wildcard || current is not { } within)
                return;
            var source = SourceOf(cardinality.binder.Resolve(node, within.Scope));
            if (source is null)
                return;

            var owner = owners.GetValueOrDefault(source);
            Read(owner, n => n.ReadsColumnOf(owner));
        }

        public override void Visit(VariableReference node) => Read(null, n => n.ReadsVariable());

        public override void Visit(QualifiedJoin node)
        {
            if (current is { } within)
                conditions.AddRange(Conjuncts(node.SearchCondition).Select(c => (c, within)));
        }

        public override void Visit(FunctionCall node)
        {
            if (current is { Reading: not Reading.One } within && cardinality.LookedUpBy(node, statement, within.Scope) != KeyedBy.Nothing)
                calls.Add((node, within));
        }

        public override void ExplicitVisit(ScalarSubquery node) => Enter(node, ForClauses.Of(node.QueryExpression) is null ? Reading.Rows : Reading.One);

        public override void ExplicitVisit(ExistsPredicate node) => Enter(node.Subquery, Reading.Test);

        public override void ExplicitVisit(InPredicate node)
        {
            node.Expression.Accept(this);
            foreach (var value in node.Values)
                value.Accept(this);
            if (node.Subquery is { } subquery)
                Enter(subquery, Reading.Test);
        }

        public override void ExplicitVisit(SubqueryComparisonPredicate node)
        {
            node.Expression.Accept(this);
            Enter(node.Subquery, Reading.Test);
        }

        public override void ExplicitVisit(QueryDerivedTable node)
        {
            // One that a PIVOT reads is a source of the operator's own scope, not of this one, so it is taken to read something from outside.
            if (current is not { } within)
                return;
            if (within.Scope.Sources.Select(s => s.Target).OfType<RelationTarget>().Select(t => t.Relation).OfType<DerivedTable>().FirstOrDefault(d => ReferenceEquals(d.Syntax, node)) is { } derived)
                Enter(derived.Query, within.Reading, isRelation: true);
            else
                Read(null, n => n.ReadsColumnOf(null));
        }

        private void Enter(ScalarSubquery node, Reading reading)
        {
            if (current is { } within)
                subqueries[node] = Enter(cardinality.binder.Bind(node.QueryExpression, within.Scope, within.Scope.Names), within.Reading == Reading.One ? Reading.One : reading);
        }
    }

    /// <summary>The columns a condition names, or a <c>FROM</c> hands on: in it, and in what its subqueries select, whose own conditions are read apart.</summary>
    private sealed class NamedColumns : TSqlFragmentVisitor
    {
        private QuerySpecification? within;

        /// <summary>Each column, with the subquery whose names it is read by; null for the query the condition is in.</summary>
        public List<(ColumnReferenceExpression Reference, QuerySpecification? In)> Columns { get; } = [];

        public List<ScalarSubquery> Subqueries { get; } = [];

        public bool HasVariable { get; private set; }

        public override void Visit(ColumnReferenceExpression node)
        {
            if (node.ColumnType != ColumnType.Wildcard)
                Columns.Add((node, within));
        }

        public override void Visit(VariableReference node) => HasVariable = true;

        public override void Visit(ScalarSubquery node) => Subqueries.Add(node);

        // Its select list compares nothing.
        public override void ExplicitVisit(ExistsPredicate node)
        {
        }

        // Its condition is one of the query's own.
        public override void ExplicitVisit(QualifiedJoin node)
        {
            node.FirstTableReference.Accept(this);
            node.SecondTableReference.Accept(this);
        }

        public override void ExplicitVisit(QuerySpecification node)
        {
            var outer = within;
            within = node;
            foreach (var element in node.SelectElements)
                element.Accept(this);
            node.FromClause?.Accept(this);
            within = outer;
        }
    }

    /// <summary>What an expression reads: its columns, whether a variable, and its subqueries, whose own reads aren't among them.</summary>
    private sealed class ValueReads : TSqlFragmentVisitor
    {
        public List<ColumnReferenceExpression> Columns { get; } = [];

        public List<ScalarSubquery> Subqueries { get; } = [];

        public bool HasVariable { get; private set; }

        public override void Visit(ColumnReferenceExpression node)
        {
            if (node.ColumnType != ColumnType.Wildcard)
                Columns.Add(node);
        }

        public override void Visit(VariableReference node) => HasVariable = true;

        public override void ExplicitVisit(ScalarSubquery node) => Subqueries.Add(node);
    }
}
