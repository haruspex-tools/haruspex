using Haruspex.SqlServer.Inference;

namespace Haruspex.DifferentialTests;

// NCHAR, the one string function whose result type depends on the database: nchar(1), or nvarchar(2) under a default collation
// that reads supplementary characters, the same collations under which LEN counts a surrogate pair as one character
// (Len_counts_a_surrogate_pair_as_one_only_under_a_supplementary_character_collation). Decision 0198 gives the rule these
// rest on.
public partial class FunctionObservationTests
{
    /// <summary>
    /// The calls each database below is read with: the type of a literal's, of one collated to a supplementary-character
    /// collation and from one; then the bytes of each code, in hexadecimal, or <c>null</c>.
    /// </summary>
    private const string NcharTypes = """
        SELECT name + ' ' + system_type_name AS c
        FROM sys.dm_exec_describe_first_result_set(N'SELECT NCHAR(65) AS a, NCHAR(65) COLLATE Latin1_General_100_CI_AS_SC AS b,
            NCHAR(128512) COLLATE SQL_Latin1_General_CP1_CI_AS AS c', NULL, 0)
        ORDER BY column_ordinal;
        """;

    private const string NcharCodes = """
        DECLARE @none int = NULL;
        SELECT CONVERT(varchar(20), CAST(NCHAR(-1) AS varbinary(8)), 1) AS below, CONVERT(varchar(20), CAST(NCHAR(0) AS varbinary(8)), 1) AS zero,
               CONVERT(varchar(20), CAST(NCHAR(65535) AS varbinary(8)), 1) AS bmp_end, CONVERT(varchar(20), CAST(NCHAR(55296) AS varbinary(8)), 1) AS high,
               CONVERT(varchar(20), CAST(NCHAR(56320) AS varbinary(8)), 1) AS low, CONVERT(varchar(20), CAST(NCHAR(65536) AS varbinary(8)), 1) AS past,
               CONVERT(varchar(20), CAST(NCHAR(1114111) AS varbinary(8)), 1) AS code_end, CONVERT(varchar(20), CAST(NCHAR(1114112) AS varbinary(8)), 1) AS beyond,
               CONVERT(varchar(20), CAST(NCHAR(@none) AS varbinary(8)), 1) AS none, LEN(NCHAR(128512)) AS len, DATALENGTH(NCHAR(128512)) AS bytes;
        """;

    [Fact]
    public async Task Nchar_is_nchar_1_or_nvarchar_2_under_a_supplementary_character_collation_and_null_outside_its_range()
    {
        // nvarchar(2) under _SC and a version-140 collation that isn't binary; nchar(1) under any other, _UTF8 and 140's _BIN and
        // _BIN2 too. Each row expected is built from the type the typer gives under that collation (Typer.NcharType), so the server
        // judges the code, not a list written beside it. A COLLATE on the result changes its collation, never its type, nor which
        // values it holds. Outside a supplementary collation a code past 65535 is NULL; inside one it is a surrogate pair up to
        // 1114111, and NULL after. A surrogate code alone gives that one code unit under both. The same at 160 and 170.
        const string NarrowCodes = "below,zero,bmp_end,high,low,past,code_end,beyond,none,len,bytes: null,0x0000,0xFFFF,0x00D8,0x00DC,null,null,null,null,null,null";
        const string WideCodes = "below,zero,bmp_end,high,low,past,code_end,beyond,none,len,bytes: null,0x0000,0xFFFF,0x00D8,0x00DC,0x00D800DC,0xFFDBFFDF,null,null,1,4";
        var token = TestContext.Current.CancellationToken;
        var seen = new List<string>();
        var expected = new List<string>();
        foreach (var collation in new[]
        {
            "SQL_Latin1_General_CP1_CI_AS", "Latin1_General_100_CI_AS", "Latin1_General_100_BIN2", "Latin1_General_100_BIN2_UTF8",
            "Japanese_XJIS_140_BIN", "Japanese_XJIS_140_BIN2", "Latin1_General_100_CI_AS_SC", "Latin1_General_100_CI_AS_SC_UTF8",
            "Japanese_XJIS_140_CI_AS", "Japanese_XJIS_140_CS_AS",
        })
        {
            var type = Typer.NcharType(collation)?.Text ?? "unknown";
            await using var scratch = await server.ScratchAsync(collation);
            foreach (var level in server.Levels(160, 170))
            {
                await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
                var types = (await InScratch(scratch, NcharTypes, token))["c: ".Length..].Replace(";", ", ", StringComparison.Ordinal);
                seen.Add($"{collation} {level}: {types} | {await InScratch(scratch, NcharCodes, token)}");
                expected.Add($"{collation} {level}: a {type}, b {type}, c {type} | {(type == "nvarchar(2)" ? WideCodes : NarrowCodes)}");
            }
        }

        Assert.Equal(expected, seen);
    }

    [Fact]
    public async Task Nchar_converts_its_code_to_int_so_a_bigint_past_it_overflows_and_a_decimal_is_cut()
    {
        // An error by default and NULL under the caller's options off, as CHAR's; a decimal is cut toward zero, a string read as
        // a number; a smallint below 0 is NULL, a tinyint never is.
        Assert.Equal(" ! 8115", (await Run([], "SELECT NCHAR(CAST(3000000000 AS bigint)) AS v;")).ToString());
        Assert.Equal("v: null", (await Run([], "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; SELECT NCHAR(CAST(3000000000 AS bigint)) AS v;")).ToString());
        Assert.Equal(
            "a,b,c,d: A,B,null,A",
            (await Run([], "SELECT NCHAR(65.9) AS a, NCHAR('66') AS b, NCHAR(CAST(-1 AS smallint)) AS c, NCHAR(CAST(65 AS tinyint)) AS d;")).ToString());
    }
}
