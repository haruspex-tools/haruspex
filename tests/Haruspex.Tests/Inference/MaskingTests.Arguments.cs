using System.Globalization;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// A call or an operator masked by an argument its rule doesn't read (Typer.UnreadMask). Each value stands inside JSON, where a mask
// shows: the server gives xxxx for the whole, which is not JSON. Observed in A_call_is_masked_by_any_argument,
// A_users_function_is_masked_by_its_argument_as_the_level_inlines_it, Collate_keeps_the_mask and
// What_only_chooses_or_orders_does_not_mask_the_result.
public partial class MaskingTests
{
    private const string Rack = """
        CREATE TABLE clinic.rack (
            id int NOT NULL PRIMARY KEY,
            m int MASKED WITH (FUNCTION = 'default()') NOT NULL,
            n int NOT NULL,
            ms varchar(20) MASKED WITH (FUNCTION = 'default()') NOT NULL,
            ns varchar(20) NOT NULL,
            day int MASKED WITH (FUNCTION = 'default()') NOT NULL);
        GO
        CREATE FUNCTION clinic.seven (@x int) RETURNS int AS BEGIN RETURN 7; END
        GO
        CREATE FUNCTION clinic.warns (@x int) RETURNS int AS BEGIN RETURN JSON_VALUE(JSON_OBJECT('a': 1), '$.b'); END
        GO
        CREATE FUNCTION clinic.fixed (@x int) RETURNS TABLE AS RETURN (SELECT 7 AS w)
        GO
        CREATE VIEW clinic.shown AS SELECT id, m AS v FROM clinic.rack
        GO
        CREATE VIEW clinic.open_shelf AS SELECT id, n AS v FROM clinic.rack2
        GO
        CREATE TABLE clinic.rack2 (id int NOT NULL PRIMARY KEY, n int NOT NULL);
        """;

    [Theory]
    [InlineData("COUNT({0}) OVER ()")]
    [InlineData("COUNT_BIG({0}) OVER ()")]
    [InlineData("COUNT({0}) OVER () + 1")]
    [InlineData("(SELECT COUNT(DISTINCT {0}) FROM clinic.rack AS r)")]
    [InlineData("(SELECT CHECKSUM_AGG({0}) FROM clinic.rack AS r)")]
    [InlineData("(SELECT APPROX_COUNT_DISTINCT({0}) FROM clinic.rack AS r)")]
    [InlineData("(SELECT COUNT({0}) AS n FROM clinic.rack AS r FOR JSON PATH)")]
    [InlineData("FORMATMESSAGE('%d', {0})")]
    [InlineData("SQL_VARIANT_PROPERTY({0}, 'BaseType')")]
    [InlineData("OBJECTPROPERTYEX({0}, 'IsTable')")]
    [InlineData("clinic.seven({0})")]
    [InlineData("clinic.seven((SELECT MAX({0}) FROM clinic.rack AS r))")]
    [InlineData("clinic.seven(COUNT({0}) OVER ())")]
    [InlineData("clinic.seven(clinic.seven({0}))")]
    public void A_call_is_masked_by_an_argument_its_rule_does_not_read(string expression) => Masks(expression, "r.m", "r.n");

    [Theory]
    [InlineData("{0} COLLATE Latin1_General_BIN2")]
    [InlineData("JSON_OBJECT({0}: 1)")]
    [InlineData("JSON_OBJECT('k': 1, {0}: 2)")]
    [InlineData("(SELECT JSON_OBJECTAGG({0}: r.id) FROM clinic.rack AS r)")]
    [InlineData("STRING_ESCAPE('a', {0})")]
    [InlineData("SERVERPROPERTY({0})")]
    [InlineData("JSON_VALUE(JSON_OBJECT('a': 1), {0})")]
    [InlineData("JSON_QUERY(N'{{\"a\":[1]}}', {0})")]
    public void A_string_that_names_or_is_collated_masks_the_result(string expression) => Masks(expression, "r.ms", "r.ns");

    [Theory]
    [InlineData("clinic.seven((SELECT MAX(s.v) FROM clinic.shown AS s))", true)]
    [InlineData("clinic.seven((SELECT MAX(s.v) FROM clinic.open_shelf AS s))", false)]
    [InlineData("clinic.seven((SELECT MAX(f.w) FROM clinic.fixed(r.m) AS f))", true)]
    [InlineData("clinic.seven((SELECT MAX(f.w) FROM clinic.fixed(r.n) AS f))", false)]
    [InlineData("clinic.seven((SELECT MAX(s.id) FROM clinic.rack AS s WHERE s.m = 1))", false)]
    [InlineData("COUNT(*) OVER (PARTITION BY r.m ORDER BY r.m)", false)]
    [InlineData("RANK() OVER (ORDER BY r.m)", false)]
    [InlineData("NULLIF(r.n, r.m)", false)]
    [InlineData("CASE WHEN COUNT(r.m) OVER () > 0 THEN 1 ELSE 0 END", false)]
    [InlineData("DATEADD(day, r.n, '2020-01-01')", false)]
    [InlineData("DATEDIFF(day, '2020-01-01', '2020-01-02')", false)]
    public void An_argument_masks_by_its_value_and_not_by_what_only_chooses_or_orders(string expression, bool masked) =>
        Assert.Equal(masked, Within(expression, SessionOptions.NotKnown) is null);

    /// <summary>
    /// Reading an argument for its mask adds nothing else. The argument here holds a path that never finds a value, which is a warning
    /// where it is read, and so does the body of the function it calls.
    /// </summary>
    [Theory]
    [InlineData("COUNT(JSON_VALUE(JSON_OBJECT('a': 1), '$.b')) OVER ()")]
    [InlineData("COUNT(clinic.warns(r.n)) OVER ()")]
    [InlineData("clinic.seven((SELECT MAX(clinic.warns(s.n)) FROM clinic.rack AS s))")]
    [InlineData("FORMATMESSAGE('%d', (SELECT TOP (1) JSON_VALUE(JSON_OBJECT('a': 1), '$.b') FROM clinic.rack AS s))")]
    public void Reading_an_argument_for_its_mask_reports_nothing(string expression)
    {
        var masks = Run(SessionOptions.NotKnown);
        var lifted = Run(new SessionOptions(Unmask: true));

        Assert.Equal(lifted.Diagnostics.Select(d => d.ToString()), masks.Diagnostics.Select(d => d.ToString()));
        Assert.Equal(lifted.Expected().Unknowns, masks.Expected().Unknowns);

        Outcome<IrDocument> Run(SessionOptions session) => InferProcedure.Inferred(
            "clinic.p", session, ("rack.sql", $"CREATE SCHEMA clinic;\nGO\n{Rack}"), ("p.sql", $"CREATE PROCEDURE clinic.p AS SELECT {expression} AS v FROM clinic.rack AS r;"));
    }

    private static void Masks(string expression, string masked, string plain)
    {
        Assert.Null(Within(With(masked), SessionOptions.NotKnown));
        Assert.NotNull(Within(With(plain), SessionOptions.NotKnown));
        Assert.NotNull(Within(With(masked), new SessionOptions(Unmask: true)));

        string With(string argument) => string.Format(CultureInfo.InvariantCulture, expression, argument);
    }

    /// <summary>The JSON of an object with the expression as its one key, or null when what it holds isn't known.</summary>
    private static IrType? Within(string expression, SessionOptions session) =>
        (Field(Procedure($"SELECT JSON_OBJECT('x': {expression}) AS v FROM clinic.rack AS r;", session, ("rack.sql", Rack)), "v").Type as IrJsonText)?.Content;
}
