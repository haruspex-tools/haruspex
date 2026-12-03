using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// A result column without a name (IR 0.44, decision 0159): the document holds it in its place, marked unnamed and without a name;
/// a reader by name, as the mssql driver is, finds it under the key "" (<see cref="IrKeyedRow"/>); and comparing, combining and
/// fitting documents follow it by its place.
/// </summary>
public class IrUnnamedColumnTests
{
    private static readonly IrScalar Int = new(IrScalarKind.Number, IrFormat.Int32, "int");

    private static readonly IrNullReason Nulls = new(IrNullRule.NullableColumn, "shop.orders.total");

    private static IrField Named(string name, IrScalar? type = null) => new(name, type ?? Int, IrPresence.Always, []);

    private static IrField Unnamed(bool nullable = false, IrScalar? type = null) => new(null, type ?? Int, IrPresence.Always, nullable ? [Nulls] : []);

    /// <summary>A procedure whose one rowset's row has <paramref name="fields"/>.</summary>
    private static IrDocument Totals(params IrField[] fields) => new(
        new IrSource("tsql") { WrittenBy = new IrBuild("0.0.0-test") },
        [
            new IrObject("shop.order_totals", "OrderTotals", IrObjectKind.Procedure, "procedures/order_totals.sql:1:1", [],
                [new IrResult(IrEncoding.Rowset, new IrArray(new IrRef("OrderTotalsRow")), [])]),
        ],
        new Dictionary<string, IrObjectType>(StringComparer.Ordinal)
        {
            ["OrderTotalsRow"] = new([.. fields]) { Identity = new IrTypeIdentity(IrTypeOwner.Procedure, "shop.order_totals", "results[0][]") },
        },
        []);

    private static IrObjectType Row(IrDocument document) => document.Types["OrderTotalsRow"];

    // ---- the document ---------------------------------------------------------------------------------

    [Fact]
    public void An_unnamed_column_is_written_unnamed_without_a_name_and_read_back_the_same()
    {
        var document = Totals(Named("customer_id"), Unnamed(), Unnamed(nullable: true));
        var text = IrJsonWriter.Write(document);

        Assert.Contains("\"unnamed\": true", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"name\": \"\"", text, StringComparison.Ordinal);
        var read = IrJsonReader.Read(text);
        Assert.Equal(document, read);
        Assert.Equal([false, true, true], Row(read).Fields.Select(f => f.Unnamed));
    }

    [Theory]
    [InlineData("\"unnamed\": true", "\"unnamed\": false", "$.types.OrderTotalsRow.fields[1].unnamed", "is false")]
    [InlineData("\"unnamed\": true", "\"unnamed\": true, \"name\": \"orders\"", "$.types.OrderTotalsRow.fields[1].name", "is given beside \"unnamed\"")]
    [InlineData("\"unnamed\": true,", "", "$.types.OrderTotalsRow.fields[1].name", "missing")]
    public void A_field_has_a_name_or_says_it_has_none_never_both_nor_neither(string from, string to, string path, string problem)
    {
        var text = IrJsonWriter.Write(Totals(Named("customer_id"), Unnamed())).Replace(from, to, StringComparison.Ordinal);

        var refused = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(text));

        Assert.Equal(path, refused.Path);
        Assert.Contains(problem, refused.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_a_rowsets_row_may_have_an_unnamed_column()
    {
        // SQL Server refuses one wherever a name is needed: a JSON key (13605), a derived table's column (8155).
        var document = Totals(Named("customer_id"), Unnamed());
        var json = document with { Objects = [document.Objects[0] with { Results = [new IrResult(IrEncoding.Json, new IrArray(new IrRef("OrderTotalsRow")), [])] }] };

        var refused = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(IrJsonWriter.Write(json)));

        Assert.Equal("$.types.OrderTotalsRow.fields[1].unnamed", refused.Path);
    }

    [Fact]
    public void Two_unnamed_columns_are_not_two_fields_of_one_name()
    {
        var document = Totals(Unnamed(), Unnamed());

        Assert.Equal(document, IrJsonReader.Read(IrJsonWriter.Write(document)));
    }

