using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which types SQL Server refuses to compare where there is no operator, a <c>DISTINCT</c>, a sort, a group, a partition or a set operation, and which of a
/// query's errors it gives first, are what haruspex warns of (docs/decisions/0235).
/// </summary>
public class ComparedTypeObservationTests(SqlServerFixture server)
{
    private const string Collation = "Latin1_General_100_CI_AS";

    private static readonly string[] AllTypes =
    [
        "bit", "tinyint", "smallint", "int", "bigint", "decimal(9,2)", "numeric(9,2)", "money", "smallmoney", "float", "real", "char(5)", "varchar(10)", "varchar(max)", "nchar(5)", "nvarchar(10)", "nvarchar(max)",
        "date", "time(3)", "datetime", "smalldatetime", "datetime2(3)", "datetimeoffset(3)", "uniqueidentifier", "binary(4)", "varbinary(10)", "varbinary(max)", "xml", "sql_variant", "json", "vector(3)", "text", "ntext", "image", "rowversion", "geography", "geometry", "hierarchyid",
    ];

    /// <summary>Each place values are compared in, and beside it the neighbours that compare nothing; {0} is a column.</summary>
    private static readonly string[] Places =
    [
        "SELECT DISTINCT {0} AS z FROM dbo.g", "SELECT DISTINCT id, {0} AS z FROM dbo.g", "SELECT {0} AS z FROM dbo.g ORDER BY {0}", "SELECT {0} AS z FROM dbo.g ORDER BY z", "SELECT {0} AS z FROM dbo.g ORDER BY 1", "SELECT 5 AS z FROM dbo.g GROUP BY {0}",
        "SELECT 5 AS z FROM dbo.g GROUP BY ROLLUP (id, {0})", "SELECT SUM(id) OVER (PARTITION BY {0}) AS z FROM dbo.g", "SELECT ROW_NUMBER() OVER (ORDER BY {0}) AS z FROM dbo.g", "SELECT STRING_AGG('a', ',') WITHIN GROUP (ORDER BY {0}) AS z FROM dbo.g",
        "SELECT {0} AS z FROM dbo.g UNION SELECT {0} FROM dbo.g", "SELECT {0} AS z FROM dbo.g INTERSECT SELECT {0} FROM dbo.g", "SELECT {0} AS z FROM dbo.g EXCEPT SELECT {0} FROM dbo.g", "SELECT {0} AS z FROM dbo.g UNION ALL SELECT {0} FROM dbo.g ORDER BY z",
        "SELECT {0} AS z FROM dbo.g UNION ALL SELECT {0} FROM dbo.g", "SELECT {0} AS z FROM dbo.g", "SELECT COUNT({0}) AS z FROM dbo.g", "SELECT 5 AS z FROM dbo.g WHERE {0} IS NULL",
    ];

    /// <summary>Those of the types above that the server has.</summary>
    private string[] Types => [.. AllTypes.Where(server.HasAllIn)];

    private string Table => $"CREATE TABLE dbo.g (id int NULL, {string.Join(", ", Types.Select((t, i) => $"c{i} {t} NULL"))});";

    private const string Schema = "CREATE TABLE dbo.g (i int NULL, d date NULL, f float NULL, x xml NULL, v varchar(10) NULL, tx text NULL, o geography NULL, h hierarchyid NULL); CREATE TABLE dbo.one (x xml NULL); CREATE SEQUENCE dbo.s AS int;";

