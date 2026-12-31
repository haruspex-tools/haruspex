namespace Haruspex.Tests.Inference;

// A table of a type the server refuses, or whose DEFAULT draws from a sequence it refuses, is refused too, and a procedure over that table
// is created (observed: RefusedTypeObservationTests, over the same forms).
public partial class RefusedObjectTests
{
    public static TheoryData<string> TypesAndSequences() => [.. TypeForms.All.Where(f => !f.IsUnread).Select(f => f.ToString())];

    [Theory]
    [MemberData(nameof(TypesAndSequences))]
    public void A_procedure_is_warned_of_only_where_the_server_surely_creates_the_types_and_sequences_under_it(string written)
    {
        var form = TypeForms.All.Single(f => f.ToString() == written);
        var (table, procedure) = TypeForms.Over(form.Sql);
        string?[] definitions = [.. form.Before, form.Sql, table, procedure];
        var (outcome, _) = InKind("procedure", "", "SELECT 1 AS one", "Latin1_General_100_CI_AS", 170, string.Join("\nGO\n", definitions.OfType<string>()));

        Assert.Equal(form is { Refused: null, IsDoubted: false }, Refusals(outcome).Any(w => w.Message.StartsWith("dbo.r: ", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("json", "222 on SQL Server 2022, 13657 on 2025")]
    [InlineData("vector(3)", "102 or 222 on SQL Server 2022, 42212 on 2025")]
    [InlineData("vector(3, float32)", "102 or 222 on SQL Server 2022, 42212 on 2025", "vector(3)")]
    [InlineData("xml", "15226")]
    [InlineData("rowversion", "222")]
    public void An_alias_of_a_type_none_may_be_of_is_warned_of_with_the_error_of_each_version(string type, string error, string? said = null)
    {
        said ??= type;
        var (outcome, _) = InKind("procedure", "", "SELECT 1 AS one", "Latin1_General_100_CI_AS", 170, $"CREATE TYPE dbo.t FROM {type};");

        Assert.Equal([$"dbo.t: it is of {said}, which no alias type may be of, which SQL Server refuses (error {error}), so the type cannot be created; use {said} itself."], Refusals(outcome).Select(w => w.Message));
    }

    [Fact]
    public void A_module_over_a_table_type_with_a_check_before_its_first_column_is_not_warned_of()
    {
        // SQL Server 2025 refuses the type (1750) and ends the session (596), so it isn't among the forms a server is asked about.
        var (outcome, _) = InKind("procedure", "", "SELECT 1 AS one", "Latin1_General_100_CI_AS", 170, "CREATE TYPE dbo.t AS TABLE (CHECK (k > 1), k int);\nGO\nCREATE PROCEDURE dbo.r @p dbo.t READONLY AS SELECT 5 AS z FROM (SELECT 1) AS d;");

        Assert.DoesNotContain(Refusals(outcome), w => w.Message.StartsWith("dbo.r: ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.r @p dbo.a AS SELECT 5 AS z FROM (SELECT 1) AS d;", true)]
    [InlineData("CREATE PROCEDURE dbo.r @p dbo.gone AS SELECT 5 AS z FROM (SELECT 1) AS d;", false)]
    [InlineData("CREATE PROCEDURE dbo.r @p dbo.bad AS SELECT 5 AS z FROM (SELECT 1) AS d;", false)]
    [InlineData("CREATE PROCEDURE dbo.r AS BEGIN DECLARE @p dbo.a; SELECT 5 AS z FROM (SELECT 1) AS d; END;", true)]
    [InlineData("CREATE PROCEDURE dbo.r AS BEGIN DECLARE @p dbo.bad; SELECT 5 AS z FROM (SELECT 1) AS d; END;", false)]
    [InlineData("CREATE FUNCTION dbo.r (@p dbo.bad) RETURNS TABLE AS RETURN SELECT 5 AS z FROM (SELECT 1) AS d;", false)]
    [InlineData("CREATE FUNCTION dbo.r () RETURNS @t TABLE (z dbo.bad) AS BEGIN INSERT @t SELECT 5 AS z FROM (SELECT 1) AS d; RETURN; END;", false)]
    [InlineData("CREATE FUNCTION dbo.r () RETURNS dbo.bad AS BEGIN RETURN (SELECT 5 AS z FROM (SELECT 1) AS d); END;", false)]
    [InlineData("CREATE FUNCTION dbo.r () RETURNS dbo.a AS BEGIN RETURN (SELECT 5 AS z FROM (SELECT 1) AS d); END;", true)]
    [InlineData("CREATE PROCEDURE dbo.r AS SELECT NEXT VALUE FOR dbo.numbers AS n FROM (SELECT 1) AS d;", true)]
    [InlineData("CREATE PROCEDURE dbo.r AS SELECT NEXT VALUE FOR dbo.none AS n FROM (SELECT 1) AS d;", false)]
    public void A_module_that_names_a_type_or_sequence_is_warned_of_only_where_that_is_surely_there(string module, bool warned)
    {
        var (outcome, _) = InKind("procedure", "", "SELECT 1 AS one", "Latin1_General_100_CI_AS", 170, "CREATE TYPE dbo.a FROM int;\nGO\nCREATE TYPE dbo.bad FROM varchar;\nGO\nCREATE SEQUENCE dbo.numbers;\nGO\nCREATE SEQUENCE dbo.none INCREMENT BY 0;\nGO\n" + module);

        Assert.Equal(warned, Refusals(outcome).Any(w => w.Message.StartsWith("dbo.r: ", StringComparison.Ordinal)));
    }

    // No schema "elsewhere" is declared, so neither sequence is warned of. The procedure is in it too, and can only be there if the schema is.
    [Theory]
    [InlineData("INCREMENT BY 1", true)]
    [InlineData("INCREMENT BY 0", false)]
    public void A_procedure_that_draws_from_a_sequence_in_an_undeclared_schema_is_warned_of_only_where_the_sequence_has_no_fault(string clause, bool warned)
    {
        var (outcome, _) = InKind(
            "procedure", "", "SELECT 1 AS one", "Latin1_General_100_CI_AS", 170,
            $"CREATE SEQUENCE elsewhere.s {clause};\nGO\nCREATE PROCEDURE elsewhere.r AS SELECT NEXT VALUE FOR elsewhere.s AS n FROM (SELECT 1) AS d;");

        Assert.Equal(warned, Refusals(outcome).Any(w => w.Message.StartsWith("elsewhere.r: ", StringComparison.Ordinal)));
    }
}
