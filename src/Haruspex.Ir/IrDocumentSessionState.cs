namespace Haruspex.Ir;

/// <summary>
/// Where a document first holds a value of the session's state (0.38): a reason of the rule <see cref="IrNullRule.SessionState"/>;
/// or of another rule a version added alone (<see cref="FirstOf"/>: 0.39's <see cref="IrNullRule.ComputedAgain"/>). What
/// <see cref="IrDocument.HoldsSessionState"/> and <see cref="IrDocument.HoldsComputedAgain"/> ask, and where the reader says one is
/// out of place in an older document.
/// </summary>
internal static class IrDocumentSessionState
{
    /// <summary>The path of the first such reason's rule; null when there is none.</summary>
    public static string? First(IrDocument document) => FirstOf(document, IrNullRule.SessionState);

    /// <summary>The path of the first reason of <paramref name="rule"/>'s; null when there is none.</summary>
    public static string? FirstOf(IrDocument document, IrNullRule rule) =>
        IrDocumentReasons.Of(document).Where(r => r.Reason.Rule == rule).Select(r => r.Path + ".rule").FirstOrDefault();
}