    /// <summary>Statements whose first error shows the server's order, or that a name is of the column it is; f is dbo.g AS g.</summary>
    private static readonly string[] Statements =
    [
        // What a window compares comes after its function's arguments and their types; and the window is one it names.
        "SELECT SUM(g.i) OVER (PARTITION BY g.x ORDER BY ABS(g.d)) AS z FROM f", "SELECT SUM(ABS(g.d)) OVER (PARTITION BY g.x) AS z FROM f", "SELECT SUM(g.d) OVER (PARTITION BY g.x) AS z FROM f", "SELECT SUM(g.i) OVER (PARTITION BY g.x) + ABS(g.d) AS z FROM f",
        "SELECT SUM(g.i) OVER (PARTITION BY g.x) AS y, ABS(g.d) AS z FROM f", "SELECT SUM(g.i) OVER (PARTITION BY g.x ORDER BY g.tx) AS z FROM f", "SELECT SUM(g.i) OVER (PARTITION BY g.i, g.tx, g.x) AS z FROM f", "SELECT LAG(g.i) OVER (ORDER BY g.x, g.tx) AS z FROM f",
        "SELECT NEXT VALUE FOR dbo.s OVER (ORDER BY g.x) AS z FROM f", "SELECT PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY g.i) OVER (PARTITION BY g.x) AS z FROM f", "SELECT STRING_AGG(g.v, ',') WITHIN GROUP (ORDER BY g.x) + ABS(MAX(g.d)) AS z FROM f",
        "SELECT STRING_AGG(g.x, ',') WITHIN GROUP (ORDER BY g.x) AS z FROM f", "SELECT STRING_AGG(ABS(g.d), ',') WITHIN GROUP (ORDER BY g.x) AS z FROM f", "SELECT JSON_ARRAYAGG(g.i ORDER BY g.x) AS z FROM f", "SELECT SUM(g.i) OVER (PARTITION BY g.x) AS z FROM f WHERE g.f % 2 = 1",

        // The items of a clause as they are written, and the clauses in their order.
        "SELECT 5 AS z FROM f ORDER BY g.x, ABS(g.d)", "SELECT 5 AS z FROM f ORDER BY ABS(g.d), g.x", "SELECT 5 AS z FROM f ORDER BY g.x, g.tx", "SELECT 5 AS z FROM f ORDER BY g.tx, g.x", "SELECT ABS(g.d) AS z FROM f ORDER BY g.x", "SELECT 5 AS z FROM f GROUP BY g.x, ABS(g.d)",
        "SELECT 5 AS z FROM f GROUP BY ABS(g.d), g.x", "SELECT ABS(MAX(g.d)) AS z FROM f GROUP BY g.x", "SELECT 5 AS z FROM f WHERE ABS(g.d) = 1 GROUP BY g.x", "SELECT 5 AS z FROM f GROUP BY g.x HAVING ABS(MAX(g.d)) = 1", "SELECT 5 AS z FROM f GROUP BY GROUPING SETS ((g.i), (g.x))",
        "SELECT 5 AS z FROM f ORDER BY (SELECT g.x)", "SELECT 5 AS z FROM f GROUP BY g.x ORDER BY ABS(MAX(g.d))",

        // A DISTINCT after the rest of its query.
        "SELECT DISTINCT g.x FROM f ORDER BY g.x", "SELECT DISTINCT g.x, ABS(g.d) AS y FROM f", "SELECT DISTINCT g.x FROM f ORDER BY ABS(g.d)", "SELECT DISTINCT g.x, g.i FROM f ORDER BY g.i", "SELECT DISTINCT g.x FROM f WHERE ABS(g.d) = 1", "SELECT DISTINCT TOP (ABS(CAST(GETDATE() AS date))) g.x FROM f",
        "SELECT 5 AS z FROM (SELECT DISTINCT g.x FROM f) AS q", "SELECT 5 AS z FROM (SELECT DISTINCT g.x, 1 FROM f) AS q", "SELECT ABS(g.d) AS z FROM f WHERE EXISTS (SELECT DISTINCT g.x FROM f)", "SELECT DISTINCT q.* FROM (SELECT g.x, g.i FROM f) AS q", "SELECT DISTINCT NULL AS a, g.v FROM f",

        // A set operation once its two queries are bound, before what the chain's columns are converted to, and each of its queries before it.
        "SELECT g.x FROM f UNION SELECT ABS(g.d) FROM f", "SELECT ABS(g.d) FROM f UNION SELECT g.x FROM f", "SELECT g.x FROM f UNION SELECT g.i FROM f", "SELECT g.i, g.x FROM f UNION SELECT g.d, g.x FROM f", "SELECT g.x FROM f UNION SELECT g.x FROM f ORDER BY x",
        "SELECT DISTINCT g.x FROM f UNION SELECT g.x FROM f", "SELECT g.x FROM f UNION SELECT DISTINCT g.x FROM f", "SELECT g.x FROM f UNION ALL SELECT g.x FROM f UNION SELECT g.x FROM f", "SELECT g.x FROM f UNION SELECT g.x FROM f UNION ALL SELECT ABS(g.d) FROM f",
        "SELECT g.v FROM f UNION SELECT g.v FROM f UNION ALL SELECT g.x FROM f", "SELECT g.d FROM f UNION SELECT g.i FROM f UNION SELECT g.x FROM f", "SELECT g.x FROM f UNION SELECT NULL", "SELECT NULL UNION SELECT g.x FROM f", "SELECT 1 AS a, g.x FROM f UNION ALL (SELECT 1, g.x FROM f UNION SELECT 1, g.x FROM f)",

        // A UNION is compared as the type its values take, before they are converted, and an EXCEPT and an INTERSECT after; nothing converts to a hierarchyid but a string or bytes.
        "SELECT g.o FROM f UNION SELECT g.i FROM f", "SELECT g.i FROM f UNION SELECT g.o FROM f", "SELECT g.o FROM f EXCEPT SELECT g.i FROM f", "SELECT g.o FROM f INTERSECT SELECT g.o FROM f", "SELECT g.i, g.o FROM f UNION SELECT g.d, NULL FROM f",
        "SELECT g.o FROM f UNION SELECT g.h FROM f", "SELECT g.h FROM f UNION SELECT g.o FROM f", "SELECT g.h FROM f UNION SELECT g.h FROM f UNION SELECT g.o FROM f", "SELECT g.o FROM f UNION SELECT g.o FROM f UNION SELECT g.h FROM f",
        "SELECT g.h FROM f UNION SELECT g.x FROM f", "SELECT g.x FROM f UNION SELECT g.h FROM f", "SELECT g.h FROM f UNION SELECT g.tx FROM f UNION SELECT g.x FROM f", "SELECT g.h FROM f UNION SELECT CAST(NULL AS json) FROM f",
        "SELECT CAST(NULL AS json) FROM f UNION SELECT g.h FROM f", "SELECT g.h FROM f UNION SELECT g.tx FROM f", "SELECT g.tx FROM f UNION SELECT g.h FROM f", "SELECT g.tx FROM f UNION SELECT g.tx FROM f UNION SELECT g.h FROM f", "SELECT g.h, g.tx FROM f UNION SELECT g.tx, g.tx FROM f",
        "SELECT g.i FROM f UNION ALL SELECT g.o FROM f UNION SELECT g.o FROM f", "SELECT g.h FROM f UNION SELECT g.h FROM f", "SELECT g.h FROM f EXCEPT SELECT g.v FROM f", "SELECT DISTINCT g.h FROM f ORDER BY g.h", "SELECT DISTINCT g.o, ABS(g.d) AS y FROM f",
        "SELECT g.x FROM f UNION SELECT g.x, 1 FROM f", "SELECT 5 AS z FROM (SELECT g.x, 1 FROM f UNION SELECT g.x, 1 FROM f) AS q", "SELECT g.x FROM f UNION SELECT g.x FROM f UNION ALL SELECT g.x, 1 FROM f",

        // A name or a position in ORDER BY is the select list's column.
        "SELECT g.x AS i, g.i AS y FROM f ORDER BY i", "SELECT g.i AS x FROM f ORDER BY x", "SELECT g.i AS x FROM f ORDER BY (x)", "SELECT g.i AS x FROM f ORDER BY g.x", "SELECT g.x AS y FROM f ORDER BY (y)", "SELECT g.i AS y, g.x FROM f ORDER BY 1", "SELECT g.i AS y, g.x FROM f ORDER BY 2", "SELECT g.x AS y FROM f ORDER BY y, ABS(g.d)",
        "SELECT * FROM f ORDER BY x", "SELECT * FROM f ORDER BY 4", "SELECT *, 5 AS x FROM f ORDER BY x", "SELECT g.x AS y, g.i AS y FROM f ORDER BY y", "SELECT g.x, g.x FROM f ORDER BY x", "SELECT g.v AS y FROM f UNION ALL SELECT g.x FROM f ORDER BY y", "SELECT g.x AS y FROM f UNION ALL SELECT g.x FROM f ORDER BY 1",
        "SELECT g.i AS y, g.x FROM f UNION ALL SELECT g.d, g.x FROM f ORDER BY x", "SELECT g.i AS x, g.x AS y FROM f UNION ALL SELECT g.i, g.x FROM f ORDER BY x",

        // Under EXISTS a star of the DISTINCT's own isn't compared.
        "SELECT 5 AS z WHERE EXISTS (SELECT DISTINCT * FROM f)", "SELECT 5 AS z WHERE NOT EXISTS ((SELECT DISTINCT * FROM f))", "IF EXISTS (SELECT DISTINCT TOP 1 * FROM f WHERE g.i = 1) SELECT 5 AS z", "SELECT 5 AS z WHERE EXISTS (SELECT DISTINCT g.i, * FROM f)", "SELECT 5 AS z WHERE EXISTS (SELECT DISTINCT *, * FROM f)",
        "SELECT 5 AS z WHERE EXISTS (SELECT DISTINCT * FROM (SELECT g.x FROM f) AS q)", "SELECT 5 AS z WHERE EXISTS (SELECT DISTINCT * FROM (SELECT DISTINCT * FROM f) AS q)", "SELECT 5 AS z WHERE EXISTS (SELECT DISTINCT g.x, * FROM f)", "SELECT 5 AS z WHERE EXISTS (SELECT DISTINCT g.* FROM f)", "SELECT 5 AS z WHERE EXISTS (SELECT DISTINCT g.x FROM f)",
        "SELECT 5 AS z WHERE EXISTS (SELECT DISTINCT * FROM f UNION ALL SELECT * FROM f)", "SELECT 5 AS z WHERE EXISTS (SELECT * FROM f UNION SELECT * FROM f)", "SELECT 5 AS z WHERE EXISTS (SELECT DISTINCT * FROM f ORDER BY g.x OFFSET 0 ROWS)", "SELECT 5 AS z WHERE EXISTS (SELECT * FROM f GROUP BY g.x)",
        "SELECT 5 AS z FROM f WHERE g.i IN (SELECT DISTINCT * FROM dbo.one)", "SELECT 5 AS z WHERE 1 = ALL (SELECT DISTINCT * FROM dbo.one)",

        // Where a write reads it.
        "INSERT dbo.one (x) SELECT DISTINCT g.x FROM f", "DECLARE @x xml; SELECT @x = g.x FROM f ORDER BY g.x", "DECLARE c CURSOR FOR SELECT g.i FROM f ORDER BY g.x",
    ];

