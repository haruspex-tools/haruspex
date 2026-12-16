using System.Text.Json.Nodes;
using Haruspex.Ir;
using Haruspex.Schemas;

namespace Haruspex.Tests.Ir;

/// <summary>
/// The IR's records refuse, as they are built, a list of reasons the IR's schema refuses: by the constructor and by <c>with</c>
/// alike, so such a record can't reach the writer (docs/decisions/0164-every-file-haruspex-writes-is-checked-against-its-schema.md).
/// A flag that disagrees with its reasons needs no check: each flag is read from its reasons (<see cref="IrResult.MayBeAbsent"/>,
/// <see cref="IrParameter.RefusesNull"/>). A parameter's NULL argument is one value whose cases can't disagree
/// (<c>NullArgumentTypeTests</c>).
/// </summary>
public class IrRecordRulesTests
{
    private static readonly IrType Rows = new IrArray(new IrRef("Row"));

    private static IrNullReason Reason(IrNullRule rule) => new(rule, "db/p.sql:1:1");

    [Fact]
    public void A_result_absent_for_a_reason_other_than_no_rows_is_refused_by_its_constructor()
    {
        var thrown = Assert.Throws<ArgumentException>(() => new IrResult(IrEncoding.Json, Rows, [Reason(IrNullRule.NotRun)]));

        Assert.StartsWith("IrResult.AbsentBecause can't hold a reason of the rule not-run (at db/p.sql:1:1): its reasons are of the rule no-rows only", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_result_absent_for_a_reason_other_than_no_rows_is_refused_by_with()
    {
        var result = new IrResult(IrEncoding.Json, Rows, [Reason(IrNullRule.NoRows)]);

        Assert.Throws<ArgumentException>(() => result with { AbsentBecause = [Reason(IrNullRule.Declared)] });
    }

    [Fact]
    public void A_result_missing_for_a_reason_other_than_not_run_not_in_both_or_declared_is_refused()
    {
        var result = new IrResult(IrEncoding.Rowset, Rows, []);

        var thrown = Assert.Throws<ArgumentException>(() => result with { MissingBecause = [Reason(IrNullRule.NoRows)] });

        Assert.StartsWith("IrResult.MissingBecause can't hold a reason of the rule no-rows (at db/p.sql:1:1): its reasons are of the rules not-run, not-in-both, declared only", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(3, (result with { MissingBecause = [Reason(IrNullRule.NotRun), Reason(IrNullRule.NotInBoth), Reason(IrNullRule.Declared)] }).MissingBecause.Count);
    }

    [Fact]
    public void A_parameter_accepted_for_a_reason_other_than_null_accepted_is_refused()
    {
        var thrown = Assert.Throws<ArgumentException>(() => new IrNullAccepted([Reason(IrNullRule.NoRows)]));

        Assert.StartsWith("IrNullAccepted.Because can't hold a reason of the rule no-rows (at db/p.sql:1:1): its reasons are of the rule null-accepted only", thrown.Message, StringComparison.Ordinal);
        Assert.Single(new IrNullAccepted([Reason(IrNullRule.NullAccepted)]).Because);
    }

    /// <summary>
    /// States a record can still hold, since a rule across two of its properties can't be checked as a <c>with</c> sets them one at a
    /// time, each written as the writer writes it: the schema refuses every one, so the writer's check refuses the file
    /// (<c>OwnSchemas</c>). The IR README's rules only the reader checks are held apart, by <c>IrReaderSchemaAgreementTests</c>.
    /// </summary>
    private static readonly Dictionary<string, Func<string>> Refused = new(StringComparer.Ordinal)
    {
        ["a refused default on a parameter with no default"] = () => WithParameter(p => p with { HasDefault = false, Passing = new IrPassedIn(new IrNullRefused(p.RefusedBy, defaultRefused: true)) }),
        ["an object that names one of its result sets and not another"] = () =>
        {
            var json = JsonNode.Parse(File.ReadAllText(Path.Combine(RepositoryPaths.Fixtures, "apply", "expected", "mart.customer_activity.ir.verified.json")))!;
            var results = First(json, "results", o => o["results"] is JsonArray { Count: > 1 } r && r.All(x => x?["name"] is null))["results"]!.AsArray();
            results[0]!["name"] = "first";
            return json.ToJsonString();
        },
    };

    public static TheoryData<string> RefusedByTheSchema { get; } = [.. Refused.Keys];

    [Theory]
    [MemberData(nameof(RefusedByTheSchema))]
    public void A_state_across_properties_the_records_can_hold_is_refused_by_the_writers_schema_check(string name) =>
        Assert.IsType<RuleBroken>(HaruspexSchema.Ir.Check(Refused[name]()));

    /// <summary><see cref="IrSamples.Refusing"/>, written, with its refused parameter changed by <paramref name="change"/>.</summary>
    private static string WithParameter(Func<IrParameter, IrParameter> change)
    {
        var document = IrSamples.Refusing with
        {
            Objects = [.. IrSamples.Refusing.Objects.Select(o => o.Id == "sales.get_order" ? o with { Parameters = [change(o.Parameters[0]), .. o.Parameters.Skip(1)] } : o)],
        };
        Assert.True(IrSamples.Refusing.Objects.Single(o => o.Id == "sales.get_order").Parameters[0].RefusesNull);
        return IrJsonWriter.Write(document);
    }

    /// <summary>
    /// A fold apart from a canonical match: no record can hold either now (<c>IrValueMatchTypeTests</c>), but a file can, and the
    /// schema refuses both, as the reader does (<c>IrJsonReaderTests</c>).
    /// </summary>
    public static TheoryData<string> FoldsApartFromACanonicalMatch { get; } = ["a fold given with a match that isn't canonical", "a canonical match without its fold"];

    [Theory]
    [MemberData(nameof(FoldsApartFromACanonicalMatch))]
    public void A_fold_apart_from_a_canonical_match_is_refused_by_the_schema_though_no_record_holds_it(string name) =>
        Assert.IsType<RuleBroken>(HaruspexSchema.Ir.Check(name == "a canonical match without its fold"
            ? WithValueSet(set => set.Remove("fold"))
            : WithValueSet(set => set["match"] = "exact")));

    /// <summary>A fixture's IR that holds a value set matched by a collation's fold, with the first such set changed by <paramref name="change"/>.</summary>
    private static string WithValueSet(Action<JsonObject> change)
    {
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(RepositoryPaths.Fixtures, "checks", "expected", "chk.ticket_rows.ir.verified.json")))!;
        var holder = First(json, "values", o => o["values"] is JsonObject { } v && v["fold"] is not null);
        change(holder["values"]!.AsObject());
        return json.ToJsonString();
    }

    /// <summary>The first object in <paramref name="node"/>, depth first, that has <paramref name="key"/> and satisfies <paramref name="where"/>.</summary>
    private static JsonObject First(JsonNode node, string key, Func<JsonObject, bool>? where = null)
    {
        static IEnumerable<JsonObject> All(JsonNode? n) => n switch
        {
            JsonObject o => [o, .. o.SelectMany(p => All(p.Value))],
            JsonArray a => a.SelectMany(All),
            _ => [],
        };

        return All(node).First(o => o.ContainsKey(key) && (where is null || where(o)));
    }
}
