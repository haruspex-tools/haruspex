using System.Globalization;

namespace Haruspex.DifferentialTests;

/// <summary>Which expressions of only NULL the server takes as a NULL constant when it derives a type, at every level and plan.</summary>
public partial class FoldingObservationTests
{
    private const string Null = "CAST(NULL AS varchar(16))";

    /// <summary>Those haruspex takes as NULL constants too (<c>Typer.IsNullConstant</c>).</summary>
    private static readonly string[] NullConstants =
    [
        "NULL", Null, "CONVERT(varchar(16), NULL)", "TRY_CAST(NULL AS varchar(16))", "TRY_CONVERT(varchar(16), NULL)", $"CAST({Null} AS varchar(12))",
        $"COALESCE({Null}, {Null})", $"COALESCE({Null}, NULL)", $"COALESCE(COALESCE({Null}, NULL), {Null})", $"CAST(COALESCE({Null}, {Null}) AS varchar(12))",
        "ISNULL(NULL, NULL)",
        $"IIF(1 = 1, {Null}, {Null})", $"IIF(1 = 1, {Null}, 'bb')", $"IIF(1 = 0, 'bb', {Null})", $"CASE WHEN 1 = 0 THEN {Null} END", $"CASE 1 WHEN 1 THEN {Null} END",
        $"CAST(IIF(1 = 1, {Null}, {Null}) AS varchar(12))",
        $"NULLIF({Null}, 'x')", $"NULLIF({Null}, NULL)", $"NULLIF({Null}, k.kind_name)", $"NULLIF({Null}, @s)", $"CAST(NULLIF({Null}, 'x') AS varchar(12))",
        $"{Null} + {Null}", $"{Null} + 'b'", $"'b' + {Null}", "CAST(NULL + 1 AS varchar(16))", $"CAST({Null} + 'b' AS varchar(12))",
    ];

    /// <summary>Those the server folds, though haruspex doesn't say so: a CASE or COALESCE they decide is unknown.</summary>
    private static readonly string[] OtherNullConstants =
        ["CONVERT(varchar(16), NULL, 0)", "NULLIF('b', 'b')", $"LEFT({Null}, 3)", $"REPLACE({Null}, 'a', 'b')", "CAST(CAST(NULL AS int) * 1 AS varchar(16))", "CAST(-CAST(NULL AS int) AS varchar(16))"];

    /// <summary>Those always NULL that the server doesn't fold.</summary>
    private static readonly string[] NullsNotFolded =
    [
        $"ISNULL({Null}, NULL)", $"ISNULL({Null}, {Null})", $"ISNULL(NULL, {Null})", $"CAST(ISNULL({Null}, {Null}) AS varchar(16))",
        $"IIF(k.id = 1, {Null}, {Null})", $"IIF(@n = 1, {Null}, {Null})", $"CAST(IIF(k.id = 1, {Null}, {Null}) AS varchar(16))",
        $"CHOOSE(1, {Null}, {Null})", $"CHOOSE(k.id, {Null}, {Null})",
        $"{Null} + k.kind_name", $"k.kind_name + {Null}", $"{Null} + @s", $"UPPER({Null})", $"(SELECT {Null})",
    ];

    /// <summary>
    /// How the server types an IIF each of <paramref name="values"/> decides by <c>IS NULL</c>, by a comparison and by <c>IS NOT NULL</c>, one text for each:
    /// <c>varchar(1)</c>, the literal's, where it folds, and <c>varchar(16)</c> where it doesn't.
    /// </summary>
    private async Task<string[]> DecidedBy(IEnumerable<string> values)
    {
        var types = await FoldedTypes(Kinds, [.. values.SelectMany(v => new[]
        {
            $"IIF({v} IS NULL, 'a', {Null})", $"IIF({v} = 'x', {Null}, 'a')", $"IIF({v} IS NOT NULL, {Null}, 'a')",
        })]);
        return [.. types.Select(Width).Chunk(3).Select(t => string.Join(", ", t.Distinct()))];
    }

    [Fact]
    public async Task Which_expressions_of_only_null_are_a_null_constant_at_every_level()
    {
        Assert.All(await DecidedBy([.. NullConstants, .. OtherNullConstants]), t => Assert.Equal("varchar(1)", t));
        Assert.All(await DecidedBy(NullsNotFolded), t => Assert.Equal("varchar(16)", t));

        // First in a COALESCE each is passed over, and the literal after it is the result; a bare NULL is an argument like any other there.
        Assert.All(await FoldedTypes(Kinds, [.. NullConstants.Select(v => $"COALESCE({v}, 'a')")]), t => Assert.Equal("varchar(1) not null", t));
        Assert.DoesNotContain("varchar(1) not null", await FoldedTypes(Kinds, [.. NullsNotFolded.Select(v => $"COALESCE({v}, 'a')")]));
    }

