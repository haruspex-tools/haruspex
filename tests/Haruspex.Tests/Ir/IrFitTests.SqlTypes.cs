using System.Globalization;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Ir;

/// <summary>
/// Types the IR's kind, format and facets say alike, so that only the SQL type a scalar keeps tells them apart: which of them fits where, as a parameter,
/// as a table type's column, as an <c>OUTPUT</c> parameter's value, in a result's JSON and in a parameter's
/// (docs/decisions/0241-a-type-fits-only-where-the-server-keeps-every-value.md). <c>SqlTypeFitTests</c>, in the differential tests, sends the values.
/// </summary>
public partial class IrFitTests
{
    private static IrDocument Typed(string procedure, string type) => Infer(string.Format(CultureInfo.InvariantCulture, procedure, type));

    [Theory]
    [InlineData("float", "real", true)]
    [InlineData("real", "float", false)]
    [InlineData("nvarchar(max)", "varchar(max)", true)]
    [InlineData("varchar(max)", "nvarchar(max)", false)]
    [InlineData("nvarchar(50)", "varchar(max)", true)]
    [InlineData("nchar(5)", "varchar(max)", true)]
    [InlineData("varchar(50)", "nvarchar(max)", false)]
    [InlineData("char(5)", "varchar(max)", false)]
    [InlineData("decimal(9, 2)", "numeric(9, 2)", false)]
    [InlineData("smallmoney", "decimal(19, 4)", false)]
    [InlineData("image", "varbinary(max)", false)]
    public void A_parameter_or_a_table_type_s_column_is_refused_where_only_its_sql_type_says_a_value_is_lost(string sent, string taken, bool refused)
    {
        const string Find = "CREATE PROCEDURE shop.find_orders @at {0} AS SELECT o.order_id FROM shop.orders AS o;";
        const string Take = "CREATE TYPE shop.weights AS TABLE (at {0} NULL);\nGO\nCREATE PROCEDURE shop.take @rows shop.weights READONLY AS SELECT 1 AS n;";

        Assert.Equal(refused ? [$"refused: shop.find_orders parameters[\"@at\"]: SQL type changed from {sent} to {taken}"] : [], Fit(Typed(Find, sent), Typed(Find, taken)));
        Assert.Equal(refused ? [$"refused: shop.take parameters[\"@rows\"][].at: SQL type changed from {sent} to {taken}"] : [], Fit(Typed(Take, sent), Typed(Take, taken)));
    }

    [Theory]
    [InlineData("rowversion", "binary(8)")]
    [InlineData("binary(8)", "rowversion")]
    public void Eight_bytes_fit_whatever_their_type_is_called(string sent, string taken)
    {
        // Not a table type's column: one of a rowversion is filled by the server, so none is sent.
        const string Find = "CREATE PROCEDURE shop.find_orders @at {0} OUTPUT AS SELECT o.order_id FROM shop.orders AS o;";

        Assert.Empty(Fit(Typed(Find, sent), Typed(Find, taken)));
    }

    [Theory]
    [InlineData("real", "float", true)]
    [InlineData("varchar(max)", "nvarchar(max)", true)]
    [InlineData("time(0)", "time(3)", true)]
    [InlineData("datetime2(0)", "datetime2(7)", true)]
    [InlineData("smalldatetime", "datetime2(0)", true)]
    [InlineData("datetime", "datetime2(7)", true)]
    [InlineData("datetimeoffset(0)", "datetimeoffset(7)", true)]
    [InlineData("decimal(9, 2)", "numeric(9, 2)", false)]
    [InlineData("varbinary(max)", "image", false)]
    public void An_output_parameter_is_refused_where_the_type_the_application_declares_would_lose_a_value_that_comes_back(string declared, string returned, bool refused)
    {
        const string Get = "CREATE PROCEDURE shop.get_total @total {0} OUTPUT AS SET @total = NULL;";

        Assert.Equal(refused ? [$"refused: shop.get_total parameters[\"@total\"]: SQL type changed from {declared} to {returned}"] : [], Fit(Typed(Get, declared), Typed(Get, returned)));
    }

