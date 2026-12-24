using System.Globalization;
using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A statement that takes a claim away counts where the name it writes may be the object's under the database's collation, and one
/// that gives a claim only where it surely is (docs/decisions/0248-a-name-is-claimed-only-where-each-catalog-collation-agrees.md).
/// Each lost claim was observed wrong: <c>NameClaimObservationTests</c>.
/// </summary>
public class OtherSpellingTests
{
    private const string Checked = "CREATE TABLE dbo.t (id int NOT NULL, k varchar(5) NOT NULL CONSTRAINT cafe CHECK (k IN ('a','b')));";
    private const string OnCafe = "CREATE TABLE dbo.cafe (id int NOT NULL, k varchar(5) NOT NULL CONSTRAINT ck CHECK (k IN ('a','b')));";
    private const string Unique = "CREATE TABLE dbo.t (id int NOT NULL CONSTRAINT uq UNIQUE, k int NOT NULL);";
    private const string ReadsT = "CREATE PROCEDURE dbo.p AS SELECT k FROM dbo.t;";
    private const string ReadsCafe = "CREATE PROCEDURE dbo.p AS SELECT k FROM dbo.cafe;";
    private const string ReadsOne = "CREATE PROCEDURE dbo.p AS SELECT k FROM dbo.t WHERE id = 1;";

    [Theory]
    [InlineData("Latin1_General_100_CI_AS", Checked, "ALTER TABLE dbo.t NOCHECK CONSTRAINT [cafe ];", ReadsT)]
    [InlineData("Latin1_General_100_CI_AI", Checked, "ALTER TABLE dbo.t NOCHECK CONSTRAINT [café];", ReadsT)]
    [InlineData(null, Checked, "ALTER TABLE dbo.t NOCHECK CONSTRAINT CAFE;", ReadsT)]
    [InlineData("Latin1_General_100_CI_AI", OnCafe, "ALTER TABLE dbo.[café] NOCHECK CONSTRAINT ck;", ReadsCafe)]
    [InlineData("Latin1_General_100_CI_AI", OnCafe, "CREATE PROCEDURE dbo.q AS ALTER TABLE [café] NOCHECK CONSTRAINT ck;", ReadsCafe)]
    [InlineData("Latin1_General_100_CS_AS", Checked, "ALTER TABLE dbo.t NOCHECK CONSTRAINT cafe; ALTER TABLE dbo.t WITH CHECK CHECK CONSTRAINT CAFE;", ReadsT)]
    public void A_check_a_statement_may_name_another_way_claims_no_values(string? collation, params string[] scripts) =>
        Assert.DoesNotContain("'a'", Said(collation, scripts), StringComparison.Ordinal);

    [Theory]
    [InlineData("Latin1_General_100_CS_AS", Checked, "ALTER TABLE dbo.t NOCHECK CONSTRAINT CAFE;", ReadsT)]
    [InlineData("Turkish_100_CI_AS", Checked, "ALTER TABLE dbo.t NOCHECK CONSTRAINT other;", ReadsT)]
    [InlineData("Latin1_General_100_CI_AI", OnCafe, "ALTER TABLE dbo.cave NOCHECK CONSTRAINT ck;", ReadsCafe)]
    [InlineData("Latin1_General_100_CS_AS", Checked, "ALTER TABLE dbo.t NOCHECK CONSTRAINT cafe; ALTER TABLE dbo.t WITH CHECK CHECK CONSTRAINT cafe;", ReadsT)]
    // Two tables, so the two names are two under the database's collation, whichever it is.
    [InlineData("Latin1_General_100_CI_AS", OnCafe, "CREATE TABLE dbo.[café] (k int NOT NULL);", "ALTER TABLE dbo.[café] NOCHECK CONSTRAINT ck;", ReadsCafe)]
    public void A_check_no_statement_names_keeps_its_values(string? collation, params string[] scripts) =>
        Assert.Equal("Many varchar(5) not null 'a','b'", Said(collation, scripts));

    [Theory]
    [InlineData("Latin1_General_100_CI_AS", "ALTER INDEX [uq ] ON dbo.t DISABLE;", false)]
    [InlineData(null, "ALTER INDEX UQ ON dbo.t DISABLE;", false)]
    [InlineData("Latin1_General_100_CS_AS", "ALTER INDEX UQ ON dbo.t DISABLE;", true)]
    [InlineData("Latin1_General_100_CS_AS", "ALTER TABLE dbo.t DROP CONSTRAINT uq;", false)]
    public void A_key_a_statement_may_name_another_way_gives_no_single_row(string? collation, string disable, bool atMostOne) =>
        Assert.Equal(atMostOne, Said(collation, Unique, disable, ReadsOne).StartsWith("AtMostOne", StringComparison.Ordinal));

    [Theory]
    [InlineData("ALTER TABLE dbo.[café] ALTER COLUMN k varchar(5) NULL;", OnCafe, ReadsCafe)]
    [InlineData("ALTER PROCEDURE dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.cafe AS SELECT 1 AS v;", "CREATE PROCEDURE dbo.p AS EXEC dbo.cafe;")]
    [InlineData("CREATE OR ALTER PROCEDURE dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.cafe AS SELECT 1 AS v;", "CREATE PROCEDURE dbo.p AS EXEC dbo.cafe;")]
    [InlineData("CREATE OR ALTER FUNCTION dbo.[café]() RETURNS TABLE AS RETURN SELECT CAST(NULL AS int) AS v;", "CREATE FUNCTION dbo.cafe() RETURNS TABLE AS RETURN SELECT 1 AS v;", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.cafe();")]
    [InlineData("ALTER VIEW dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "CREATE VIEW dbo.cafe AS SELECT 1 AS v;", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.cafe;")]
    [InlineData("ALTER PROCEDURE dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "ALTER PROCEDURE dbo.cafe AS SELECT 1 AS v;", "CREATE PROCEDURE dbo.p AS EXEC dbo.cafe;")]
    public void An_object_changed_by_a_name_that_may_be_its_own_is_unknown(string change, params string[] scripts)
    {
        Assert.Contains("unknown", Said("Latin1_General_100_CI_AI", [change, .. scripts]), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unknown", Said("Latin1_General_100_CI_AI", [change.Replace("café", "cave", StringComparison.Ordinal), .. scripts]), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What is said of <c>dbo.p</c>'s first result: its rows, its first column's type, nullability and values, or that it is unknown.</summary>
    private static string Said(string? collation, params string[] scripts)
    {
        var document = InferProcedure.InferUnder(collation, "dbo.p", [.. scripts.Select((s, i) => ($"{i.ToString(CultureInfo.InvariantCulture)}.sql", s))]);
        if (Assert.Single(document.Objects).Results is not [var result, ..])
            return "unknown results";
        var field = Fields(document)[0];
        return field.Type is IrScalar scalar
            ? $"{result.Cardinality} {scalar.Sql} {(field.Nullable ? "null" : "not null")} {(scalar.Facets?.Values is { } set ? string.Join(",", set.Items.Select(i => $"'{i.Text}'")) : "")}"
            : "unknown field";
    }
}
