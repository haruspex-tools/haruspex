using System.Text;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server's JSON functions do with text a CLR function returns, as a scalar function's value and as a table function's
/// column, beside the same text held by a T-SQL variable of the same type: the observation decision 0151's declarations rest
/// on. Observed on SQL Server 2025 RTM-CU10, a SAFE assembly compiled from source (<see cref="ClrDatabase"/>).
/// </summary>
public class ClrJsonObservationTests(SqlServerFixture server)
{
    /// <summary>The texts: two objects, an array, JSON scalars (the JSON null among them), text that isn't JSON, text cut short, empty text, and NULL.</summary>
    private static readonly string?[] Texts = ["""{"a":1,"b":[1]}""", """{"c":2}""", "[1,2]", "1", "\"x\"", "null", "abc", """{"a":1""", "", null];

    /// <summary>Each shape a value <c>r.v</c> is read in, from a row source <c>{0}</c> aliased <c>r</c>.</summary>
    private static readonly (string Name, string Query)[] Shapes =
    [
        ("json_query for json path", "SELECT json_query(r.v) AS j FROM {0} FOR JSON PATH;"),
        ("json_query for json auto", "SELECT json_query(r.v) AS j FROM {0} FOR JSON AUTO;"),
        ("plain for json path", "SELECT r.v AS j FROM {0} FOR JSON PATH;"),
        ("openjson", "SELECT o.[key], o.type FROM {0} CROSS APPLY OPENJSON(r.v) AS o;"),
        ("openjson with", "SELECT o.a, o.b FROM {0} CROSS APPLY OPENJSON(r.v) WITH (a int '$.a', b nvarchar(max) '$.b' AS JSON) AS o;"),
        ("json_value lax", "SELECT JSON_VALUE(r.v, '$.a') AS a FROM {0};"),
        ("json_value strict", "SELECT JSON_VALUE(r.v, 'strict $.a') AS a FROM {0};"),
        ("json_query lax", "SELECT JSON_QUERY(r.v, '$.b') AS b FROM {0};"),
        ("json_query strict", "SELECT JSON_QUERY(r.v, 'strict $.b') AS b FROM {0};"),
        ("json_query whole", "SELECT JSON_QUERY(r.v) AS w FROM {0};"),
    ];

