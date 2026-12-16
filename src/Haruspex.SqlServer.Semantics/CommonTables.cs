using System.Text;
using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A <c>WITH</c> that names a CTE twice, which SQL Server refuses (error 239, observed:
/// <c>A_with_that_names_a_cte_twice_is_refused</c>), so no statement with one is ever run, and none is typed: each reader of a
/// <c>WITH</c> asks here first rather than letting one of the two win. Two names are one as the database's collation compares them,
/// which isn't always known, and a <c>WITH</c> whose names may or may not be one isn't typed either.
/// </summary>
/// <remarks>
/// <para>
/// What was observed (<c>A_with_that_names_a_cte_twice_is_refused</c>): trailing spaces count for nothing (<c>a</c> and
/// <c>[a ]</c> are refused under every collation); <c>a</c> and <c>A</c> are refused where the collation ignores case and are two
/// CTEs where it counts it; and under <c>_AI</c>, <c>a</c> and <c>á</c> are refused.
/// </para>
/// <para>
/// So a pair the same as written but for trailing spaces is refused. A pair of ASCII names alone that differ only in case is refused
/// under a collation known to ignore case, and is unsettled otherwise. Under a collation that counts case they are two CTEs, but
/// every lookup of a CTE ignores case, so it would bind the wrong one: the reader is unknown until lookups follow the collation. A
/// pair with a character outside ASCII that isn't the same as written is unsettled, since such a character may stand for others
/// (<c>á</c> is <c>a</c> under <c>_AI</c>). So is every pair not the same as written under a collation whose ASCII names compare by
/// more than case (<see cref="NotPlain"/>) or one haruspex doesn't know.
/// </para>
/// <para>
/// This rule is the CTE case of comparing two names under the database's collation. When one comparison of names serves every
/// lookup, it moves there: a pair it calls the same is refused, one it calls unsettled is unknown, and one it calls different is two
/// CTEs, bound apart.
/// </para>
/// </remarks>
public static class CommonTables
{
    /// <summary>
    /// The designators, with their version, of the collations under which names of ASCII characters alone compare by more than case:
    /// <c>ch</c> is one letter in Czech, Turkish keeps <c>i</c> apart from <c>I</c>, and <c>v</c> is <c>w</c> under Finnish_Swedish.
    /// </summary>
    private static readonly HashSet<string> NotPlain = new(StringComparer.OrdinalIgnoreCase)
    {
        "Albanian_100", "Azeri_Cyrillic_100", "Azeri_Latin_100", "Bosnian_Latin_100", "Breton_100", "Corsican_100", "Croatian",
        "Croatian_100", "Czech", "Czech_100", "Danish_Greenlandic_100", "Danish_Norwegian", "Estonian", "Estonian_100",
        "Finnish_Swedish", "Finnish_Swedish_100", "Frisian_100", "Hungarian", "Hungarian_100", "Maori_100", "Mapudungan_100",
        "SQL_Croatian_CP1250", "SQL_Czech_CP1250", "SQL_Danish_Pref_CP1", "SQL_Hungarian_CP1250", "SQL_Latin1_General_CP1254",
        "SQL_Slovak_CP1250", "Serbian_Cyrillic_100", "Serbian_Latin_100", "Slovak", "Slovak_100", "Traditional_Spanish",
        "Traditional_Spanish_100", "Turkish", "Turkish_100", "Uighur_100", "Upper_Sorbian_100", "Vietnamese", "Vietnamese_100",
        "Welsh_100",
    };

    private enum Rule
    {
        /// <summary>ASCII names are one ignoring the case of ASCII letters.</summary>
        IgnoringCase,

        /// <summary>ASCII names are one as they are, but every CTE lookup ignores case.</summary>
        ByCase,

        /// <summary>ASCII names that differ only in case may or may not be one.</summary>
        CaseNotKnown,

        /// <summary>Names that aren't the same as written may or may not be one.</summary>
        NotModelled,
    }

    /// <summary>
    /// The first CTE of <paramref name="with"/> whose name an earlier one's is, or may be, under <paramref name="collation"/>, and why
    /// the statement isn't typed; null when every name is its own.
    /// </summary>
    /// <param name="with">The statement's <c>WITH</c>.</param>
    /// <param name="collation">The database's collation; null when it isn't known.</param>
    public static (CommonTableExpression At, string Why)? Repeated(WithCtesAndXmlNamespaces? with, string? collation)
    {
        var ctes = with?.CommonTableExpressions ?? [];
        var rule = RuleOf(collation);
        for (var i = 1; i < ctes.Count; i++)
        {
            for (var j = 0; j < i; j++)
            {
                var earlier = ctes[j].ExpressionName.Value;
                var later = ctes[i].ExpressionName.Value;
                if (Why(earlier, later, rule, collation) is { } why)
                    return (ctes[i], why);
            }
        }

        return null;
    }

    /// <summary>Why a statement whose WITH names both <paramref name="a"/> and <paramref name="b"/> isn't typed; null when every lookup tells them apart.</summary>
    private static string? Why(string a, string b, Rule rule, string? collation)
    {
        var x = a.AsSpan().TrimEnd(' ');
        var y = b.AsSpan().TrimEnd(' ');
        var ascii = Ascii.IsValid(x) && Ascii.IsValid(y);
        var caseOnly = ascii && x.Equals(y, StringComparison.OrdinalIgnoreCase);
        if (x.SequenceEqual(y) || (caseOnly && rule == Rule.IgnoringCase))
            return $"its WITH names the CTE {y} twice, which SQL Server refuses (error 239)";
        if (caseOnly && rule == Rule.ByCase)
            return $"its WITH names the CTEs {a} and {b}, which {Describe(collation)} takes for two, and CTEs whose names differ only in case are not modelled";
        if (!ascii || caseOnly || rule == Rule.NotModelled)
            return $"its WITH names the CTEs {a} and {b}, which {Describe(collation)} may take for one name, which SQL Server refuses (error 239), or for two, which is not modelled";
        return null;
    }

    private static Rule RuleOf(string? collation)
    {
        if (collation is null)
            return Rule.CaseNotKnown;
        if (!CollationCatalogue.IsKnown(collation))
            return Rule.NotModelled;
        if (collation.EndsWith("_BIN", StringComparison.OrdinalIgnoreCase) || collation.Contains("_BIN2", StringComparison.OrdinalIgnoreCase))
            return Rule.ByCase;
        var ci = collation.IndexOf("_CI_", StringComparison.OrdinalIgnoreCase);
        var cs = collation.IndexOf("_CS_", StringComparison.OrdinalIgnoreCase);
        var options = ci >= 0 ? ci : cs;
        if (options < 0 || NotPlain.Contains(collation[..options]))
            return Rule.NotModelled;
        return ci >= 0 ? Rule.IgnoringCase : Rule.ByCase;
    }

    private static string Describe(string? collation) => collation is null
        ? "a database collation that neither the project nor the config file names"
        : CollationCatalogue.IsKnown(collation) ? $"the collation {collation}" : $"the collation {collation}, which haruspex doesn't know,";
}