    [Fact]
    public void A_datetime_comes_back_whole_into_a_datetime2_of_three_places_alone()
    {
        Assert.True(IrDateTimes.TakesBack("datetime2(3)", "datetime"));
        Assert.All([4, 5, 6, 7], places => Assert.False(IrDateTimes.TakesBack($"datetime2({places})", "datetime")));
        Assert.True(IrDateTimes.Takes("datetime2(7)", "datetime"));
    }

    [Theory]
    [InlineData("datetime2(7)", "datetime2(3)", true)]
    [InlineData("datetime2(3)", "datetime2(7)", true)]
    [InlineData("datetime2(0)", "datetime2(3)", true)]
    [InlineData("datetime2(7)", "datetime2(0)", false)]
    [InlineData("datetime2(7)", "smalldatetime", false)]
    [InlineData("datetime2(3)", "datetime", false)]
    [InlineData("datetime", "datetime2(3)", true)]
    [InlineData("datetime", "datetime2(0)", false)]
    [InlineData("smalldatetime", "datetime2(0)", true)]
    [InlineData("time(3)", "time(0)", false)]
    [InlineData("time(0)", "time(3)", true)]
    [InlineData("datetimeoffset(7)", "datetimeoffset(3)", true)]
    public void A_date_in_a_result_s_json_is_refused_where_the_server_writes_a_fraction_the_schema_does_not_take(string known, string met, bool refused)
    {
        const string Json = "CREATE PROCEDURE shop.get_slot @at {0} AS SELECT @at AS at FOR JSON PATH, INCLUDE_NULL_VALUES;";
        const string Text = "CREATE PROCEDURE shop.get_slot @at {0} AS SELECT (SELECT @at AS at FOR JSON PATH, INCLUDE_NULL_VALUES) AS j;";
        const string Row = "CREATE PROCEDURE shop.get_slot @at {0} AS SELECT @at AS at;";
        static List<string> Results(IrDocument application, IrDocument database) => [.. Fit(application, database).Where(f => f.Contains(" results", StringComparison.Ordinal))];

        Assert.Equal(refused ? [$"refused: shop.get_slot results[0][].at: SQL type changed from {known} to {met}"] : [], Results(Typed(Json, known), Typed(Json, met)));
        Assert.Equal(refused ? [$"refused: shop.get_slot results[0][].j<json>[].at: SQL type changed from {known} to {met}"] : [], Results(Typed(Text, known), Typed(Text, met)));
        Assert.Empty(Results(Typed(Row, known), Typed(Row, met)));
    }

    [Fact]
    public void A_type_met_first_in_a_row_is_still_judged_where_it_is_met_in_json()
    {
        static IrDocument Slot(string sql)
        {
            var row = new IrArray(new IrRef("Slot"));
            return Infer(ListOrders) with
            {
                Objects = [new IrObject("shop.slots", "slots", IrObjectKind.Procedure, "procedures.sql:1:1", [], [new IrResult(IrEncoding.Rowset, row, []), new IrResult(IrEncoding.Json, row, [])])],
                Types = new Dictionary<string, IrObjectType> { ["Slot"] = new([new IrField("at", new IrScalar(IrScalarKind.Datetime, IrFormat.Local, sql), IrPresence.Always, [])]) },
            };
        }

        Assert.Equal(["refused: shop.slots results[1][].at: SQL type changed from datetime2(7) to datetime2(3)"], Fit(Slot("datetime2(7)"), Slot("datetime2(3)")));
    }

