using Haruspex.Ir;
using Haruspex.Schemas;
using Haruspex.Tests.Schemas;

namespace Haruspex.Tests.Ir;

/// <summary>
/// One type of the candidate's that meets two or more of the baseline's: here a procedure whose baseline returns rows of another
/// shape from each branch, where the candidate returns one, so its row type must accept the rows of every branch. Each field's
/// candidate side is the candidate's own field, and its baseline side holds what every baseline type that returns the key gives.
/// </summary>
public partial class IrCombinationTests
{
    private const string OneRow = "CREATE PROCEDURE shop.get_order @mode int AS SELECT o.order_id, o.status, o.note FROM shop.orders AS o;";

    /// <summary>A field's claims: whether the key is there, why its value may be null, and its SQL type.</summary>
    private static (IrPresence, string, string?) Claims(IrField field) =>
        (field.Presence, Rules(field.NullableBecause), (field.Type as IrScalar)?.Sql);

    private static string Rules(IEnumerable<IrNullReason> reasons) => string.Join(", ", reasons.Select(r => r.Rule));

    /// <summary>A side as each test states it: whether that database sends the key, why null, its SQL type and its columns.</summary>
    private static (IrPresence, string, string?, string)? Side(IrFieldSide? side) =>
        side is null ? null : (side.Presence, Rules(side.NullableBecause), side.Sql, string.Join(", ", side.From.Select(c => c.Column)));

    private static ((IrPresence, string, string?, string)? Baseline, (IrPresence, string, string?, string)? Candidate) Sides(IrField field) =>
        field.Sides switch
        {
            null => (null, null),
            IrBothSides both => (Side(both.Baseline), Side(both.Candidate)),
            IrBaselineOnly only => (Side(only.Baseline), null),
            IrCandidateOnly only => (null, Side(only.Candidate)),
            _ => throw new InvalidOperationException("a case IrFieldSides doesn't have"),
        };

    /// <summary>The combined document passes the IR's schema and reads back as it was written, sides and all.</summary>
    private static void WritesAndReadsBack(IrCombined combined)
    {
        var json = IrJsonWriter.Write(combined.Document);
        Assert.Empty(SchemaErrors.Of(HaruspexSchema.Ir, json));
        Assert.Equal(combined.Document, IrJsonReader.Read(json));
    }

    [Fact]
    public void A_type_that_meets_two_of_the_baseline_s_keeps_the_candidate_s_own_side_and_the_baseline_s_of_each_key()
    {
        // Before, { order_id, status } or { order_id, customer } by @mode; after, { order_id, status, note } always.
        var baseline = Infer("""
            CREATE PROCEDURE shop.get_order @mode int AS
            IF @mode = 1 SELECT o.order_id, o.status FROM shop.orders AS o
            ELSE SELECT o.order_id, o.customer FROM shop.orders AS o;
            """);
        var candidate = Infer(OneRow);

        var combined = Combine(baseline, candidate);

        var order = Field(combined.Document, "shop.get_order", "order_id");
        Assert.Equal((IrPresence.Always, "", "int"), Claims(order));
        Assert.Null(order.Sides);

        // Both return status, so it has both sides; the second branch doesn't, so the combined key may be left out.
        var status = Field(combined.Document, "shop.get_order", "status");
        Assert.Equal((IrPresence.Optional, "", "varchar(10)"), Claims(status));
        Assert.Equal(
            ((IrPresence.Always, "", "varchar(10)", "shop.orders.status"), (IrPresence.Always, "", "varchar(10)", "shop.orders.status")),
            Sides(status));

        var note = Field(combined.Document, "shop.get_order", "note");
        Assert.Equal((IrPresence.Optional, "NullableColumn", "nvarchar(200)"), Claims(note));
        Assert.Equal((null, (IrPresence.Always, "NullableColumn", "nvarchar(200)", "shop.orders.note")), Sides(note));

        var customer = Field(combined.Document, "shop.get_order", "customer");
        Assert.Equal((IrPresence.Optional, "", "nvarchar(50)"), Claims(customer));
        Assert.Equal(((IrPresence.Always, "", "nvarchar(50)", "shop.orders.customer"), null), Sides(customer));

        Assert.Equal(["order_id", "status", "note", "customer"], RowFields(combined.Document));
        FitsBoth(combined, baseline, candidate);
        WritesAndReadsBack(combined);
    }

