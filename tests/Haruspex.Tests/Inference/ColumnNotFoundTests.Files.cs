namespace Haruspex.Tests.Inference;

// A query file with a SET PARSEONLY ON is only parsed, so it isn't refused for a column the server can't find (observed: QueryFileRefusalObservationTests).
public partial class ColumnNotFoundTests
{
    private const string MissingInAFile = "SELECT order_id FROM shop.orders WHERE missing = 1;";

    /// <summary>A procedure that reads a column its caller's temporary table lacks.</summary>
    private const string Reader = "\nGO\nCREATE PROCEDURE shop.reads AS SELECT 1 AS one FROM #t WHERE missing = 1;";

    [Theory]
    [InlineData(MissingInAFile + " SET PARSEONLY ON;")]
    [InlineData("SET PARSEONLY ON; " + MissingInAFile)]
    [InlineData(MissingInAFile + " SET PARSEONLY OFF; SET PARSEONLY ON;")]
    [InlineData(MissingInAFile + " IF 1 = 0 SET NOCOUNT, PARSEONLY ON;")]
    // What the file calls isn't run.
    [InlineData("CREATE TABLE #t (n int); EXEC shop.reads; SET PARSEONLY ON;")]
    public void One_in_a_file_the_server_only_parses_is_not_warned_of(string file) => Assert.Empty(Warnings(InferQuery.Inferred(FileTables + Reader, file)));

    [Theory]
    [InlineData(MissingInAFile + " SET PARSEONLY OFF;")]
    [InlineData(MissingInAFile + " SET PARSEONLY ON; SET PARSEONLY OFF;")]
    [InlineData(MissingInAFile + " SET NOEXEC ON;")]
    [InlineData(MissingInAFile + " SET FMTONLY ON;")]
    [InlineData(MissingInAFile + " USE elsewhere;")]
    [InlineData("SELECT order_id FROM shop.orders WHERE qty = \"missing\"; SET QUOTED_IDENTIFIER OFF;")]
    [InlineData("CREATE TABLE #t (n int); EXEC shop.reads;")]
    public void One_in_a_file_the_server_compiles_is_warned_of(string file) => Assert.Single(Warnings(InferQuery.Inferred(FileTables + Reader, file)));
}
