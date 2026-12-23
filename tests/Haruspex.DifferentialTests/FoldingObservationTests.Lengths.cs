namespace Haruspex.DifferentialTests;

/// <summary>
/// A string function's length the server folds when it derives the type. Folded, the length sets the type as a literal does; never
/// folded, the type is 8000 bytes, or the string's own. A length haruspex can't place gives an unknown, since a width too large is
/// no safe answer: ISNULL cuts to the server's (Haruspex.SqlServer.Inference's README.md, "What the server folds").
/// </summary>
public partial class FoldingObservationTests
{
    /// <summary>The types of <c>REPLICATE('abc', n)</c> and <c>LEFT(k.kind_name, n)</c>, a <c>varchar(20)</c>, for each length.</summary>
    private async Task<string[]> Lengths(params string[] lengths)
    {
        var types = await FoldedTypes(Kinds, [.. lengths.SelectMany(n => new[] { $"REPLICATE('abc', {n})", $"LEFT(k.serial, {n})" })]);
        return [.. types.Chunk(2).Zip(lengths, (t, n) => $"{n}: {Width(t[0])}, {Width(t[1])}")];
    }

    /// <summary>The type without whether it may be NULL.</summary>
    private static string Width(string type) => type.Replace(" not null", "", StringComparison.Ordinal).Replace(" null", "", StringComparison.Ordinal);

    [Fact]
    public async Task A_length_that_reads_a_column_a_variable_or_a_subquery_is_never_folded_unless_a_constant_decides_past_it()
    {
        string[] never =
        [
            "k.id", "k.id * 0 + 2", "k.id % 1", "k.id + NULL", "-k.id + 5", "@n", "@n + 1", "@n - 1 + 2", "LEN(@s)", "LEN(@s) - 1", "LEN(k.serial) - 1",
            "10 - LEN(k.kind_name)", "DATALENGTH(k.serial) / 2", "CHARINDEX('-', k.serial) - 1", "CHARINDEX('x', @s) + 1", "PATINDEX('%x%', k.serial)",
            "ABS(k.id)", "DATEPART(month, k.at)", "CAST(k.id AS int)", "CONVERT(int, @n)", "TRY_CAST(k.serial AS int)", "(SELECT 2)",
            "(SELECT MAX(t.id) FROM k2.tag AS t)", "ISNULL(k.id, 2)", "ISNULL(NULLIF(CHARINDEX('x', @s), 0) - 1, LEN(@s))", "NULLIF(k.id, 0)", "COALESCE(k.id, 2)",
            "CASE WHEN k.id > 0 THEN 2 ELSE 2 END", "IIF(k.id IS NULL, 5, 2)", "IIF(@n = 1, 2, 3)", "IIF(LEN(@s) > 5, 5, LEN(@s))",
            "CASE WHEN CHARINDEX('x', k.serial) > 0 THEN CHARINDEX('x', k.serial) - 1 ELSE LEN(k.serial) END", "ROW_NUMBER() OVER (ORDER BY k.id) * 0",
        ];

        Assert.Equal(never.Select(n => $"{n}: varchar(8000), varchar(20)"), await Lengths(never));
    }

    [Fact]
    public async Task A_length_a_constant_decides_may_be_folded_though_it_reads_a_column_and_which_constants_fold_follows_no_simple_rule()
    {
        // The answers of two columns: 'abc' twice and two characters where it folds to 2, 8000 bytes and the string's own where it doesn't.
        string[] folded =
        [
            "1 + 1", "3 - 1", "2 * 1", "7 / 3", "5 % 3", "6 & 3", "~(-3)", "CAST('2' AS int)", "ABS(-2)", "LEN('ab')", "DATEPART(day, '20200102')",
            "IIF(1 = 1, 2, k.id)", "CASE WHEN k.id = NULL THEN k.id ELSE 2 END", "COALESCE(2, k.id)", "COALESCE(NULL, 2)", "@@DATEFIRST * 0 + 2",
        ];
        Assert.Equal(folded.Select(n => $"{n}: varchar(6), varchar(2)"), await Lengths(folded));

        string[] not =
        [
            "CONVERT(tinyint, 2)", "CAST(2 AS bigint)", "ISNULL(2, 5)", "NULLIF(2, 5)", "CHOOSE(1, 2, 5)", "@@NESTLEVEL * 0 + 2", "@@SPID * 0 + 2",
            "@@TRANCOUNT * 0 + 2", "DATEPART(year, GETDATE()) * 0 + 2", "LEN(DB_NAME()) * 0 + 2",
        ];
        Assert.Equal(not.Select(n => $"{n}: varchar(8000), varchar(20)"), await Lengths(not));
    }

