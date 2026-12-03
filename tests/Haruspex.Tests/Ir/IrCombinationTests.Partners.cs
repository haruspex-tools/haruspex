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
    public void A_key_one_baseline_type_sends_as_null_and_another_leaves_out_when_null_has_a_baseline_side_that_may_leave_it_out()
    {
        // FOR JSON leaves a null key out, unless INCLUDE_NULL_VALUES sends it as null. The procedure changed: its second branch, the
        // one that sent note as null, is gone, so the first branch's type of the candidate's, the only one of the same keys, takes
        // both of the baseline's that return them. Together they may leave note out, or send it as null, so its baseline side says
        // optional (0.47). Before 0.47 the procedure was left out (HAR6046).
        var baseline = Infer("""
            CREATE PROCEDURE shop.get_order @mode int AS
            IF @mode = 1 SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH
            ELSE IF @mode = 2 SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH, INCLUDE_NULL_VALUES
            ELSE SELECT o.customer FROM shop.orders AS o FOR JSON PATH;
            """);
        var candidate = Infer("""
            CREATE PROCEDURE shop.get_order @mode int AS
            IF @mode = 1 SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH
            ELSE SELECT o.customer FROM shop.orders AS o FOR JSON PATH;
            """);

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Findings);
        var note = JsonField(combined.Document, "note");
        Assert.Equal((IrPresence.Optional, "NullableColumn", "nvarchar(200)"), Claims(note));
        Assert.Equal(
            ((IrPresence.Optional, "NullableColumn", "nvarchar(200)", "shop.orders.note"), (IrPresence.OmittedWhenNull, "NullableColumn", "nvarchar(200)", "shop.orders.note")),
            Sides(note));
        Assert.Equal("0.47", combined.Document.Version);
        FitsBoth(combined, baseline, candidate);
        WritesAndReadsBack(combined);
    }

    [Fact]
    public void A_procedure_whose_one_array_meets_a_baseline_that_returns_one_of_two_combines_into_one_array_that_fits_both()
    {
        // The candidate returns one array where the baseline returns one of two. Its sides can be said (0.47), and both of the
        // baseline's arrays join the candidate's, so the combined result is one array, read as null or at least one item. Each of
        // the baseline's branches is a FOR JSON query, which over no rows returns no row, so that holds of both databases. The fit
        // once bounded only a result that is one array, so it refused the baseline's union ("number of items changed from at least
        // 1 to any") and left the procedure out (HAR6033); decision 0068's amendment of 3 Dec 2026 bounds each of its arrays.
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

        Assert.Empty(combined.Findings);
        Assert.Equal(["shop.get_order", "shop.list_orders"], combined.Document.Objects.Select(o => o.Id));
        var result = combined.Document.Objects.Single(o => o.Id == "shop.get_order").Results![0];
        Assert.IsType<IrArray>(result.Type);
        Assert.Equal((1, null), (result.FewestItems, result.MostItems));
        var note = JsonField(combined.Document, "note");
        Assert.Equal((IrPresence.Optional, "NullableColumn", "nvarchar(200)"), Claims(note));
        Assert.Equal(
            ((IrPresence.Optional, "NullableColumn", "nvarchar(200)", "shop.orders.note"), (IrPresence.OmittedWhenNull, "NullableColumn", "nvarchar(200)", "shop.orders.note")),
            Sides(note));
        FitsBoth(combined, baseline, candidate);
        FitsBoth(combined, baseline, candidate, strict: true);
        WritesAndReadsBack(combined);
    }

    [Fact]
    public void A_procedure_unchanged_whose_own_branches_send_a_key_two_ways_combines_with_itself_into_itself()
    {
        // Each branch pairs with its own (0167), so no type stands for both ways. On main the first branch's type met both of the
        // baseline's, so note's baseline side said optional (0.47); before that the procedure was left out (HAR6046).
        var document = Infer("""
            CREATE PROCEDURE shop.get_order @mode int AS
            IF @mode = 1 SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH
            ELSE SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH, INCLUDE_NULL_VALUES;
            """);

        var combined = Combine(document, document);

        Assert.Empty(combined.Findings);
        Assert.Equal(document with { Source = document.Source with { Baseline = document.Source } }, combined.Document);
        Assert.Equal("0.46", combined.Document.Version);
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

    private static IrObjectType RowType(IrDocument document)
    {
        var result = document.Objects.Single(o => o.Id == "shop.get_order").Results![0];
        return document.Types[((IrRef)((IrArray)result.Type).Items).Name];
    }

    private static string?[] RowFields(IrDocument document) => [.. RowType(document).Fields.Select(f => f.Name)];

    /// <summary>The field of <c>shop.get_order</c>'s first JSON array's object type, by name.</summary>
    private static IrField JsonField(IrDocument document, string name)
    {
        // One array, or one of two where the procedure's branches return two (its first).
        var result = document.Objects.Single(o => o.Id == "shop.get_order").Results![0];
        var array = result.Type as IrArray ?? (IrArray)((IrUnion)result.Type).Variants[0];
        return document.Types[((IrRef)array.Items).Name].Fields.Single(f => f.Name == name);
    }
}
