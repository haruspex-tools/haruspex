using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server takes a value of a CLR type for beside another value is what haruspex takes it for, so each module is refused with the error haruspex warns of, and one the
/// server creates is called refused by none (docs/decisions/0301).
/// </summary>
public class ClrValueObservationTests(SqlServerFixture server)
{
    private static readonly string[] ClrTypes = ["geography", "geometry", "hierarchyid"];

    private static readonly string[] OtherTypes =
    [
        "bit", "int", "decimal(9,2)", "money", "float", "char(5)", "varchar(10)", "varchar(max)", "nchar(5)", "nvarchar(10)", "nvarchar(max)", "sysname", "date", "time(3)", "datetime", "datetimeoffset(3)",
        "uniqueidentifier", "binary(4)", "varbinary(10)", "varbinary(max)", "xml", "sql_variant", "json", "vector(3)", "text", "ntext", "image", "rowversion", "geography", "geometry", "hierarchyid",
    ];

    /// <summary>Each way two values are taken together as one, <c>z</c>.</summary>
    private static readonly string[] Together =
    [
        "SELECT COALESCE(w.{0}, w.{1}) AS z FROM dbo.w AS w", "SELECT CASE WHEN w.id = 1 THEN w.{0} WHEN w.id = 2 THEN NULL ELSE w.{1} END AS z FROM dbo.w AS w", "SELECT IIF(w.id = 1, w.{0}, w.{1}) AS z FROM dbo.w AS w",
        "SELECT CHOOSE(w.id, w.{0}, NULL, w.{1}) AS z FROM dbo.w AS w", "SELECT v.z FROM dbo.w AS w CROSS APPLY (VALUES (w.{0}), (w.{1})) AS v (z)", "SELECT w.{0} AS z FROM dbo.w AS w UNION ALL SELECT w.{1} FROM dbo.w AS w",
    ];

    /// <summary>What is done with the value, <c>d.z</c>: read, compared, and converted to a type that each CLR type is refused as.</summary>
    private static readonly string[] Uses = ["SELECT d.z FROM ({0}) AS d;", "SELECT DISTINCT d.z FROM ({0}) AS d;", "SELECT CAST(d.z AS int) AS y FROM ({0}) AS d;"];

    /// <summary>The same of a recursive query's column.</summary>
    private static readonly string[] UsesOfRecursive = ["SELECT r.id FROM r;", "SELECT DISTINCT r.z FROM r;", "SELECT CAST(r.z AS int) AS y FROM r;"];

    [Theory]
    [InlineData("geography")]
    [InlineData("geometry")]
    [InlineData("hierarchyid")]
    public async Task A_clr_value_beside_another_is_of_its_own_type_or_refused(string clr)
    {
        await server.RequireAsync();
        var types = server.Those(OtherTypes);
        var schema = $"CREATE TABLE dbo.w (id int NOT NULL, clr {clr} NULL, {string.Join(", ", types.Select((t, i) => $"c{i} {t}{(t == "rowversion" ? "" : " NULL")}"))});";
        List<string> statements = [];
        foreach (var form in Together)
        {
            foreach (var use in Uses)
            {
                foreach (var other in types.Select((_, i) => $"c{i}"))
                {
                    statements.Add(Filled(use, Filled(form, "clr", other)));
                    statements.Add(Filled(use, Filled(form, other, "clr")));
                }
            }
        }

        foreach (var level in server.Levels(100, 160, 170))
            await RefusedModules.Compared(server, schema, statements, level, least: 100);
    }

