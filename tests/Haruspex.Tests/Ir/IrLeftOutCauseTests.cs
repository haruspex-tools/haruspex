using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// Every key a combined document makes optional has a cause its two databases show, which is what
/// <see cref="IrFieldText.LeftOutWhateverItsValue"/> says, read from the field's sides; the cause "another of the baseline's types at
/// this place doesn't return the key" isn't recorded, but deduced from how combining makes a key optional, so it is checked here
/// against the baseline's own types. A key made optional some other way would have no cause in this list, and fails here first.
/// The pairs are those the review runs: each fixture with itself; with a baseline whose every <c>NOT NULL</c> is <c>NULL</c>
/// (<c>IS NOT NULL</c> kept), each way round; with one whose every type lacks its last key, each way round; and with one that sends
/// as null each key it leaves out when null, each way round.
/// </summary>
public class IrLeftOutCauseTests
{
    public static TheoryData<string> Fixtures { get; } = [.. Fixture.All.Select(f => f.Name)];

    /// <summary>The cause said where no side shows why: the deduction checked here.</summary>
    private const string AnotherType = "another of the baseline's types at this place doesn't return the key";

    /// <summary>The fixture's document beside each document it is combined with, as the baseline and the candidate.</summary>
    private static IEnumerable<(string How, IrDocument Baseline, IrDocument Candidate)> Pairs(Fixture fixture)
    {
        var document = fixture.Ir;
        var lacking = document with
        {
            Types = document.Types.ToDictionary(t => t.Key, t => t.Value.Fields.Count > 1 ? t.Value with { Fields = [.. t.Value.Fields.SkipLast(1)] } : t.Value, StringComparer.Ordinal),
        };
        var nullable = Nullable(fixture);

        // As if INCLUDE_NULL_VALUES were added to every FOR JSON: each key left out when null is sent as null instead.
        var sent = document with
        {
            Types = document.Types.ToDictionary(t => t.Key, t => t.Value with { Fields = [.. t.Value.Fields.Select(f => f.Presence == IrPresence.OmittedWhenNull ? f with { Presence = IrPresence.Always } : f)] }, StringComparer.Ordinal),
        };
        yield return ("with itself", document, document);
        yield return ("with a baseline lacking a key", lacking, document);
        yield return ("with a candidate lacking a key", document, lacking);
        yield return ("with a baseline whose NOT NULL is NULL", nullable, document);
        yield return ("with a candidate whose NOT NULL is NULL", document, nullable);
        yield return ("with a baseline that sends null where it left the key out", sent, document);
        yield return ("with a candidate that sends null where it left the key out", document, sent);
    }

