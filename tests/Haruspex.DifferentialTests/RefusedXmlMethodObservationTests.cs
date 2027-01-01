using Haruspex.DifferentialTests.Server;
using static Haruspex.DifferentialTests.XmlMethodCallObservationTests;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server refuses a module for because of how a call of one of XML's methods is written, or where it stands, and that haruspex names the same error (docs/decisions/0234).
/// </summary>
public class RefusedXmlMethodObservationTests(SqlServerFixture server)
{
    private const string Declared = "DECLARE @x xml, @i int, @s nvarchar(50), @v sql_variant, @p nvarchar(20), @d date, @j xml(dbo.shapes); ";

    private const string Collection = "CREATE XML SCHEMA COLLECTION dbo.shapes AS N'<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"><xs:element name=\"a\" type=\"xs:int\"/></xs:schema>';";

    private static readonly string[] Instances =
        ["@x", "(@x)", "CAST(N'<a/>' AS xml)", "(g.x)", "g.x", "@x.query('/a')", "@i", "@s", "@v", "(g.n)", "g.n", "(@i + 1)", "'a'", "@x.exist('/a')", "@x.value('(/a)[1]', 'int')", "@zz"];

    private static readonly string[] Calls =
    [
        "value('(/a)[1]', 'int')", "value('/a', 'int')", "value('/a/b[1]', 'int')", "value()", "value('/a')", "value('/a', 'int', 'c')", "value(@p, 'int')", "value('/a', @p)", "value('/a', NULL)", "value(1, 'int')", "value(@p, 'xml')", "value('/a', 'xml', 'c')",
        "value('/a' + '/b', 'int')", "value(g.s, 'int')", "value((SELECT '/a'), 'int')", "value(0x01, 'int')", "value('/a' COLLATE Latin1_General_BIN, 'int')", "value(@zz, 'int')", "value((N'/a'), 'int')",
        "value(CASE WHEN 1 = 1 THEN '/a' END, 'int')", "value(UPPER('/a'), 'int')", "value(ABS(g.d), 'int')",
        "value('/a', 'xml')", "value('/a', 'sys.text')", "value('/a', 'image')", "value('/a', 'sql_variant')", "value('/a', 'hierarchyid')", "value('/a', 'geography')", "value('][', '[xml]')", "value('/a', 'varchar(9000)')",
        "value('/a', 'decimal(40)')", "value('/a', 'datetime2(8)')", "value('/a', 'float(54)')", "value('/a', 'nonesuch')", "value('/a', 'vector')", "value('/a', 'vector(3)')", "value('/a', 'json')",
        "exist()", "exist('/a', 'b')", "exist(@p)", "exist('/a')", "exist('][')", "query()", "query('/a', 'b')", "query(@p)", "query('/a')", "query('/a[1]/@k')", "query('//@k')", "query('@k')", "query(DEFAULT)",
        "modify('delete /a')", "modify()", "nodes('/a')", "nodes()", "other()", "other('/a')", "Value('/a', 'int')", "EXIST('/a')", "ToString()",
    ];

