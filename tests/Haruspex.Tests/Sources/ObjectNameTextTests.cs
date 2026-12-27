using Haruspex.SqlServer.Sources;

namespace Haruspex.Tests.Sources;

/// <summary>A name given to <c>sp_rename</c>, split as the server splits it (observed: RenamedObjectObservationTests).</summary>
public class ObjectNameTextTests
{
    public static TheoryData<string> Names => [.. SplitNames.All.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public void A_name_is_split_as_parsename_splits_it(string name)
    {
        // Where the last part is none, sp_rename refuses the name, whatever the others are.
        var expected = SplitNames.All[name];

        var parts = ObjectNameText.Parts(name);

        Assert.Equal(
            expected.EndsWith("|-", StringComparison.Ordinal) ? null : expected,
            parts is null ? null : string.Join('|', Enumerable.Repeat<string?>(null, 4 - parts.Count).Concat(parts).Select(p => p is null ? "-" : $"{{{p}}}")));
    }
}
