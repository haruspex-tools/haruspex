using System.Data.Common;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The type of a CASE, IIF or COALESCE the server folds to one result when it derives the type. Folded, the expression is
/// that result converted to the type of highest precedence over every result, and it keeps the result's own type only where
/// the conversion changes nothing. The rules rest on these (Haruspex.SqlServer.Inference's README.md, "What the server
/// folds"; decision 0182). A random query maker found the first test's twelve cases.
/// </summary>
public partial class FoldingObservationTests
{
    /// <summary>A variable of each kind the shrunk cases read, declared in each batch.</summary>
    private const string Variables = "DECLARE @a1 nvarchar(40) = N'abc', @vb varbinary(16) = 0x0102, @n int = 1, @b bit = 1, @s varchar(11) = 'x', @d38 decimal(38,0) = 1;";

    private const string Kinds = "FROM k2.kind AS k";

    /// <summary>
    /// The type of <c>SELECT {expression} AS v {from}</c> after <see cref="Variables"/>, as the server describes it, with whether
    /// it may be NULL, and as <c>SELECT … INTO</c> stores it, which must agree; an error's number where running it fails.
    /// </summary>
    private async Task<string[]> FoldedTypes(string from, params string[] expressions) => await FoldedTypesAt(null, from, expressions);

    /// <summary><see cref="FoldedTypes"/> at <paramref name="levels"/> only, or at every level where null.</summary>
    private async Task<string[]> FoldedTypesAt(IReadOnlyList<int>? levels, string from, params string[] expressions) =>
        await Everywhere(async (connection, query) =>
        {
            var parts = query.Split('\u0001');
            var described = await DescribedWithNulls(connection, parts[0]);
            var stored = await Stored(connection, parts[1]);
            if (described == stored)
                return described;
            return stored.StartsWith("error", StringComparison.Ordinal) ? $"{described}, run {stored}" : $"described {described}, stored {stored}";
        }, [.. expressions.Select(e => $"{Variables} SELECT {e} AS v {from}{{0}}\u0001{Variables} SELECT {e} AS v INTO #folded {from}{{0}};")], levels);