    /// <summary>Statements with a call beside another fault, or in a place of its own.</summary>
    private static readonly string[] Places =
    [
        "SELECT ABS(g.d) AS a, {0} AS z FROM dbo.g AS g;", "SELECT {0} AS z, ABS(g.d) AS a FROM dbo.g AS g;", "SELECT ABS(@d + {0}) AS z FROM dbo.g AS g;", "SELECT ABS(g.d) AS a FROM dbo.g AS g WHERE {0} = 1;",
        "SELECT {0} AS z FROM dbo.g AS g WHERE g.d = 1;", "SELECT {0} AS z FROM dbo.g AS g JOIN dbo.h AS h ON h.d = 1;", "SELECT COUNT(*) AS c, {0} AS z FROM dbo.g AS g;", "SELECT g.id, COUNT(*) AS c, {0} AS z FROM dbo.g AS g;",
        "SELECT 1 AS z FROM dbo.g AS g GROUP BY {0};", "SELECT 1 AS z FROM dbo.g AS g GROUP BY g.id, ISNULL({0}, 1);", "SELECT ABS(MAX(g.d)) AS z FROM dbo.g AS g GROUP BY GROUPING SETS (({0}), ());", "SELECT 1 AS z FROM dbo.g AS g WHERE g.d = 1 GROUP BY {0};",
        "SELECT 1 AS z FROM dbo.g AS g GROUP BY g.id + g.d, {0};", "SELECT 1 AS z FROM dbo.g AS g GROUP BY (SELECT {0});", "SELECT 1 AS z FROM dbo.g AS g GROUP BY {0} HAVING MAX(g.d) = 1;",
        "SELECT TOP ('a') {0} AS z FROM dbo.g AS g;", "SELECT (SELECT {0}) AS z, ABS(@d) AS y FROM dbo.g AS g;", "SELECT 1 AS z FROM dbo.g AS g WHERE EXISTS (SELECT {0}) AND g.d = 1;",
        "INSERT INTO dbo.h (d, id) SELECT 1, {0} FROM dbo.g AS g;", "UPDATE g SET d = 1, id = {0} FROM dbo.g AS g;", "DELETE g FROM dbo.g AS g WHERE g.d = 1 AND {0} = 1;",
        "SELECT m.a, {0} AS z FROM dbo.missing AS m CROSS JOIN dbo.g AS g;", "SELECT dbo.missing({0}) AS z FROM dbo.g AS g;", "WITH q AS (SELECT {0} AS z, g.d FROM dbo.g AS g) SELECT ABS(q.d) AS z FROM q;",
    ];

    private static readonly string[] Prints =
    [
        "PRINT {0};", "PRINT CONCAT({0}, 'a');", "PRINT {0} % @d;", "PRINT ABS(@d) + {0};", "PRINT CASE WHEN {0} = 1 THEN 'a' END;", "PRINT {0}; PRINT ABS(@d);", "SET @i = @d; PRINT {0};", "SET @i = {0}; SET @d = @i;", "IF {0} = 1 SELECT ABS(@d) AS z;",
    ];

    private static readonly string[] Placed =
        ["@x.value('(/a)[1]', 'int')", "@x.value('(/a)[1]', 'date')", "@x.value('(/a)[1]', 'rowversion')", "@x.exist('/a')", "@x.query('/a')", "@x.query('/a[1]/@k')", "@x.value('/a', 'int')", "@x.value('/a', 'xml')", "@x.exist(@p)", "@x.exist()", "@x.other()", "@x.modify('delete /a')", "@i.exist('/a')"];

    private static readonly string[] OfAColumn = ["g.x.value('(/a)[1]', 'int')", "(g.x).exist('/a')", "g.x.value('/a', 'int')", "g.x.value('/a', 'xml')", "g.x.exist()"];

