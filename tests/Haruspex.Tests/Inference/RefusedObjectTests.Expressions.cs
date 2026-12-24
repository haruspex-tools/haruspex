namespace Haruspex.Tests.Inference;

// A module with a CAST or CONVERT between types that don't convert (observed: CastGridTests and RefusedExpressionObservationTests;
// docs/decisions/0235).
public partial class RefusedObjectTests
{
    [Theory]
    [InlineData("SELECT CAST(w.id AS date) AS z FROM dbo.w AS w", "CAST(w.id AS date) converts int to date, which SQL Server refuses (error 529), so the procedure cannot be created; give it a value of a type that converts to date.")]
    [InlineData("SELECT CONVERT(uniqueidentifier, w.id) AS z FROM dbo.w AS w", "CONVERT(uniqueidentifier, w.id) converts int to uniqueidentifier, which SQL Server refuses (error 529), so the procedure cannot be created; give it a value of a type that converts to uniqueidentifier.")]
    [InlineData("SELECT CONVERT(decimal(9, 2), w.d, 1) AS z FROM dbo.w AS w", "CONVERT(decimal(9, 2), w.d, 1) converts date to decimal(9,2), which SQL Server refuses (error 529), so the procedure cannot be created; give it a value of a type that converts to decimal(9,2).")]
    [InlineData("SELECT TRY_CAST(w.id AS date) AS z FROM dbo.w AS w", "TRY_CAST(w.id AS date) converts int to date, which SQL Server refuses (error 529), so the procedure cannot be created; give it a value of a type that converts to date.")]
    [InlineData("SELECT TRY_CONVERT(date, w.id) AS z FROM dbo.w AS w", "TRY_CONVERT(date, w.id) converts int to date, which SQL Server refuses (error 529), so the procedure cannot be created; give it a value of a type that converts to date.")]
    [InlineData("SELECT CAST(w.dc AS xml) AS z FROM dbo.w AS w", "CAST(w.dc AS xml) converts decimal(9,2) to xml, which SQL Server refuses (error 529), so the procedure cannot be created; give it a value of a type that converts to xml.")]
    // The chart lets a varchar into sql_variant, which holds no max value.
    [InlineData("SELECT CAST(w.vm AS sql_variant) AS z FROM dbo.w AS w", "CAST(w.vm AS sql_variant) converts varchar(max) to sql_variant, which SQL Server refuses (error 529), so the procedure cannot be created; give it a value of a type that converts to sql_variant.")]
    // Where nothing reads it and nothing reaches it.
    [InlineData("IF 1 = 0 SELECT 5 AS z WHERE CAST(1 AS date) IS NULL", "CAST(1 AS date) converts int to date, which SQL Server refuses (error 529), so the procedure cannot be created; give it a value of a type that converts to date.")]
    [InlineData("DECLARE @d date = CAST(1 AS date); SELECT 5 AS z", "CAST(1 AS date) converts int to date, which SQL Server refuses (error 529), so the procedure cannot be created; give it a value of a type that converts to date.")]
    public void A_refused_cast_is_named_with_its_types_and_what_to_write(string body, string message)
    {
        var (outcome, reader) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Typed);