    [Fact]
    public void A_type_that_meets_three_of_the_baseline_s_takes_each_key_s_baseline_side_from_every_one_that_returns_it()
    {
        var baseline = Infer("""
            CREATE PROCEDURE shop.get_order @mode int AS
            IF @mode = 1 SELECT o.order_id, o.status FROM shop.orders AS o
            ELSE IF @mode = 2 SELECT o.order_id, o.customer FROM shop.orders AS o
            ELSE SELECT o.order_id, o.status, o.note FROM shop.orders AS o;
            """);
        var candidate = Infer(OneRow);

        var combined = Combine(baseline, candidate);

        var status = Field(combined.Document, "shop.get_order", "status");
        Assert.Equal((IrPresence.Optional, "", "varchar(10)"), Claims(status));
        Assert.Equal(
            ((IrPresence.Always, "", "varchar(10)", "shop.orders.status"), (IrPresence.Always, "", "varchar(10)", "shop.orders.status")),
            Sides(status));

        // The third branch returns note as the candidate does, but the second doesn't return it.
        var note = Field(combined.Document, "shop.get_order", "note");
        Assert.Equal((IrPresence.Optional, "NullableColumn", "nvarchar(200)"), Claims(note));
        Assert.Equal(
            ((IrPresence.Always, "NullableColumn", "nvarchar(200)", "shop.orders.note"), (IrPresence.Always, "NullableColumn", "nvarchar(200)", "shop.orders.note")),
            Sides(note));

        var customer = Field(combined.Document, "shop.get_order", "customer");
        Assert.Equal((IrPresence.Optional, "", "nvarchar(50)"), Claims(customer));
        Assert.Equal(((IrPresence.Always, "", "nvarchar(50)", "shop.orders.customer"), null), Sides(customer));

        Assert.Equal(["order_id", "status", "note", "customer"], RowFields(combined.Document));
        Assert.Null(Field(combined.Document, "shop.get_order", "order_id").Sides);
        FitsBoth(combined, baseline, candidate);
        WritesAndReadsBack(combined);
    }

    [Fact]
    public void Baseline_types_that_give_a_key_another_type_give_one_side_with_no_one_SQL_type_and_every_column()
    {
        // amount is a tinyint in one branch and a decimal(10,2) in the other: no one SQL type is the baseline's.
        var baseline = Infer("""
            CREATE PROCEDURE shop.get_order @mode int AS
            IF @mode = 1 SELECT o.order_id, o.qty AS amount FROM shop.orders AS o
            ELSE SELECT o.order_id, o.total AS amount FROM shop.orders AS o;
            """);
        var candidate = Infer("CREATE PROCEDURE shop.get_order @mode int AS SELECT o.order_id, o.total AS amount FROM shop.orders AS o;");

        var combined = Combine(baseline, candidate);

        var amount = Field(combined.Document, "shop.get_order", "amount");
        Assert.Equal((IrPresence.Always, "", null), Claims(amount));
        Assert.Equal("one of number (decimal), number (uint8)", IrClaimText.Type(amount.Type));
        Assert.Equal(
            ((IrPresence.Always, "", null, "shop.orders.qty, shop.orders.total"), (IrPresence.Always, "", "decimal(10,2)", "shop.orders.total")),
            Sides(amount));
        FitsBoth(combined, baseline, candidate);
        WritesAndReadsBack(combined);
    }

    [Fact]
    public void Columns_without_a_name_only_the_baseline_returns_pair_across_its_types_and_have_only_the_baseline_s_side()
    {
        var baseline = Infer("""
            CREATE PROCEDURE shop.get_order @mode int AS
            IF @mode = 1 SELECT o.order_id, o.qty + 1 FROM shop.orders AS o
            ELSE SELECT o.order_id, o.qty * 2 FROM shop.orders AS o;
            """);
        var candidate = Infer("CREATE PROCEDURE shop.get_order @mode int AS SELECT o.order_id FROM shop.orders AS o;");

        var combined = Combine(baseline, candidate);

        var unnamed = Assert.Single(RowType(combined.Document).Fields, f => f.Unnamed);
        Assert.Equal(IrPresence.Optional, unnamed.Presence);
        var only = Assert.IsType<IrBaselineOnly>(unnamed.Sides);
        Assert.Equal(IrPresence.Always, only.Baseline.Presence);
        Assert.Equal(["shop.orders.qty"], only.Baseline.From.Select(c => c.Column));
        FitsBoth(combined, baseline, candidate);
        WritesAndReadsBack(combined);
    }

