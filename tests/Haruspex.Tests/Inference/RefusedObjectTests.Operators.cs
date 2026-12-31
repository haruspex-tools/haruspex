namespace Haruspex.Tests.Inference;

// A module with an operator that doesn't take its operands' types (observed: RefusedOperatorObservationTests, OperandPairGridTests and
// OperandTypeObservationTests; docs/decisions/0233).
public partial class RefusedObjectTests
{
    private const string Typed = "CREATE TABLE dbo.w (id int NOT NULL PRIMARY KEY, f float NULL, d date NULL, x xml NULL, j json NULL, vm varchar(max) NULL, g uniqueidentifier NULL, b varbinary(8) NULL, bt bit NULL, dc decimal(9,2) NULL);";

    [Theory]
    [InlineData("SELECT w.f % 2 AS z FROM dbo.w AS w", "w.f % 2 has operands of float and int, which SQL Server refuses (error 402), so the procedure cannot be created; convert one of them to a type `%` takes beside the other.")]
    [InlineData("SELECT w.x + w.x AS z FROM dbo.w AS w", "w.x + w.x has operands of xml and xml, which SQL Server refuses (error 8117), so the procedure cannot be created; convert both to types `+` takes.")]
    [InlineData("SELECT ~w.f AS z FROM dbo.w AS w", "~w.f has an operand of float, which SQL Server refuses (error 8117), so the procedure cannot be created; convert it to a type `~` takes.")]
    [InlineData("SELECT -('x') AS z", "-('…') has an operand of varchar, which SQL Server refuses (error 403), so the procedure cannot be created; convert it to a number, or write it as one.")]
    [InlineData("SELECT 5 AS z FROM dbo.w AS w WHERE w.d = 1", "w.d = 1 compares date with int, which SQL Server refuses (error 206), so the procedure cannot be created; convert one of them to a type the comparison takes beside the other.")]
    [InlineData("SELECT 5 AS z FROM dbo.w AS w WHERE w.x = w.x", "w.x = w.x compares xml with xml, which SQL Server refuses (error 305), so the procedure cannot be created; convert both to types the comparison takes.")]
    [InlineData("SELECT 5 AS z FROM dbo.w AS w WHERE w.x LIKE 'a'", "w.x LIKE '…' has operands of xml and varchar, which SQL Server refuses (error 8116), so the procedure cannot be created; convert one of them to a type `LIKE` takes beside the other.")]
    [InlineData("SELECT d.n & 1.5 AS z FROM (VALUES (NULL)) AS d (n)", "d.n & 1.5 has operands of NULL and numeric, which SQL Server refuses (error 402), so the procedure cannot be created; convert one of them to a type `&` takes beside the other.")]
    [InlineData("SELECT d.n & d.n AS z FROM (SELECT NULL AS n UNION ALL SELECT ISNULL(NULL, NULL)) AS d", "d.n & d.n has operands of NULL and NULL, which SQL Server refuses (error 402), so the procedure cannot be created; convert one of them to a type `&` takes beside the other.")]
    [InlineData("WITH d AS (SELECT NULL AS n) SELECT 5 AS z FROM d CROSS JOIN dbo.w AS w WHERE COALESCE(d.n, d.n) = w.x", "COALESCE(d.n, d.n) = w.x compares NULL with xml, which SQL Server refuses (error 305), so the procedure cannot be created; convert one of them to a type the comparison takes beside the other.")]
    [InlineData("DECLARE @v date; SET @v += 1; SELECT 5 AS z", "SET @v += 1 has operands of date and int, which SQL Server refuses (error 206), so the procedure cannot be created; write it without `+=`.")]
    [InlineData("DECLARE @v int; SET @v &= 1.5; SELECT 5 AS z", "SET @v &= 1.5 has operands of int and numeric, which SQL Server refuses (error 402), so the procedure cannot be created; convert the value to a type `&` takes beside int.")]
    [InlineData("DECLARE @v xml; SET @v += 1; SELECT 5 AS z", "SET @v += 1 has operands of xml and int, which SQL Server refuses (error 206), so the procedure cannot be created; write it without `+=`.")]
    public void A_refused_operator_is_named_with_its_operands_types_and_what_to_write(string body, string message)
    {
        var (outcome, reader) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Typed);

