using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Config;

/// <summary>
/// Each entry <see cref="IrWaysOut"/> gives for a field of a fixture is one the config file takes there (decision 0250): a kind of place
/// no one listed shows here first, as a recursive function's type did.
/// </summary>
public class WaysOutHarvestTests
{
    [Fact]
    public void Every_entry_given_for_a_fixture_s_field_is_applied()
    {
        var files = Directory.GetFiles(Path.Combine(RepositoryPaths.Root, "tests", "fixtures"), "*.ir.verified.json", SearchOption.AllDirectories);
        var applied = 0;
        var refused = new List<string>();
        foreach (var file in files)
        {
            var document = IrJsonReader.Read(File.ReadAllText(file));
            var entries = document.Types.SelectMany(t => t.Value.Fields.SelectMany(f => IrWaysOut.Of(document, t.Key, f)))
                .Concat(document.Unknowns.SelectMany(u => IrWaysOut.Of(document, u)))
                .Select(w => w.Entry).OfType<IrConfigEntry>().Where(e => e.Path is not null).Distinct();
            foreach (var entry in entries)
            {
                applied++;
                if (Refusal(document, entry) is { } why)
                    refused.Add($"{Path.GetFileName(file)}: {why}");
            }
        }

        Assert.True(applied > 100, $"Only {applied} entries were given.");
        Assert.Empty(refused);
    }

    /// <summary>Why the config file with this one entry is refused, or that the entry does nothing; null when it is taken.</summary>
    private static string? Refusal(IrDocument document, IrConfigEntry entry)
    {
        var path = new PathOverride(entry.Path!, new JsonLocation("haruspex.json", "", 1, 1))
        {
            NotNull = entry.Setting == IrOverrideSetting.NotNull,
            Imported = entry.Setting == IrOverrideSetting.Type ? new ImportedType("Known", "./known") : null,
            Why = "the data says so",
        };
        var separator = entry.Procedure.IndexOf('.', StringComparison.Ordinal);
        var name = new ObjectName(entry.Procedure[..separator], entry.Procedure[(separator + 1)..]);
        var config = new HaruspexConfig
        {
            File = "haruspex.json",
            Directory = ".",
            Procedures = [new InferredResultsOverride(name, entry.Procedure, null, [path], path.At, null)],
        };
        var outcome = ConfigApplication.Apply(document, config, [name]);
        return outcome.Diagnostics.Where(d => d.IsError || d.Code == ConfigCodes.NullableAgrees).Select(d => $"{entry.Place}: {d.Message}").FirstOrDefault();
    }
}