    /// <summary>
    /// A recursive query's columns must be of one type (240), a string beside a CLR value or an <c>xml</c> included, which haruspex doesn't say. So it says nothing of what is done with such a column,
    /// and goes on saying it where both are of the CLR type.
    /// </summary>
    [Fact]
    public async Task A_recursive_query_s_clr_column_is_of_that_type_only_where_every_part_is()
    {
        await server.RequireAsync();
        string[] types = [.. ClrTypes, "xml", "varchar(20)", "varbinary(20)"];
        var schema = $"CREATE TABLE dbo.w (id int NOT NULL, {string.Join(", ", types.Select((t, i) => $"c{i} {t} NULL"))});";
        var pairs = from a in Enumerable.Range(0, types.Length) from b in Enumerable.Range(0, types.Length) where a < 4 || b < 4 select ($"c{a}", $"c{b}");
        const string Common = "WITH r AS (SELECT w.id, w.{0} AS z FROM dbo.w AS w UNION ALL SELECT r.id + 1, w.{1} FROM r INNER JOIN dbo.w AS w ON w.id = r.id) ";
        List<string> statements =
        [
            .. pairs.SelectMany(p => UsesOfRecursive.Select(use => Filled(Common, p.Item1, p.Item2) + use)),
            .. types.Select((_, i) => $"WITH r AS (SELECT w.id, w.c{i} AS z FROM dbo.w AS w UNION ALL SELECT r.id + 1, r.z FROM r WHERE r.id < 9) SELECT DISTINCT r.z FROM r;"),
        ];

        foreach (var level in server.Levels(100, 160, 170))
            await RefusedModules.Compared(server, schema, statements, level, least: 5, "240");
    }

    // ---- methods -------------------------------------------------------------------------------------------------------------

    private const string Values = "CREATE TABLE dbo.t (i int NOT NULL, geography geography NULL, geometry geometry NULL, hierarchyid hierarchyid NULL);";

    /// <summary>What is called on a type itself, with how many arguments it takes. The four aggregates are left out.</summary>
    private static readonly (string Method, int Arguments)[] OnSpatial =
    [
        ("GeomFromGml", 2), ("Parse", 1), ("Point", 3), ("STGeomCollFromText", 2), ("STGeomFromText", 2), ("STGeomFromWKB", 2), ("STLineFromText", 2), ("STMLineFromText", 2), ("STMPointFromText", 2),
        ("STMPolyFromText", 2), ("STPointFromText", 2), ("STPointFromWKB", 2), ("STPolyFromText", 2),
    ];

    private static readonly (string Method, int Arguments)[] OnHierarchyId = [("GetRoot", 0), ("Parse", 1)];

    private static readonly string[] OfProperties = ["HasM", "HasZ", "IsNull", "Lat", "Long", "M", "STSrid", "STX", "STY", "Z"];

    /// <summary>What is done with what a method gives, <c>{0}</c>: read, compared, converted and computed with.</summary>
    private static readonly string[] UsesOfResult =
    [
        "SELECT {0} AS z FROM dbo.t AS t;", "SELECT DISTINCT {0} AS z FROM dbo.t AS t;", "SELECT 1 AS z FROM dbo.t AS t ORDER BY {0};", "SELECT ROW_NUMBER() OVER (ORDER BY {0}) AS z FROM dbo.t AS t;",
        "SELECT 1 AS z FROM dbo.t AS t GROUP BY {0};", "SELECT CAST({0} AS int) AS z FROM dbo.t AS t;", "SELECT CAST({0} AS date) AS z FROM dbo.t AS t;", "SELECT COALESCE({0}, 0x01) AS z FROM dbo.t AS t;",
        "SELECT 1 AS z FROM dbo.t AS t WHERE {0} = 1;", "SELECT t.i AS z, {0} AS y FROM dbo.t AS t GROUP BY t.i;", "SELECT t.i AS z FROM dbo.t AS t GROUP BY t.i ORDER BY {0};",
    ];

    private static string Of(string method, int arguments) => $"{method}({string.Join(", ", Enumerable.Repeat("NULL", arguments))})";

    /// <summary>Each method, property and call on a type, written on a column where it is on a value, with the type haruspex takes what it gives for.</summary>
    private static IEnumerable<(string Written, ScalarType? Gives)> Reads()
    {
        foreach (var type in ClrTypes)
        {
            var on = ScalarType.Of(BuiltInType.Named(type)!);
            foreach (var (_, method, arguments) in TypeMethods.Listed.Where(m => m.Type == type))
                yield return ($"t.{type}.{Of(method, arguments)}", TypeMethods.GivenBy(on, method, arguments));
            foreach (var property in OfProperties.Where(p => TypeMethods.GivenBy(on, p) is not null))
                yield return ($"(t.{type}).{property}", TypeMethods.GivenBy(on, property));
            foreach (var (method, arguments) in type == "hierarchyid" ? OnHierarchyId : OnSpatial)
                yield return ($"{type}::{Of(method, arguments)}", TypeMethods.IsStatic(on.Type, method, arguments) ? on : null);
            yield return ($"{type}::[Null]", on);
        }
    }