        Assert.Equal($"{reader}: {message}", Assert.Single(Refusals(outcome)).Message);
        Assert.Null(outcome.Expected().Objects[0].Results);
    }

    [Theory]
    [InlineData("UPDATE dbo.v SET d += 1", "d += 1 has operands of date and int, which SQL Server refuses (error 206), so the procedure cannot be created; write it without `+=`.")]
    [InlineData("UPDATE dbo.f(1) SET fl %= 2", "fl %= 2 has operands of float and int, which SQL Server refuses (error 402), so the procedure cannot be created; write it without `%=`.")]
    [InlineData("WITH q AS (SELECT d AS e FROM dbo.v) UPDATE q SET e += 1", "e += 1 has operands of date and int, which SQL Server refuses (error 206), so the procedure cannot be created; write it without `+=`.")]
    [InlineData("UPDATE q SET n &= 1.5 FROM (SELECT * FROM dbo.v) AS q", "n &= 1.5 has operands of int and numeric, which SQL Server refuses (error 402), so the procedure cannot be created; convert the value to a type `&` takes beside int.")]
    [InlineData("MERGE dbo.v AS q USING (SELECT 1 AS id) AS s ON s.id = q.id WHEN MATCHED THEN UPDATE SET d += 1;", "d += 1 has operands of date and int, which SQL Server refuses (error 206), so the procedure cannot be created; write it without `+=`.")]
    public void A_refused_compound_assignment_through_another_source_is_named_with_the_table_s_type(string body, string message)
    {
        var (outcome, reader) = InKind("procedure", "", $"{body} SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, Through);

        Assert.Equal($"{reader}: {message}", Assert.Single(Refusals(outcome)).Message);
        Assert.Null(outcome.Expected().Objects[0].Results);
    }

    [Theory]
    // Taken, an expression's column, a column beside one of another table, and a synonym (docs/decisions/0225).
    [InlineData("UPDATE dbo.v SET n += 1")]
    [InlineData("UPDATE dbo.v SET e += CAST(1 AS date)")]
    [InlineData("UPDATE dbo.once SET d += 1")]
    [InlineData("UPDATE dbo.j SET d += 1, z = 1")]
    [InlineData("UPDATE dbo.other SET d += 1")]
    public void Nothing_is_said_of_a_compound_assignment_the_server_takes_or_does_not_read(string body)
    {
        var (outcome, _) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Through);

        Assert.Empty(Refusals(outcome));
    }

    private const string Through = """
        CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, n int NULL, d date NULL, fl float NULL);
        CREATE TABLE dbo.o (id int NOT NULL PRIMARY KEY, z int NULL);
        GO
        CREATE VIEW dbo.v AS SELECT id, n, d, fl, n + 1 AS e FROM dbo.t;
        GO
        CREATE VIEW dbo.once AS SELECT DISTINCT id, d FROM dbo.t;
        GO
        CREATE VIEW dbo.j AS SELECT t.id, t.d, o.z FROM dbo.t AS t JOIN dbo.o AS o ON o.id = t.id;
        GO
        CREATE FUNCTION dbo.f (@n int) RETURNS TABLE AS RETURN (SELECT d, fl FROM dbo.t WHERE n = @n);
        GO
        CREATE SYNONYM dbo.other FOR dbo.v;
        GO

        """;

    [Theory]
    [InlineData("~-2147483648", null)]
    [InlineData("-(2147483648) & 1", null)]
    [InlineData("~-(+2147483648)", null)]
    [InlineData("~2147483648", "~2147483648 has an operand of numeric")]
    [InlineData("~(-(-2147483648))", "~(-(-2147483648)) has an operand of numeric")]
    [InlineData("(-2147483648 / 7) & 1", "(-2147483648 / 7) & 1 has operands of numeric and int")]
    public void The_least_int_is_an_operand_of_a_bit_operator_where_its_signs_make_it_negative(string expression, string? refused)
    {
        var (outcome, _) = InKind("procedure", "", $"SELECT {expression} AS z", "Latin1_General_100_CI_AS", 170, Typed);

        if (refused is null)
        {
            Assert.Empty(Refusals(outcome));
            Assert.NotNull(outcome.Expected().Objects[0].Results);
        }
        else
        {
            Assert.Contains(refused, Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    // At 100 the server gives another error for two bits added; with no level known, only what every level refuses is said.
    [InlineData(100, "w.bt + w.bt", "8117")]
    [InlineData(110, "w.bt + w.bt", "402")]
    [InlineData(170, "w.bt + w.bt", "402")]
    [InlineData(180, "w.bt + w.bt", "402")]
    [InlineData(null, "w.bt + w.bt", "402, or 8117 at compatibility level 100")]
    [InlineData(null, "w.f % 2", "402")]
    // At 100 the server takes a datetime and a date added, so with no level known nothing is said.
    [InlineData(100, "CAST(w.d AS datetime) + w.d", null)]
    [InlineData(110, "CAST(w.d AS datetime) + w.d", "402")]
    [InlineData(170, "w.d + CAST(w.d AS datetime)", "402")]
    [InlineData(null, "CAST(w.d AS datetime) + w.d", null)]
    // Below 100 nothing was observed.
    [InlineData(90, "w.f % 2", null)]
    public void What_an_operator_is_refused_with_is_the_level_s(int? level, string expression, string? error)
    {
        var (outcome, _) = InKind("procedure", "", $"SELECT {expression} AS z FROM dbo.w AS w", "Latin1_General_100_CI_AS", level, Typed);

        if (error is null)
            Assert.Empty(Refusals(outcome));
        else
            Assert.Contains($"(error {error})", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Theory]
    // An operand's type that isn't known exactly: a string beside a number, a sign inside a product, which the server groups
    // otherwise than the parser, a function not listed, a column that isn't there, a CASE with a
    // branch of unknown type, and a bit under MAX, which is refused itself. A column that is only NULL is the NULL literal, which `+` and
    // ISNULL take, and with a minus before it is an int.
    [InlineData("SELECT ('1' * 2) % w.f AS z FROM dbo.w AS w")]
    [InlineData("SELECT w.id * -w.f * 2 % 2 AS z FROM dbo.w AS w")]
    [InlineData("SELECT d.n + d.n AS z FROM (SELECT NULL AS n) AS d")]
    [InlineData("SELECT d.n & 1 AS z FROM (VALUES (NULL)) AS d (n)")]
    [InlineData("SELECT ISNULL(d.n, w.d) AS z FROM (SELECT NULL AS n UNION ALL SELECT NULL) AS d CROSS JOIN dbo.w AS w")]
    [InlineData("SELECT d.n & d.n AS z FROM (SELECT -e.n AS n FROM (SELECT NULL AS n) AS e) AS d")]
    [InlineData("SELECT PARSENAME(N'a', 1) + w.x AS z FROM dbo.w AS w")]
    [InlineData("SELECT w.f % PARSENAME(N'a', 1) AS z FROM dbo.w AS w")]
    [InlineData("SELECT w.missing % w.f AS z FROM dbo.w AS w")]
    [InlineData("SELECT CASE WHEN w.id = 1 THEN LEN(w.vm) ELSE 'a' END & 'b' AS z FROM dbo.w AS w")]
    [InlineData("SELECT MAX(w.id) OVER () + NULL AS z FROM dbo.w AS w")]
    public void An_operand_whose_type_is_not_known_exactly_refuses_nothing(string query)
    {
        var (outcome, _) = InKind("procedure", "", query, "Latin1_General_100_CI_AS", 170, Typed);

        Assert.DoesNotContain(Refusals(outcome), w => w.Message.Contains("which SQL Server refuses (error ", StringComparison.Ordinal));
    }

    [Fact]
    public void An_operator_in_dynamic_sql_is_not_charged_to_the_module_that_runs_it()
    {
        var (outcome, _) = InKind("procedure", "", "EXEC (N'SELECT CAST(1 AS float) % 2 AS z'); SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, Typed);

        Assert.Empty(Refusals(outcome));
    }

    [Theory]
    // The left operand's refusal before the right's, a FROM's before the select list's, and a table variable's computed column first.
    [InlineData("SELECT (w.d + 1) & (w.f % 2) AS z FROM dbo.w AS w", "206")]
    [InlineData("SELECT (w.f % 2) & (w.d + 1) AS z FROM dbo.w AS w", "402")]
    [InlineData("SELECT w.f % 2 AS z FROM dbo.w AS w JOIN dbo.w AS k ON k.d = 1", "206")]
    [InlineData("DECLARE @t TABLE (y int CHECK (y & 1.5 = 1), d date, x AS (d + 1)); SELECT 5 AS z", "206")]
    public void Of_several_refused_operators_the_server_s_first_is_named(string body, string error)
    {
        var (outcome, _) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Typed);

        Assert.Contains($"(error {error})", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_function_whose_return_table_holds_a_refused_operator_is_refused()
    {
        var (outcome, _) = InKind("procedure", "", "SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, "CREATE FUNCTION dbo.m() RETURNS @r TABLE (d float NULL, x AS (d % 2)) AS BEGIN RETURN; END;");

        Assert.StartsWith("dbo.m: d % 2 has operands of float and int", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Theory]
    // Every column here is w.f, read through two views over each other. None has a type to refuse the operator by, so what reads one
    // is the same as what reads another; a type kept from halfway round the cycle would leave one refused.
    [InlineData("a.k")]
    [InlineData("a.o")]
    [InlineData("b.k")]
    [InlineData("b.o")]
    public void No_column_of_views_over_each_other_has_a_type_that_refuses_an_operator(string column)
    {
        const string first = "CREATE VIEW dbo.a AS SELECT w.f AS k, b.k AS o FROM dbo.w AS w CROSS JOIN dbo.b AS b;";
        const string second = "CREATE VIEW dbo.b AS SELECT k, o FROM dbo.a;";
        foreach (var views in new[] { $"{first}\nGO\n{second}", $"{second}\nGO\n{first}" })
        {
            var (outcome, _) = InKind("procedure", "", $"SELECT {column} % 2 AS z, 5 AS five FROM dbo.{column[..1]} AS {column[..1]}", "Latin1_General_100_CI_AS", 170, $"{Typed}\nGO\n{views}");

            Assert.Empty(Refusals(outcome));
            Assert.NotNull(outcome.Expected().Objects[0].Results);
        }
    }

    [Theory]
    // A type read through two views, and through views over each other, which the server can't create: asked about in either order.
    [InlineData("CREATE VIEW dbo.{0} AS SELECT f AS k FROM dbo.w;", "CREATE VIEW dbo.{1} AS SELECT k FROM dbo.{0};", "SELECT v.k % 2 AS z FROM dbo.{1} AS v", true)]
    [InlineData("CREATE VIEW dbo.{0} AS SELECT k FROM dbo.{1};", "CREATE VIEW dbo.{1} AS SELECT k FROM dbo.{0};", "SELECT v.k % 2 AS z FROM dbo.{0} AS v", false)]
    [InlineData("CREATE VIEW dbo.{0} AS SELECT k FROM dbo.{1};", "CREATE VIEW dbo.{1} AS SELECT k FROM dbo.{0};", "SELECT v.k % 2 AS z FROM dbo.{1} AS v", false)]
    public void An_operand_s_type_is_the_same_whichever_module_is_asked_about_first(string first, string second, string query, bool refused)
    {
        foreach (var names in new string[][] { ["a", "b"], ["b", "a"] })
        {
            string Named(string text) => string.Format(System.Globalization.CultureInfo.InvariantCulture, text, names[0], names[1]);
            foreach (var definitions in new string[][] { [Named(first), Named(second)], [Named(second), Named(first)] })
            {
                var (outcome, reader) = InKind("procedure", "", Named(query), "Latin1_General_100_CI_AS", 170, Typed, definitions);
                Assert.Equal(refused, Refusals(outcome).Any(w => w.Message.StartsWith(reader + ": ", StringComparison.Ordinal) && w.Message.Contains("(error 402)", StringComparison.Ordinal)));
            }
        }
    }

    [Theory]
    // A ~ before a sign is of the product after it to the server: ~-a / 1.5 is ~(-(a / 1.5)). Without a sign, or with parentheses, it is a's.
    [InlineData("~-w.id / 1.5", "~-w.id / 1.5 has an operand of numeric")]
    [InlineData("~+w.id / 1.5", "~+w.id / 1.5 has an operand of numeric")]
    [InlineData("-~-w.id / 1.5", "-~-w.id / 1.5 has an operand of numeric")]
    [InlineData("~-w.id * 2 / 1.5", "~-w.id * 2 / 1.5 has an operand of numeric")]
    [InlineData("~w.id / 1.5", null)]
    [InlineData("(~-w.id) / 1.5", null)]
    [InlineData("~(-w.id) / 1.5", null)]
    [InlineData("~-w.id * 2", null)]
    [InlineData("~-w.id + 1.5", null)]
    [InlineData("2 * ~-w.id", null)]
    [InlineData("2 * ~-w.id / 1.5", null)]
    public void A_bit_not_before_a_sign_is_of_the_product(string expression, string? refusal)
    {
        var (outcome, _) = InKind("procedure", "", $"SELECT {expression} AS z FROM dbo.w AS w", "Latin1_General_100_CI_AS", 170, Typed);
        var found = Refusals(outcome).Select(r => r.Message).ToList();
        if (refusal is null)
            Assert.Empty(found);
        else
            Assert.Contains(refusal, Assert.Single(found), StringComparison.Ordinal);
    }
}