    [Fact]
    public async Task Isnull_cuts_to_the_length_a_folded_sum_gives_and_a_number_too_long_for_it_is_an_error_or_null()
    {
        // The IIF takes the literal and drops REPLICATE, whose width it still has: ISNULL's second argument is cut to it.
        Assert.Equal(
            ["o", "o", "o", "a", "error 8115", "NULL"],
            await Everywhere(Scalar,
            [
                "SELECT ISNULL(IIF(1 = 1, NULLIF('a', 'a'), REPLICATE(N'', 0 - 1)), 'order') AS v{0}",
                "SELECT ISNULL(IIF(1 = 1, NULLIF('a', 'a'), STUFF(N'a', 1, 1 + 0, N'x')), 'order') AS v{0}",
                "SELECT ISNULL(IIF(1 = 1, NULLIF('a', 'a'), LEFT(k.note, IIF(1 = 1, 1, k.id))), 'order') AS v FROM k2.kind AS k{0}",
                "SELECT ISNULL(SPACE(0 - 1), 'abcdef') AS v{0}",
                "SELECT ISNULL(SPACE(0 - 1), 12.5) AS v{0}",
                "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; SELECT ISNULL(SPACE(0 - 1), 12.5) AS v{0}",
            ]));
    }

    [Fact]
    public async Task Every_function_that_takes_a_length_takes_a_folded_ones_width()
    {
        Assert.Equal(
            [
                "varchar(6) null", "varchar(5) null", "varchar(1) null", "varchar(18) null", "varchar(18) null", "varchar(6) null",
                "varchar(3) null", "varchar(3) null", "varchar(3) null", "varbinary(3) null",
            ],
            await FoldedTypes(Kinds,
                "REPLICATE(k.serial, 0 + 0) + REPLICATE(NULLIF('ab', 'a'), 1 + 1)", "SPACE(2 + 3)", "SPACE(0 % 9)", "STUFF(k.serial, 1, 1 + 2, 'x')", "STUFF(k.serial, 2 - 1, 3, 'x')",
                "STR(1.5, 3 + 3)", "LEFT(k.serial, 1 + 2)", "RIGHT(k.serial, 1 + 2)", "SUBSTRING(k.serial, 1, 1 + 2)", "SUBSTRING(k.tag, 1, 1 + 2)"));
    }

    [Fact]
    public async Task A_max_string_stays_max_whatever_its_length_folds_to()
    {
        string[] max =
        [
            "REPLICATE(CAST(k.serial AS varchar(max)), 0 % 5)", "REPLICATE(CAST(k.serial AS varchar(max)), 1 + 1)", "STUFF(CAST(k.serial AS varchar(max)), 0 % 5, 1, 'x')",
            "STUFF(k.serial, 1 + 0, 1, CAST('x' AS varchar(max)))", "LEFT(CAST(k.serial AS varchar(max)), 1 + 1)", "RIGHT(CAST(k.serial AS varchar(max)), 1 + 1)",
            "SUBSTRING(CAST(k.serial AS varchar(max)), 1, 1 + 1)",
        ];
        Assert.All(await FoldedTypes(Kinds, max), t => Assert.Equal("varchar(max)", Width(t)));
    }
}