        Assert.Equal($"{reader}: {message}", Assert.Single(Refusals(outcome)).Message);
        Assert.Null(outcome.Expected().Objects[0].Results);
    }

    [Theory]
    [InlineData("view", "view")]
    [InlineData("inline", "function")]
    [InlineData("multi", "function")]
    [InlineData("scalar", "function")]
    [InlineData("procedure", "procedure")]
    [InlineData("trigger", "trigger")]
    public void A_refused_cast_refuses_a_module_of_every_kind(string kind, string named)
    {
        var (outcome, reader) = InKind(kind, "", "SELECT w.id AS z FROM dbo.w AS w WHERE CAST(w.id AS date) IS NULL", "Latin1_General_100_CI_AS", 170, Typed);

        var refusal = Assert.Single(Refusals(outcome)).Message;
        Assert.StartsWith(kind == "procedure" ? $"{reader}: CAST(w.id AS date) converts" : "dbo.m: CAST(w.id AS date) converts", refusal, StringComparison.Ordinal);
        Assert.Contains($"(error 529), so the {named} cannot be created", refusal, StringComparison.Ordinal);
    }

    [Theory]
    // Each is the neighbour of one that is refused: datetime for date, a string for a number, and varchar(8000) for max.
    [InlineData("SELECT CAST(w.id AS datetime) AS z FROM dbo.w AS w")]
    [InlineData("SELECT CAST('2020-01-01' AS date) AS z")]
    [InlineData("SELECT TRY_CAST('no date' AS date) AS z")]
    [InlineData("SELECT CAST(w.d AS datetime) AS z FROM dbo.w AS w")]
    [InlineData("SELECT CAST(CAST(w.vm AS varchar(8000)) AS sql_variant) AS z FROM dbo.w AS w")]
    [InlineData("SELECT CONVERT(varbinary(3), w.d) AS z FROM dbo.w AS w")]
    // A NULL literal converts to anything.
    [InlineData("SELECT CAST(NULL AS date) AS z")]
    [InlineData("SELECT CAST((NULL) AS xml) AS z")]
    // An operand of unknown type: a column that isn't there, a function whose type isn't known, a column of nothing but NULL.
    [InlineData("SELECT CAST(w.missing AS date) AS z FROM dbo.w AS w")]
    [InlineData("SELECT CAST(PARSENAME(N'a', 1) AS image) AS z")]
    [InlineData("SELECT CAST(d.n AS date) AS z FROM (SELECT NULL AS n) AS d")]
    [InlineData("SELECT CAST(d.n AS image) AS z FROM (SELECT CASE WHEN 1 = 1 THEN PARSENAME(N'a', 1) ELSE 1 END AS n) AS d")]
    // The server leaves both until they run.
    [InlineData("EXEC (N'SELECT CAST(1 AS date) AS z'); SELECT 5 AS z")]
    [InlineData("CREATE TABLE #t (x int CHECK (CAST(1 AS date) IS NULL)); SELECT 5 AS z")]
    public void A_cast_the_server_takes_or_of_a_type_not_known_refuses_nothing(string body)
    {
        var (outcome, _) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Typed);

        Assert.DoesNotContain(Refusals(outcome), w => w.Message.Contains("(error 529)", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(170, true)]
    [InlineData(null, true)]
    // At these nothing was observed.
    [InlineData(90, false)]
    [InlineData(180, false)]
    public void A_cast_is_refused_at_every_level_it_was_observed_at(int? level, bool refused)
    {
        var (outcome, _) = InKind("procedure", "", "SELECT CAST(w.id AS date) AS z FROM dbo.w AS w", "Latin1_General_100_CI_AS", level, Typed);

        Assert.Equal(refused, Refusals(outcome).Any(w => w.Message.Contains("(error 529)", StringComparison.Ordinal)));
    }

    [Theory]
    // An inner expression before the one around it, the left before the right, a WHERE before the select list.
    [InlineData("SELECT CAST(w.f % 2 AS date) AS z FROM dbo.w AS w", "402")]
    [InlineData("SELECT CAST(w.id AS date) + 1 AS z FROM dbo.w AS w", "529")]
    [InlineData("SELECT w.f % 2 AS y, CAST(w.id AS date) AS z FROM dbo.w AS w", "402")]
    [InlineData("SELECT CAST(w.id AS date) AS y, w.f % 2 AS z FROM dbo.w AS w", "529")]
    [InlineData("SELECT w.f % 2 AS z FROM dbo.w AS w WHERE CAST(w.id AS date) IS NULL", "529")]
    public void Of_a_refused_cast_and_a_refused_operator_the_server_s_first_is_named(string body, string error)
    {
        var (outcome, _) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Typed);

        Assert.Contains($"(error {error})", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_procedure_with_a_refused_cast_over_a_table_outside_the_project_is_not_said_to_be_refused()
    {
        var (outcome, reader) = InKind("procedure", "", "SELECT CAST(n.id AS date) AS y, CAST(1 AS date) AS z FROM dbo.nowhere AS n", "Latin1_General_100_CI_AS", 170, Typed);

        Assert.DoesNotContain(Refusals(outcome), w => w.Message.Contains("cannot be created", StringComparison.Ordinal));
        Assert.Null(outcome.Expected().Objects.Single(o => o.Id == reader).Results);
    }
}