    [Theory]
    [InlineData("float", "real", "refused: 0.1")]
    [InlineData("decimal(9, 2)", "real", "refused: 0.1")]
    [InlineData("int", "real", "refused: 16777217")]
    [InlineData("smallint", "real", null)]
    [InlineData("decimal(5, 0)", "real", null)]
    [InlineData("real", "float", null)]
    [InlineData("int", "bit", "refused: -1")]
    [InlineData("nvarchar(5)", "varchar(5)", "ignored: a code page")]
    [InlineData("varchar(5)", "nvarchar(5)", null)]
    public void A_key_of_a_parameter_s_json_read_into_another_type_is_refused_or_undecided_where_it_may_lose_a_value(string was, string now, string? says)
    {
        const string Read = "CREATE PROCEDURE crate.weigh @load nvarchar(max) AS SELECT COUNT(x.weight) AS n FROM OPENJSON(@load) WITH (weight {0} '$.weight') AS x;";
        static IrDocument Weigh(string type) => Crate(string.Format(CultureInfo.InvariantCulture, Read, type));

        var findings = Content(Weigh(was), Weigh(now));

        Assert.All(findings, f => Assert.StartsWith((says ?? "nothing").Split(':')[0], f, StringComparison.Ordinal));
        Assert.All(findings, f => Assert.Contains(says!.Split(": ")[1], f, StringComparison.Ordinal));
        Assert.Equal(says is null ? 0 : 2, findings.Count);
    }

    /// <summary>A <c>real</c> holds every whole number to 2^24, and not the next.</summary>
    [Theory]
    [InlineData("-16777216", "16777216", true)]
    [InlineData("0", "16777217", false)]
    [InlineData("-16777217", "0", false)]
    public void A_whole_number_read_into_a_real_fits_to_the_last_one_it_counts_to(string least, string most, bool fits)
    {
        const string Read = "CREATE PROCEDURE crate.weigh @load nvarchar(max) AS SELECT COUNT(x.weight) AS n FROM OPENJSON(@load) WITH (weight {0} '$.weight') AS x;";
        static IrDocument Weigh(string type) => Crate(string.Format(CultureInfo.InvariantCulture, Read, type));
        IrType Bounded(IrType type) => type switch
        {
            IrUnion union => new IrUnion([.. union.Variants.Select(Bounded)]),
            IrScalar { Sql: "int" } number => number with { Facets = new IrFacets(Min: new IrBound(least, true, Declared), Max: new IrBound(most, true, Declared)) },
            _ => type,
        };
        var sent = Weigh("int");
        sent = sent with { Types = sent.Types.ToDictionary(t => t.Key, t => t.Value with { Fields = [.. t.Value.Fields.Select(f => f with { Type = Bounded(f.Type) })] }, StringComparer.Ordinal) };

        Assert.Equal(fits, Content(sent, Weigh("real")).Count == 0);
    }

    [Fact]
    public void Text_a_parameter_of_a_code_page_already_holds_loses_nothing_more_in_a_column_of_one()
    {
        const string Read = "CREATE PROCEDURE crate.name @load varchar(max) AS SELECT COUNT(x.sku) AS n FROM OPENJSON(@load) WITH (sku {0} '$.sku') AS x;";
        static IrDocument Name(string type, string? collation) =>
            Crate(string.Format(CultureInfo.InvariantCulture, Read, type)) is var read ? read with { Source = read.Source with { Collation = collation } } : throw new InvalidOperationException();

        // With no collation known, the two code pages aren't shown to be one.
        const string Latin = "Latin1_General_CI_AS";
        Assert.Empty(IrFit.Of(Name("nvarchar(5)", Latin), Name("varchar(5)", Latin), new IrFitOptions { Content = true, BaselineInferred = true, CodePage = CollationCatalogue.CodePage }));
        Assert.NotEmpty(Content(Name("nvarchar(5)", null), Name("varchar(5)", null)));
    }

    [Fact]
    public void A_key_that_can_t_be_decided_is_said_beside_one_that_is_refused()
    {
        const string Read = "CREATE PROCEDURE crate.weigh @load nvarchar(max) AS SELECT COUNT(x.weight) AS n, COUNT(x.sku) AS m FROM OPENJSON(@load) WITH (weight {0} '$.weight', sku {1} '$.sku') AS x;";
        static IrDocument Weigh(string weight, string sku) => Crate(string.Format(CultureInfo.InvariantCulture, Read, weight, sku));

        var findings = Content(Weigh("float", "nvarchar(5)"), Weigh("real", "varchar(5)"));

        Assert.Equal([(true, "weight"), (true, "weight"), (false, "sku"), (false, "sku")], findings.Select(f => (f.StartsWith("refused", StringComparison.Ordinal), f.Contains(".weight:", StringComparison.Ordinal) ? "weight" : "sku")));
    }
}
