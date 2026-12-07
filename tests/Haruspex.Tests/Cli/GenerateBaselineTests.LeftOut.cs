namespace Haruspex.Tests.Cli;

/// <summary>
/// Declarations in the config file, written for the release, that the deployed project can't hold, against a baseline given as its
/// source: a callee's declared results it infers otherwise, a column, parameter or function's JSON it lacks or can't hold, and one
/// its SQL declares otherwise. Each is left out of the baseline, whose own inference stands, rather than stopping the run. Where
/// that changes the combined document (the baseline has what the declaration names), one HAR6048 at the object says so, naming the
/// entry; where it changes nothing (the release adds what it names), nothing is said. <c>check --baseline</c> reads the same rules
/// (decision 0068), and a plain run of the deployed database still refuses each.
/// Why: docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
/// </summary>
public partial class GenerateBaselineTests
{
    private const string Meta = """{ "type": "object", "properties": { "tier": { "type": "string" } }, "required": ["tier"] }""";

    private const string OrdersWithMeta = """
        CREATE TABLE shop.orders (
            order_id int NOT NULL PRIMARY KEY,
            status varchar(10) NOT NULL CHECK (status IN ('open', 'closed')),
            channel varchar(10) NULL,
            meta nvarchar(max) NULL);
        """;

    private const string GetOrderMeta = "CREATE PROCEDURE shop.get_order @order_id int AS\nSELECT o.order_id, o.meta FROM shop.orders AS o WHERE o.order_id = @order_id;";

    private const string GetPlan = "CREATE FUNCTION shop.get_plan(@id int) RETURNS nvarchar(max) AS EXTERNAL NAME PlanTools.[Plans].GetPlan;";

    private const string GetOrderPlan = "CREATE PROCEDURE shop.get_order @order_id int AS\nSELECT o.order_id, shop.get_plan(o.order_id) AS [plan] FROM shop.orders AS o WHERE o.order_id = @order_id;";

    private const string MetaDeclared = """, "columns": { "shop.orders.meta": { "jsonSchema": "meta.schema.json" } } }""";

    private const string OtherMeta = "\nGO\nEXEC sp_addextendedproperty N'haruspex.jsonSchema', N'old.schema.json', N'SCHEMA', N'shop', N'TABLE', N'orders', N'COLUMN', N'meta';";

    /// <summary>HAR6048 for a declaration the baseline left out, at the line its object's <c>CREATE PROCEDURE</c> is on.</summary>
    private static string LeftOutSaid(int line, string entry, string why) =>
        $"db/procedures.sql:{line}:1: warning HAR6048: shop.get_order results: the declaration in haruspex.json at {entry} ({why}) isn't applied to the baseline release/db, which is read with the config file, so the combined values take what the baseline returns there as well, until it moves on to a release that holds it.\n";

    /// <summary>
    /// A case: the deployed database's tables and procedures, the release's, the config file, the code a plain run of the deployed
    /// database refuses the entry with, and what a run against the source baseline says.
    /// </summary>
    private sealed record LeftOutCase(string Name, string DeployedTables, string Deployed, string ReleaseTables, string Release, string Config, string Refused, string Said);

    public static TheoryData<string> LeftOutCases => [.. LeftOutOfBaseline.Select(c => c.Name)];