    /// <summary>An error haruspex doesn't look for, so that it says nothing: an ambiguous name (209).</summary>
    private static readonly string[] Unchecked = ["209"];

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task Each_type_is_compared_or_refused_in_each_place_as_haruspex_says(int level)
    {
        await server.RequireAsync();
        List<string> statements = [.. Places.SelectMany(p => Types.Select((_, i) => string.Format(CultureInfo.InvariantCulture, p, $"c{i}") + ";"))];
        if (level < 110)
            statements.RemoveAll(s => s.Contains("WITHIN GROUP", StringComparison.Ordinal));
        await Compared(Table, statements, level, 1);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task What_is_compared_is_refused_in_the_server_s_order(int level)
    {
        // What the level itself refuses is another check's: WITHIN GROUP (102, 10762) and JSON_ARRAYAGG.
        var statements = Statements.Where(s => level == 170 || !(s.Contains("WITHIN GROUP", StringComparison.Ordinal) || s.Contains("JSON_ARRAYAGG", StringComparison.Ordinal)));
        await Compared(Schema, [.. statements.Select(s => s.Replace("FROM f", "FROM dbo.g AS g", StringComparison.Ordinal) + ";")], level, 0);
    }

    [Theory]
    [InlineData("SELECT SUM(g.i) OVER w AS z FROM dbo.g AS g WINDOW w AS (PARTITION BY g.x)", "305")]
    [InlineData("SELECT SUM(ABS(g.d)) OVER w AS z FROM dbo.g AS g WINDOW w AS (PARTITION BY g.x)", "206")]
    [InlineData("SELECT SUM(g.i) OVER w AS z FROM dbo.g AS g WINDOW w AS (PARTITION BY g.x ORDER BY ABS(g.d))", "206")]
    [InlineData("SELECT SUM(g.i) OVER v AS z FROM dbo.g AS g WINDOW w AS (PARTITION BY g.x), v AS (w ORDER BY g.i)", "305")]
    [InlineData("SELECT SUM(g.i) OVER (w ORDER BY g.x) AS z FROM dbo.g AS g WINDOW w AS (PARTITION BY g.tx)", "306")]
    [InlineData("SELECT 5 AS z FROM dbo.g AS g WINDOW w AS (PARTITION BY g.x)", null)]
    [InlineData("SELECT ABS(g.d) AS z FROM dbo.g AS g WINDOW w AS (PARTITION BY LEN(g.x))", "8116")]
    [InlineData("SELECT SUM(g.i) OVER w AS y, ABS(g.d) AS z FROM dbo.g AS g WINDOW w AS (PARTITION BY LEN(g.x))", "8116")]
    [InlineData("SELECT SUM(g.i) OVER w AS z FROM dbo.g AS g WINDOW w AS (PARTITION BY g.x), v AS (PARTITION BY g.f % 2)", "402")]
    [InlineData("SELECT ABS(g.d) AS z FROM dbo.g AS g WINDOW w AS (PARTITION BY g.f % 2) ORDER BY LEN(g.x)", "402")]
    [InlineData("SELECT 5 AS z FROM dbo.g AS g WHERE ABS(g.d) = 1 WINDOW w AS (PARTITION BY g.f % 2)", "206")]
    [InlineData("SELECT 5 AS z FROM dbo.g AS g GROUP BY g.i HAVING ABS(MAX(g.d)) = 1 WINDOW w AS (PARTITION BY MAX(g.f) % 2)", "206")]
    [InlineData("SELECT 5 AS z FROM dbo.g AS g WINDOW w AS (PARTITION BY g.f % 2) ORDER BY g.x", "402")]
    public async Task A_named_window_compares_what_it_is_defined_with_where_a_function_uses_it(string statement, string? error) =>
        Assert.Equal([error], await Compared(Schema, [statement + ";"], await server.TopLevelAsync(), 0));

    /// <summary>
    /// Values of two types are taken together as one of them, and that is what is compared: a vector beside a string as the string, beside json as json
    /// (<c>RefusedConversionObservationTests</c>). Every ordered pair of types is combined and compared, and so are chains of three around a vector.
    /// </summary>
    [Fact]
    public async Task Values_taken_together_are_compared_as_the_type_they_take()
    {
        await server.RequireAsync();
        var types = server.Those(
            "bit", "int", "decimal(9,2)", "money", "float", "char(5)", "varchar(10)", "varchar(max)", "nchar(5)", "nvarchar(10)", "nvarchar(max)", "sysname", "date", "time(3)", "datetime", "datetimeoffset(3)",
            "uniqueidentifier", "binary(4)", "varbinary(max)", "xml", "sql_variant", "json", "vector(3)", "text", "ntext", "image", "rowversion", "geography", "geometry", "hierarchyid");
        var table = $"CREATE TABLE dbo.w ({string.Join(", ", types.Select((t, i) => $"c{i} {t}{(t == "rowversion" ? "" : " NULL")}"))});";
        string[] pairs =
        [
            "SELECT {0} AS z FROM dbo.w UNION SELECT {1} FROM dbo.w;", "SELECT {0} AS z FROM dbo.w EXCEPT SELECT {1} FROM dbo.w;", "SELECT {0} AS z FROM dbo.w INTERSECT SELECT {1} FROM dbo.w;",
            "SELECT {0} AS z FROM dbo.w UNION ALL SELECT {1} FROM dbo.w ORDER BY z;", "SELECT DISTINCT d.z FROM (SELECT {0} AS z FROM dbo.w UNION ALL SELECT {1} FROM dbo.w) AS d;",
            "SELECT 1 AS o FROM dbo.w GROUP BY COALESCE({0}, {1});", "SELECT LEN(d.z) AS z FROM (SELECT {0} AS z FROM dbo.w UNION ALL SELECT {1} FROM dbo.w) AS d;",
        ];
        string[] chains =
        [
            "SELECT {0} AS z FROM dbo.w UNION SELECT {1} FROM dbo.w UNION SELECT {2} FROM dbo.w;", "SELECT {0} AS z FROM dbo.w UNION ALL SELECT {1} FROM dbo.w UNION SELECT {2} FROM dbo.w;",
            "SELECT {0} AS z FROM dbo.w UNION SELECT {1} FROM dbo.w UNION ALL SELECT {2} FROM dbo.w;", "SELECT {0} AS z FROM dbo.w EXCEPT (SELECT {1} FROM dbo.w UNION SELECT {2} FROM dbo.w);",
            "SELECT {0} AS z FROM dbo.w UNION SELECT {0} FROM dbo.w UNION (SELECT {1} FROM dbo.w UNION ALL SELECT {2} FROM dbo.w);", "SELECT {0} AS z FROM dbo.w EXCEPT SELECT {1} FROM dbo.w EXCEPT SELECT {2} FROM dbo.w;",
            "SELECT {0} AS z FROM dbo.w UNION ALL SELECT {1} FROM dbo.w UNION ALL SELECT {2} FROM dbo.w ORDER BY z;", "(SELECT {0} AS z FROM dbo.w UNION SELECT {1} FROM dbo.w) UNION SELECT {2} FROM dbo.w;",
        ];
        var columns = types.Select((_, i) => $"c{i}").ToList();
        var around = server.Those("vector(3)", "varchar(10)", "nvarchar(max)", "json", "xml", "int", "text");
        List<string> some = [.. around.Select(t => columns[Array.IndexOf(types, t)])];
        List<string> statements =
        [
            .. from form in pairs from a in columns from b in columns select string.Format(CultureInfo.InvariantCulture, form, a, b),
            .. from form in chains from a in some from b in some from c in some select string.Format(CultureInfo.InvariantCulture, form, a, b, c),
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(table, token);
        await using var session = await scratch.SessionAsync(token);

        var errors = await RefusedModules.EachStatement(session, statements, token);
        var warned = RefusedModules.Warned(table, statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {s}")), 170);
        var said = statements.Select((_, i) => warned.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}"))).ToList();

        var differences = Enumerable.Range(0, statements.Count).Where(i => said[i] is not null && errors[i] is null).Select(i => $"{statements[i]} haruspex {said[i]}").ToList();
        Assert.True(differences.Count == 0, $"{differences.Count} of {statements.Count} are warned of and created:\n" + string.Join("\n", differences.Take(60)));
        Assert.InRange(said.Count(s => s is not null), statements.Count / 4, statements.Count - 1);
        var strings = Enumerable.Range(0, types.Length).Where(i => types[i].Contains("char", StringComparison.Ordinal) || types[i] == "sysname").ToList();
        if (!server.Has(ServerFeature.VectorType))
            return;
        var vector = Array.IndexOf(types, "vector(3)");
        Assert.All(strings, i => Assert.Null(errors[(vector * types.Length) + i]));

        // json ranks above a vector, whichever is first.
        var sorted = 3 * types.Length * types.Length;
        var json = Array.IndexOf(types, "json");
        Assert.All([sorted + (vector * types.Length) + json, sorted + (json * types.Length) + vector], i => Assert.Equal(("13636", "13636"), (errors[i], said[i])));
    }

    /// <summary>What the server refuses for something haruspex doesn't check, so that the warning names another error; the module is refused either way.</summary>
    [Theory]
    [InlineData("SELECT CAST(NULL AS vector(3)) AS z FROM dbo.g AS g UNION SELECT g.i FROM dbo.g AS g", "206", "5335")]
    [InlineData("SELECT g.x FROM dbo.g AS g UNION SELECT g.i FROM dbo.g AS g", "5335", "5335")]
    [InlineData("SELECT g.o FROM dbo.g AS g EXCEPT SELECT g.o FROM dbo.g AS g EXCEPT SELECT g.i FROM dbo.g AS g", "403", "206")]
    [InlineData("SELECT g.o FROM dbo.g AS g INTERSECT SELECT g.o FROM dbo.g AS g EXCEPT SELECT g.v FROM dbo.g AS g", "403", "5335")]
    [InlineData("SELECT g.tx FROM dbo.g AS g EXCEPT SELECT g.tx FROM dbo.g AS g EXCEPT SELECT g.x FROM dbo.g AS g", "402", "5335")]
    [InlineData("SELECT SUM((SELECT g.d)) AS z FROM dbo.g AS g", "130", "8117")]
    [InlineData("SELECT SUM(MAX(g.d)) AS z FROM dbo.g AS g", "130", "8117")]
    [InlineData("SELECT SUM(MAX(g.d) OVER ()) AS z FROM dbo.g AS g", "4109", "8117")]
    [InlineData("SELECT 5 AS z FROM dbo.g AS g WHERE SUM(g.d) OVER () = 1", "4108", "8117")]
    public async Task A_module_refused_for_more_than_a_type_is_warned_of_with_the_type_s_error(string statement, string error, string warned)
    {
        await server.NeedsAnyInAsync(statement);
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(Schema, token);
        await using var session = await scratch.SessionAsync(token);

        Assert.Equal(error, await RefusedModules.FirstError(session, $"CREATE PROCEDURE dbo.p AS {statement};", token));
        Assert.Equal(warned, RefusedModules.Warned(Schema, [$"CREATE PROCEDURE dbo.p AS {statement};"], 170).GetValueOrDefault("dbo.p"));
    }

    /// <summary>
    /// A column taken as a <c>hierarchyid</c> depends on every type in it and on their order, and haruspex works it out two queries at a time: every list of three with a <c>hierarchyid</c> in it, first, in the middle or last,
    /// beside types that can't be compared, some that can and an untyped NULL.
    /// </summary>
    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task A_hierarchyid_anywhere_in_a_list_of_three_is_taken_as_the_server_takes_it(int level)
    {
        string[] values = ["g.h", "g.o", "g.tx", "g.x", "CAST(NULL AS json)", "NULL", "g.i", "g.v"];
        string[] lists =
        [
            "SELECT {0} AS z FROM dbo.g AS g UNION SELECT {1} FROM dbo.g AS g UNION SELECT {2} FROM dbo.g AS g;", "SELECT {0} AS z FROM dbo.g AS g UNION (SELECT {1} FROM dbo.g AS g UNION SELECT {2} FROM dbo.g AS g);",
            "SELECT {0} AS z FROM dbo.g AS g UNION ALL SELECT {1} FROM dbo.g AS g UNION SELECT {2} FROM dbo.g AS g;", "SELECT {0} AS z FROM dbo.g AS g UNION SELECT {1} FROM dbo.g AS g UNION ALL SELECT {2} FROM dbo.g AS g;",
        ];
        List<string> statements =
        [
            .. from list in lists from a in values from b in values from c in values where a == "g.h" || b == "g.h" || c == "g.h" select string.Format(CultureInfo.InvariantCulture, list, a, b, c),
        ];

        // A UNION of a text and an int alone, whatever it is in: the server's error is that one can't be converted to the other (206), and haruspex gives the comparison's (5335). The procedure is refused by both.
        statements.RemoveAll(s => s.StartsWith("SELECT g.tx AS z FROM dbo.g AS g UNION SELECT g.i ", StringComparison.Ordinal) && s.EndsWith(" UNION ALL SELECT g.h FROM dbo.g AS g;", StringComparison.Ordinal));
        statements.RemoveAll(s => s.StartsWith("SELECT g.i AS z FROM dbo.g AS g UNION SELECT g.tx ", StringComparison.Ordinal) && s.EndsWith(" UNION ALL SELECT g.h FROM dbo.g AS g;", StringComparison.Ordinal));

        await Compared(Schema, statements, level, 1);
    }

    private Task<IReadOnlyList<string?>> Compared(string schema, List<string> statements, int level, int least) =>
        RefusedModules.Compared(server, schema, statements, level, least, Unchecked);
}
