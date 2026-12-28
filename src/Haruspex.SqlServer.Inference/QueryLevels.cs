using System.Globalization;
using System.Text;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The compatibility level each query is optimised at: the one its <c>USE HINT</c> names, the database's where it names none, and not
/// known where it has a hint or a trace flag haruspex doesn't know. Only what the plan decides follows it: whether <c>IS NOT NULL</c>
/// folds, and whether a scalar function is inlined. Types, and what a level refuses, stay with the database's level (observed:
/// <c>Is_not_null_folds_by_the_level_a_hint_sets_even_in_a_view_and_a_function_is_inlined_by_it_only_in_the_query_itself</c>,
/// <c>Only_the_test_of_is_not_null_among_the_listed_differences_follows_a_level_hint</c>).
/// </summary>
/// <remarks>
/// A view's or function's body is read once, whoever reads it, but its <c>IS NOT NULL</c> folds by its reader's level. So where any hinted
/// statement may read a body, that body's level isn't known. Which bodies those are is an over-approximation by name, as
/// <see cref="ClrCallers"/> is: a statement reads what it names, in any part of a name, and what that names. Two names are one here where
/// binding takes them for one. A name it can't settle, and a body the source doesn't hold (an encrypted view's), need no mark: what a
/// statement reads through either is unknown already.
/// </remarks>
/// <param name="model">The model.</param>
/// <param name="queries">The query files, whose statements may be hinted too.</param>
internal sealed class QueryLevels(DatabaseModel model, IReadOnlyList<QueryFile> queries)
{
    // cspell:disable (the server's names for its hints)
    private const string LevelHint = "QUERY_OPTIMIZER_COMPATIBILITY_LEVEL_";
    private const string NoInlining = "DISABLE_TSQL_SCALAR_UDF_INLINING";

    /// <summary>
    /// The other hints and trace flags seen to change nothing that folds (observed:
    /// <c>Only_the_level_hints_and_the_one_against_inlining_change_what_folds</c>).
    /// </summary>
    private static readonly HashSet<string> Harmless = new(StringComparer.OrdinalIgnoreCase)
    {
        "ASSUME_FIXED_MAX_SELECTIVITY_FOR_REGEXP", "ASSUME_FIXED_MIN_SELECTIVITY_FOR_REGEXP", "ASSUME_FULL_INDEPENDENCE_FOR_FILTER_ESTIMATES",
        "ASSUME_JOIN_PREDICATE_DEPENDS_ON_FILTERS", "ASSUME_MIN_SELECTIVITY_FOR_FILTER_ESTIMATES", "ASSUME_PARTIAL_CORRELATION_FOR_FILTER_ESTIMATES",
        "DISABLE_BATCH_MODE_ADAPTIVE_JOINS", "DISABLE_BATCH_MODE_MEMORY_GRANT_FEEDBACK", "DISABLE_CE_FEEDBACK", "DISABLE_DEFERRED_COMPILATION_TV",
        "DISABLE_DOP_FEEDBACK", "DISABLE_INTERLEAVED_EXECUTION_TVF", "DISABLE_MEMORY_GRANT_FEEDBACK_PERSISTENCE", "DISABLE_OPTIMIZED_NESTED_LOOP",
        "DISABLE_OPTIMIZED_PLAN_FORCING", "DISABLE_OPTIMIZER_ROWGOAL", "DISABLE_PARAMETER_SNIFFING", "DISABLE_ROW_MODE_MEMORY_GRANT_FEEDBACK",
        "DISALLOW_BATCH_MODE", "ENABLE_HIST_AMENDMENT_FOR_ASC_KEYS", "ENABLE_QUERY_OPTIMIZER_HOTFIXES", "FORCE_DEFAULT_CARDINALITY_ESTIMATION",
        "FORCE_LEGACY_CARDINALITY_ESTIMATION", "QUERY_PLAN_PROFILE",
        "2312", "4136", "4137", "4138", "4139", "4199", "9471", "9472", "9476", "9481",
    };

    // cspell:enable
    private readonly Lazy<(Dictionary<TSqlFragment, QueryLevel> Hinted, HashSet<SourceSpan> Read)> found = new(() => Find(model, queries));

    /// <summary>The level a CASE or IIF, <paramref name="at"/>, in <paramref name="body"/> folds <c>IS NOT NULL</c> by: its reader's.</summary>
    public QueryLevel Folding(TSqlFragment at, SourceSpan body) =>
        found.Value.Hinted.TryGetValue(at, out var hinted) ? hinted
        : found.Value.Read.Contains(body) ? new QueryLevel(null, "a query whose hints may set another level reads this")
        : new QueryLevel(model.CompatibilityLevel);

    /// <summary>The level <paramref name="call"/> is inlined by: its own statement's, whoever reads the body it is in.</summary>
    public QueryLevel Inlining(FunctionCall call) => found.Value.Hinted.TryGetValue(call, out var hinted) ? hinted : new QueryLevel(model.CompatibilityLevel);

