using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// A key the database leaves out when null, met by an application whose schema lets the key be left out whatever its value and
/// refuses null: the key arrives either absent or not null, both of which the schema accepts. A combined document has such a key
/// wherever only one database returns it (decision 0073), and a declared JSON schema wherever it doesn't require it (IR 0.28).
/// </summary>
public partial class IrFitTests
{
    /// <summary>The same key from a nullable column in three places: the row's own, a nested object's and the rows of a nested array.</summary>
    /// <remarks><c>{0}</c> is where <c>INCLUDE_NULL_VALUES</c> goes to make the key's own <c>FOR JSON</c> clause send a null.</remarks>
    private static readonly (string Procedure, string Path)[] Shapes =
    [
        ("CREATE PROCEDURE shop.list_cards AS SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH{0};", "results[0][].note"),
        ("CREATE PROCEDURE shop.list_cards AS SELECT o.order_id, o.qty AS [detail.qty], o.note AS [detail.note] FROM shop.orders AS o FOR JSON PATH{0};", "results[0][].detail.note"),
        (
            "CREATE PROCEDURE shop.list_cards AS SELECT o.order_id, (SELECT i.qty, i.note FROM shop.orders AS i WHERE i.order_id = o.order_id FOR JSON PATH{0}) AS lines FROM shop.orders AS o FOR JSON PATH;",
            "results[0][].lines[].note"),
    ];

    /// <summary>Each of <see cref="Shapes"/>, with where its key is.</summary>
    public static TheoryData<string, string> LeftOutKeys => [.. Shapes];

    /// <summary>The document with every field named <paramref name="name"/> made optional and never null, as a combined document has a key only one database returns.</summary>
    private static IrDocument Optional(IrDocument document, string name) => document with
    {
        Types = document.Types.ToDictionary(
            t => t.Key,
            t => t.Value with { Fields = [.. t.Value.Fields.Select(f => f.Name == name ? f with { Presence = IrPresence.Optional, NullableBecause = [] } : f)] },
            StringComparer.Ordinal),
    };

    /// <summary>The procedures of <see cref="LeftOutKeys"/> alone.</summary>
    public static TheoryData<string> LeftOutKeyProcedures => [.. Shapes.Select(s => s.Procedure)];

    [Theory]
    [MemberData(nameof(LeftOutKeyProcedures))]
    public void A_key_left_out_when_null_fits_an_application_that_may_go_without_it_and_refuses_null(string procedure)
    {
        // The key never arrives as null: SQL Server leaves it out instead, which the application's .optional() accepts.
        var database = Infer(string.Format(System.Globalization.CultureInfo.InvariantCulture, procedure, ""));
        var application = Optional(database, "note");
        Assert.Contains(database.Types.Values.SelectMany(t => t.Fields), f => f.Name == "note" && f.Presence == IrPresence.OmittedWhenNull && f.Nullable);

        Assert.Empty(Fit(application, database));
        Assert.Empty(Fit(application, database, strict: true));
    }

    [Theory]
    [MemberData(nameof(LeftOutKeys))]
    public void A_key_that_may_arrive_as_null_is_still_refused_by_an_application_that_refuses_null(string procedure, string path)
    {
        // Observed: with INCLUDE_NULL_VALUES the key arrives as "note": null, which the application's .optional() refuses.
        var application = Optional(Infer(string.Format(System.Globalization.CultureInfo.InvariantCulture, procedure, "")), "note");
        var database = Infer(string.Format(System.Globalization.CultureInfo.InvariantCulture, procedure, ", INCLUDE_NULL_VALUES"));

        Assert.Equal([$"refused: shop.list_cards {path}: became nullable"], Fit(application, database));
    }

    [Fact]
    public void A_column_that_may_be_null_is_still_refused_by_an_application_whose_key_may_be_left_out_and_refuses_null()
    {
        // A row always has the column, so a null arrives as null.
        const string Rows = "CREATE PROCEDURE shop.list_cards AS SELECT o.order_id, o.note FROM shop.orders AS o;";
        var database = Infer(Rows);

        Assert.Equal(["refused: shop.list_cards results[0][].note: became nullable"], Fit(Optional(database, "note"), database));
    }

    [Fact]
    public void A_key_left_out_when_null_is_still_refused_by_an_application_that_requires_the_key()
    {
        // The presence rule: an application whose schema requires the key refuses it absent.
        const string Cards = "CREATE PROCEDURE shop.list_cards AS SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH;";
        var database = Infer(Cards);
        var always = database with
        {
            Types = database.Types.ToDictionary(
                t => t.Key,
                t => t.Value with { Fields = [.. t.Value.Fields.Select(f => f.Name == "note" ? f with { Presence = IrPresence.Always, NullableBecause = [] } : f)] },
                StringComparer.Ordinal),
        };

        Assert.Contains("refused: shop.list_cards results[0][].note: presence changed from always to omitted-when-null", Fit(always, database));
    }