    [Theory]
    [InlineData("results[0][][#2]")]
    [InlineData("[#12]")]
    public void A_column_is_found_by_its_place_counted_from_one(string path)
    {
        Assert.True(IrPath.TryParse(path, out var segments, out _));
        Assert.IsType<IrPathColumn>(segments[^1]);
        Assert.Equal(path, IrPath.Render(segments));
    }

    [Theory]
    [InlineData("[#0]")]
    [InlineData("[#]")]
    [InlineData("[#x]")]
    public void A_place_is_a_number_from_one(string path) => Assert.False(IrPath.TryParse(path, out _, out _));

    // ---- a reader by name -----------------------------------------------------------------------------

    [Fact]
    public void One_unnamed_column_is_the_key_empty_holding_its_value_and_nulls_in_its_place()
    {
        var row = Row(Totals(Named("customer_id"), Unnamed(nullable: true), Named("total")));

        var keyed = IrKeyedRow.Fields(row);

        Assert.Equal(["customer_id", "", "total"], keyed.Select(f => f.Name));
        Assert.Equal(Int, keyed[1].Type);
        Assert.Equal([Nulls], keyed[1].NullableBecause);
        Assert.Equal(IrKeyedFold.One, IrKeyedRow.Unnamed(row)!.Value.Fold);
    }

    [Fact]
    public void Several_whose_first_is_never_null_are_a_tuple_in_order_each_with_its_nulls()
    {
        var text = new IrScalar(IrScalarKind.String, null, "varchar(1)");
        var row = Row(Totals(Named("customer_id"), Unnamed(), Named("total"), Unnamed(nullable: true, type: text)));

        var keyed = IrKeyedRow.Fields(row);

        Assert.Equal(["customer_id", "", "total"], keyed.Select(f => f.Name));
        var tuple = Assert.IsType<IrTuple>(keyed[1].Type);
        Assert.Equal([new IrElement(Int, []), new IrElement(text, [Nulls])], tuple.Items);
        Assert.False(keyed[1].Nullable);
        Assert.Equal([2, 4], IrKeyedRow.Unnamed(row)!.Value.Positions);
    }

    [Fact]
    public void Several_whose_first_may_be_null_are_unknown_since_the_driver_drops_a_leading_null()
    {
        var row = Row(Totals(Unnamed(nullable: true), Unnamed()));

        var keyed = Assert.Single(IrKeyedRow.Fields(row));

        Assert.Equal(new IrUnknownType(IrUnknownReason.UnnamedColumn), keyed.Type);
        Assert.Equal(IrKeyedFold.Varies, IrKeyedRow.Unnamed(row)!.Value.Fold);
        Assert.Contains("give each an alias", IrKeyedRow.Explanation(IrKeyedRow.Unnamed(row)!.Value), StringComparison.Ordinal);
    }

    [Fact]
    public void A_row_without_unnamed_columns_is_its_own_fields()
    {
        var row = Row(Totals(Named("customer_id"), Named("total")));

        Assert.Null(IrKeyedRow.Unnamed(row));
        Assert.Equal(row.Fields, IrKeyedRow.Fields(row));
    }

    // ---- comparing, combining, fitting ----------------------------------------------------------------

    [Fact]
    public void Aliasing_an_unnamed_column_is_a_change_of_its_name_at_its_place()
    {
        var before = Totals(Named("customer_id"), Unnamed());
        var after = Totals(Named("customer_id"), Named("orders"));

        Assert.Equal(["shop.order_totals results[0][].orders: now named orders, where it had no name"], IrComparison.Compare(before, after).Select(c => c.ToString()));
        Assert.Equal(["shop.order_totals results[0][][#2]: no longer named orders: it has no name"], IrComparison.Compare(after, before).Select(c => c.ToString()));
    }

