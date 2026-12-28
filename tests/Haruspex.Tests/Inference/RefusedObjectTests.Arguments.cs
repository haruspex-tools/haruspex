namespace Haruspex.Tests.Inference;

// A module with a call of a built-in function that doesn't take an argument's type (observed: ArgumentTypeGridTests and
// RefusedExpressionObservationTests; docs/decisions/0235).
public partial class RefusedObjectTests
{
    [Theory]
    [InlineData("SUM(w.d)", "SUM(w.d) is given date, which SQL Server refuses (error 8117), so the procedure cannot be created; write it without `SUM`.")]
    [InlineData("SUM(w.bt)", "SUM(w.bt) is given bit, which SQL Server refuses (error 8117), so the procedure cannot be created; convert it to a type `SUM` takes.")]
    [InlineData("COUNT(DISTINCT w.x)", "COUNT(DISTINCT w.x) is given xml, which SQL Server refuses (error 8117), so the procedure cannot be created; convert it to a type `COUNT` takes.")]
    [InlineData("MAX(w.bt) OVER (PARTITION BY w.id)", "MAX(w.bt) OVER (PARTITION BY w.id) is given bit, which SQL Server refuses (error 8117), so the procedure cannot be created; convert it to a type `MAX` takes.")]
    [InlineData("ABS(w.d)", "ABS(w.d) is given date, which SQL Server refuses (error 206), so the procedure cannot be created; convert it to a type `ABS` takes.")]
    [InlineData("LEN(w.x)", "LEN(w.x) is given xml, which SQL Server refuses (error 8116), so the procedure cannot be created; convert it to a type `LEN` takes.")]
    [InlineData("LEFT(w.vm, w.d)", "LEFT(w.vm, w.d) is given date as argument 2, which SQL Server refuses (error 206), so the procedure cannot be created; convert it to a type `LEFT` takes.")]
    [InlineData("w.id AT TIME ZONE 'UTC'", "w.id AT TIME ZONE 'UTC' is given int as argument 1, which SQL Server refuses (error 8116), so the procedure cannot be created; convert it to a type `AT TIME ZONE` takes.")]
    [InlineData("PARSE(w.id AS int)", "PARSE(w.id AS int) is given int, which SQL Server refuses (error 8116), so the procedure cannot be created; convert it to a type `PARSE` takes.")]
    [InlineData("CONVERT(varchar(20), w.d, w.f)", "CONVERT(varchar(20), w.d, w.f) is given float as its style, which SQL Server refuses (error 8116), so the procedure cannot be created; convert it to a type `CONVERT` takes.")]
    [InlineData("PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY w.d) OVER ()", "PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY w.d) OVER () is given date to sort by, which SQL Server refuses (error 402), so the procedure cannot be created; write it without `PERCENTILE_CONT`.")]
    // The kind an argument can't be comes before a conversion, though the argument stands after it.
    [InlineData("REPLICATE(w.x, w.d)", "REPLICATE(w.x, w.d) is given xml as argument 1, which SQL Server refuses (error 8116), so the procedure cannot be created; convert it to a type `REPLICATE` takes.")]
    [InlineData("DATEFROMPARTS(w.d, CAST(NULL AS vector(3)), 1)", "DATEFROMPARTS(w.d, CAST(NULL AS vector(3)), 1) is given vector(3) as argument 2, which SQL Server refuses (error 8116), so the procedure cannot be created; convert it to a type `DATEFROMPARTS` takes.")]
    [InlineData("DATEADD(day, w.d, w.x)", "DATEADD(day, w.d, w.x) is given date as argument 2, which SQL Server refuses (error 8116), so the procedure cannot be created; write it without `DATEADD`.")]
    [InlineData("CHOOSE(w.d, 1, w.g)", "CHOOSE(w.d, 1, w.g) is given date as argument 1, which SQL Server refuses (error 206), so the procedure cannot be created; convert it to a type `CHOOSE` takes.")]
    public void A_refused_argument_is_named_with_its_type_its_place_and_what_to_write(string call, string message)
    {
        var (outcome, reader) = InKind("procedure", "", $"SELECT {call} AS z FROM dbo.w AS w", "Latin1_General_100_CI_AS", 170, Typed);

        Assert.Equal($"{reader}: {message}", Assert.Single(Refusals(outcome)).Message);
        Assert.Null(outcome.Expected().Objects[0].Results);
    }

