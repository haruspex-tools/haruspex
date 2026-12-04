using System.Globalization;

namespace Haruspex.Tests.Corpus;

/// <summary>What the corpus pages say of the bar: the promise, today's figures against it, and each corpus's floors.</summary>
internal static class CoverageBarPage
{
    /// <summary>The decision that sets the bar, as a link from a page in <c>docs/</c>.</summary>
    public const string Decision = "[decision 0172](decisions/0172-a-coverage-bar-that-can-t-fall-unnoticed.md)";

    /// <summary>The promise, in the sentence the pages give it.</summary>
    public static string Promise(CoverageBar bar, int corpora)
    {
        ArgumentNullException.ThrowIfNull(bar);
        var p = bar.Promised;
        return string.Create(CultureInfo.InvariantCulture,
            $"1.0 promises that haruspex types at least {p.FieldsTyped}% of fields and describes at least {p.ProceduresDescribed}% of procedures across the {N(corpora)} corpora written as applications' databases");
    }

    /// <summary>Today's figures across the corpora the promise covers, in a sentence.</summary>
    public static string Today(CorpusFigures covered)
    {
        ArgumentNullException.ThrowIfNull(covered);
        var described = covered.Procedures - covered.ProceduresNotDescribed;
        return $"Today it types {N(covered.FieldsTyped)} of {N(covered.Fields)} fields ({CoverageBar.Share(covered.FieldsTyped, covered.Fields)}) and describes {N(described)} of {N(covered.Procedures)} procedures ({CoverageBar.Share(described, covered.Procedures)}).";
    }

    /// <summary>The floors of these corpora, as a table, each row ending in a line break.</summary>
    public static string Floors(CoverageBar bar, IEnumerable<string> corpora)
    {
        ArgumentNullException.ThrowIfNull(bar);
        ArgumentNullException.ThrowIfNull(corpora);
        var table = new System.Text.StringBuilder("| Corpus | Fields typed | Procedures described | Procedures fully typed, of those that return fields |\n|---|---:|---:|---:|\n");
        foreach (var name in corpora)
        {
            var f = bar.Corpora[name][^1];
            table.Append(CultureInfo.InvariantCulture, $"| {name} | {N(f.FieldsTyped)} of {N(f.Fields)} | {N(f.ProceduresDescribed)} of {N(f.Procedures)} | {N(f.ProceduresFullyTyped)} of {N(f.ProceduresReturningFields)} |\n");
        }

        return table.ToString();
    }

    private static string N(int n) => n.ToString("N0", CultureInfo.InvariantCulture);
}