    [Fact]
    public void An_unnamed_columns_change_is_said_at_its_place()
    {
        var before = Totals(Named("customer_id"), Unnamed());
        var after = Totals(Named("customer_id"), Unnamed(nullable: true));

        var change = Assert.Single(IrComparison.Compare(before, after));

        Assert.Equal(IrChangeKind.BecameNullable, change.Kind);
        Assert.Equal("results[0][][#2]", change.Path);
    }

    [Fact]
    public void An_unnamed_column_added_or_removed_is_said_at_its_place()
    {
        var before = Totals(Named("customer_id"));
        var after = Totals(Named("customer_id"), Unnamed());

        Assert.Equal([(IrChangeKind.FieldAdded, "results[0][][#2]")], IrComparison.Compare(before, after).Select(c => (c.Kind, c.Path)));
        Assert.Equal([(IrChangeKind.FieldRemoved, "results[0][][#2]")], IrComparison.Compare(after, before).Select(c => (c.Kind, c.Path)));
    }

    [Fact]
    public void Two_databases_with_as_many_unnamed_columns_combine_them_in_order()
    {
        var baseline = Totals(Named("customer_id"), Unnamed(), Unnamed());
        var candidate = Totals(Named("customer_id"), Unnamed(nullable: true), Unnamed());

        var combined = IrCombination.Of(baseline, candidate, new IrFitOptions());

        Assert.Empty(combined.Findings);
        var fields = Row(combined.Document).Fields;
        Assert.Equal([false, true, true], fields.Select(f => f.Unnamed));
        Assert.True(fields[1].Nullable);
        Assert.All(fields, f => Assert.Equal(IrPresence.Always, f.Presence));
    }

    [Fact]
    public void Unnamed_columns_only_one_database_has_may_be_left_out()
    {
        var baseline = Totals(Named("customer_id"));
        var candidate = Totals(Named("customer_id"), Unnamed());

        var combined = IrCombination.Of(baseline, candidate, new IrFitOptions());

        var unnamed = Assert.Single(Row(combined.Document).Fields, f => f.Unnamed);
        Assert.Equal(IrPresence.Optional, unnamed.Presence);
        Assert.Equal(IrPresence.Optional, IrKeyedRow.Fields(Row(combined.Document))[1].Presence);
    }

    [Fact]
    public void Two_databases_with_different_numbers_of_unnamed_columns_cant_be_read_by_one_function()
    {
        // A reader by name finds them under one key: a value for one, an array for two.
        var baseline = Totals(Named("customer_id"), Unnamed());
        var candidate = Totals(Named("customer_id"), Unnamed(), Unnamed());

        var finding = Assert.Single(IrCombination.Of(baseline, candidate, new IrFitOptions()).Findings);

        Assert.Equal(IrCombinationKind.Unbridgeable, finding.Kind);
        Assert.Equal("results[0]", finding.Path);
        Assert.Contains("columns without a name that the other database's rows don't have", finding.What, StringComparison.Ordinal);
    }

    [Fact]
    public void A_procedure_whose_branches_have_different_numbers_of_unnamed_columns_combines_with_itself()
    {
        // IF … SELECT a, 1 + 0 ELSE SELECT a, 1 + 0, 2 + 0: each branch's rows are a variant, and each pairs with its own.
        var one = Totals(Named("customer_id"), Unnamed());
        var two = Totals(Named("customer_id"), Unnamed(), Unnamed(nullable: true));
        var document = one with
        {
            Objects = [one.Objects[0] with { Results = [new IrResult(IrEncoding.Rowset, new IrUnion([new IrArray(new IrRef("OneRow")), new IrArray(new IrRef("TwoRow"))]), [])] }],
            Types = new Dictionary<string, IrObjectType>(StringComparer.Ordinal)
            {
                ["OneRow"] = Row(one),
                ["TwoRow"] = Row(two) with { Identity = Row(one).Identity },
            },
        };

        var combined = IrCombination.Of(document, document, new IrFitOptions());

        Assert.Empty(combined.Findings);
        Assert.Equal(Row(one).Fields, combined.Document.Types["OneRow"].Fields);
        Assert.Equal(Row(two).Fields, combined.Document.Types["TwoRow"].Fields);
    }