    [Theory]
    // Each is the neighbour of one that is refused.
    [InlineData("SUM(w.id)")]
    [InlineData("COUNT(w.x)")]
    [InlineData("COUNT(*)")]
    [InlineData("COUNT(DISTINCT w.d)")]
    [InlineData("MAX(w.d)")]
    [InlineData("ABS(w.f)")]
    [InlineData("LEN(w.vm)")]
    [InlineData("ABS(NULL)")]
    [InlineData("DATALENGTH(w.x)")]
    [InlineData("ISJSON(w.vm, VALUE)")]
    // UNISTR takes a varchar of a UTF-8 collation, and which a column has isn't known (observed: What_haruspex_warns_of_is_refused_in_each_collation).
    [InlineData("UNISTR(w.vm)")]
    // Another argument's type decides these, or may.
    [InlineData("GREATEST(w.d, w.id)")]
    [InlineData("LAG(w.d, 1, w.id) OVER (ORDER BY w.id)")]
    // A type not known: a column that isn't there, or a function whose type isn't known.
    [InlineData("SUM(w.missing)")]
    [InlineData("REPLACE(w.x, w.missing, 'a')")]
    [InlineData("REPLACE(w.x, PARSENAME(N'a', 1), 'a')")]
    [InlineData("CONVERT(varchar(20), PARSENAME(N'a', 1), w.f)")]
    // COLLATE of anything but a string is refused for itself (447).
    [InlineData("ABS(w.d COLLATE Latin1_General_CI_AS)")]
    [InlineData("LEN(w.x COLLATE Latin1_General_CI_AS)")]
    // A constant to sort by is refused for that (5309), and a call of too many arguments for them (174).
    [InlineData("PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY CAST(NULL AS date)) OVER ()")]
    [InlineData("ABS(w.d, 1)")]
    // The project's own function, not the server's.
    [InlineData("other.ABS(w.d)")]
    public void An_argument_the_server_takes_or_of_a_type_not_known_refuses_nothing(string call)
    {
        var (outcome, _) = InKind("procedure", "", $"SELECT {call} AS z FROM dbo.w AS w", "Latin1_General_100_CI_AS", 170, Typed);

        Assert.DoesNotContain(Refusals(outcome), w => w.Message.Contains(" is given ", StringComparison.Ordinal));
    }

