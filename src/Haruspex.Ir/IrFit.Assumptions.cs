namespace Haruspex.Ir;

public static partial class IrFit
{
    /// <summary>
    /// What the config file has the tool assume of the database become another. Nothing fails for it, but a result that fits may do so by what is
    /// assumed of one and not of the other, and no change of a claim shows that.
    /// Why: docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md.
    /// </summary>
    private static void Assumed(IrDocument application, IrDocument database, List<IrFitFinding> findings)
    {
        var (was, now) = (application.Source.Assumptions, database.Source.Assumptions);
        if (was != now)
        {
            findings.Add(new IrFitFinding(
                new IrChange(IrChangeKind.AssumptionsChanged, "", "source.assumptions", IrClaimText.Assumptions(was), IrClaimText.Assumptions(now)),
                IrFitVerdict.Ignored,
                now.Any(name => !was.Contains(name)) ? "what fits may rest on what the baseline didn't assume" : "what the baseline claimed may rest on what isn't assumed now"));
        }
    }
}