    [Fact]
    public void A_branch_without_unnamed_columns_added_before_branches_of_one_and_two_leaves_each_its_own()
    {
        // The check that refuses rows of different numbers replays the pairing, so the two must agree: here each of the
        // baseline's branches pairs with its own, and the new first branch, which has none, meets neither. Paired by first alike,
        // as on main, the new branch would take both, 1 and 2, and the procedure would be refused.
        var one = Totals(Named("customer_id"), Unnamed());
        var two = Totals(Named("customer_id"), Unnamed(), Unnamed());
        var none = Totals(Named("order_id"));
        var baseline = Branched(("OneRow", one), ("TwoRow", two));
        var candidate = Branched(("NoneRow", none), ("OneRow", one), ("TwoRow", two));

        var combined = IrCombination.Of(baseline, candidate, new IrFitOptions());

        Assert.Empty(combined.Findings);
        Assert.Equal(candidate.Types, combined.Document.Types);
    }

    /// <summary>A procedure whose one rowset is a union of the rows of each of <paramref name="branches"/>, by type name.</summary>
    private static IrDocument Branched(params (string Name, IrDocument Rows)[] branches)
    {
        var first = branches[0].Rows;
        return first with
        {
            Objects = [first.Objects[0] with { Results = [new IrResult(IrEncoding.Rowset, new IrUnion([.. branches.Select(b => new IrArray(new IrRef(b.Name)))]), [])] }],
            Types = branches.ToDictionary(b => b.Name, b => Row(b.Rows), StringComparer.Ordinal),
        };
    }

    [Fact]
    public void Branches_of_different_numbers_of_unnamed_columns_that_would_meet_one_row_without_any_cant_be_read_by_one_function()
    {
        // The candidate's one row, with no unnamed column, would take both of the baseline's branches, and so 1 and 2 of them.
        var one = Totals(Named("customer_id"), Unnamed());
        var two = Totals(Named("customer_id"), Unnamed(), Unnamed());
        var baseline = one with
        {
            Objects = [one.Objects[0] with { Results = [new IrResult(IrEncoding.Rowset, new IrUnion([new IrArray(new IrRef("OneRow")), new IrArray(new IrRef("TwoRow"))]), [])] }],
            Types = new Dictionary<string, IrObjectType>(StringComparer.Ordinal) { ["OneRow"] = Row(one), ["TwoRow"] = Row(two) with { Identity = Row(one).Identity } },
        };
        var candidate = Totals(Named("customer_id"));

        var finding = Assert.Single(IrCombination.Of(baseline, candidate, new IrFitOptions()).Findings);

        Assert.Equal(IrCombinationKind.Unbridgeable, finding.Kind);
        Assert.Equal("results[0]", finding.Path);
        Assert.Contains("columns without a name", finding.What, StringComparison.Ordinal);
    }

    [Fact]
    public void An_application_reads_unnamed_columns_by_the_key_empty_so_naming_one_takes_that_key_away()
    {
        var application = Totals(Named("customer_id"), Unnamed());
        var database = Totals(Named("customer_id"), Named("orders"));

        var findings = IrFit.Of(application, database, new IrFitOptions());

        var removed = Assert.Single(findings, f => f.Change.Kind == IrChangeKind.FieldRemoved);
        Assert.Equal("results[0][][\"\"]", removed.Change.Path);
        Assert.Equal(IrFitVerdict.Refused, removed.Verdict);
    }

    [Fact]
    public void An_application_that_read_one_unnamed_column_refuses_a_second()
    {
        // One is a value under "", two are an array: the application's schema of a number refuses the array.
        var application = Totals(Named("customer_id"), Unnamed());
        var database = Totals(Named("customer_id"), Unnamed(), Unnamed());

        var findings = IrFit.Of(application, database, new IrFitOptions());

        Assert.Contains(findings, f => f.Verdict == IrFitVerdict.Refused && f.Change.Path == "results[0][][\"\"]");
    }
}
