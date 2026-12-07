using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// A claim declared of the candidate's results, where both list them, is kept only where the combined type still rests on it: the
/// baseline's value may be wider than the claim (an IR file written before it, or a source whose procedure couldn't take it), and
/// the widened value then holds of both databases without the claim. A claim on a key only the candidate returns holds of both,
/// since the baseline never sends it. Why: docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
/// </summary>
public partial class IrCombinationTests
{
    private const string GetOrderWithNote = "CREATE PROCEDURE shop.get_order @order_id int AS SELECT o.order_id, o.customer, o.note, o.status FROM shop.orders AS o WHERE o.order_id = @order_id;";

    /// <summary>
    /// The document of <see cref="GetOrderWithNote"/> with three claims made as the config file makes them, each in the type as
    /// well as in the overrides: <c>note</c> never null, <c>status</c>'s values exact, and <c>customer</c> of an imported type.
    /// </summary>
    private static IrDocument ClaimedInType(IrDocument document)
    {
        var row = ((IrRef)((IrArray)document.Objects.Single(o => o.Id == "shop.get_order").Results![0].Type).Items).Name;
        var fields = document.Types[row].Fields.Select(f => f.Name switch
        {
            "note" => f with { NullableBecause = [] },
            "status" => f with { Type = Exact((IrScalar)f.Type) },
            "customer" => f with { Type = new IrImport("CustomerSchema", "@app/customer") },
            _ => f,
        });
        var types = document.Types.ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal);
        types[row] = types[row] with { Fields = [.. fields] };
        return document with
        {
            Types = types,
            Overrides =
            [
                new IrOverride("shop.get_order", "results[0][].customer", IrOverrideSetting.Type, "Customers follow the customer format."),
                new IrOverride("shop.get_order", "results[0][].note", IrOverrideSetting.NotNull, "Every order has a note."),
                new IrOverride("shop.get_order", "results[0][].status", IrOverrideSetting.ExactValues, "Only these statuses are written."),
            ],
        };