    private static readonly string[] Sources =
    [
        "@i.nodes('/a') AS q(c)", "@s.nodes('/a') AS q(c)", "@x.nodes() AS q(c)", "@x.nodes('/a', 'b') AS q(c)", "@x.nodes(@p) AS q(c)", "@x.nodes(NULL) AS q(c)", "@x.nodes('/a') AS q(c, e)", "@i.nodes('/a') AS q(c, e)", "@x.nodes(@p) AS q(c, e)",
        "@x.nodes('/a') AS q(c)", "@x.nodes('][') AS q(c, e)", "@j.nodes(@p) AS q(c)", "@x.nodes(@zz) AS q(c)", "@i.nodes(@zz) AS q(c)", "dbo.g AS g CROSS APPLY g.n.nodes('/a') AS q(c)", "dbo.g AS g CROSS APPLY g.x.nodes(@p) AS q(c)", "dbo.g AS g CROSS APPLY g.x.nodes() AS q(c)",
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(130)]
    [InlineData(170)]
    public async Task What_a_call_of_an_xml_method_is_refused_for_is_named_as_the_server_names_it(int level) =>
        await Compare([.. Instances.SelectMany(i => Calls.Select(c => $"{Declared}SELECT {i}.{c} AS z FROM dbo.g AS g;"))], level, ["258", "227", "8137", "174", "8172", "9500", "2389", "2396"]);

    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task What_an_xml_method_is_refused_for_takes_its_place_among_the_other_errors(int level) =>
        await Compare(
            [.. Placed.Concat(OfAColumn).SelectMany(c => Places.Select(p => Declared + p.Replace("{0}", c, StringComparison.Ordinal))), .. Placed.SelectMany(c => Prints.Select(p => Declared + p.Replace("{0}", c, StringComparison.Ordinal)))],
            level,
            ["4148", "2722", "258", "227", "8137", "174", "8172", "9500", "2389", "2396"],
            s => [s.Replace("COUNT(*) AS c, ", "", StringComparison.Ordinal), s.Replace("'rowversion'", "'int'", StringComparison.Ordinal).Replace(".query('/a')", ".exist('/a')", StringComparison.Ordinal)]);

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(140)]
    [InlineData(150)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task What_nodes_is_refused_for_is_named_as_the_server_names_it(int level) =>
        await Compare(
            [.. Sources.SelectMany(s => new[] { $"SELECT 1 AS z FROM {s};", $"SELECT ABS(@d) AS z FROM {s};", $"SELECT 1 AS z FROM {s} WHERE @d = 1;", $"SELECT q.c.value('/b', 'int') AS z FROM {s};" }.Select(q => Declared + q)),
             .. Sources.Where(s => s.StartsWith('@')).Select(s => $"{Declared}SELECT 1 AS z FROM dbo.g AS y JOIN dbo.h AS h ON h.d = 1 CROSS JOIN {s};")],
            level,
            ["9506", "174", "8172", "8159"]);

    /// <summary>
    /// Once a query is known to be grouped, the server refuses a column that is in no group before it comes to the path of a call that reads it, and after everything else it looks at in the call. Before
    /// the first aggregate it doesn't know that yet.
    /// </summary>
    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task A_column_in_no_group_is_refused_before_the_path_of_the_method_that_reads_it(int level)
    {
        string[] calls =
        [
            "(g.x).value('/a', 'int')", "(g.x).query('/a[1]/@k')", "(g.x).value('/a', 'xml')", "(g.x).exist(@p)", "(g.x).exist()", "(g.x).other()", "(g.x).exist('/a')", "@x.value('/a', 'int')", "CAST(g.n AS xml).value('/a', 'int')", "CAST(MAX(g.n) AS xml).value('/a', 'int')",
            "g.x.value('/a', 'int')", "(g.x).query('/a').value('/b', 'int')", "(SELECT @x.value('/a', 'int'))", "(SELECT (g.x).value('/a', 'int'))", "(SELECT (h.x).value('/a', 'int') FROM dbo.g AS h)",
        ];
        string[] items = ["{0}", "ISNULL({0}, 1)", "CASE WHEN g.d IS NULL THEN {0} END", "CONCAT(MAX(g.n), {0})", "CONCAT({0}, MAX(g.n))", "CONCAT({0}, ABS(@d))", "CONCAT(ABS(@d), {0})", "MAX({0})"];
        string[] places =
        [
            "SELECT {0} AS z FROM dbo.g AS g GROUP BY g.id;", "SELECT g.id FROM dbo.g AS g GROUP BY g.id HAVING {0} IS NULL;", "SELECT g.id FROM dbo.g AS g GROUP BY g.id ORDER BY {0};", "SELECT {0} AS z FROM dbo.g AS g GROUP BY g.n;", "SELECT {0} AS z FROM dbo.g AS g;",
            "SELECT MAX(g.id) AS y, {0} AS z FROM dbo.g AS g;", "SELECT {0} AS z, MAX(g.id) AS y FROM dbo.g AS g;", "SELECT MAX(g.id) AS y, ROW_NUMBER() OVER (ORDER BY {0}) AS z FROM dbo.g AS g;", "SELECT @i = MAX(g.id), @i = {0} FROM dbo.g AS g;",
        ];
        await Compare(
            [.. from place in places from item in items from call in calls select Declared + place.Replace("{0}", item.Replace("{0}", call, StringComparison.Ordinal), StringComparison.Ordinal)],
            level,
            ["8120", "8121", "8127", "2389", "2396", "9500", "8172", "174", "227"],
            s => calls.Where(c => s.Contains(c, StringComparison.Ordinal)).SelectMany(c => new[] { $"{Declared}SELECT {c} AS z FROM dbo.g AS g;", $"{Declared}SELECT MAX(g.id) AS y, {c} AS z FROM dbo.g AS g;" }));
    }

    /// <summary>
    /// A grouped query whose column in no group is worked away, or is only <c>NULL</c>, isn't refused for that column, and the server doesn't come to the path either, so the module is created. It does come to
    /// the path before it knows that the query is grouped, and where the call reads no such column.
    /// </summary>
    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task A_path_is_taken_where_the_column_its_method_reads_is_in_no_group_and_worked_away(int level)
    {
        string[] away = ["CASE WHEN 1 = 0 THEN {0} END", "CASE WHEN 1 = 1 THEN NULL ELSE {0} END", "CASE 1 WHEN 0 THEN {0} END", "IIF(1 = 0, {0}, NULL)", "COALESCE('1', {0})"];
        string[] grouped = ["SELECT {0} AS z FROM dbo.g AS g GROUP BY g.id;", "SELECT {0} AS z FROM dbo.g AS g HAVING 1 = 1;", "SELECT g.id FROM dbo.g AS g GROUP BY g.id HAVING {0} IS NULL;", "SELECT MAX(g.id) AS y, {0} AS z FROM dbo.g AS g;"];
        string[] ungrouped = ["SELECT {0} AS z FROM dbo.g AS g;", "SELECT {0} AS z, MAX(g.id) AS y FROM dbo.g AS g;", "SELECT 1 AS z FROM dbo.g AS g WHERE {0} IS NULL GROUP BY g.id;", "SELECT DISTINCT {0} AS z FROM dbo.g AS g;"];
        string[] ofAColumn = ["(g.x).value('/a', 'int')", "g.x.value('/a', 'int')", "CAST(g.n AS xml).value('/a', 'int')"];
        List<string> created =
        [
            .. Written(grouped, away, ofAColumn), .. Written(grouped[..2], away, ["(g.x).query('/a[1]/@k')"]),
            .. Written(["SELECT {0} AS z FROM (SELECT k.id, NULL AS n FROM dbo.g AS k) AS g GROUP BY g.id;"], [.. away, "{0}"], ["CAST(g.n AS xml).value('/a', 'int')"]),
        ];
        List<string> refused =
        [
            .. Written(ungrouped, away, ["(g.x).value('/a', 'int')"]), .. Written(grouped[..1], away, ["@x.value('/a', 'int')", "CAST(CAST(g.id AS nvarchar(9)) AS xml).value('/a', 'int')"]),
            .. Written(["SELECT {0} AS z FROM dbo.g AS g GROUP BY g.id, g.n;"], away, ["CAST(g.n AS xml).value('/a', 'int')"]),
        ];

        await using (var scratch = await server.ScratchAsync())
        {
            await using var session = await Created(scratch, level);
            await using (var create = session.Command(Collection))
                await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            Assert.All(await First(session, created), Assert.Null);
        }

        Assert.All(Said(created, level, Collection), Assert.Null);
        await Compare(refused, level, ["2389"]);
        Assert.All(Said(refused, level, Collection), c => Assert.Equal("2389", c));

        static IEnumerable<string> Written(string[] places, string[] items, string[] calls) =>
            from place in places from item in items from call in calls select Declared + place.Replace("{0}", item.Replace("{0}", call, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    /// <summary>What an argument holds is refused before the call is (8120, 206), but for a <c>nodes()</c>, whose number of arguments and instance come first.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task What_an_argument_holds_is_refused_in_its_place(int level)
    {
        string[] arguments =
        [
            "MAX(g.n)", "COUNT(*)", "MAX(g.n), MAX(g.n)", "'/a' + MAX(g.n)", "(SELECT MAX(g.n))", "ABS(MAX(g.d))", "MAX(g.n), ABS(@d)", "ABS(@d), MAX(g.n)", "MAX(g.n) OVER ()", "ROW_NUMBER() OVER (ORDER BY g.d)", "(SELECT 1, 2)", "(SELECT '/a' UNION SELECT '/b')",
            "@i + @d", "'/a' + @d", "@d + @d", "@x + @x", "(SELECT ABS(@d))", "ABS(1, 2)", "DEFAULT, '/a'", "'/a' COLLATE Latin1_General_BIN",
        ];
        string[] instances = ["(g.x)", "@x", "(g.d)", "g.x"];
        string[] methods = ["exist", "value", "query", "other"];
        string[] places = ["SELECT {0} AS z FROM dbo.g AS g;", "SELECT 1 AS z FROM dbo.g AS g WHERE {0} IS NULL;", "SELECT g.id FROM dbo.g AS g GROUP BY g.id HAVING {0} IS NULL;"];
        string[] seconds = ["", ", '/b'"];
        string[] sources = ["@x", "@i", "@j", "dbo.g AS g CROSS APPLY g.x", "dbo.g AS g CROSS APPLY g.n"];
        await Compare(
            [
                .. from place in places from instance in instances from method in methods from argument in arguments select Declared + place.Replace("{0}", $"{instance}.{method}({argument})", StringComparison.Ordinal),
                .. from source in sources from argument in arguments.Where(a => !a.Contains("g.", StringComparison.Ordinal) && a[0] != 'D') from second in seconds select $"{Declared}SELECT ABS(@d) AS z FROM {source}.nodes({argument}{second}) AS q(c);",
            ],
            level,
            ["8120", "206", "402", "8117", "174", "8172", "227", "258", "9506"],
            Alone);

        // The call where any column may be read, and given what has no fault of its own in place of an aggregate, a window function, a query of two columns and a call with too many arguments.
        static IEnumerable<string> Alone(string statement)
        {
            string[] faults = ["MAX(g.n) OVER ()", "ROW_NUMBER() OVER (ORDER BY g.d)", "MAX(g.n)", "COUNT(*)", "(SELECT 1, 2)", "ABS(1, 2)"];
            var argued = faults.Aggregate(statement, (s, f) => s.Replace(f, "@p", StringComparison.Ordinal)).Replace("MAX(g.d)", "@d", StringComparison.Ordinal);
            yield return argued;
            yield return argued.Replace("SELECT 1 AS z FROM dbo.g AS g WHERE ", "SELECT ", StringComparison.Ordinal).Replace("SELECT g.id FROM dbo.g AS g GROUP BY g.id HAVING ", "SELECT ", StringComparison.Ordinal).Replace(" IS NULL;", " AS z FROM dbo.g AS g;", StringComparison.Ordinal);
        }
    }

    /// <summary>An aggregate or a window function that is refused for where it stands or what it is over, which haruspex doesn't say, comes before a method's error, which the server gives for the call alone.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task What_goes_unsaid_before_a_method_hides_its_error(int level)
    {
        string[] calls = ["@x.value('/a', 'int')", "@x.other()"];
        string[] queries =
        [
            "SELECT MAX((SELECT {0})) AS z FROM dbo.g AS g;", "SELECT MAX(MAX(g.id) + {0}) AS z FROM dbo.g AS g;", "SELECT CONCAT((SELECT MAX(h.id + g.id) FROM dbo.h AS h), {0}) AS z FROM dbo.g AS g;",
            "SELECT g.id FROM dbo.g AS g WHERE CONCAT((SELECT MAX(g.id) FROM dbo.h AS h), {0}) = 'a';", "SELECT g.id FROM dbo.g AS g WHERE CONCAT(ROW_NUMBER() OVER (ORDER BY g.id), {0}) = 'a';", "SELECT g.id FROM dbo.g AS g GROUP BY g.id HAVING CONCAT(SUM(g.id) OVER (), {0}) = 'a';",
            "SELECT g.id FROM dbo.g AS g WHERE CONCAT({0}, ROW_NUMBER() OVER (ORDER BY g.id)) = 'a';", "SELECT MAX({0} + MAX(g.id)) AS z FROM dbo.g AS g;",
        ];
        await Compare([.. from call in calls from query in queries select Declared + query.Replace("{0}", call, StringComparison.Ordinal)], level, ["2389", "227"], s => calls.Where(c => s.Contains(c, StringComparison.Ordinal)).Select(c => $"{Declared}SELECT {c} AS z FROM dbo.g AS g;"));
    }

    [Fact]
    public async Task A_faulty_method_of_an_xml_column_is_refused_even_beside_a_function_it_may_be()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var level = await server.TopLevelAsync();
        await using var session = await Created(scratch, level);
        await using var name = session.Command("SELECT DB_NAME();");
        var alias = "[" + (string)await name.ExecuteScalarAsync(token) + "]";
        foreach (var batch in new[]
        {
            "CREATE SCHEMA x;", "CREATE SCHEMA n;", "CREATE FUNCTION x.value (@p sql_variant, @t sql_variant) RETURNS int AS BEGIN RETURN 42; END;", "CREATE FUNCTION x.exist (@p sql_variant) RETURNS int AS BEGIN RETURN 42; END;",
            "CREATE FUNCTION x.query () RETURNS int AS BEGIN RETURN 42; END;", "CREATE FUNCTION x.modify (@p sql_variant) RETURNS int AS BEGIN RETURN 42; END;", "CREATE FUNCTION x.other () RETURNS int AS BEGIN RETURN 42; END;",
            "CREATE FUNCTION n.exist (@p sql_variant) RETURNS int AS BEGIN RETURN 42; END;",
        })
        {
            await using var create = session.Command(batch);
            await create.ExecuteNonQueryAsync(token);
        }

        // The first eight are refused as ambiguous, and the last three call the function.
        string[] calls = ["x.value('/a', 'int')", "x.value()", "x.value('/a', 'xml')", "x.value(1, 2)", "x.exist()", "x.exist(1)", "x.query()", "x.query('/a', 'b')", "x.modify('a')", "x.other()", "n.exist('/a')"];
        List<string> statements = [.. calls.Select(c => $"SELECT {alias}.{c} AS z FROM dbo.g AS {alias};")];
        var errors = await First(session, statements);
        var said = Said(statements, level);

        Assert.Equal([.. Enumerable.Repeat("327", 8), null, null, null], errors);
        Assert.All(said.Skip(8), Assert.Null);

        // One that needs no name but the column's own is the method's, and is refused for the fault that is named of each.
        List<string> bracketed = [.. calls.Take(8).Select(c => $"SELECT ({alias}.x){c[1..]} AS z FROM dbo.g AS {alias};")];
        var faults = await First(session, bracketed);
        Assert.Equal(faults, said.Take(8));
        Assert.Equal(faults, Said(bracketed, level));
    }

    /// <summary>Whether the type a <c>value()</c> names is one that the server lacks, 2022 being asked, which refuses the name before the path (9500).</summary>
    private bool IsOfNewerType(string statement) =>
        (!server.Has(ServerFeature.JsonType) && statement.Contains("'json'", StringComparison.Ordinal)) || (!server.Has(ServerFeature.VectorType) && statement.Contains("'vector(", StringComparison.Ordinal));

    /// <summary>
    /// Compares each statement in a procedure of its own: the error named is the first the server gives, and each of <paramref name="expected"/> is named of one at least.
    /// </summary>
    /// <param name="statements">The statements, each after <see cref="Declared"/>.</param>
    /// <param name="level">The compatibility level.</param>
    /// <param name="expected">The errors haruspex names of some of them.</param>
    /// <param name="alone">Forms of a statement with one of its two faults alone: the error named is right where the server gives it for one of those.</param>
    private async Task Compare(List<string> statements, int level, string[] expected, Func<string, IEnumerable<string>>? alone = null)
    {
        await using var scratch = await server.ScratchAsync();
        await using var session = await Created(scratch, level);
        await using (var create = session.Command(Collection))
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        var errors = await First(session, statements);
        var said = Said(statements, level, Collection);

        var unlike = statements.Select((s, i) => (Statement: s, Said: said[i], First: errors[i])).Where(c => c.Said is { } said && said != c.First && !(IsOfNewerType(c.Statement[Declared.Length..]) && c.First == "9500")).ToList();
        var wrong = new List<string>();
        foreach (var (statement, named, first) in unlike)
        {
            var others = first is null || alone is null ? [] : await First(session, [.. alone(statement)]);
            if (!others.Contains(named))
                wrong.Add($"{first} but said {named}, with one fault {string.Join(", ", others)}: {statement[Declared.Length..]}");
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
        Assert.Empty(expected.Except(said));
    }
}
