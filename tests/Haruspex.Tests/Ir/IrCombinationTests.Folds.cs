using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// Value sets compared by canonical form under a fold that the two documents hold with different content behind one name, as two
/// versions of haruspex may observe one collation. A parameter's set can't be shown to hold under both, so the procedure is
/// refused, and the reason says the fold differs rather than that the match changed. A result's set is dropped, claiming less, and
/// the procedure is kept: a result accepts what either database returns, and without the set it claims nothing of the values.
/// </summary>
public partial class IrCombinationTests
{
    private const string Trays =
        """
        CREATE TYPE shop.tray_line AS TABLE (colour varchar(10) COLLATE Latin1_General_100_CI_AS NOT NULL CHECK (colour IN ('red', 'green', 'blue')));
        """;

    private const string LoadTray = "CREATE PROCEDURE shop.load_tray @lines shop.tray_line READONLY AS SELECT l.colour FROM @lines AS l;";

    private static IrDocument WithTrays() => InferProcedure.Infer("shop.*", ("tables.sql", Orders), ("type.sql", Trays), ("procedures.sql", LoadTray));

    /// <summary><paramref name="document"/> with one class taken out of each fold: the same names, other folds.</summary>
    private static IrDocument FoldedOtherwise(IrDocument document)
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(document))!;
        foreach (var (_, fold) in json["folds"]!.AsObject())
            fold!["classes"]!.AsObject().Remove("R");
        return IrJsonReader.Read(json.ToJsonString());
    }

    private const string FoldDiffers = "value set's fold Latin1_General_100_CI_AS.codepage holds different content in the two documents under one name (as two versions of haruspex may observe it)";

    /// <summary>
    /// Narrowing meets two sets by the fold's name alone, so this refusal is the fit check's comparison of the folds themselves
    /// (<c>IrFit.Values</c>): without it the combined column would claim the candidate's fold against the baseline's database.
    /// </summary>
    [Fact]
    public void A_table_type_s_column_under_a_fold_the_two_hold_differently_is_refused_at_the_column_saying_so()
    {
        var combined = Combine(FoldedOtherwise(WithTrays()), WithTrays());

        var finding = Assert.Single(combined.Findings);
        Assert.Equal((IrCombinationKind.Unbridgeable, "shop.load_tray", "parameters[\"@lines\"][].colour"), (finding.Kind, finding.Object, finding.Path));
        Assert.Contains(FoldDiffers, finding.What, StringComparison.Ordinal);
        Assert.DoesNotContain("match changed", finding.What, StringComparison.Ordinal);
        Assert.DoesNotContain(combined.Document.Objects, o => o.Id == "shop.load_tray");
    }

    [Fact]
    public void A_result_s_column_under_a_fold_the_two_hold_differently_is_combined_without_its_set_and_the_procedure_kept()
    {
        var tables = Edit(Orders, "status varchar(10) NOT NULL", "status varchar(10) COLLATE Latin1_General_100_CI_AS NOT NULL");
        var candidate = Infer(GetOrder, tables);
        var baseline = FoldedOtherwise(candidate);
        Assert.IsType<IrCanonicalMatch>(((IrScalar)Field(candidate, "shop.get_order", "status").Type).Facets!.Values!.Match);

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Findings);
        Assert.Null(((IrScalar)Field(combined.Document, "shop.get_order", "status").Type).Facets?.Values);
        FitsBoth(combined, baseline, candidate);
    }

    [Fact]
    public void A_table_type_s_column_under_one_fold_both_hold_alike_narrows_to_the_items_both_take()
    {
        var baseline = InferProcedure.Infer("shop.*", ("tables.sql", Orders), ("type.sql", Trays.Replace("'blue'", "'teal'", StringComparison.Ordinal)), ("procedures.sql", LoadTray));

        var combined = Combine(baseline, WithTrays());

        Assert.Empty(combined.Findings);
        var colour = (IrScalar)combined.Document.TableTypes["shop.tray_line"].Columns.Single().Type!;
        Assert.Equal(["green", "red"], colour.Facets!.Values!.Items.Select(i => i.Text));
        Assert.IsType<IrCanonicalMatch>(colour.Facets.Values.Match);
    }

    [Fact]
    public void A_scalar_parameter_under_a_fold_the_two_hold_differently_is_refused_saying_so()
    {
        var procedure = Edit(GetOrder, "@order_id int AS", "@order_id int, @state varchar(8) AS");
        var fold = new IrFold("", [new("O", "Oo"), new("S", "Ss")]);
        IrDocument WithState(IrFold stateFold) => WithParameterType(Infer(procedure), "@state", new IrScalar(IrScalarKind.String, null, "varchar(8)", new IrFacets(
            Values: new IrValueSet([new IrValue("open", IsString: true), new IrValue("shut", IsString: true)], new IrCanonicalMatch("Latin1_General_100_CI_AS.codepage", stateFold), [new IrFactSource(IrFactSourceKind.Check, "shop.ck_state")]))));

        var same = Combine(WithState(fold), WithState(fold));
        var apart = Combine(WithState(fold), WithState(fold with { Ignored = "-" }));

        Assert.Empty(same.Findings);
        var finding = Assert.Single(apart.Findings);
        Assert.Equal((IrCombinationKind.Unbridgeable, "parameters[\"@state\"]"), (finding.Kind, finding.Path));
        Assert.Contains(FoldDiffers, finding.What, StringComparison.Ordinal);
        Assert.DoesNotContain("match changed", finding.What, StringComparison.Ordinal);
    }

    [Fact]
    public void A_match_that_changes_is_still_said_as_a_match_that_changed() =>
        Assert.Equal(
            "value set's match changed from canonical (Latin1_General_100_CI_AS.codepage) to collation",
            new IrChange(IrChangeKind.ValueMatchChanged, "shop.p", "results[0][].colour", "canonical (Latin1_General_100_CI_AS.codepage)", "collation").Description);

    /// <summary><paramref name="document"/> with the type of <c>shop.get_order</c>'s parameter <paramref name="name"/> made <paramref name="type"/>.</summary>
    private static IrDocument WithParameterType(IrDocument document, string name, IrType type) => document with
    {
        Objects = [.. document.Objects.Select(o => o.Id == "shop.get_order" ? o with { Parameters = [.. o.Parameters.Select(p => p.Name == name ? p with { Type = type } : p)] } : o)],
    };
}
