using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A <c>WITH</c> in a definition that names a CTE twice, or names two the collation may take for one (<see cref="CommonTables"/>).
/// SQL Server compiles a view's or function's whole definition at CREATE and refuses one with such a <c>WITH</c> (239), wherever it
/// stands, after a <c>RETURN</c> too (observed: <c>A_view_or_inline_function_whose_with_names_a_cte_twice_is_refused_at_create</c>,
/// <c>A_function_or_procedure_whose_body_names_a_cte_twice_is_refused_at_create</c>), so the object never exists, and nothing that reads it is
/// typed: a view's or table function's columns aren't listed, as a view's whose columns aren't each named once aren't (4506). A
/// query file is refused when it runs, since <c>sp_executesql</c> compiles the whole text first
/// (<c>A_query_file_whose_with_names_a_cte_twice_after_a_return_returns_nothing</c>).
/// </summary>
/// <param name="At">The CTE whose name an earlier one's is, or may be.</param>
/// <param name="Why">Why, as <see cref="CommonTables.Repeated"/> gives it.</param>
/// <param name="Refused">Whether the collation surely takes the two for one, so that SQL Server refuses the definition.</param>
public sealed record RepeatedCte(CommonTableExpression At, string Why, bool Refused)
{
    /// <summary>The first <c>WITH</c> in <paramref name="definition"/> that names a CTE twice, or may; null when there is none.</summary>
    /// <param name="definition">A view's query, a function's body, or any part of a definition.</param>
    /// <param name="names">How the database compares names.</param>
    public static RepeatedCte? In(TSqlFragment? definition, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (definition is null)
            return null;
        var finder = new Finder(names);
        definition.Accept(finder);
        return finder.Found;
    }

    /// <summary>What <paramref name="with"/> repeats, or may; null when it names each CTE once.</summary>
    /// <param name="with">A statement's <c>WITH</c>.</param>
    /// <param name="names">How the database compares names.</param>
    public static RepeatedCte? Of(WithCtesAndXmlNamespaces? with, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (with is null || CommonTables.Repeated(with, names) is not var (at, why))
            return null;

        // The earlier CTE CommonTables compared it with: the first whose name isn't surely another.
        var later = at.ExpressionName.Value;
        var earlier = with.CommonTableExpressions.TakeWhile(c => !ReferenceEquals(c, at)).First(c => names.Compare(c.ExpressionName.Value, later) != NameMatch.Different);
        return new RepeatedCte(at, why, names.Compare(earlier.ExpressionName.Value, later) == NameMatch.Same);
    }

    /// <summary>
    /// The reason what reads the object isn't typed, naming it, since each read reports it where it reads, and saying what to do. A
    /// pair the collation surely takes for one is refused, and renaming one of the two is the remedy. A pair it may take for one is
    /// not said to be refused: names of ASCII characters that differ in more than case and trailing spaces are two under every
    /// collation the comparison models, so renaming settles it there (trailing spaces are ignored under every collation: <c>a</c>
    /// and <c>[a ]</c> are one); under one it doesn't model, no names are settled, and no remedy is given.
    /// </summary>
    /// <param name="name">The object's name, or a query file's path.</param>
    /// <param name="refusal">What the refusal means for it, such as <c>the view cannot be created</c>.</param>
    /// <param name="names">How the database compares names.</param>
    public string Detail(string name, string refusal, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (Refused)
            return $"{name}: {Why}, so {refusal}; rename one of the two.";

        // Two plain ASCII names unsettled: a collation the comparison doesn't model, where renaming settles nothing.
        return names.Compare("a", "b") == NameMatch.Unsure
            ? $"{name}: {Why}."
            : $"{name}: {Why}; rename one so that the two are names of ASCII characters that differ in more than case and trailing spaces.";
    }

    /// <summary>Finds the first <c>WITH</c> that repeats a name, or may, in the order the text is written.</summary>
    private sealed class Finder(NameComparison names) : TSqlFragmentVisitor
    {
        public RepeatedCte? Found { get; private set; }

        public override void Visit(WithCtesAndXmlNamespaces node) => Found ??= Of(node, names);
    }
}
