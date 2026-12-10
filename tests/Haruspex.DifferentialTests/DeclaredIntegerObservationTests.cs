using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server does with a JSON number read into a whole-number column by <c>OPENJSON … WITH</c>, which is why the generated
/// function refuses a fraction a declared integer refuses: a <c>decimal(38,0)</c> column rounds <c>1.5</c> to 2 without an error, so
/// a call the declaration refuses stores another number; a <c>tinyint</c> column refuses it, and also <c>1.0</c>, which the
/// declaration allows as an integer but <c>JSON.stringify</c> never writes. A whole number past 2^53, as <c>JSON.stringify</c>
/// writes it, is stored exactly. Observed on SQL Server 2025 RTM-CU10.
/// Why: docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md.
/// </summary>
public class DeclaredIntegerObservationTests(SqlServerFixture server)
{
    [Theory]
    [InlineData("1.5", "decimal(38,0)", "v: 2")]
    [InlineData("2.5", "decimal(38,0)", "v: 3")]
    [InlineData("1152921504606847000", "decimal(38,0)", "v: 1152921504606847000")]
    [InlineData("1.5", "tinyint", " ! 245")]
    [InlineData("1.0", "tinyint", " ! 245")]
    [InlineData("255", "tinyint", "v: 255")]
    public async Task A_json_number_read_into_a_whole_number_column(string number, string column, string observed) =>
        Assert.Equal(observed, (await ObservedCall.Run(server, [], $$"""SELECT CONVERT(varchar(40), v) AS v FROM OPENJSON(N'{"v":{{number}}}') WITH (v {{column}} '$.v');""")).ToString());
}