    [Theory]
    [InlineData("nvarchar(4000)")]
    [InlineData("nvarchar(max)")]
    public async Task A_clr_functions_text_is_read_by_the_json_functions_as_any_strings_is(string declared)
    {
        await using var clr = await ClrDatabase.CreateAsync(server);
        await clr.ExecuteAsync($"CREATE FUNCTION dbo.s(@t nvarchar(4000)) RETURNS {declared} AS EXTERNAL NAME Shelf.[Values].S_SqlString;");
        await clr.ExecuteAsync($"CREATE FUNCTION dbo.t(@t nvarchar(4000)) RETURNS TABLE (v {declared}) AS EXTERNAL NAME Shelf.[Values].T_SqlString;");

        var table = new StringBuilder();
        var differ = new List<string>();
        foreach (var text in Texts)
        {
            var literal = text is null ? "NULL" : $"N'{text.Replace("'", "''", StringComparison.Ordinal)}'";
            (string Source, string Rows)[] sources =
            [
                ("variable", $"(SELECT CAST({literal} AS {declared}) AS v) AS r"),
                ("scalar", $"(SELECT dbo.s({literal}) AS v) AS r"),
                ("column", $"dbo.t({literal}) AS r"),
            ];
            foreach (var (name, query) in Shapes)
            {
                var outcomes = new List<string>();
                foreach (var (source, rows) in sources)
                {
                    var outcome = (await clr.CallAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, query, rows))).ToString();

                    // FOR JSON AUTO takes a CLR table function for no table, as it takes OPENJSON: alone, it is 13600.
                    if (source == "column" && name.EndsWith("auto", StringComparison.Ordinal))
                        Assert.Equal(" ! 13600", outcome);
                    else
                        outcomes.Add(outcome);
                }

                table.Append(System.Globalization.CultureInfo.InvariantCulture, $"{text ?? "NULL"} | {name}: {outcomes[0]}\n");
                if (outcomes.Distinct().Count() > 1)
                    differ.Add($"{text ?? "NULL"} | {name}: {string.Join(" / ", outcomes)}");
            }
        }

        Assert.True(differ.Count == 0, string.Join("\n", differ));
        Assert.True(string.Equals(table.ToString(), Observed, StringComparison.Ordinal), "Observed:\n" + table);
    }

    [Fact]
    public async Task The_server_takes_the_property_on_a_clr_scalar_function_and_on_a_clr_table_functions_column()
    {
        await using var clr = await ClrDatabase.CreateAsync(server);
        await clr.ExecuteAsync("CREATE FUNCTION dbo.s(@t nvarchar(4000)) RETURNS nvarchar(max) AS EXTERNAL NAME Shelf.[Values].S_SqlString;");
        await clr.ExecuteAsync("CREATE FUNCTION dbo.t(@t nvarchar(4000)) RETURNS TABLE (v nvarchar(max)) AS EXTERNAL NAME Shelf.[Values].T_SqlString;");

        await clr.ExecuteAsync("EXEC sp_addextendedproperty N'haruspex.jsonSchema', N'schemas/plan.schema.json', N'SCHEMA', N'dbo', N'FUNCTION', N's';");
        await clr.ExecuteAsync("EXEC sp_addextendedproperty N'haruspex.jsonSchema', N'schemas/line.schema.json', N'SCHEMA', N'dbo', N'FUNCTION', N't', N'COLUMN', N'v';");

        Assert.Equal(
            "o,c,v: s,null,schemas/plan.schema.json;t,v,schemas/line.schema.json",
            (await clr.CallAsync("""
                SELECT OBJECT_NAME(p.major_id) AS o, COL_NAME(p.major_id, p.minor_id) AS c, CAST(p.value AS nvarchar(100)) AS v
                FROM sys.extended_properties AS p WHERE p.name = N'haruspex.jsonSchema' ORDER BY o;
                """)).ToString());
    }

    [Fact]
    public async Task What_haruspex_infers_of_declared_clr_json_holds_for_what_the_server_returns()
    {
        string[] objects =
        [
            "CREATE TABLE dbo.req (id int NOT NULL PRIMARY KEY, body nvarchar(4000) NULL);",
            "CREATE FUNCTION dbo.s(@t nvarchar(4000)) RETURNS nvarchar(max) AS EXTERNAL NAME Shelf.[Values].S_SqlString;",
            "CREATE FUNCTION dbo.t(@t nvarchar(4000)) RETURNS TABLE (v nvarchar(max)) AS EXTERNAL NAME Shelf.[Values].T_SqlString;",
            "CREATE PROCEDURE dbo.plans AS SELECT r.id, json_query(dbo.s(r.body)) AS [plan], json_value(dbo.s(r.body), '$.tier') AS tier FROM dbo.req AS r ORDER BY r.id FOR JSON PATH;",
            "CREATE PROCEDURE dbo.plan_texts AS SELECT r.id, dbo.s(r.body) AS plan_text FROM dbo.req AS r;",
            "CREATE PROCEDURE dbo.lines AS SELECT r.id, json_value(l.v, '$.sku') AS sku, j.qty FROM dbo.req AS r CROSS APPLY dbo.t(r.body) AS l CROSS APPLY OPENJSON(l.v) WITH (sku nvarchar(20), qty int) AS j;",
        ];
        const string plan = """{ "type": "object", "required": ["tier"], "properties": { "tier": { "enum": ["free", "pro"] }, "sku": { "type": "string" }, "qty": { "type": "integer", "format": "int32" } } }""";
        await using var clr = await ClrDatabase.CreateAsync(server);
        foreach (var batch in objects)
            await clr.ExecuteAsync(batch);
        await clr.ExecuteAsync("""INSERT dbo.req VALUES (1, N'{"tier":"pro","sku":"A-1","qty":3}'), (2, NULL), (3, N'{"tier":"free","extra":[1]}');""");

        using var dir = new TempDirectory();
        dir.File("db/objects.sql", string.Join("\nGO\n", objects));
        dir.File("schemas/plan.schema.json", plan);
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        var config = """{ "functions": { "dbo.s": { "jsonSchema": "schemas/plan.schema.json" } }, "columns": { "dbo.t.v": { "jsonSchema": "schemas/plan.schema.json" } } }""";
        var read = ConfigReader.Read(Encoding.UTF8.GetBytes(config), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        var ir = project.Infer(project.Procedures, read.Expected()).Expected();

        Assert.Empty(ir.Unknowns);
        Assert.Equal(2, ir.Declarations.Functions.Count);
        foreach (var procedure in new[] { "dbo.plans", "dbo.plan_texts", "dbo.lines" })
            Assert.Empty(IrValidator.Validate(ir, procedure, await clr.RunAsync(procedure)).Violations);
    }

    /// <summary>
    /// What every source gave, the same for both widths: an object or array nests live under <c>json_query</c> and is an escaped
    /// string without it; text that isn't JSON, empty text and a JSON scalar are 13609 in every JSON function, lax or strict;
    /// <c>JSON_VALUE</c> reads text cut short up to the path it finds, as it does any string's; NULL leaves the key out and gives
    /// <c>OPENJSON</c> no rows.
    /// </summary>
    private const string Observed = """
        {"a":1,"b":[1]} | json_query for json path: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"j":{"a":1,"b":[1]}}]
        {"a":1,"b":[1]} | json_query for json auto: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"j":{"a":1,"b":[1]}}]
        {"a":1,"b":[1]} | plain for json path: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"j":"{\"a\":1,\"b\":[1]}"}]
        {"a":1,"b":[1]} | openjson: key,type: a,2;b,4
        {"a":1,"b":[1]} | openjson with: a,b: 1,[1]
        {"a":1,"b":[1]} | json_value lax: a: 1
        {"a":1,"b":[1]} | json_value strict: a: 1
        {"a":1,"b":[1]} | json_query lax: b: [1]
        {"a":1,"b":[1]} | json_query strict: b: [1]
        {"a":1,"b":[1]} | json_query whole: w: {"a":1,"b":[1]}
        {"c":2} | json_query for json path: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"j":{"c":2}}]
        {"c":2} | json_query for json auto: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"j":{"c":2}}]
        {"c":2} | plain for json path: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"j":"{\"c\":2}"}]
        {"c":2} | openjson: key,type: c,2
        {"c":2} | openjson with: a,b: null,null
        {"c":2} | json_value lax: a: null
        {"c":2} | json_value strict:  ! 13608
        {"c":2} | json_query lax: b: null
        {"c":2} | json_query strict:  ! 13608
        {"c":2} | json_query whole: w: {"c":2}
        [1,2] | json_query for json path: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"j":[1,2]}]
        [1,2] | json_query for json auto: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"j":[1,2]}]
        [1,2] | plain for json path: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"j":"[1,2]"}]
        [1,2] | openjson: key,type: 0,2;1,2
        [1,2] | openjson with: a,b: null,null;null,null
        [1,2] | json_value lax: a: null
        [1,2] | json_value strict:  ! 13608
        [1,2] | json_query lax: b: null
        [1,2] | json_query strict:  ! 13608
        [1,2] | json_query whole: w: [1,2]
        1 | json_query for json path:  ! 13609
        1 | json_query for json auto:  ! 13609
        1 | plain for json path: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"j":"1"}]
        1 | openjson:  ! 13609
        1 | openjson with:  ! 13609
        1 | json_value lax:  ! 13609
        1 | json_value strict:  ! 13609
        1 | json_query lax:  ! 13609
        1 | json_query strict:  ! 13609
        1 | json_query whole:  ! 13609
        "x" | json_query for json path:  ! 13609
        "x" | json_query for json auto:  ! 13609
        "x" | plain for json path: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"j":"\"x\""}]
        "x" | openjson:  ! 13609
        "x" | openjson with:  ! 13609
        "x" | json_value lax:  ! 13609
        "x" | json_value strict:  ! 13609
        "x" | json_query lax:  ! 13609
        "x" | json_query strict:  ! 13609
        "x" | json_query whole:  ! 13609
        null | json_query for json path:  ! 13609
        null | json_query for json auto:  ! 13609
        null | plain for json path: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"j":"null"}]
        null | openjson:  ! 13609
        null | openjson with:  ! 13609
        null | json_value lax:  ! 13609
        null | json_value strict:  ! 13609
        null | json_query lax:  ! 13609
        null | json_query strict:  ! 13609
        null | json_query whole:  ! 13609
        abc | json_query for json path:  ! 13609
        abc | json_query for json auto:  ! 13609
        abc | plain for json path: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"j":"abc"}]
        abc | openjson:  ! 13609
        abc | openjson with:  ! 13609
        abc | json_value lax:  ! 13609
        abc | json_value strict:  ! 13609
        abc | json_query lax:  ! 13609
        abc | json_query strict:  ! 13609
        abc | json_query whole:  ! 13609
        {"a":1 | json_query for json path:  ! 13609
        {"a":1 | json_query for json auto:  ! 13609
        {"a":1 | plain for json path: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"j":"{\"a\":1"}]
        {"a":1 | openjson:  ! 13609
        {"a":1 | openjson with:  ! 13609
        {"a":1 | json_value lax: a: 1
        {"a":1 | json_value strict: a: 1
        {"a":1 | json_query lax:  ! 13609
        {"a":1 | json_query strict:  ! 13609
        {"a":1 | json_query whole:  ! 13609
         | json_query for json path:  ! 13609
         | json_query for json auto:  ! 13609
         | plain for json path: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"j":""}]
         | openjson:  ! 13609
         | openjson with:  ! 13609
         | json_value lax:  ! 13609
         | json_value strict:  ! 13609
         | json_query lax:  ! 13609
         | json_query strict:  ! 13609
         | json_query whole:  ! 13609
        NULL | json_query for json path: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{}]
        NULL | json_query for json auto: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{}]
        NULL | plain for json path: JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{}]
        NULL | openjson: key,type: 
        NULL | openjson with: a,b: 
        NULL | json_value lax: a: null
        NULL | json_value strict: a: null
        NULL | json_query lax: b: null
        NULL | json_query strict: b: null
        NULL | json_query whole: w: null

        """;
}
