namespace Haruspex.DifferentialTests;

// Two CTEs of one WITH whose names differ only in case or accents, in databases of several collations: refused (error 239) where
// the collation takes them for one name, and two CTEs, each read by its own name, where it doesn't (CommonTables).
public partial class NameComparisonObservationTests
{
    private const string CaseOnly = "WITH a AS (SELECT 'lower' AS v), A AS (SELECT 'upper' AS v) ";
    private const string AccentOnly = "WITH a AS (SELECT 'plain' AS v), á AS (SELECT 'accented' AS v) ";

    [Theory]
    [InlineData("Latin1_General_100_CI_AS", CaseOnly + "SELECT v FROM a;", "! 239")]
    [InlineData("SQL_Latin1_General_CP1_CI_AS", CaseOnly + "SELECT v FROM a;", "! 239")]
    [InlineData("Latin1_General_100_CS_AS", CaseOnly + "SELECT v FROM a;", "lower")]
    [InlineData("Latin1_General_100_CS_AS", CaseOnly + "SELECT v FROM A;", "upper")]
    [InlineData("Latin1_General_100_BIN2", CaseOnly + "SELECT v FROM a;", "lower")]
    [InlineData("Latin1_General_100_BIN2", CaseOnly + "SELECT v FROM A;", "upper")]
    [InlineData("Latin1_General_100_CI_AI", AccentOnly + "SELECT v FROM a;", "! 239")]
    [InlineData("Latin1_General_100_CI_AS", AccentOnly + "SELECT v FROM á;", "accented")]
    [InlineData("Latin1_General_100_BIN2", "WITH a AS (SELECT 1 AS v), [a ] AS (SELECT 2 AS v) SELECT v FROM a;", "! 239")]
    public async Task A_with_whose_ctes_differ_only_in_case_or_accent_is_refused_or_two_by_the_collation(string collation, string query, string outcome) =>
        Assert.Equal(outcome, await OnCollation(collation, query));
}