    [Fact]
    public async Task A_null_of_a_max_type_is_no_null_constant()
    {
        // Nor is one cast on to a short type, nor a short NULL a CASE picks beside a longer type. nvarchar(max) is one by itself but not joined to
        // a string, so haruspex takes no large type as a constant.
        const string Long = "CAST(NULL AS varchar(max))";
        Assert.All(
            await DecidedBy([
                Long, "CAST(NULL AS varbinary(max))", $"CAST({Long} AS varchar(16))", $"NULLIF({Long}, 'x')", $"COALESCE({Long}, {Long})", $"{Null} + {Long}",
                "CAST(NULL AS nvarchar(max)) + 'b'", $"IIF(1 = 1, {Null}, {Long})", $"IIF(1 = 1, {Null}, CAST(NULL AS nvarchar(max)))",
            ]),
            t => Assert.Equal("varchar(16)", t));
        Assert.All(await DecidedBy(["CAST(NULL AS nvarchar(max))", "CAST(CAST(NULL AS nvarchar(max)) AS varchar(16))"]), t => Assert.Equal("varchar(1)", t));
    }

    [Fact]
    public async Task Coalesce_of_only_null_has_the_type_of_its_last_argument_unless_that_is_bare()
    {
        // Folded to the last; where that is a bare NULL, the type over them all.
        Assert.Equal(
            ["varchar(5) null", "nvarchar(3) null", "char(8) null", "varchar(20) null", "varchar(16) null", "nvarchar(16) null"],
            await FoldedTypes(Kinds,
                $"COALESCE({Null}, CAST(NULL AS varchar(5)))", $"COALESCE({Null}, CAST(NULL AS nvarchar(3)))", $"COALESCE({Null}, CAST(NULL AS char(8)))",
                $"COALESCE(NULLIF({Null}, 'x'), CAST(NULL AS varchar(20)))", $"COALESCE({Null}, CAST(NULL AS varchar(5)), NULL)", $"COALESCE({Null}, CAST(NULL AS nvarchar(3)), NULL)"));

        // A bare NULL after a column is an argument left too, so nothing folds; before it, it is passed over.
        Assert.Equal(
            ["varchar(40) null", "varchar(11) not null"],
            await FoldedTypes(Kinds, "COALESCE(CAST(NULL AS varchar(40)), k.kind_name, NULL)", "COALESCE(CAST(NULL AS varchar(40)), NULL, k.kind_name)"));
    }

    [Fact]
    public async Task A_null_added_to_a_string_is_the_string_where_concat_null_yields_null_is_off_and_to_a_number_is_null()
    {
        (string Sum, string Off)[] sums =
        [
            ($"{Null} + 'a'", "a"), ($"'a' + {Null}", "a"), ("NULL + 'a'", "a"), ("CAST(NULL AS nchar(2)) + N'a'", "a"), ("CAST(NULL AS varbinary(2)) + 0x61", "a"),
            ("CAST(NULL AS int) + 1", "crates"), ("NULL + 1", "crates"), ("CAST(NULL AS int) + '1'", "crates"), ($"{Null} + 1", "crates"), ($"{Null} + 1.5", "crates"),
            ("TRY_CAST(NULL AS money) + '1'", "crates"), ("NULL + 1 + '1'", "crates"), ("'1' + (1 + NULL)", "crates"), ("CAST(NULL AS varbinary(2)) + 1", "crates"),
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var level in server.Levels(Levels))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level.ToString(CultureInfo.InvariantCulture)};", token);
            await using var connection = await scratch.OpenAsync(token);
            async Task<string> Given(string query)
            {
                await using var command = Command(connection, "EXEC sp_executesql @q;", query);
                return (string)(await command.ExecuteScalarAsync(token))!;
            }

            foreach (var (sum, off) in sums)
            {
                var query = $"SELECT COALESCE(CAST({sum} AS varchar(10)), 'crates')";
                Assert.Equal($"{level} {sum}: crates", $"{level} {sum}: {await Given("SET CONCAT_NULL_YIELDS_NULL ON; " + query)}");
                Assert.Equal($"{level} {sum}: {off}", $"{level} {sum}: {await Given("SET CONCAT_NULL_YIELDS_NULL OFF; " + query)}");
            }
        }
    }
}