        static IrScalar Exact(IrScalar scalar) =>
            scalar.Facets is { Values: { } values } facets ? scalar with { Facets = facets with { Values = values with { Match = IrValueMatch.Exact, Fold = null } } } : throw new InvalidOperationException("status has a value set");
    }

    [Fact]
    public void Claims_the_baseline_s_wider_values_take_out_of_the_combined_type_are_left_out_and_said_once_for_the_object()
    {
        // The baseline's note may be null, its statuses aren't known to be exact, and its customer is a string: the combined values
        // are the wider ones, a union for the customer, so none of the claims holds of what the baseline's database sends.
        var baseline = Infer(GetOrderWithNote);
        var candidate = ClaimedInType(Infer(GetOrderWithNote));

        var combined = Combine(baseline, candidate);

        FitsBoth(combined, baseline, candidate);
        Assert.Empty(combined.Document.Overrides);
        Assert.NotEmpty(Field(combined.Document, "shop.get_order", "note").NullableBecause);
        Assert.Equal(
            ["claims out of effect: shop.get_order results: the claims declared of its results aren't in effect where the baseline's values are wider (results[0][].customer of a declared type, where the baseline's is of another type; results[0][].note not null, where the baseline's may be null; results[0][].status with exact values, where the baseline's aren't known to be exact)"],
            combined.Findings.Select(f => f.ToString()));
    }

    [Fact]
    public void Claims_on_keys_only_the_candidate_returns_are_kept_since_the_baseline_never_sends_them()
    {
        var baseline = Infer(GetOrder);
        var candidate = ClaimedInType(Infer(GetOrderWithNote));

        var combined = Combine(baseline, candidate);

        // The status, which both return, is wider in the baseline, so only its claim goes.
        FitsBoth(combined, baseline, candidate);
        Assert.Equal(
            ["claims out of effect: shop.get_order results: the claims declared of its results aren't in effect where the baseline's values are wider (results[0][].status with exact values, where the baseline's aren't known to be exact)"],
            combined.Findings.Select(f => f.ToString()));
        Assert.Equal(["results[0][].customer", "results[0][].note"], combined.Document.Overrides.Select(o => o.Path));
        Assert.Empty(Field(combined.Document, "shop.get_order", "note").NullableBecause);
        Assert.Equal(new IrImport("CustomerSchema", "@app/customer"), Field(combined.Document, "shop.get_order", "customer").Type);
    }

    [Fact]
    public void Claims_the_baseline_s_values_bear_out_are_kept()
    {
        // The baseline took the same claims (a source read with the config file), so the combined values are the claimed ones.
        var candidate = ClaimedInType(Infer(GetOrderWithNote));

        var combined = Combine(candidate, candidate);

        Assert.Empty(combined.Findings);
        Assert.Equal(candidate.Overrides, combined.Document.Overrides);
    }

    [Fact]
    public void Set_names_only_the_baseline_s_unlisted_results_leave_out_are_said_with_the_claims()
    {
        var baseline = Infer(GetOrderDynamically);
        var listed = Infer(GetOrder);
        var candidate = listed with { Objects = [.. listed.Objects.Select(o => o with { Results = [.. o.Results!.Select(r => r with { Name = "orders" })] })] };
        var why = baseline.Unknowns.Single(u => u.Path == "results");

        var combined = Combine(baseline, candidate);

        Assert.Equal(
            [$"claims out of effect: shop.get_order results: the claims declared of its results aren't in effect (its set names), since the baseline's result sets can't be listed (dynamic-sql at {why.At}: {why.Detail.TrimEnd('.')})"],
            combined.Findings.Select(f => f.ToString()));
    }

    [Fact]
    public void Declared_results_are_said_out_of_effect_where_the_baseline_infers_its_own_and_the_claims_it_bears_out_stay()
    {
        // The release declares what the deployed procedure infers: the combined results take the baseline's inference too, so
        // "declared, not inferred" isn't true of what the deployed database returns. The field claims the combined values show stay.
        var combined = Combine(Infer(GetOrder), Declared(Infer(GetOrder)));

        Assert.DoesNotContain(combined.Document.Overrides, o => o.Setting == IrOverrideSetting.Results);
        Assert.Contains(combined.Document.Overrides, o => o.Path == "results[0][].order_id" && o.Setting == IrOverrideSetting.NotNull);
        var finding = Assert.Single(combined.Findings);
        Assert.Equal(IrCombinationKind.ClaimsWidened, finding.Kind);
        Assert.Equal(
            "the claims declared of its results aren't in effect where the baseline's values are wider (its declared results, where the baseline infers its own)",
            finding.What);
    }

    /// <summary>A caller of <see cref="GetOrder"/>, whose results are the callee's.</summary>
    private const string ShowOrder = "CREATE PROCEDURE shop.show_order AS EXEC shop.get_order @order_id = 1;";

    /// <summary>A document whose caller's results rest on its callee's declared results, as inference records the claim.</summary>
    private static IrDocument Inherited(IrDocument document) => document with
    {
        Overrides = [new IrOverride("shop.show_order", "results", IrOverrideSetting.Results, "It returns the order's id and status.") { Via = "shop.get_order" }],
    };

    [Fact]
    public void Results_a_caller_inherits_through_a_declaration_are_said_out_of_effect_where_the_baseline_infers_its_own()
    {
        // The caller's results rest on its callee's declaration in the release, and the deployed caller's on what its callee
        // infers: the combined results take the baseline's inference too, so "declared, not inferred, through" the callee isn't
        // true of what the deployed database returns.
        var baseline = Infer(GetOrder + "\nGO\n" + ShowOrder);
        var candidate = Inherited(Infer(GetOrder + "\nGO\n" + ShowOrder));

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Document.Overrides);
        Assert.Equal(
            ["claims out of effect: shop.show_order results: the claims declared of its results aren't in effect where the baseline's values are wider (its results declared through shop.get_order, where the baseline infers its own)"],
            combined.Findings.Select(f => f.ToString()));
    }

    [Fact]
    public void Results_a_caller_inherits_through_a_declaration_the_baseline_rests_on_too_are_kept()
    {
        // The deployed caller's results rest on the same declaration (an IR file written with it, or a source read with it), so the
        // combined results do too.
        var document = Inherited(Infer(GetOrder + "\nGO\n" + ShowOrder));

        var combined = Combine(document, document);

        Assert.Empty(combined.Findings);
        Assert.Equal(document.Overrides, combined.Document.Overrides);
    }
}