    [Fact]
    public void A_key_one_baseline_type_sends_as_null_and_another_leaves_out_when_null_leaves_its_procedure_out_and_says_so()
    {
        // FOR JSON leaves a null key out, unless INCLUDE_NULL_VALUES sends it as null: the IR's one baseline side can't say both.
        // The procedure changed: the candidate returns one array where the baseline returns two, so both of the baseline's meet
        // the candidate's one type however variants are paired.
        const string Other = "CREATE PROCEDURE shop.list_orders AS SELECT o.order_id FROM shop.orders AS o;";
        var baseline = Infer($"""
            CREATE PROCEDURE shop.get_order @mode int AS
            IF @mode = 1 SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH
            ELSE SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH, INCLUDE_NULL_VALUES;
            GO
            {Other}
            """);
        var candidate = Infer($"""
            CREATE PROCEDURE shop.get_order @mode int AS SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH;
            GO
            {Other}
            """);

        var combined = Combine(baseline, candidate);

        var finding = Assert.Single(combined.Findings);
        Assert.Equal(IrCombinationKind.SidesUnsaid, finding.Kind);
        Assert.Equal("shop.get_order", finding.Object);
        Assert.StartsWith("note is sent as null by the baseline's GetOrderRow2 and left out when null by its GetOrderRow, and the IR", finding.What, StringComparison.Ordinal);
        Assert.Equal(["shop.list_orders"], combined.Document.Objects.Select(o => o.Id));
        Assert.DoesNotContain(combined.Document.Types.Keys, k => k.StartsWith("GetOrder", StringComparison.Ordinal));
        FitsBoth(combined, baseline, candidate);
        WritesAndReadsBack(combined);
    }

    [Fact]
    public void A_procedure_unchanged_whose_own_branches_send_a_key_two_ways_is_said_with_advice_that_needs_no_change_to_deploy()
    {
        // Nothing changed, so no order of releases helps: the advice is to make the branches agree, or to go without a baseline.
        var document = Infer("""
            CREATE PROCEDURE shop.get_order @mode int AS
            IF @mode = 1 SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH
            ELSE SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH, INCLUDE_NULL_VALUES;
            """);

        var combined = Combine(document, document);

        var finding = Assert.Single(combined.Findings);
        Assert.Equal(IrCombinationKind.SidesUnsaid, finding.Kind);
        Assert.Contains("make the baseline's branches send it alike", finding.What, StringComparison.Ordinal);
        Assert.DoesNotContain("deploy the database's change first", finding.What, StringComparison.Ordinal);
        Assert.Empty(combined.Document.Objects);
    }

    [Fact]
    public void A_document_whose_own_keys_may_be_left_out_combined_with_itself_says_what_it_says()
    {
        // A key a column's declared JSON schema doesn't require is optional in one database's own document (0.28). Both give it
        // alike, so it has no sides, and none is built to find that out.
        var document = Fixture.Named("relays").Ir;
        Assert.Contains(document.Types.Values.SelectMany(t => t.Fields), f => f.Presence == IrPresence.Optional);

        var combined = Combine(document, document);

        Assert.Empty(combined.Findings);
        Assert.Equal(document with { Source = document.Source with { Baseline = document.Source } }, combined.Document);
    }

    [Theory]
    [InlineData("tariffs", new[] { "billing.get_plan_v2" })]
    [InlineData("parcels", new[] { "parcels.get_parcel", "parcels.modified_options", "parcels.parcel_feed", "parcels.routes", "parcels.staged_routes" })]
    public void A_key_optional_in_its_own_database_that_needs_a_side_leaves_its_procedure_out_and_says_so(string fixture, string[] left)
    {
        // Combined with itself, a type of rows of two shapes meets both of the baseline's, so a key only the second returns, optional
        // there, has a baseline side alone, which can't say optional at this version of the IR. On main the side was written and
        // broke the IR's schema (HAR6045), so nothing was written; now those procedures are left out and said, and the rest kept.
        var document = Fixture.Named(fixture).Ir;

        var combined = Combine(document, document);

        Assert.All(combined.Findings, f => Assert.Equal(IrCombinationKind.SidesUnsaid, f.Kind));
        Assert.All(combined.Findings, f => Assert.Contains("a key its declared JSON schema doesn't require, and a side of the IR can't yet say so: generate this procedure without a baseline until it can", f.What, StringComparison.Ordinal));
        Assert.Equal(left, combined.Findings.Select(f => f.Object).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(document.Objects.Select(o => o.Id).Except(left).Order(StringComparer.Ordinal), combined.Document.Objects.Select(o => o.Id).Order(StringComparer.Ordinal));
        FitsBoth(combined, document, document);
        WritesAndReadsBack(combined);
    }

    private static IrObjectType RowType(IrDocument document)
    {
        var result = document.Objects.Single(o => o.Id == "shop.get_order").Results![0];
        return document.Types[((IrRef)((IrArray)result.Type).Items).Name];
    }

    private static string?[] RowFields(IrDocument document) => [.. RowType(document).Fields.Select(f => f.Name)];
}