    private static async Task<string> DescribedWithNulls(DbConnection connection, string batch)
    {
        await using var describe = Command(connection, "SELECT TOP (1) CONCAT(system_type_name, IIF(is_nullable = 1, ' null', ' not null'), error_message) FROM sys.dm_exec_describe_first_result_set(@q, NULL, 0);", batch);
        return (string)(await describe.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    /// <summary>
    /// Runs <paramref name="batch"/>, which stores its row in <c>#folded</c>, and gives the column's type as stored, read in the
    /// same batch (the table is gone once <c>sp_executesql</c> returns).
    /// </summary>
    private static async Task<string> Stored(DbConnection connection, string batch)
    {
        await using var run = Command(connection, "EXEC sp_executesql @q;", batch + """
             SELECT CONCAT(TYPE_NAME(system_type_id),
               CASE WHEN TYPE_NAME(system_type_id) IN ('decimal', 'numeric') THEN CONCAT('(', precision, ',', scale, ')')
                    WHEN TYPE_NAME(system_type_id) IN ('nvarchar', 'nchar') THEN IIF(max_length = -1, '(max)', CONCAT('(', max_length / 2, ')'))
                    WHEN TYPE_NAME(system_type_id) IN ('varchar', 'char', 'varbinary', 'binary') THEN IIF(max_length = -1, '(max)', CONCAT('(', max_length, ')'))
                    WHEN TYPE_NAME(system_type_id) IN ('datetime2', 'time', 'datetimeoffset') THEN CONCAT('(', scale, ')') ELSE '' END,
               IIF(is_nullable = 1, ' null', ' not null'))
             FROM tempdb.sys.columns WHERE object_id = OBJECT_ID('tempdb..#folded');
             """);
        try
        {
            return (string)(await run.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
        }
        catch (SqlException e)
        {
            return $"error {e.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        }
    }

    [Fact]
    public async Task The_query_makers_twelve_shrunk_cases_take_the_type_of_the_result_the_server_folds_to()
    {
        // The random query maker's twelve findings, shrunk (two pairs are the same expression; seed 1's second was in a procedure with joins and
        // APPLY, seed 2's first in a CTE read by a subquery). Each condition or first argument is a constant, so the server
        // folds to one result and gives its type, where haruspex gave the type over every result.
        var types = await FoldedTypes(Kinds,
            "IIF(0 > 0, 0.0, CAST(NULL AS decimal(19, 4)))",
            "(SELECT COALESCE(N'', CAST(NULL AS nvarchar(40))) FROM k2.kind AS j CROSS APPLY (SELECT TOP (1) t.id FROM k2.tag AS t) AS a WHERE j.id = k.id)",
            "COALESCE(N'', k.kind_name)",
            "(SELECT c.x FROM (SELECT CASE WHEN N'' = CAST(NULL AS nvarchar(40)) THEN CAST(k.note AS nvarchar(4000)) ELSE N'' END AS x) AS c)",
            "CASE WHEN 0x > 0x THEN CAST(k.note AS nvarchar(4000)) ELSE @a1 END",
            "IIF(CAST(NULL AS nvarchar(40)) BETWEEN N'' AND N'', CAST(N'' AS varbinary(40)), 0x)",
            "CASE WHEN CAST(1 AS bit) > CAST(1 AS bit) THEN k.serial ELSE k.kind_name END",
            "COALESCE(N'', k.kind_name)",
            "CASE WHEN $1.25 >= CAST(NULL AS money) THEN 0.0 ELSE CAST(NULL AS decimal(19, 4)) END",
            "COALESCE(CAST(NULL AS nvarchar(40)), N'')",
            "COALESCE(0x, CAST(NULL AS varbinary(16)))",
            "COALESCE(CAST(NULL AS nvarchar(40)), N'')");
        Assert.Equal(
            [
                "decimal(19,4) null", "nvarchar(1) null", "nvarchar(1) not null", "nvarchar(1) null", "nvarchar(40) null",
                "varbinary(1) not null", "varchar(11) not null", "nvarchar(1) not null", "decimal(19,4) null", "nvarchar(1) not null",
                "varbinary(1) not null", "nvarchar(1) not null",
            ],
            types);

        // With the constant a column or a variable, nothing folds and the type is over every result.
        Assert.Equal(
            ["numeric(19,4) null", "varchar(20) null", "varbinary(16) null", "varbinary(1) not null", "nvarchar(40) null"],
            await FoldedTypes(Kinds,
                "IIF(k.id > 0, 0.0, CAST(NULL AS decimal(19, 4)))", "CASE WHEN @b > CAST(1 AS bit) THEN k.serial ELSE k.kind_name END",
                "COALESCE(@vb, 0x)", "COALESCE(0x, @vb)", "COALESCE(@a1, N'')"));
    }

    [Fact]
    public async Task A_folded_string_or_binary_keeps_its_own_length_beside_a_longer_varying_one_of_its_kind()
    {
        // The conversion to a longer varying type of the same kind (national or not, string or binary) changes nothing, so it
        // is left out and the result keeps its type: varchar(11) beside varchar(20), nvarchar(1) beside nvarchar(11),
        // varbinary(1) beside varbinary(16), and a NULL cast's own length.
        Assert.Equal(
            ["varchar(11) not null", "varchar(11) null", "varchar(3) not null", "nvarchar(2) not null", "varbinary(1) not null", "varchar(5) null"],
            await FoldedTypes(Kinds,
                "IIF(1 = 1, k.kind_name, k.serial)", "CASE WHEN 1 = 1 THEN @s ELSE k.serial END", "IIF(1 = 1, 'abc', k.kind_name)",
                "COALESCE(N'ab', k.note)", "COALESCE(0x, k.tag)", "IIF(1 = 1, CAST(NULL AS varchar(5)), k.kind_name)"));
    }

    [Fact]
    public async Task A_folded_fixed_length_string_or_binary_keeps_its_type_beside_a_varying_one()
    {
        // char into varchar, nchar into nvarchar and binary into varbinary change nothing either: char(4), nchar(2), binary(2).
        Assert.Equal(
            ["char(4) null", "nchar(2) null", "binary(2) null", "nchar(2) null", "binary(2) null"],
            await FoldedTypes(Kinds,
                "IIF(1 = 1, k.fixed, k.kind_name)", "IIF(1 = 1, CAST(N'a' AS nchar(2)), k.note)",
                "COALESCE(CAST(0x01 AS binary(2)), CAST(0x01 AS varbinary(5)))", "COALESCE(CAST(N'a' AS nchar(2)), k.note)",
                "IIF(1 = 1, CAST(0x01 AS binary(2)), CAST(0x01 AS varbinary(5)))"));
    }

    [Fact]
    public async Task A_folded_decimal_keeps_its_own_name_beside_a_numeric_of_the_same_digits()
    {
        // The chain's decimal is named as its first decimal is, numeric here; folded to a decimal of the same precision and
        // scale it is that decimal, as named. Folded to one of other digits it is converted, and is the chain's numeric.
        Assert.Equal(
            ["decimal(19,4) null", "numeric(19,4) null", "decimal(19,4) null", "numeric(5,2) null", "numeric(19,4) null", "decimal(19,4) null", "numeric(19,4) null"],
            await FoldedTypes(Kinds,
                "IIF(0 > 0, 0.0, CAST(NULL AS decimal(19, 4)))", "COALESCE(CAST(1 AS numeric(19,4)), CAST(2 AS decimal(19,4)))",
                "COALESCE(CAST(1 AS decimal(19,4)), CAST(2 AS numeric(19,4)))", "IIF(1 = 0, CAST(1 AS decimal(5,2)), CAST(1 AS numeric(5,2)))",
                "IIF(1 = 1, CAST(1 AS numeric(19,4)), CAST(2 AS decimal(19,4)))", "IIF(1 = 1, CAST(1 AS decimal(19,4)), CAST(2 AS numeric(19,4)))",
                "IIF(0 = 0, 0.0, CAST(NULL AS decimal(19, 4)))"));
    }

    [Fact]
    public async Task A_folded_result_takes_the_type_over_every_result_where_converting_it_changes_the_value()
    {
        // Padding, national text, max, a collation, other digits, another type: the conversion stays, so the type is the
        // chain's. The kind of value still follows precedence: IIF(1 = 1, 'abc', 5) is int, and running it fails (245).
        Assert.Equal(
            [
                "char(5) null", "binary(5) null", "char(5) null", "nvarchar(40) null", "nvarchar(4) not null", "varchar(max) null", "varbinary(max) null",
                "varchar(11) null", "decimal(10,2) null", "decimal(6,3) null", "decimal(38,0) null", "bigint null", "int null",
                "numeric(2,1) null", "float null", "money null", "decimal(19,4) null", "datetime2(3) null", "datetime2(7) null",
                "varchar(11) null", "int null, run error 245",
            ],
            await FoldedTypes(Kinds,
                "COALESCE(CAST('a' AS char(2)), CAST('b' AS char(5)))", "COALESCE(CAST(0x01 AS binary(2)), CAST(0x01 AS binary(5)))",
                "IIF(1 = 1, CAST('a' AS char(2)), CAST('b' AS char(5)))",
                "IIF(1 = 1, 'abc', k.note)", "IIF(1 = 1, 'abc', N'abcd')", "IIF(1 = 1, 'abc', CAST(k.note AS varchar(max)))",
                "IIF(1 = 1, CAST(0x01 AS varbinary(2)), CAST(0x01 AS varbinary(max)))", "COALESCE('ab', k.code)",
                "IIF(1 = 1, CAST(1 AS decimal(5,2)), CAST(1 AS decimal(10,2)))", "IIF(1 = 1, CAST(1 AS decimal(5,2)), CAST(1 AS decimal(5,3)))",
                "CASE WHEN 0 > 0 THEN CAST(NULL AS decimal(38,0)) ELSE 0.1234567891 END", "COALESCE(1, k.big)", "IIF(1 = 1, CAST(1 AS tinyint), 300)",
                "IIF(1 = 1, 5, 2.5)", "COALESCE(CAST(1 AS real), CAST(1 AS float))", "COALESCE(CAST(1 AS smallmoney), k.amount)",
                "IIF(1 = 1, k.amount, k.price)", "COALESCE(CAST('20260101' AS date), k.at)", "IIF(1 = 1, k.at, CAST(NULL AS datetime2(7)))",
                "IIF(1 = 1, NULL, k.kind_name)", "IIF(1 = 1, 'abc', 5)"));
    }

    [Fact]
    public async Task A_case_folds_only_where_its_constants_decide_the_result_every_row_takes()
    {
        // kind_name, varchar(11), where it folds; serial's varchar(20) where it does not. Literal comparisons fold, across
        // integer, decimal and money; money of more than four places does not, nor binary of two lengths. A comparison with
        // NULL is UNKNOWN, even of a column. AND and OR fold where a constant decides them. A column, a variable or a subquery
        // never folds, under any operator, function or cast, nor beside NULL, nor does a function of literals the database's
        // collation or the moment decides; LEN, ABS and CAST of literals fold. A dead branch before a condition on a column
        // is not removed.
        string[] folded =
        [
            "IIF(1 = 1.0, k.kind_name, k.serial)", "IIF($1.5 = 1.5, k.kind_name, k.serial)", "IIF(2147483648 > 2147483647, k.kind_name, k.serial)",
            "IIF(-1 < 0, k.kind_name, k.serial)", "IIF(1.23456 = $1.2346, k.serial, k.kind_name)", "IIF(0x0102 > 0x0101, k.kind_name, k.serial)",
            "IIF(0x = 0x, k.kind_name, k.serial)", "IIF(1 = CAST(NULL AS int), k.serial, k.kind_name)", "IIF(NULL = NULL, k.serial, k.kind_name)",
            "IIF(k.id = NULL, k.serial, k.kind_name)", "IIF(1 BETWEEN NULL AND 2, k.serial, k.kind_name)", "IIF(1 NOT IN (2, NULL), k.serial, k.kind_name)",
            "IIF(0x IS NULL, k.serial, k.kind_name)", "IIF(CAST(NULL AS varchar(3)) IS NULL, k.kind_name, k.serial)", "IIF(NOT (1 = NULL OR 1 = 0), k.serial, k.kind_name)",
            "IIF(k.id > 0 OR 1 = 1, k.kind_name, k.serial)", "IIF(1 = 0 AND k.id > 0, k.serial, k.kind_name)", "CASE 1 WHEN 2 THEN k.serial ELSE k.kind_name END",
            "CASE WHEN 1 = 0 THEN k.serial WHEN 1 = 1 THEN k.kind_name ELSE k.serial END", "CASE WHEN 1 = 1 THEN k.kind_name WHEN k.id > 0 THEN k.serial ELSE k.serial END",
            "IIF(LEN(N'') = 0, k.kind_name, k.serial)", "IIF(CAST('1' AS int) = 1, k.kind_name, k.serial)", "IIF('a' = 'A', k.kind_name, k.serial)",
            "IIF(IIF(1 = 1, 1, 0) = 1, k.kind_name, k.serial)",
        ];
        string[] unfolded =
        [
            "IIF($1.00001 = 1, k.serial, k.kind_name)", "IIF(0x01 = 0x0100, k.serial, k.kind_name)", "IIF(k.id > 0 AND 1 = 1, k.kind_name, k.serial)",
            "IIF(@b = 1, k.kind_name, k.serial)", "IIF(@n IS NULL, k.serial, k.kind_name)", "IIF((SELECT 1) = 1, k.kind_name, k.serial)",
            "IIF(k.id * 0 = 0, k.kind_name, k.serial)", "IIF(k.id + NULL IS NULL, k.kind_name, k.serial)", "IIF(LEN(k.kind_name) >= 0, k.kind_name, k.serial)",
            "IIF(ISNULL(k.qty, 1) = 1, k.kind_name, k.serial)", "IIF(k.kind_name LIKE @s + '%', k.kind_name, k.serial)", "IIF(UPPER('a') = 'A', k.kind_name, k.serial)",
            "IIF(GETDATE() > '20000101', k.kind_name, k.serial)", "CASE WHEN 1 = 0 THEN k.serial WHEN k.id > 0 THEN k.kind_name ELSE k.kind_name END",
            "CASE WHEN k.id > 0 THEN k.kind_name WHEN 1 = 1 THEN k.kind_name ELSE k.serial END", "CASE k.id WHEN 1 THEN k.kind_name ELSE k.serial END",
        ];
        var types = await FoldedTypes(Kinds, [.. folded, .. unfolded]);
        Assert.Equal([.. folded.Select(_ => "varchar(11) not null"), .. unfolded.Select(_ => "varchar(20) null")], types);
    }

    [Fact]
    public async Task A_predicate_over_a_column_a_variable_or_a_subquery_never_folds()
    {
        // LIKE and IS [NOT] DISTINCT FROM with any operand a column or a variable, NULL beside it or not (unlike a comparison:
        // k.id = NULL is UNKNOWN); EXISTS, IN, ANY and ALL over a subquery, even of constants; PARSE, TRY_PARSE and AT TIME
        // ZONE of a column. Each gives serial's varchar(20), and the same predicates over literals alone fold.
        string[] unfolded =
        [
            "IIF(k.kind_name LIKE NULL, k.serial, k.kind_name)", "IIF('abc' LIKE k.serial, k.kind_name, k.serial)",
            "IIF(NOT (k.kind_name LIKE k.serial), k.kind_name, k.serial)", "IIF(TRIM(k.kind_name) LIKE 'a%' ESCAPE '!', k.kind_name, k.serial)",
            "IIF(EXISTS (SELECT 1 FROM k2.kind AS i WHERE i.id = k.id), k.kind_name, k.serial)", "IIF(NOT EXISTS (SELECT 1), k.serial, k.kind_name)",
            "IIF(k.id IN (SELECT i.id FROM k2.kind AS i), k.kind_name, k.serial)", "IIF(1 IN (SELECT 1), k.kind_name, k.serial)",
            "IIF(k.id NOT IN (SELECT i.id FROM k2.kind AS i), k.kind_name, k.serial)", "IIF(k.id = ANY (SELECT i.id FROM k2.kind AS i), k.kind_name, k.serial)",
            "IIF(1 = ANY (SELECT 1), k.kind_name, k.serial)", "IIF(NULL = ANY (SELECT i.id FROM k2.kind AS i), k.serial, k.kind_name)",
            "IIF(k.id > ALL (SELECT i.id FROM k2.kind AS i), k.kind_name, k.serial)", "IIF(k.serial IS DISTINCT FROM 'x', k.kind_name, k.serial)",
            "IIF(k.serial IS NOT DISTINCT FROM NULL, k.serial, k.kind_name)", "IIF(@s IS DISTINCT FROM NULL, k.kind_name, k.serial)",
            "IIF(PARSE(CAST(k.id AS varchar(11)) AS int) > 0, k.kind_name, k.serial)", "IIF(TRY_PARSE(k.serial AS int) > 0, k.kind_name, k.serial)",
            "IIF(k.at AT TIME ZONE 'UTC' IS NULL, k.kind_name, k.serial)",
        ];
        string[] folded = ["IIF('abc' LIKE 'a%', k.kind_name, k.serial)", "IIF(1 IS DISTINCT FROM 2, k.kind_name, k.serial)"];
        var types = await FoldedTypes(Kinds, [.. unfolded, .. folded]);
        Assert.Equal([.. unfolded.Select(_ => "varchar(20) null"), .. folded.Select(_ => "varchar(11) not null")], types);
    }

    [Fact]
    public async Task Regexp_like_over_a_column_or_a_variable_never_folds()
    {
        await server.NeedsAsync(ServerFeature.Level170);

        // At 170 only: REGEXP_LIKE raises 195 below it (docs/built-in-functions.md, "Regular expressions"). With
        // a column or a variable as any operand, NULL beside it or not, it never folds; a constant beside it still decides OR;
        // over literals alone it folds.
        string[] unfolded =
        [
            "IIF(REGEXP_LIKE(k.note, N'^a'), k.kind_name, k.serial)", "IIF(NOT REGEXP_LIKE(TRIM(k.note), N'^[a-z]+@[a-z]+$'), k.kind_name, k.serial)",
            "IIF(REGEXP_LIKE(@a1, N'^a'), k.kind_name, k.serial)", "IIF(REGEXP_LIKE(N'abc', k.note), k.kind_name, k.serial)",
            "IIF(REGEXP_LIKE(k.note, NULL), k.serial, k.kind_name)", "IIF(REGEXP_LIKE(k.note, N'^a', NULL), k.serial, k.kind_name)",
            "IIF(REGEXP_LIKE(k.note, N'^a', 'i'), k.kind_name, k.serial)", "IIF(REGEXP_LIKE(k.note, N'^a') AND 1 = 1, k.kind_name, k.serial)",
        ];
        string[] folded = ["IIF(REGEXP_LIKE(k.note, N'^a') OR 1 = 1, k.kind_name, k.serial)", "IIF(REGEXP_LIKE(N'abc', N'^a'), k.kind_name, k.serial)"];
        var types = await FoldedTypesAt([170], Kinds, [.. unfolded, .. folded]);
        Assert.Equal([.. unfolded.Select(_ => "varchar(20) null"), .. folded.Select(_ => "varchar(11) not null")], types);

        // Three literals of different lengths, every condition reading a column: the type over every result.
        Assert.Equal(
            ["nvarchar(25) not null"],
            await FoldedTypesAt([170], Kinds,
                "CASE WHEN k.note IS NULL OR NOT REGEXP_LIKE(TRIM(k.note), N'^[a-z]+@[a-z]+$') THEN N'missing or malformed note' " +
                "WHEN k.id > 1 THEN N'abc' ELSE N'fine' END"));
    }

    [Fact]
    public async Task A_constant_that_raises_is_not_folded_when_the_type_is_derived_and_fails_when_run()
    {
        // A division by zero, a string that is not a number and an overflow, in a condition or as COALESCE's first argument:
        // the server describes the type over every result, and running it fails (8134, 245, 8115, 220).
        Assert.Equal(
            ["varchar(20) null, run error 8134", "varchar(20) null, run error 245", "varchar(20) null, run error 8115", "varchar(20) null, run error 220", "int null, run error 8134"],
            await FoldedTypes(Kinds,
                "IIF(1 / 0 > 0, k.kind_name, k.serial)", "IIF(CAST('x' AS int) = 1, k.kind_name, k.serial)", "IIF(2147483647 + 1 > 0, k.kind_name, k.serial)",
                "IIF(CAST(300 AS tinyint) = 1, k.kind_name, k.serial)", "COALESCE(1 / 0, k.qty)"));
    }

    [Fact]
    public async Task Coalesce_folds_to_its_first_constant_other_than_null_or_to_its_one_argument_left()
    {
        // NULL constants first are passed over; a constant other than NULL after them is the result, and so is a lone argument
        // left. A first argument that is not constant (a column, a variable, ISNULL even of a literal) folds nothing, even
        // where a later constant leaves the rest unread.
        Assert.Equal(
            [
                "varchar(2) not null", "varchar(2) not null", "varchar(11) not null", "int not null", "varchar(2) not null", "varchar(2) null",
                "varchar(40) null", "varchar(11) null", "varchar(11) null", "nvarchar(40) null", "nvarchar(40) null", "nvarchar(40) null",
            ],
            await FoldedTypes(Kinds,
                "COALESCE('ab', k.kind_name)", "COALESCE(CAST(NULL AS varchar(40)), 'ab', k.kind_name)", "COALESCE(CAST(NULL AS varchar(40)), k.kind_name)",
                "COALESCE(1, k.qty)", "COALESCE(NULLIF('ab', 'a'), k.kind_name)", "COALESCE(LEFT('abc', 2), k.kind_name)",
                "COALESCE(CAST(NULL AS varchar(40)), k.kind_name, 'ab')", "COALESCE(UPPER('ab'), k.kind_name)", "COALESCE(@s, k.kind_name)",
                "COALESCE(k.serial, 'ab', k.note)", "COALESCE(ISNULL('ab', k.serial), k.note)", "COALESCE(k.kind_name, k.note)"));
    }

    [Fact]
    public async Task A_folded_type_carries_through_a_view_a_derived_table_and_a_set_operation()
    {
        // The view's column folds to kind_name; a derived table's folded column, and a UNION ALL beside a literal, keep
        // varchar(11); beside serial the set operation's chain is varchar(20).
        Assert.Equal(["varchar(11) not null"], await FoldedTypes("FROM k2.folded_kind AS k", "k.folded"));
        Assert.Equal(
            ["varchar(11) not null"],
            await FoldedTypes("FROM (SELECT IIF(1 = 1, kind_name, serial) AS f FROM k2.kind UNION ALL SELECT 'x') AS k", "k.f"));
        Assert.Equal(
            ["varchar(20) null"],
            await FoldedTypes("FROM (SELECT IIF(1 = 1, kind_name, serial) AS f FROM k2.kind UNION ALL SELECT serial FROM k2.kind) AS k", "k.f"));
    }
}
