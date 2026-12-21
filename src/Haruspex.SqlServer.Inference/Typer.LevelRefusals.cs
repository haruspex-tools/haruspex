using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// What a declared compatibility level means for a column SQL Server can't find (HAR2110, decision 0230): a construct the level
// refuses at CREATE with an error of its own may come before the column's 207, and a rowset function the level doesn't find is
// taken for an object that isn't there, which defers the statement where it comes first (decision 0231).
internal sealed partial class Typer
{
    /// <summary>
    /// REGEXP_LIKE's least level: below 170 the server refuses it at CREATE (195). It types nothing, so no claim is withdrawn for
    /// it, but a module that holds it is refused for it (decision 0231, "Left out").
    /// </summary>
    internal static LevelNeeded RegexpLikeNeeds => new(170, "195", WhenRun: false);

    /// <summary>
    /// The first construct in <paramref name="fragment"/> that <paramref name="level"/> refuses at CREATE with an error of its own
    /// (195, 10762, 102, 319 or 10753): the rows of <see cref="LevelTable"/> SQL Server refuses when it creates the module, a
    /// <c>WINDOW</c> clause no <c>OVER</c> names, and <c>REGEXP_LIKE</c>; with the level it needs. Null where there is none. A
    /// module that holds one is refused for it, before anything else (decision 0232), and never for a column it can't find.
    /// </summary>
    /// <param name="fragment">A module's body, a view's or function's query, or a query file.</param>
    /// <param name="level">The database's declared level.</param>
    internal static (string Construct, LevelNeeded Needs)? RefusedAtCreate(TSqlFragment fragment, int level)
    {
        var finder = new LevelRefusalFinder(level);
        fragment.Accept(finder);
        return finder.First;
    }

    /// <summary>
    /// Whether <paramref name="level"/> lacks the built-in rowset function <paramref name="builtIn"/> (written in upper case) and
    /// doesn't find it (208), taking it for an object that isn't there: <c>STRING_SPLIT</c> and <c>OPENJSON</c> below 130,
    /// <c>GENERATE_SERIES</c> below 160, the <c>REGEXP_</c> tables below 170.
    /// </summary>
    internal static bool NotFoundAt(string builtIn, int level) =>
        LevelTable.Any(e => e.Needs.WhenRun && level < e.Needs.Level && string.Equals(e.Construct, builtIn, StringComparison.Ordinal));

    private sealed class LevelRefusalFinder(int level) : TSqlFragmentVisitor
    {
        public (string Construct, LevelNeeded Needs)? First { get; private set; }

        public override void Visit(ScalarExpression node)
        {
            if (TypingOf(node) is { Needs: { } needs } typing)
                Refuses(typing.Function.Name.ToUpperInvariant(), needs);
        }

        public override void Visit(FunctionCall node)
        {
            foreach (var entry in CallClauses.All)
            {
                if (entry.Needs is { } needs && entry.Present(node))
                    Refuses(entry.Written, needs);
            }

            if (node.OverClause?.WindowName is not null)
                Refuses("a window that OVER names", NamedWindowNeeds);
        }

        public override void Visit(QuerySpecification node)
        {
            if (node.WindowClause is not null)
                Refuses("WINDOW", NamedWindowNeeds);
        }

        public override void Visit(OpenJsonTableReference node)
        {
            if (node.SchemaDeclarationItems.Count > 0)
                Refuses("OPENJSON WITH", OpenJsonWithNeeds);
        }

        public override void Visit(AIGenerateFixedChunksTableReference node)
        {
            if (TypingByFunction[RowsetFunctions.AiGenerateChunks].Needs is { } needs)
                Refuses("AI_GENERATE_CHUNKS", needs);
        }

        public override void Visit(RegexpLikePredicate node) => Refuses("REGEXP_LIKE", RegexpLikeNeeds);

        private void Refuses(string what, LevelNeeded needs)
        {
            if (First is null && !needs.WhenRun && level < needs.Level)
                First = (what, needs);
        }
    }
}
