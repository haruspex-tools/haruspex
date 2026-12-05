namespace Haruspex.Tests.Config;

/// <summary>
/// The config file applied to a baseline (<c>HaruspexConfig.AppliedToBaseline</c>), the database before the change: the file
/// describes the release, so an entry the baseline's procedure can't take isn't applied there, and the baseline's own inference
/// stands at that place. The combination then says what that leaves out (<c>GenerateBaselineTests</c>). A plain run is unchanged:
/// each such entry is an error there. Why: docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
/// </summary>
public partial class ConfigApplicationTests
{
    private const string Dynamic = "CREATE PROCEDURE dbo.p AS EXEC ('SELECT 1 AS one');\nGO\n";

    /// <summary>Entries a procedure can't take: its SQL, the config file, and the code a plain run refuses it with.</summary>
    public static TheoryData<string, string, string> NotTaken => new()
    {
        // Results that can't be listed, as the release lists them.
        { Dynamic, """{ "procedures": { "dbo.p": { "paths": { "[].one": { "nullable": false, "why": "x" } } } } }""", "HAR4104" },

        // A key the release adds.
        { GetCustomer, """{ "procedures": { "sales.get_customer": { "paths": { "[].added": { "nullable": false, "why": "x" } } } } }""", "HAR4104" },

        // A value the release makes one type, of several types here.
        {
            "CREATE PROCEDURE dbo.p AS SELECT json_array(json_object('a': 1), (SELECT l.sku FROM sales.line AS l FOR JSON PATH)) AS u;\nGO\n",
            """{ "procedures": { "dbo.p": { "paths": { "[].u<json>[].a": { "nullable": false, "why": "x" } } } } }""", "HAR4105"
        },

        // A value set the release adds, by a CHECK constraint.
        { GetCustomer, """{ "procedures": { "sales.get_customer": { "paths": { "[].name": { "values": "exact", "why": "x" } } } } }""", "HAR4108" },

        // An object the release makes of a value.
        { GetCustomer, """{ "procedures": { "sales.get_customer": { "paths": { "[].name": { "name": "Named" } } } } }""", "HAR4109" },

        // A procedure the release adds.
        { GetCustomer, """{ "procedures": { "sales.get_added": { "paths": { "[].id": { "nullable": false, "why": "x" } } } } }""", "HAR4101" },

        // Sets the release lists.
        { Dynamic, """{ "procedures": { "dbo.p": { "sets": ["ones"] } } }""", "HAR4112" },

        // Results the release declares, which differ from what is inferred here.
        {
            "CREATE PROCEDURE dbo.p AS SELECT c.customer_id FROM sales.customer AS c;\nGO\n",
            """{ "procedures": { "dbo.p": { "results": { "rowset": { "type": "object", "properties": { "id": { "type": "integer" } }, "required": ["id"] } }, "why": "x" } } }""",
            "HAR4201"
        },
    };

    [Theory]
    [MemberData(nameof(NotTaken))]
    public void An_entry_a_baseline_s_procedure_can_t_take_isn_t_applied_there_and_its_inference_stands(string procedures, string config, string code)
    {
        Assert.Contains($"error {code}:", Apply(procedures, config).Error, StringComparison.Ordinal);

        var baseline = Apply(procedures, config, asBaseline: true);

        Assert.DoesNotContain(baseline.Applied.Diagnostics, d => d.IsError);
        Assert.Equal(Apply(procedures, "{}", asBaseline: true).Document, baseline.Document);
    }

    [Fact]
    public void An_entry_not_taken_is_left_out_by_its_place_and_the_entries_the_baseline_takes_still_apply()
    {
        var run = Apply(GetCustomer, """{ "procedures": { "sales.get_customer": { "paths": { "[].added": { "nullable": false, "why": "x" }, "[].name": { "nullable": false, "why": "Every customer is named." } } } } }""", asBaseline: true);

        Assert.DoesNotContain(run.Applied.Diagnostics, d => d.IsError);
        Assert.Equal(["results[0][].name"], run.Document.Overrides.Select(o => o.Path));
        Assert.Empty(Field(run.Document, "GetCustomerRow", "name").NullableBecause);
    }

    [Fact]
    public void An_entry_not_taken_leaves_nothing_of_itself_behind_though_part_of_it_could_be_taken()
    {
        // The name's nullability could be declared here, but its value set can't: the entry is one claim of the release, left
        // out whole, so that no part of it stands without the rest.
        var run = Apply(GetCustomer, """{ "procedures": { "sales.get_customer": { "paths": { "[].name": { "nullable": false, "values": "exact", "why": "x" } } } } }""", asBaseline: true);

        Assert.Equal(Apply(GetCustomer, "{}", asBaseline: true).Document, run.Document);
    }

    [Fact]
    public void An_error_in_the_file_itself_is_still_an_error_applied_to_a_baseline()
    {
        var run = Apply(GetCustomer, """{ "procedures": { "sales.get_customer": { "name": "A" }, "Sales.Get_Customer": { "name": "B" } } }""", asBaseline: true);

        Assert.Contains("error HAR4103:", run.Error, StringComparison.Ordinal);
    }
}