    /// <summary>
    /// The JSON document whose key <c>note</c> has the presence given, nullable for the reason the column gives or never null;
    /// the rest of the document is as inferred.
    /// </summary>
    private static IrDocument Keyed(IrPresence presence, bool nullable, Func<IrType, IrType>? type = null)
    {
        var document = Infer("CREATE PROCEDURE shop.list_cards AS SELECT o.order_id, o.note FROM shop.orders AS o FOR JSON PATH;");
        return document with
        {
            Types = document.Types.ToDictionary(
                t => t.Key,
                t => t.Value with
                {
                    Fields = [.. t.Value.Fields.Select(f => f.Name != "note" ? f : f with
                    {
                        Presence = presence,
                        NullableBecause = nullable ? f.NullableBecause : [],
                        Type = type is null ? f.Type : type(f.Type),
                    })],
                },
                StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// Every pair of a key's presence and nullability that the presence and null rules judge apart, with the exact findings each
    /// gives: presence is read before nullability, so a key left out when null is nullable only as a key that may be missing.
    /// Each finding is the change as <c>IrComparison</c> words it (decision 0068).
    /// </summary>
    [Theory]
    // Left out when null and never null is always there: it fits itself, and a key that may be missing is refused.
    [InlineData(IrPresence.OmittedWhenNull, false, IrPresence.OmittedWhenNull, false, "")]
    [InlineData(IrPresence.OmittedWhenNull, false, IrPresence.Always, false, "")]
    [InlineData(IrPresence.OmittedWhenNull, false, IrPresence.OmittedWhenNull, true, "became nullable")]
    [InlineData(IrPresence.OmittedWhenNull, false, IrPresence.Optional, false, "presence changed from omitted-when-null to optional")]
    [InlineData(IrPresence.OmittedWhenNull, false, IrPresence.Optional, true, "became nullable|presence changed from omitted-when-null to optional")]
    [InlineData(IrPresence.OmittedWhenNull, true, IrPresence.Always, true, "presence changed from omitted-when-null to always")]
    [InlineData(IrPresence.OmittedWhenNull, true, IrPresence.OmittedWhenNull, true, "")]
    // Optional and never null takes a key left out when null, never a null.
    [InlineData(IrPresence.Optional, false, IrPresence.OmittedWhenNull, true, "")]
    [InlineData(IrPresence.Optional, false, IrPresence.Always, true, "became nullable")]
    [InlineData(IrPresence.Optional, false, IrPresence.Optional, true, "became nullable")]
    [InlineData(IrPresence.Optional, true, IrPresence.OmittedWhenNull, true, "")]
    // Always requires the key, whatever its value.
    [InlineData(IrPresence.Always, false, IrPresence.OmittedWhenNull, true, "became nullable|presence changed from always to omitted-when-null")]
    [InlineData(IrPresence.Always, false, IrPresence.Optional, false, "presence changed from always to optional")]
    [InlineData(IrPresence.Always, true, IrPresence.OmittedWhenNull, true, "presence changed from always to omitted-when-null")]
    public void A_key_s_presence_and_nullability_give_exactly_these_findings(IrPresence was, bool wasNullable, IrPresence now, bool nowNullable, string findings)
    {
        string[] expected = findings.Length == 0 ? [] : [.. findings.Split('|').Select(f => $"refused: shop.list_cards results[0][].note: {f}")];

        Assert.Equal(expected, Fit(Keyed(was, wasNullable), Keyed(now, nowNullable)));
    }

    /// <summary>
    /// The rule for a key left out when null is the key's own: a value inside it (an array's items, a tuple's element, a record's
    /// values) has no presence, so a null there is refused as before, though the key around it may be left out.
    /// </summary>
    [Fact]
    public void A_null_inside_a_key_left_out_when_null_is_still_refused_by_an_application_whose_key_may_be_left_out()
    {
        var reason = new IrNullReason(IrNullRule.NoRows, "t.sql:1:1");
        IrType Array(IrType item, bool nullable) => new IrArray(item) { ItemsNullableBecause = nullable ? [reason] : [] };
        IrType Tuple(IrType item, bool nullable) => new IrTuple([new IrElement(item, nullable ? [reason] : [])]);
        IrType Record(IrType item, bool nullable) => new IrRecord(item, nullable ? [reason] : []);

        foreach (var (wrap, path) in new (Func<IrType, bool, IrType>, string)[] { (Array, "[]"), (Tuple, "[0]"), (Record, "{}") })
        {
            var application = Keyed(IrPresence.Optional, nullable: false, t => wrap(t, false));
            var database = Keyed(IrPresence.OmittedWhenNull, nullable: true, t => wrap(t, true));

            Assert.Equal([$"refused: shop.list_cards results[0][].note{path}: became nullable"], Fit(application, database));
            Assert.Empty(Fit(application, Keyed(IrPresence.OmittedWhenNull, nullable: true, t => wrap(t, false))));
        }
    }
}