    /// <summary>The fixture's document inferred again with every <c>NOT NULL</c> of its SQL but <c>IS NOT NULL</c> made <c>NULL</c>.</summary>
    private static IrDocument Nullable(Fixture fixture)
    {
        using var folder = new TempDirectory();
        foreach (var file in Directory.GetFiles(fixture.Database, "*", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            if (file.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
                text = Regex.Replace(text, @"(?<!\bIS\s+)\bNOT\s+NULL\b", "NULL", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
            folder.File(Path.GetRelativePath(fixture.Database, file), text);
        }

        var config = fixture.Config is { } path ? ConfigReader.Read(path).Expected() : null;
        var project = SqlProject.Load(folder.Path, config?.Collation, config?.Descriptions);
        return config is null ? project.Infer(project.Procedures).Expected() : project.Infer(project.Procedures, config).Expected();
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Every_key_a_combined_fixture_makes_optional_has_a_cause_its_databases_show(string name)
    {
        foreach (var (how, baseline, candidate) in Pairs(Fixture.Named(name)))
        {
            var combined = IrCombination.Of(baseline, candidate, new IrFitOptions()).Document;
            var unexplained = Unexplained(baseline, candidate, combined);
            Assert.True(unexplained.Count == 0, $"{name} {how}:\n{string.Join("\n", unexplained)}");
        }
    }

    [Fact]
    public void The_check_finds_a_key_made_optional_some_other_way()
    {
        // As if combining made a key optional that every type of both always sends: its sides say always, and the baseline has
        // no type at that place without the key, so no cause in the list holds.
        const string Procedure = "CREATE PROCEDURE shop.order_note AS SELECT o.order_id, o.note FROM shop.customer_order AS o;";
        var document = Infer(Procedure);
        var candidate = Infer(Procedure.Replace("o.note", "o.note, o.placed_at", StringComparison.Ordinal));
        var combined = IrCombination.Of(document, candidate, new IrFitOptions()).Document;
        var (name, type) = combined.Types.Single();
        var planted = combined with
        {
            Types = new Dictionary<string, IrObjectType>(StringComparer.Ordinal)
            {
                [name] = type with
                {
                    Fields = [.. type.Fields.Select(f => f.Name == "note" ? f with { Presence = IrPresence.Optional, Sides = new IrBothSides(IrFieldSide.Of(f), IrFieldSide.Of(f)) } : f)],
                },
            },
        };

        Assert.Empty(Unexplained(document, candidate, combined));
        Assert.Equal(["note"], Unexplained(document, candidate, planted).Select(u => u.Split(' ')[1].TrimEnd(':')));
    }

    private static IrDocument Infer(string procedures) => InferProcedure.Infer(
        "shop.*",
        ("tables.sql", "CREATE TABLE shop.customer_order (order_id int NOT NULL PRIMARY KEY, note nvarchar(40) NULL, placed_at datetime2(0) NOT NULL);"),
        ("procedures.sql", procedures));

    /// <summary>
    /// Each optional key of <paramref name="combined"/> that none of the causes holds for, as "type key: why not", read from the two
    /// documents it was combined from: its sides missing one database's field, or saying it may be left out, or one leaving it out
    /// when null beside one sending null; with no sides, a field of either that is optional itself; or else a type of the
    /// baseline's met at the same place in some result that doesn't return the key, which is what the deduced cause says.
    /// </summary>
    internal static List<string> Unexplained(IrDocument baseline, IrDocument candidate, IrDocument combined)
    {
        var met = Met(baseline, combined);
        var unexplained = new List<string>();
        foreach (var (name, type) in combined.Types)
        {
            var places = met.GetValueOrDefault(name) ?? [];
            foreach (var field in type.Fields.Where(f => f.Presence == IrPresence.Optional))
            {
                var key = field.Name ?? "(unnamed)";
                var cause = IrFieldText.LeftOutWhateverItsValue(combined, field);
                var own = candidate.Types.TryGetValue(name, out var mine) ? Same(mine, field) : null;
                var lacking = places.Where(b => Same(baseline.Types[b], field) is null).ToList();
                var explained = field.Sides switch
                {
                    null => own?.Presence == IrPresence.Optional || places.Any(b => Same(baseline.Types[b], field)?.Presence == IrPresence.Optional)
                        || (baseline.Types.TryGetValue(name, out var theirs) && Same(theirs, field)?.Presence == IrPresence.Optional),
                    IrBaselineOnly => own is null,
                    IrCandidateOnly => own is not null,
                    IrBothSides { Baseline: var b, Candidate: var c } when b.Presence == IrPresence.Optional || c.Presence == IrPresence.Optional => true,
                    IrBothSides { Baseline: var b, Candidate: var c } when Mismatched(b, c) || Mismatched(c, b) => true,
                    IrBothSides => lacking.Count > 0,
                };
                if (!explained)
                    unexplained.Add($"{name} {key}: no cause holds; explain would say \"{cause}\"");
                else if (cause.Contains(AnotherType, StringComparison.Ordinal) && lacking.Count == 0)
                    unexplained.Add($"{name} {key}: says \"{AnotherType}\", but every type of the baseline's at its place returns it");
            }
        }

        return unexplained;

        static bool Mismatched(IrFieldSide leftOut, IrFieldSide sent) =>
            leftOut.Presence == IrPresence.OmittedWhenNull && sent.Presence == IrPresence.Always && sent.NullableBecause.Count > 0;
    }

    /// <summary>The field of <paramref name="type"/> that is <paramref name="field"/>'s key: by name, or for a column without a name, by its place among them.</summary>
    private static IrField? Same(IrObjectType type, IrField field) =>
        field.Name is { } key ? type.Fields.FirstOrDefault(f => f.Name == key) : type.Fields.Any(f => f.Unnamed) ? type.Fields.First(f => f.Unnamed) : null;

    /// <summary>
    /// For each object type of <paramref name="combined"/>, the baseline's object types met at the same place as it in some result:
    /// the same result of the same object, then the same key, through every type each refers to.
    /// </summary>
    private static Dictionary<string, HashSet<string>> Met(IrDocument baseline, IrDocument combined)
    {
        var met = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var seen = new HashSet<(string, string)>();
        foreach (var obj in combined.Objects)
        {
            var before = baseline.Objects.FirstOrDefault(o => o.Id == obj.Id);
            foreach (var (now, was) in (obj.Results ?? []).Zip(before?.Results ?? []))
                Align(now.Type, was.Type);
        }

        return met;

        void Align(IrType now, IrType was)
        {
            var names = IrTypeTree.References(now).Where(combined.Types.ContainsKey).ToList();
            var theirs = IrTypeTree.References(was).Where(baseline.Types.ContainsKey).ToList();
            foreach (var name in names)
            {
                var set = met.TryGetValue(name, out var found) ? found : met[name] = new HashSet<string>(StringComparer.Ordinal);
                set.UnionWith(theirs);
            }

            foreach (var name in names)
            {
                foreach (var other in theirs.Where(o => seen.Add((name, o))))
                {
                    foreach (var field in combined.Types[name].Fields.Where(f => f.Name is not null))
                    {
                        if (baseline.Types[other].Fields.FirstOrDefault(f => f.Name == field.Name) is { } old)
                            Align(field.Type, old.Type);
                    }
                }
            }
        }
    }
}
