using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// A number in a URL a call sends: which declarations its digits may be a part of, so that the call takes a response only where one
// declaration matches whatever the number is. Why: docs/decisions/0286-a-number-in-a-url-may-be-a-fixed-path-s-digits.md.
public partial class RestEndpointTests
{
    /// <summary>A procedure that calls <c>GET</c> the URL <paramref name="url"/> builds from <c>@n</c>, a <c>@type</c> never NULL, with an endpoint declared for each path, separated by spaces.</summary>
    private static IrDocument Numbered(string paths, string url, string type = "int") => Declared(
        $"""
        CREATE PROCEDURE dbo.p @x {type} AS
        DECLARE @response nvarchar(max), @n {type} = ISNULL(@x, 0);
        DECLARE @url nvarchar(200) = N'https://billing.example' + {url};
        EXEC sys.sp_invoke_external_rest_endpoint @url = @url, @method = N'GET', @response = @response OUTPUT;
        SELECT JSON_QUERY(@response, '$.result') AS plan_body;
        """,
        $"\"endpoints\": [{string.Join(", ", paths.Split(' ').Select(p => $$"""{ "url": "https://billing.example{{p}}", "method": "GET", "response": "schemas/plan.json" }"""))}]").Expected();

    private const string AsText = "CAST(@n AS nvarchar(50))";

    [Theory]
    [InlineData("/plans/{id} /plans/5", "N'/plans/' + " + AsText, "int")]
    [InlineData("/plans/{id} /plans/5", "CONCAT(N'/plans/', @n)", "int")]
    [InlineData("/plans/{id} /plans/1", "N'/plans/' + " + AsText, "bit")]
    [InlineData("/plans/{id} /plans/-5", "N'/plans/' + " + AsText, "int")]
    [InlineData("/plans/{id} /plans/1.0", "N'/plans/' + " + AsText, "decimal(9,1)")]
    [InlineData("/plans/{id} /plans/1.2500", "N'/plans/' + CONVERT(nvarchar(30), @n, 2)", "money")]
    [InlineData("/plans/{id} /plans/{id}5", "N'/plans/' + " + AsText, "int")]
    [InlineData("/plans/{id} /plans/5{id}", "N'/plans/' + " + AsText, "int")]
    [InlineData("/plans/{id} /plans/{whole}.{part}", "N'/plans/' + " + AsText, "decimal(9,2)")]
    [InlineData("/plans/{id}/lines /plans/5/lines", "N'/plans/' + " + AsText + " + N'/lines'", "int")]
    [InlineData("/v{version}/plans /v2/plans", "N'/v' + " + AsText + " + N'/plans'", "int")]
    [InlineData("/plans?page={page} /plans?page=1", "N'/plans?page=' + " + AsText, "int")]
    [InlineData("/plans/{id} /plans/75", "N'/plans/' + " + AsText + " + " + AsText, "int")]
    [InlineData("/plans/{id} /plans/5-3", "N'/plans/' + " + AsText + " + " + AsText, "int")]
    [InlineData("/plans/{id} /plans/5", "N'/plans/' + IIF(@n = 1, N'all', " + AsText + ")", "int")]
    // An integer that doesn't fit in a varchar is written *.
    [InlineData("/plans/{id} /plans/*", "N'/plans/' + ISNULL(CAST(@n AS varchar(2)), '0')", "int")]
    [InlineData("/plans/{id} /plans/*", "N'/plans/' + ISNULL(CAST(@n AS varchar(5)), '0')", "smallint")]
    public void A_number_that_may_be_another_declaration_s_digits_leaves_result_unknown(string paths, string sent, string type)
    {
        var doc = Numbered(paths, sent, type);

        Assert.Contains($"it may send a request that {string.Join(" and ", paths.Split(' ').Select(p => $"GET https://billing.example{p}"))} all match", Unknown(doc), StringComparison.Ordinal);
        Assert.DoesNotContain(doc.Overrides, o => o.Setting == IrOverrideSetting.EndpointJson);
    }

    [Theory]
    [InlineData("/plans/new", "int")]
    [InlineData("/plans/2024-01", "int")] // A minus sign is only a number's first character.
    [InlineData("/plans/1.0", "int")]
    [InlineData("/plans/-5", "tinyint")]
    [InlineData("/plans/-1", "bit")]
    [InlineData("/plans/1.0", "decimal(9,0)")]
    [InlineData("/plans/*", "int")]
    [InlineData("/plans/", "int")]
    public void A_number_that_can_t_be_another_declaration_s_text_takes_the_response(string other, string type) =>
        AssertDeclared(Numbered($"/plans/{{id}} {other}", "N'/plans/' + " + AsText, type), "GET https://billing.example/plans/{id}");

    [Fact]
    public void A_number_that_may_be_written_as_a_star_is_still_a_name_s_value() =>
        AssertDeclared(Numbered("/plans/{id}", "N'/plans/' + ISNULL(CAST(@n AS varchar(2)), '0')"), "GET https://billing.example/plans/{id}");

    [Fact]
    public void A_wrapper_s_parameter_with_a_number_may_be_another_declaration_s_digits()
    {
        var doc = Declared(
            """
            CREATE PROCEDURE dbo.call_api @url nvarchar(200) AS
            DECLARE @response nvarchar(max);
            EXEC sys.sp_invoke_external_rest_endpoint @url = @url, @method = N'GET', @response = @response OUTPUT;
            SELECT JSON_QUERY(@response, '$.result') AS plan_body;
            GO
            CREATE PROCEDURE dbo.p @plan_id int AS
            DECLARE @url nvarchar(200) = CONCAT(N'https://billing.example/plans/', ISNULL(@plan_id, 0));
            EXEC dbo.call_api @url;
            """,
            """
            "endpoints": [
                { "url": "https://billing.example/plans/{id}", "method": "GET", "response": "schemas/plan.json" },
                { "url": "https://billing.example/plans/5", "method": "GET", "response": "schemas/plan.json" } ]
            """).Expected();

        Assert.Contains(doc.Unknowns, u => u.Detail.Contains("/plans/{id} and GET https://billing.example/plans/5 all match", StringComparison.Ordinal));
        Assert.DoesNotContain(doc.Overrides, o => o.Setting == IrOverrideSetting.EndpointJson);
    }

    [Theory]
    [InlineData("/plans/5", "GET https://billing.example/plans/5 matches, but not surely")]
    [InlineData("/plans/5 /plans/7", "GET https://billing.example/plans/5 or GET https://billing.example/plans/7 matches, but not surely")]
    [InlineData("/plans/new", "no endpoint declared in the config file matches")]
    public void A_number_that_no_declaration_surely_matches_leaves_result_unknown(string paths, string why) =>
        Assert.Contains(why, Unknown(Numbered(paths, "N'/plans/' + " + AsText)), StringComparison.Ordinal);

    [Theory]
    // A char or an nchar is filled with spaces, which the URL then holds. The others write an exponent, a separator or a padded text.
    [InlineData("CAST(@n AS char(12))", "int")]
    [InlineData("CAST(@n AS nchar(12))", "int")]
    [InlineData("CAST(CAST(@n AS varchar(11)) AS char(12))", "int")]
    [InlineData("CAST('7' AS char(12))", "int")]
    [InlineData("CAST(@n AS nvarchar(30))", "float")]
    [InlineData("CAST(@n AS nvarchar(30))", "real")]
    [InlineData("CAST(@n AS nvarchar(30))", "money")]
    [InlineData("CONVERT(nvarchar(30), @n, 1)", "money")]
    [InlineData("CONVERT(nvarchar(30), @n, 1)", "decimal(9,2)")]
    [InlineData("ISNULL(FORMAT(@n, 'N0'), N'0')", "int")]
    [InlineData("ISNULL(STR(@n, 5), '0')", "int")]
    public void A_number_written_with_other_characters_is_not_read_as_a_number(string text, string type)
    {
        var doc = Numbered("/plans/{id} /plans/7", $"N'/plans/' + {text}", type);

        Assert.Contains("its @url is built at run time", Unknown(doc), StringComparison.Ordinal);
    }

    [Fact]
    public void A_literal_that_fills_its_char_is_read_as_it_is() =>
        AssertDeclared(Numbered("/plans/{id}", "N'/plans/' + CAST('7' AS char(1))"), "GET https://billing.example/plans/{id}");

    [Theory]
    [InlineData("/plans/{a}5?x")]
    [InlineData("/plans/5{a}#top")]
    public void A_number_may_be_shared_between_a_name_and_the_text_of_a_path_that_can_t_be_read(string path) =>
        Assert.Contains("all match", Unknown(Calling("N'https://gateway.example/billing/plans/' + CAST(@id AS nvarchar(11))", document: Beside($$"""{{'"'}}{{path}}": { "get": OTHER }"""))), StringComparison.Ordinal);

    [Theory]
    [InlineData("/plans/{plan}", true)]
    [InlineData("/plans/5", false)]
    public void An_endpoint_speaks_over_a_path_that_can_t_be_read_only_where_it_surely_matches(string endpoint, bool declared)
    {
        var services = $$"""
            "services": [{ "url": "https://gateway.example/billing", "openapi": "openapi/billing.json" }],
            "endpoints": [{ "url": "https://gateway.example/billing{{endpoint}}", "method": "GET", "response": "schemas/plan.json" }]
            """;
        var document = Beside("\"/plans/{a\": { \"get\": OTHER }").Replace("\"/plans/{id}\"", "\"/other\"", StringComparison.Ordinal);

        var doc = Calling("N'https://gateway.example/billing/plans/' + CAST(@id AS nvarchar(11))", services, document);

        if (declared)
            AssertDeclared(doc, $"GET https://gateway.example/billing{endpoint}");
        else
            Assert.Contains("all match", Unknown(doc), StringComparison.Ordinal);
    }

    [Fact]
    public void Text_in_a_char_is_not_read_as_json_without_its_spaces()
    {
        var doc = Declared("""
            CREATE PROCEDURE dbo.p AS
            SELECT JSON_QUERY('{"tier":"' + CAST('x' AS char(3)) + '"}') AS padded, JSON_QUERY('{"tier":"' + CAST('xyz' AS char(3)) + '"}') AS filled;
            """).Expected();

        Assert.Null(Tier("padded"));
        Assert.Equal("xyz", Assert.Single(Tier("filled") ?? []).Text);

        IReadOnlyList<IrValue>? Tier(string column) =>
            Field(doc, column).Type is IrJsonText { Content: { } content } && Assert.Single(Fields(doc, content)).Type is IrScalar { Facets: var facets } ? facets?.Values?.Items : null;
    }
}