    [Theory]
    // What a window holds comes before what the function's arguments hold; otherwise the order is the text's.
    [InlineData("SUM(ABS(w.d)) OVER (PARTITION BY LEN(w.x))", "LEN(w.x)", 8116)]
    [InlineData("SUM(CAST(w.id AS date)) OVER (ORDER BY LEN(w.x))", "LEN(w.x)", 8116)]
    [InlineData("SUM(ABS(w.d)) OVER (PARTITION BY LEN(w.x) ORDER BY w.f % 2)", "LEN(w.x)", 8116)]
    [InlineData("SUM(ABS(w.d)) OVER (PARTITION BY w.f % 2 ORDER BY LEN(w.x))", "w.f % 2", 402)]
    [InlineData("PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY ABS(w.d)) OVER (PARTITION BY LEN(w.x))", "LEN(w.x)", 8116)]
    [InlineData("ABS(w.d) + SUM(w.id) OVER (PARTITION BY LEN(w.x))", "ABS(w.d)", 206)]
    [InlineData("SUM(w.id) OVER (PARTITION BY LEN(w.x)) + ABS(w.d)", "LEN(w.x)", 8116)]
    [InlineData("LAG(ABS(w.d), LEN(w.x)) OVER (ORDER BY w.id)", "ABS(w.d)", 206)]
    [InlineData("SUM(ABS(w.d))", "ABS(w.d)", 206)]
    public void A_window_s_refusal_comes_before_the_arguments(string call, string refused, int error)
    {
        var (outcome, reader) = InKind("procedure", "", $"SELECT {call} AS z FROM dbo.w AS w", "Latin1_General_100_CI_AS", 170, Typed);

        var message = Assert.Single(Refusals(outcome)).Message;
        Assert.StartsWith($"{reader}: {refused} ", message, StringComparison.Ordinal);
        Assert.Contains($"(error {error})", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SUM(w.d)", 100, true)]
    [InlineData("SUM(w.d)", 170, true)]
    [InlineData("SUM(w.d)", null, true)]
    // At these nothing was observed.
    [InlineData("SUM(w.d)", 90, false)]
    [InlineData("SUM(w.d)", 180, false)]
    // The level refuses the call itself below 110, and may where it isn't known.
    [InlineData("PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY w.d) OVER ()", 110, true)]
    [InlineData("PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY w.d) OVER ()", 100, false)]
    [InlineData("PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY w.d) OVER ()", null, false)]
    public void An_argument_is_refused_at_every_level_it_was_observed_at(string call, int? level, bool refused)
    {
        var (outcome, _) = InKind("procedure", "", $"SELECT {call} AS z FROM dbo.w AS w", "Latin1_General_100_CI_AS", level, Typed);

        Assert.Equal(refused, Refusals(outcome).Any(w => w.Message.Contains(" is given date", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_table_whose_computed_column_has_a_refused_argument_is_not_there_for_a_module_to_be_surely_refused_over()
    {
        // The server refuses the first table (257), so that is warned of, and the procedure's own refusal waits until it runs.
        const string query = "SELECT ABS(CAST(q.d AS date)) AS z FROM dbo.q AS q";
        foreach (var (column, warned) in new[] { ("ABS(CAST(id AS datetime))", false), ("ABS(CAST(id AS float))", true) })
        {
            var (outcome, _) = InKind("procedure", "", query, "Latin1_General_100_CI_AS", 170, $"CREATE TABLE dbo.q (id int, d date, e AS {column});");

            Assert.Equal(warned, !Assert.Single(Refusals(outcome)).Message.StartsWith("dbo.q: ", StringComparison.Ordinal));
            Assert.Null(outcome.Expected().Objects[0].Results);
        }
    }

    // Every database has these types and no other of their names, so the module is surely refused, whatever a project says it creates.
    [Theory]
    [InlineData("geography")]
    [InlineData("Geography")]
    [InlineData("geometry")]
    [InlineData("hierarchyid")]
    public void A_style_beside_a_system_type_of_net_is_refused_whatever_types_the_project_has(string type)
    {
        foreach (var more in new[] { "", "GO\nCREATE TYPE dbo.geography FROM int;" })
        {
            foreach (var collation in new[] { "Latin1_General_100_CI_AS", "Latin1_General_100_CS_AS" })
            {
                var (outcome, _) = InKind("procedure", "", $"SELECT CONVERT({type}, NULL, w.d) AS z FROM dbo.w AS w", collation, 170, $"{Typed}\n{more}");

                Assert.Contains("(error 8116)", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
            }
        }
    }

    // The project may lack a type written with its schema, which is another error (243).
    [Fact]
    public void A_style_beside_a_type_written_with_a_schema_the_project_lacks_it_in_refuses_nothing() =>
        Assert.Empty(Refusals(InKind("procedure", "", "SELECT CONVERT(dbo.geography, NULL, w.d) AS z FROM dbo.w AS w", "Latin1_General_100_CI_AS", 170, Typed).Outcome));

    [Theory]
    [InlineData("VALUE", 1)]
    [InlineData("[value]", 1)]
    [InlineData("ARRAY", 1)]
    // No kind, though one is a column: the server's error is another (155).
    [InlineData("w.id", 0)]
    [InlineData("id", 0)]
    [InlineData("other", 0)]
    public void The_kind_isjson_tests_for_is_no_column(string kind, int refused) =>
        Assert.Equal(refused, Refusals(InKind("procedure", "", $"SELECT ISJSON(w.x, {kind}) AS z FROM dbo.w AS w", "Latin1_General_100_CI_AS", 170, Typed).Outcome).Count);

    // What each gives is of a wider type than its argument, and the function takes that, though not the argument's own type.
    [Theory]
    [InlineData("CERTENCODED(ABS(k.ti))", "CERTENCODED(k.ti)")]
    [InlineData("CERTENCODED(CEILING(k.si))", "CERTENCODED(k.si)")]
    [InlineData("CERTENCODED(FLOOR(k.ti))", "CERTENCODED(k.ti)")]
    [InlineData("CERTENCODED(ROUND(k.ti, 0))", "CERTENCODED(k.ti)")]
    [InlineData("CERTENCODED(SUM(k.ti))", "CERTENCODED(MAX(k.ti))")]
    [InlineData("CERTENCODED(AVG(DISTINCT k.si))", "CERTENCODED(MIN(k.si))")]
    [InlineData("CERTENCODED(SUM(k.si) OVER ())", "CERTENCODED(MAX(k.si) OVER ())")]
    [InlineData("REGEXP_COUNT('abc', 'a', -k.ti)", "REGEXP_COUNT('abc', 'a', +k.ti)")]
    [InlineData("OBJECT_ID_FROM_NODE_ID(UPPER(k.nc))", "OBJECT_ID_FROM_NODE_ID(k.nc)")]
    [InlineData("OBJECT_ID_FROM_NODE_ID(SUBSTRING(k.c, 1, 2))", "OBJECT_ID_FROM_NODE_ID(k.c)")]
    [InlineData("SESSION_CONTEXT(LEFT(k.nc, 1))", "SESSION_CONTEXT(k.nc)")]
    public void What_a_function_gives_is_read_as_the_wider_type_it_is_of(string taken, string refused)
    {
        const string Narrow = "CREATE TABLE dbo.k (ti tinyint NULL, si smallint NULL, c char(5) NULL, nc nchar(5) NULL);";
        static int Refused(string call) => Refusals(InKind("procedure", "", $"SELECT {call} AS z FROM dbo.k AS k", "Latin1_General_100_CI_AS", 170, Narrow).Outcome).Count;

        Assert.Equal((0, 1), (Refused(taken), Refused(refused)));
    }
}