    private static readonly LeftOutCase[] LeftOutOfBaseline =
    [
        // A callee's declaration, there for its caller, where the deployed callee infers other results: said by the claims' warning
        // at the caller, whose claim through the callee the combined document drops.
        new("callee inferred otherwise", Tables, CallsWithChannel, Tables, CallsDynamically, CallerAlone[..^1] + DeclaredOrder, "HAR4201",
            Widened("shop.show_order", 4, Inherited, FromSource)),

        // What the declaration names, the release adds: the baseline reads nothing it would type, so nothing changes.
        new("column added", Tables, GetOrderOfOldShape, OrdersWithMeta, GetOrderMeta, Config[..^1] + MetaDeclared, "HAR4113", ""),
        new("parameter added", Tables, GetOrderOfOldShape, Tables,
            "CREATE PROCEDURE shop.get_order @order_id int, @filter nvarchar(max) = NULL AS\nSELECT o.order_id, json_value(@filter, '$.tier') AS tier FROM shop.orders AS o WHERE o.order_id = @order_id;",
            Config[..^1] + """, "parameters": { "shop.get_order.@filter": { "jsonSchema": "meta.schema.json" } } }""", "HAR4117", ""),
        new("function added", Tables, GetOrderOfOldShape, Tables, GetPlan + "\nGO\n" + GetOrderPlan,
            Config[..^1] + """, "functions": { "shop.get_plan": { "jsonSchema": "meta.schema.json" } } }""", "HAR4118", ""),

        // What it names, the baseline has, and can't take the declaration on: its own inference widens the combined values.
        new("column of another type", Edit(OrdersWithMeta, "meta nvarchar(max)", "meta int"), GetOrderMeta, OrdersWithMeta, GetOrderMeta, Config[..^1] + MetaDeclared, "HAR4113",
            LeftOutSaid(1, "columns[\"shop.orders.meta\"]", "shop.orders.meta is of the type int, which can't hold JSON text: only a string type (char, varchar, nchar, nvarchar) or json can")),
        new("function in T-SQL", Tables, "CREATE FUNCTION shop.get_plan(@id int) RETURNS nvarchar(max) AS BEGIN RETURN N'{}'; END;\nGO\n" + GetOrderPlan, Tables, GetPlan + "\nGO\n" + GetOrderPlan,
            Config[..^1] + """, "functions": { "shop.get_plan": { "jsonSchema": "meta.schema.json" } } }""", "HAR4118",
            LeftOutSaid(3, "functions[\"shop.get_plan\"]", "shop.get_plan is a T-SQL function, whose JSON is inferred from its body: what it returns is in the project, and a declaration could only contradict it")),

        // The deployed SQL declares it otherwise: its declaration, the deployed database's own, stands.
        new("column declared otherwise in the SQL", OrdersWithMeta + OtherMeta, GetOrderMeta, OrdersWithMeta, GetOrderMeta, Config[..^1] + MetaDeclared, "HAR4114",
            LeftOutSaid(1, "columns[\"shop.orders.meta\"]", "its SQL declares shop.orders.meta to hold JSON of old.schema.json")),
        new("results declared otherwise in the SQL", Tables,
            GetOrderIdDynamically + "\nGO\nEXEC sp_addextendedproperty N'haruspex.results', N'old.results.json', N'SCHEMA', N'shop', N'PROCEDURE', N'get_order';",
            Tables, GetOrderDynamically, Config[..^1] + DeclaredOrder, "HAR4114",
            LeftOutSaid(1, "procedures[\"shop.get_order\"].results", "its SQL declares the results of shop.get_order differently, in old.results.json")),
    ];

    private static TempDirectory LeftOutProject(LeftOutCase c)
    {
        var folder = Project(c.Deployed, c.Release, c.Config, c.ReleaseTables);
        folder.File("release/db/tables.sql", c.DeployedTables);
        folder.File("meta.schema.json", Meta);
        folder.File("old.schema.json", """{ "type": "object", "properties": { "tier": { "type": "integer" } } }""");
        folder.File("old.results.json", """{ "results": { "rowset": { "type": "object", "properties": { "order_id": { "type": "integer" } }, "required": ["order_id"] } }, "why": "It returns the order's id." }""");
        return folder;
    }

    /// <summary>The lines of a run's error output that speak of the config file's entries or the combination's claims.</summary>
    private static string[] Declarations(string error) =>
        [.. error.Split('\n').Where(l => l.Contains("HAR6048", StringComparison.Ordinal) || l.Contains("HAR41", StringComparison.Ordinal) || l.Contains("HAR42", StringComparison.Ordinal))];

    [Theory]
    [MemberData(nameof(LeftOutCases))]
    public void A_declaration_the_deployed_project_can_t_hold_is_left_out_of_a_source_baseline_and_said_where_it_changes_the_types(string name)
    {
        var c = LeftOutOfBaseline.Single(c => c.Name == name);
        using var folder = LeftOutProject(c);

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal(0, exitCode);
        Assert.Equal(c.Said, error);

        // check reads the baseline by the same rules (decision 0068): the same warnings, and no refusal.
        var (checkExit, _, checkError) = Run(folder, "check", "--baseline", "release/db");
        Assert.NotEqual(2, checkExit);
        Assert.Equal(Declarations(error), Declarations(checkError));

        // A plain run of the deployed database with the release's config file still refuses the entry.
        var (plainExit, _, plainError) = Run(folder, "generate", "release/db", "--out", "deployed");
        Assert.NotEqual(0, plainExit);
        Assert.Contains($"error {c.Refused}:", plainError, StringComparison.Ordinal);
    }
}
