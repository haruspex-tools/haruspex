using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// An object that <c>sp_rename</c>, <c>sp_changeobjectowner</c> or <c>ALTER SCHEMA … TRANSFER</c> renames or moves: what was claimed of it,
/// and of what then has its name, is unknown, and the reason names the statement and its place. The server's answers are observed by
/// RenamedObjectObservationTests.
/// </summary>
public class RenamedObjectTests
{
    public static TheoryData<string> Names => [.. RenameCases.All.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public void What_is_said_of_a_renamed_object_is_only_what_stays_true(string name)
    {
        var one = RenameCases.All[name];

        var document = InferProcedure.Infer(one.Reader, ("a.sql", one.Script));

        Assert.Equal(one.Said, RenameCase.Say(document));
        if (one.Named is not null && one.Said.Contains("unknown", StringComparison.Ordinal))
            Assert.Contains(document.Unknowns, u => u.Reason is IrUnknownReason.Redefined or IrUnknownReason.AmbiguousProcedure or IrUnknownReason.TriggerResults && u.Detail.Contains($"{one.Named} at a.sql:", StringComparison.Ordinal));
    }
}