    [Fact]
    public async Task A_method_a_property_and_a_call_on_a_type_give_the_type_listed()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(Values, token);
        await using var session = await scratch.SessionAsync(token);
        var wrong = new List<string>();
        foreach (var (written, gives) in Reads())
        {
            await using var command = session.Command("SELECT system_type_name FROM sys.dm_exec_describe_first_result_set(@q, NULL, 0);");
            command.Parameters.AddWithValue("@q", $"SELECT {written} AS z FROM dbo.t AS t");
            var given = await command.ExecuteScalarAsync(token) as string;
            if (given != gives?.ToString())
                wrong.Add($"{written}: {given}, not {gives}");
        }

        Assert.Empty(wrong);
    }

    [Fact]
    public async Task What_a_method_gives_is_refused_as_a_value_of_its_type()
    {
        await server.RequireAsync();
        List<string> statements = [.. from use in UsesOfResult from read in Reads() select Filled(use, read.Written)];

        // A document of XML is refused for a spatial value, and beside any other for a name given twice.
        statements.AddRange(from read in Reads() from columns in (string[])["{0} AS g", "t.i, t.i, {0} AS g"] select $"SELECT (SELECT {Filled(columns, read.Written)} FROM dbo.t AS t FOR XML RAW) AS x;");

        // What sorts by a hierarchyid that is a constant is refused for that, which isn't said (408, 5309).
        foreach (var level in server.Levels(100, 160, 170))
            await RefusedModules.Compared(server, Values, statements, level, least: 300, "408", "5309");
    }

    /// <summary>What reads no column of the query is refused in a <c>GROUP BY</c> for that, whatever its type is, and a subquery before it; what reads one is of its type.</summary>
    [Fact]
    public async Task A_method_on_no_column_is_no_group_and_may_be_sorted_by()
    {
        await server.RequireAsync();
        string[] values =
        [
            "@g.STBuffer(1)", "@g.STAsText()", "@h.GetLevel()", "@h.GetAncestor(1)", "@g", "@g.Lat", "COALESCE(@g, 'x')", "geography::Point(1, 1, 4326).STBuffer(1)", "geography::Point(1, 1, 4326)", "hierarchyid::GetRoot()",
            "hierarchyid::GetRoot().GetLevel()", "CAST('/1/' AS hierarchyid).GetLevel()", "geography::[Null]", "(SELECT TOP (1) t2.geography FROM dbo.t AS t2).STBuffer(1)",
            "t.geography.STUnion(@g)", "geography.STUnion(@g)", "(t.geography).STAsText()", "geography::Point(t.i, 1, 4326)", "@g.STBuffer(t.i)", "@g.STBuffer(t.i).STAsText()", "t.hierarchyid.GetLevel()", "hierarchyid.GetAncestor(1)",
        ];
        string[] uses =
        [
            "SELECT 1 AS z FROM dbo.t AS t GROUP BY {0};", "SELECT 1 AS z FROM dbo.t AS t GROUP BY t.i, {0};", "SELECT 1 AS z FROM dbo.t AS t ORDER BY {0};", "SELECT ROW_NUMBER() OVER (ORDER BY {0}) AS z FROM dbo.t AS t;",
            "SELECT SUM(t.i) OVER (PARTITION BY {0}) AS z FROM dbo.t AS t;", "SELECT {0} AS z FROM dbo.t AS t GROUP BY t.i;", "SELECT {0} AS z, COUNT(*) AS y FROM dbo.t AS t;", "SELECT DISTINCT {0} AS z FROM dbo.t AS t;",
        ];
        List<string> statements = [.. from use in uses from value in values select "DECLARE @g geography, @h hierarchyid; " + Filled(use, value)];

        foreach (var level in server.Levels(100, 160, 170))
            await RefusedModules.Compared(server, Values, statements, level, least: 40, "408", "5309");
    }

    /// <summary>A method in each kind of statement, before one that is refused for a type (529): what the server refuses the first for comes before that.</summary>
    [Fact]
    public async Task A_method_in_any_statement_is_taken_or_refused_before_what_follows_it()
    {
        await server.RequireAsync();
        const string Schema = Values + "\nGO\nCREATE PROCEDURE dbo.taking @a nvarchar(max) AS SELECT @a AS a;";
        string[] first =
        [
            "PRINT @g.STAsText();", "PRINT 'a' + @g.STAsText();", "PRINT (@g).Lat;", "PRINT @h.GetLevel();", "SET @s = @g.STAsText();", "SET @g = @g.STBuffer(1);", "SELECT @s = @g.STAsText();", "DECLARE @o float = (@g).Lat;",
            "IF @g.STIsEmpty() = 1 RETURN;", "WHILE @h.GetLevel() = 1 BREAK;", "RETURN @h.GetLevel();", "SET @g.STSrid = 4326;", "INSERT dbo.t (i, geography) VALUES (1, @g.STBuffer(1));", "UPDATE dbo.t SET geography = geography.STBuffer(1);",
            "DELETE dbo.t WHERE geography.STIsEmpty() = 1;", "SELECT v.a FROM (VALUES (@g.STAsText())) AS v (a);", "SELECT TOP (@h.GetLevel()) t.i FROM dbo.t AS t;",
            "SELECT t.i FROM dbo.t AS t ORDER BY t.i OFFSET @h.GetLevel() ROWS;", "SELECT u.a FROM dbo.t AS t CROSS APPLY (SELECT t.geography.STAsText() AS a) AS u;", "RAISERROR('a', 16, 1); THROW 50000, 'a', 1;",
            "SELECT CASE WHEN t.geography.STIsEmpty() = 1 THEN t.geography.STAsText() ELSE t.geography.STArea() END AS z FROM dbo.t AS t;", "SELECT t.geography.STBuffer(1) + 1 AS z FROM dbo.t AS t;", "SELECT @g.STAsText() + 1 AS z;",
        ];
        const string Declared = "DECLARE @g geography, @h hierarchyid, @s nvarchar(max); ";
        List<string> statements = [Declared + "UPDATE dbo.t SET geography.STSrid = 4326;", .. first.Select(s => Declared + s), .. first.Select(s => $"{Declared}{s} SELECT CAST(t.i AS date) AS q FROM dbo.t AS t;")];

        foreach (var level in server.Levels(100, 160, 170))
            await RefusedModules.Compared(server, Schema, statements, level, least: 15);
    }

    /// <summary>In a table, a method on a column that a function of the same name may be called for instead is refused in its place in the text (327).</summary>
    [Fact]
    public async Task A_table_takes_a_method_in_a_computed_column_and_a_check()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        async Task<string?> Error(string columns)
        {
            var error = await RefusedModules.FirstError(session, $"CREATE TABLE dbo.site (node hierarchyid NULL, at geography NULL, {columns});", token);
            await scratch.ExecuteAsync("DROP TABLE IF EXISTS dbo.site;", token);
            return error;
        }

        Assert.Null(await Error("level AS node.GetLevel()"));
        Assert.Null(await Error("around AS at.STBuffer(1), CHECK (at.STSrid = 4326)"));
        Assert.Equal("529", await Error("level AS node.GetLevel(), day AS CAST(node AS date)"));
        await scratch.ExecuteAsync("CREATE SCHEMA node;", token);
        await scratch.ExecuteAsync("CREATE FUNCTION node.GetLevel() RETURNS int AS BEGIN RETURN 1; END;", token);
        Assert.Equal("327", await Error("level AS node.GetLevel(), day AS CAST(node AS date)"));
        Assert.Equal("529", await Error("day AS CAST(node AS date), level AS node.GetLevel()"));
    }

    // ---- FOR JSON ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What a <c>DISTINCT</c> is sorted by is refused where it isn't selected (145), is there twice (169) or can't be sorted (249, 305), before what the <c>DISTINCT</c> compares (421), under a <c>FOR</c> clause too.
    /// </summary>
    [Fact]
    public async Task What_a_distinct_is_sorted_by_is_refused_before_what_it_compares()
    {
        string[] lists = ["p.id + 1 AS a, p.at AS g", "p.id AS a, p.at AS g", "UPPER(p.label) AS a, p.at AS g", "'a' + p.label AS a, p.doc AS g", "CAST(p.id AS int) AS a, p.at AS g", "(SELECT p.id) AS a, p.at AS g", "p.at AS g, p.id AS a", "p.*", "p.id AS a, p.id AS b, p.at AS g", "ROW_NUMBER() OVER (ORDER BY p.id) AS a, p.at AS g", "p.id + 1 AS b, p.*"];
        string[] orders = ["p.id", "p.label", "a", "1", "2", "p.id + 1", "p.id+1", "p.id + 2", "UPPER(p.label)", "'A' + p.label", "'a' + p.label", "(SELECT p.id)", "a, p.id", "a, 1", "p.id, p.id DESC", "g", "a + 1", "b COLLATE Latin1_General_BIN", "dbo.place.id", "ROW_NUMBER() OVER (ORDER BY p.id)", "p.next, p.id + 1", "1, p.next", "p.next, p.id", "p.same, p.id"];
        string[] documents = ["", " FOR XML PATH", " FOR JSON PATH"];
        await Said([.. from list in lists from order in orders from document in documents select $"PROCEDURE dbo.p{{0}} AS SELECT DISTINCT {list} FROM dbo.place AS p ORDER BY {order}{document};"], 360, Alone);

        // Not sorted, and where a column is sorted by twice (169), sorted by once.
        string[] Alone(string module) =>
        [
            orders.Aggregate(module, (m, o) => m.Replace($" FROM dbo.place AS p ORDER BY {o};", " FROM dbo.place AS p;", StringComparison.Ordinal).Replace($" FROM dbo.place AS p ORDER BY {o} FOR ", " FROM dbo.place AS p FOR ", StringComparison.Ordinal)),
            module.Replace("p.id, p.id DESC", "p.id", StringComparison.Ordinal),
        ];
    }

    /// <summary>A name the server doesn't find (4104, 209) is refused before what a CLR value is refused for in the same statement or a later one.</summary>
    [Fact]
    public async Task A_name_that_is_not_there_is_refused_before_what_a_clr_value_is_refused_for()
    {
        string[] queries =
        [
            "SELECT DISTINCT p.at AS g{0} FROM {1}{2} FOR JSON PATH", "SELECT DISTINCT p.at AS g{0} FROM {1}{2} FOR XML PATH", "SELECT DISTINCT COALESCE(p.at, 'x') AS g{0} FROM {1}{2}",
            "SELECT p.at AS g{0} FROM {1}{2} ORDER BY 1 FOR JSON PATH", "SELECT (SELECT w.at FROM dbo.place AS w FOR JSON PATH) AS g{0} FROM {1}{2}",
        ];
        await Said([.. queries.SelectMany(q => Absent.SelectMany(n => Each(q, n))).Select(w => $"PROCEDURE dbo.p{{0}} AS {w};")], 40, Named);

        // Without the name, or with one that is there.
        static string[] Named(string module) =>
            [Absent.Aggregate(module, (m, n) => m.Replace($", {n} AS n", "", StringComparison.Ordinal).Replace($" WHERE {n} = 1", "", StringComparison.Ordinal).Replace($"SELECT {n} AS n", "SELECT p.id AS n", StringComparison.Ordinal))];

        static string[] Each(string query, string name) =>
            [In(query, $", {name} AS n", ""), In(query, "", $" WHERE {name} = 1"), $"SELECT {name} AS n FROM {Both}; {In(query, "", "")}", $"{In(query, "", "")}; SELECT {name} AS n FROM {Both}"];

        static string In(string query, string listed, string where) => string.Format(CultureInfo.InvariantCulture, query, listed, Both, where);
    }

    private static readonly string[] Absent = ["z.id", "id"];

    private const string Both = "dbo.place AS p JOIN dbo.place AS q ON q.id = p.id";

    /// <summary>
    /// A table type, a table variable and the table a function returns take no CLR value in an expression, nor a <c>DEFAULT</c> of a CLR column (2785). That isn't said, and comes before what stands after it: a computed
    /// column before every default and check, and those in the order they are written.
    /// </summary>
    [Fact]
    public async Task A_table_without_a_name_in_the_schema_takes_no_clr_value()
    {
        string[] clr = ["h hierarchyid DEFAULT hierarchyid::GetRoot()", "h hierarchyid DEFAULT NULL", "g geography DEFAULT 'POINT(1 2)'", "h hierarchyid CHECK (h IS NOT NULL)", "h hierarchyid, c AS h", "g geometry, c AS g.STArea()", "k int, c AS CAST(NULL AS hierarchyid)",
            "k int DEFAULT hierarchyid::GetRoot().GetLevel()", "h hierarchyid"];
        string[] others = ["n int DEFAULT ABS(GETDATE())", "n int CHECK (ABS(GETDATE()) = 1)", "n AS ABS(GETDATE())", "n date DEFAULT 1"];
        string[] tables = [.. from value in clr from other in others from columns in (string[])[$"{value}, {other}", $"{other}, {value}"] select columns];
        await Said(
        [
            .. tables.Select(t => $"TYPE dbo.p{{0}} AS TABLE ({t});"),
            .. tables.Select(t => $"PROCEDURE dbo.p{{0}} AS BEGIN DECLARE @t TABLE ({t}); END;"),
            .. tables.Select(t => $"FUNCTION dbo.p{{0}}() RETURNS @t TABLE ({t}) AS BEGIN RETURN; END;"),
            .. clr.Select(c => $"PROCEDURE dbo.p{{0}} AS BEGIN DECLARE @t TABLE ({c}); SELECT ABS(GETDATE()) AS a; END;"),
        ], 200, m => [m.Replace(clr.First(c => m.Contains(c, StringComparison.Ordinal)), "k int", StringComparison.Ordinal)]);
    }

    /// <summary>
    /// Asserts that each module haruspex warns of is refused, with the error it names, or with that one once the other of its two faults is taken out (<paramref name="alone"/>). At least <paramref name="least"/> of them are warned of.
    /// </summary>
    private async Task Said(string[] modules, int least, Func<string, string[]>? alone = null)
    {
        var token = TestContext.Current.CancellationToken;
        const string Schema = "CREATE TABLE dbo.place (id int NOT NULL PRIMARY KEY, label nvarchar(20) NULL, at geography NULL, doc xml NULL, next AS id + 1, same AS id);";
        string[] definitions = [.. modules.Select((m, i) => "CREATE " + string.Format(CultureInfo.InvariantCulture, m, i))];
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(Schema, token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var level in new[] { 100, 160 })
        {
            await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
            var said = RefusedModules.Warned(Schema, definitions, level);
            var wrong = await RefusedModules.Untrue(session, definitions.Select((d, i) => (d, said.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}")), (IReadOnlyList<string>)(alone?.Invoke(d) ?? []))), token);
            Assert.True(wrong.Count == 0, string.Create(CultureInfo.InvariantCulture, $"{wrong.Count} of {said.Count} at {level}:\n") + string.Join("\n", wrong.Take(20)));
            Assert.True(said.Count >= least, string.Create(CultureInfo.InvariantCulture, $"Only {said.Count} are warned of."));
        }
    }

    /// <summary>The columns of a document, a spatial one among what else it may be refused for.</summary>
    private static readonly string[] Documents =
    [
        "t.geography AS g", "t.geometry AS g", "t.geography.STBuffer(1) AS g", "COALESCE(t.geography, 'x') AS g", "geography::Point(1, 1, 4326) AS g", "*", "t.i AS a, t.geography AS g",
        "t.hierarchyid AS h", "t.geography.STAsText() AS g", "(t.geography).Lat AS g", "CAST(t.geography AS nvarchar(max)) AS g", "t.hierarchyid.GetAncestor(1) AS h",

        // Beside a column with no name (13605), in the order of the columns, and before a name that can't be a key (13601, 13603).
        "t.geography AS g, t.i + 1", "t.i + 1, t.geography AS g", "t.geography.STBuffer(1)", "t.geography AS g, t.i AS a, t.i AS a", "t.i AS a, t.i AS a, t.geography AS g", "t.i AS [a..b], t.geography AS g",
        "t.geography AS [a..b]", "t.geography AS g, t.i AS g",

        // After what the query holds.
        "t.geography AS g, CAST(t.i AS xml) AS x", "t.i + t.geography AS b, t.geography AS g", "DISTINCT t.geography AS g",
    ];

    /// <summary>Where a document stands, <c>{0}</c> its query: where the server checks it as it creates the module, and as a procedure's own, which waits.</summary>
    private static readonly string[] OfDocuments =
    [
        "SELECT ({0}) AS j;", "DECLARE @j nvarchar(max) = ({0}); SELECT @j AS j;", "DECLARE @j nvarchar(max); SET @j = ({0}); SELECT @j AS j;", "SELECT d.j FROM ({0}) AS d (j);", "WITH d (j) AS ({0}) SELECT d.j FROM d;",
        "IF EXISTS (SELECT 1 FROM dbo.t AS u WHERE ({0}) IS NULL) SELECT 1 AS z;", "SELECT u.i AS a, ({0}) AS b FROM dbo.t AS u FOR JSON PATH;", "SELECT ({0}) AS j; SELECT u.i + u.geography AS z FROM dbo.t AS u;",
        "SELECT u.i + u.geography AS z FROM dbo.t AS u; SELECT ({0}) AS j;", "INSERT dbo.k (j) SELECT ({0});", "INSERT dbo.k SELECT ({0}), 1;", "INSERT dbo.k (j) VALUES (({0}));", "UPDATE dbo.k SET j = ({0});",
        "{0};",
    ];

    [Fact]
    public async Task A_document_with_a_spatial_column_is_refused_in_its_place()
    {
        await server.RequireAsync();
        const string Schema = Values + "\nGO\nCREATE TABLE dbo.k (j nvarchar(max) NULL, n int NULL);";
        string[] clauses = ["SELECT {0} FROM dbo.t AS t FOR JSON PATH", "SELECT {0} FROM dbo.t AS t FOR JSON AUTO"];
        List<string> statements = [.. from place in OfDocuments from clause in clauses from columns in Documents select Filled(place, Filled(clause, columns))];
        statements.AddRange(
        [
            "SELECT (SELECT geography::Point(1, 1, 4326) AS g FOR JSON AUTO) AS j;", "SELECT (SELECT geography::Point(1, 1, 4326) AS g FOR JSON PATH) AS j;",
            "SELECT (SELECT t.geography AS g FROM dbo.t AS t ORDER BY t.geometry FOR JSON PATH) AS j;", "SELECT (SELECT t.geography AS g FROM dbo.t AS t FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS j;",
            "DECLARE @r TABLE (g geography); SELECT (SELECT r.g FROM @r AS r FOR JSON PATH) AS j;", "SELECT (SELECT d.g FROM (SELECT t.geography.STBuffer(1) AS g FROM dbo.t AS t) AS d FOR JSON PATH) AS j;",

            // What a DISTINCT compares and is sorted by comes before the names.
            "SELECT (SELECT DISTINCT t.geography AS a, t.i AS a FROM dbo.t AS t FOR JSON PATH) AS j;", "SELECT (SELECT DISTINCT t.i AS a, t.i AS a FROM dbo.t AS t ORDER BY t.i + 1 FOR JSON PATH) AS j;",
            "SELECT (SELECT DISTINCT t.geography AS a, t.i AS a FROM dbo.t AS t FOR XML PATH) AS j;", "SELECT DISTINCT t.geography AS g FROM dbo.t AS t FOR XML RAW;",

            // These wait until they run, over what may not be there.
            "CREATE TABLE #t (g geography); SELECT (SELECT t.g FROM #t AS t FOR JSON PATH) AS j;", "SELECT (SELECT t.geography AS g FROM dbo.t AS t CROSS JOIN dbo.missing AS m FOR JSON PATH) AS j;",
        ]);

        foreach (var level in server.Levels(100, 160, 170))
            await RefusedModules.Compared(server, Schema, statements, level, least: 100);
    }

    /// <summary>Where an <c>INSERT</c> lists its columns, how many values it is given comes first (120, 121), which isn't said, and neither is the document then.</summary>
    [Fact]
    public async Task A_document_in_an_insert_of_another_number_of_values_is_refused_for_that()
    {
        await server.RequireAsync();
        const string Schema = Values + "\nGO\nCREATE TABLE dbo.k (j nvarchar(max) NULL, n int NULL);";
        const string Document = "(SELECT t.geography AS g FROM dbo.t AS t FOR JSON PATH)";
        string[] statements = [$"INSERT dbo.k (j, n) SELECT {Document};", $"INSERT dbo.k (j) SELECT {Document}, 1;", $"INSERT dbo.k (j, n) SELECT {Document}, 1;"];

        Assert.Equal(["120", "121", "13604"], await RefusedModules.Compared(server, Schema, statements, await server.TopLevelAsync(), 0, "120", "121"));
    }

    private static string Filled(string form, params string[] values) => string.Format(CultureInfo.InvariantCulture, form, [.. values]);
}