    private static (Dictionary<TSqlFragment, QueryLevel>, HashSet<SourceSpan>) Find(DatabaseModel model, IReadOnlyList<QueryFile> queries)
    {
        var statements = new HintedStatements(model.CompatibilityLevel);
        foreach (var body in model.Procedures.Select(p => p.Body).Concat(model.Triggers.Select(t => t.Body)).Concat(model.Functions.Select(BodyOf)).OfType<SqlBody>())
            body.Statements.Accept(statements);
        foreach (var query in queries)
            query.Statements.Accept(statements);

        var read = new HashSet<SourceSpan>();
        if (!statements.Named.Any)
            return (statements.Hinted, read);

        // What the hinted statements name, then what those bodies name, until nothing more is added.
        var bodies = model.Functions.Cast<SchemaObject>().Concat(model.Views).Concat(model.Tables).Concat(model.Synonyms).ToList();
        while (bodies.RemoveAll(b => Reads(model.Names, statements.Named, b, read)) > 0)
        {
        }

        return (statements.Hinted, read);
    }

    private static ModuleBody? BodyOf(Function function) => function switch
    {
        ScalarFunction scalar => scalar.Body,
        TableFunction table => table.Body,
        _ => null,
    };

    /// <summary>Whether <paramref name="named"/> names <paramref name="definition"/>, whose own names are then added to it.</summary>
    private static bool Reads(NameComparison names, Identifiers named, SchemaObject definition, HashSet<SourceSpan> read)
    {
        if (!named.Has(definition.Name.Name, names))
            return false;
        read.Add(definition.Span);
        IEnumerable<TSqlFragment?> fragments = definition switch
        {
            InlineFunction inline => [inline.Query],
            Function function => [(BodyOf(function) as SqlBody)?.Statements],
            View view => [view.Query],
            Table table => table.Columns.Select(c => c.ComputedExpression),
            _ => [],
        };
        foreach (var fragment in fragments)
            fragment?.Accept(named);
        if (definition is Synonym synonym)
            named.Add(synonym.For.Name);
        return true;
    }

    /// <summary>Reads the hints of each statement: what its level is, for each expression whose folding follows it, and every name in it.</summary>
    private sealed class HintedStatements(int? database) : TSqlFragmentVisitor
    {
        public Dictionary<TSqlFragment, QueryLevel> Hinted { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>The names in statements whose level may not be the database's.</summary>
        public Identifiers Named { get; } = new();

        public override void Visit(StatementWithCtesAndXmlNamespaces node)
        {
            if (LevelOf(node.OptimizerHints) is not { } level)
                return;
            node.Accept(new Expressions(e => Hinted[e] = level));
            if (level.Level is null || level.Level != database)
                node.Accept(Named);
        }

        // cspell:disable (ScriptDom's names)
        private QueryLevel? LevelOf(IList<OptimizerHint> hints)
        {
            var names = hints.OfType<UseHintList>().SelectMany(h => h.Hints).Select(h => h.Value)
                .Concat(hints.OfType<LiteralOptimizerHint>().Where(h => h.HintKind == OptimizerHintKind.QueryTraceOn).Select(h => h.Value.Value))
                // cspell:enable
                .Where(h => !Harmless.Contains(h))
                .ToList();
            if (names.Count == 0)
                return null;
            var level = new QueryLevel(database);
            foreach (var name in names)
            {
                if (name.Equals(NoInlining, StringComparison.OrdinalIgnoreCase))
                {
                    level = level with { NeverInlines = true };
                }
                else if (name.StartsWith(LevelHint, StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(name.AsSpan(LevelHint.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var hinted))
                {
                    level = level with { Level = hinted, Why = $"the query's hint sets it to {hinted.ToString(CultureInfo.InvariantCulture)}" };
                }
                else
                {
                    return new QueryLevel(null, $"haruspex doesn't know what the query's hint {name} does to it");
                }
            }

            return level;
        }
    }

    private sealed class Expressions(Action<TSqlFragment> found) : TSqlFragmentVisitor
    {
        public override void Visit(CaseExpression node) => found(node);

        public override void Visit(IIfCall node) => found(node);

        public override void Visit(FunctionCall node) => found(node);
    }

    /// <summary>Collects the value of every identifier a walk of a tree meets.</summary>
    private sealed class Identifiers : TSqlFragmentVisitor
    {
        private readonly HashSet<string> found = new(NameComparison.Folded);

        /// <summary>Those not all ASCII, which alone may be the same as a name that isn't one of <see cref="found"/>, by their accents.</summary>
        private readonly HashSet<string> accented = new(StringComparer.Ordinal);

        /// <summary>Every one, as written.</summary>
        private readonly HashSet<string> written = new(StringComparer.Ordinal);

        public bool Any => found.Count > 0;

        public void Add(string name)
        {
            found.Add(name);
            written.Add(name);
            if (!Ascii.IsValid(name))
                accented.Add(name);
        }

        /// <summary>Whether one of the names is <paramref name="name"/>, as the database compares <paramref name="names"/>.</summary>
        public bool Has(string name, NameComparison names) =>
            found.Contains(name) || (Ascii.IsValid(name) ? accented : written).Any(f => names.Compare(f, name) == NameMatch.Same);

        public override void Visit(Identifier node) => Add(node.Value);
    }
}
