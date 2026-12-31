using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Where a module has SQL Server convert a value to a type it doesn't convert to unasked (257), or at all (206), the server refuses to create it, and
/// haruspex warns of it with the server's first error: in each position that takes a value, beside other refusals, and over every
/// pair of types (docs/decisions/0234).
/// </summary>
public partial class RefusedConversionObservationTests(SqlServerFixture server)
{
    /// <summary>The types of the CLR that come with the server.</summary>
    private static readonly string[] Clr = ["geography", "geometry", "hierarchyid"];

    private static readonly string[] AllTypes =
    [
        "bit", "tinyint", "smallint", "int", "bigint", "decimal(9,2)", "numeric(9,2)", "money", "smallmoney", "float", "real", "char(5)", "varchar(20)", "varchar(max)", "nchar(5)", "nvarchar(20)", "nvarchar(max)",
        "binary(8)", "varbinary(8)", "varbinary(max)", "date", "time(3)", "datetime", "smalldatetime", "datetime2(3)", "datetimeoffset(3)", "uniqueidentifier", "text", "ntext", "image", "xml", "json",
        "sql_variant", "timestamp", "vector(3)", .. Clr,
    ];

    /// <summary>Those of the types above that the server has.</summary>
    private string[] Types => [.. AllTypes.Where(server.HasAllIn)];

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_module_with_a_refused_conversion_is_warned_of_with_the_server_s_first_error(int level)
    {
        var token = TestContext.Current.CancellationToken;
        var modules = Modules();
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in Batches().Split(Schema).Where(b => !string.IsNullOrWhiteSpace(b)))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        var warned = RefusedModules.Warned(Schema, modules.Select(m => m.Definition), level);
        var differences = new List<string>();
        foreach (var (name, definition) in modules)
        {
            var error = await RefusedModules.FirstError(session, definition, token);
            var said = warned.GetValueOrDefault(name);
            if (Unsaid.Any(u => definition.EndsWith(u.Replace("{0}", name, StringComparison.Ordinal), StringComparison.Ordinal)))
            {
                if (said is not null || error is null)
                    differences.Add($"{definition}: listed as unsaid, haruspex {said ?? "says nothing"}, SQL Server {error ?? "creates it"}");
            }
            else if (said != error && !(said == "257 or 260" && error == "257"))
            {
                differences.Add($"{definition.Replace(Declared, "", StringComparison.Ordinal)}: haruspex {said ?? "says nothing"}, SQL Server {error ?? "creates it"}");
            }
        }

        Assert.True(differences.Count == 0, $"{differences.Count} of {modules.Count} differ:\n" + string.Join("\n", differences));
    }

    [Theory]
    // No order found explains which of a MERGE's values the server names first: here one column's whichever is written first, and there it
    // changes with a variable's name alone.
    // haruspex names the first in the text in each (docs/decisions/0234, "Left out").
    [InlineData("a = s.g, c = s.f", "206")]
    [InlineData("c = s.f, a = s.g", "206")]
    [InlineData("a = GETDATE(), c = 1.5e0", "206")]
    [InlineData("c = 1.5e0, a = GETDATE()", "206")]
    [InlineData("@n = s.g, @x = s.f", "257")]
    [InlineData("@x = s.f, @n = s.g", "257")]
    [InlineData("@n = s.g, @y = s.f", "206")]
    [InlineData("@y = s.f, @n = s.g", "257")]
    public async Task Which_of_two_values_a_merge_can_t_store_comes_first_follows_no_order_found(string set, string expected)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);

        Assert.Equal(expected, await RefusedModules.FirstError(
            session,
            "CREATE PROCEDURE dbo.p AS DECLARE @t TABLE (k int, a int, b date, c xml, e bit); DECLARE @n int, @x xml, @y xml; "
                + $"MERGE @t AS t USING (SELECT 1 AS k, GETDATE() AS g, CAST(1 AS float) AS f) AS s ON t.k = s.k WHEN MATCHED THEN UPDATE SET {set};",
            token));
    }

    [Theory]
    [InlineData("SELECT ISNULL(a.{0}, b.{1}) AS z FROM dbo.g AS a CROSS JOIN dbo.g AS b", 100)]
    [InlineData("SELECT ISNULL(a.{0}, b.{1}) AS z FROM dbo.g AS a CROSS JOIN dbo.g AS b", 170)]
    [InlineData("SELECT {0} AS z FROM dbo.g UNION ALL SELECT {1} FROM dbo.g", 100)]
    [InlineData("SELECT {0} AS z FROM dbo.g UNION ALL SELECT {1} FROM dbo.g", 170)]
    [InlineData("SELECT CASE WHEN 1 = 1 THEN {0} ELSE {1} END AS z FROM dbo.g", 170)]
    [InlineData("SELECT COALESCE({0}, {1}) AS z FROM dbo.g", 170)]
    [InlineData("SELECT IIF(1 = 1, {0}, {1}) AS z FROM dbo.g", 170)]
    [InlineData("SELECT 5 AS z FROM dbo.g CROSS APPLY (VALUES ({0}), ({1})) AS v (z)", 170)]
    [InlineData("INSERT INTO dbo.g ({0}) SELECT {1} FROM dbo.g", 100)]
    [InlineData("INSERT INTO dbo.g ({0}) SELECT {1} FROM dbo.g", 170)]
    [InlineData("INSERT INTO dbo.g ({0}) SELECT NULL UNION ALL SELECT {1} FROM dbo.g", 170)]
    [InlineData("UPDATE dbo.g SET {0} = {1}", 100)]
    [InlineData("UPDATE dbo.g SET {0} = {1}", 170)]
    [InlineData("MERGE dbo.g AS t USING dbo.g AS s ON 1 = 1 WHEN MATCHED THEN UPDATE SET {0} = s.{1};", 170)]
    [InlineData("UPDATE dbo.g SET {0} += {1}", 170)]
    [InlineData("UPDATE dbo.g SET {0} -= {1}", 170)]
    public async Task Each_pair_of_types_is_converted_or_refused_as_haruspex_says(string form, int level)
    {
        ArgumentNullException.ThrowIfNull(form);
        var token = TestContext.Current.CancellationToken;
        level = Math.Min(level, await server.TopLevelAsync());
        var table = $"CREATE TABLE dbo.g ({string.Join(", ", Types.Select((t, i) => $"c{i} {t}{(t == "timestamp" ? "" : " NULL")}"))});";
        var pairs = Types.SelectMany((_, a) => Types.Select((_, b) => (To: a, From: b))).ToList();
        var statements = pairs.Select(p => string.Format(CultureInfo.InvariantCulture, form, $"c{p.To}", $"c{p.From}").TrimEnd(';')).ToList();
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await scratch.ExecuteAsync(table, token);
        await using var session = await scratch.SessionAsync(token);
        var errors = await RefusedStatements.OfAsync(session, statements);
        var warned = RefusedModules.Warned(table, statements.Select((s, i) => $"CREATE PROCEDURE dbo.p{i} AS {s};"), level);

        var differences = new List<string>();
        for (var i = 0; i < pairs.Count; i++)
        {
            var error = errors[i]?.ToString(CultureInfo.InvariantCulture);
            var said = warned.GetValueOrDefault($"dbo.p{i}");

            // The operator's own refusal of columns is 260 where that of variables is 257 (decision 0233), and a rowversion is never written (272, 273).
            var same = said == error || (said == "257 or 260" && error == "260") || (said is null && error is "272" or "273");
            if (!same && !(said is null && Unknown(Types[pairs[i].To], Types[pairs[i].From], form)))
            {
                differences.Add($"{Types[pairs[i].To]}, {Types[pairs[i].From]}: haruspex {said ?? "says nothing"}, SQL Server {error ?? "takes it"}");
            }
        }

        Assert.True(differences.Count == 0, $"{differences.Count} of {pairs.Count} differ at {level}:\n" + string.Join("\n", differences));
        Assert.Contains(errors, e => e is 257 or 206);
        Assert.Contains(errors, e => e is null);
    }

    /// <summary>
    /// What takes two values together stores one type, and that is what is converted to the column's: of every ordered pair of types by a set operation and
    /// <c>VALUES</c>, and of a type of no published rank beside any other by the rest.
    /// </summary>
    [Fact]
    public async Task What_two_values_become_together_is_refused_a_column_only_where_the_server_refuses_it()
    {
        await server.RequireAsync();
        string[] every =
        [
            "INSERT INTO dbo.k (i) SELECT {0} FROM dbo.g UNION ALL SELECT {1} FROM dbo.g", "INSERT INTO dbo.k (i) SELECT {0} FROM dbo.g UNION SELECT {1} FROM dbo.g",
            "INSERT INTO dbo.k (d) SELECT {0} FROM dbo.g UNION ALL SELECT {1} FROM dbo.g",
        ];
        string[] unranked =
        [
            "INSERT INTO dbo.k (i) SELECT {0} FROM dbo.g EXCEPT SELECT {1} FROM dbo.g", "INSERT INTO dbo.k (i) SELECT {0} FROM dbo.g INTERSECT SELECT {1} FROM dbo.g",
            "INSERT INTO dbo.k (i) VALUES ((SELECT TOP (1) {0} FROM dbo.g)), ((SELECT TOP (1) {1} FROM dbo.g))",
            "INSERT INTO dbo.k (i) SELECT v.z FROM dbo.g CROSS APPLY (VALUES ({0}), ({1})) AS v (z)", "INSERT INTO dbo.k (i) SELECT CASE WHEN 1 = 1 THEN {0} ELSE {1} END FROM dbo.g",
            "INSERT INTO dbo.k (i) SELECT COALESCE({0}, {1}) FROM dbo.g", "INSERT INTO dbo.k (i) SELECT IIF(1 = 1, {0}, {1}) FROM dbo.g", "INSERT INTO dbo.k (i) SELECT CHOOSE(1, {0}, {1}) FROM dbo.g",
            "INSERT INTO dbo.k (i) SELECT ISNULL({0}, {1}) FROM dbo.g",
        ];
        string[] chains =
        [
            "SELECT {0} AS z FROM dbo.g UNION SELECT {1} FROM dbo.g UNION ALL SELECT {2} FROM dbo.g", "SELECT {0} AS z FROM dbo.g UNION ALL (SELECT {1} FROM dbo.g UNION SELECT {2} FROM dbo.g)",
            "INSERT INTO dbo.k (d) SELECT {0} FROM dbo.g UNION ALL SELECT {1} FROM dbo.g UNION ALL SELECT {2} FROM dbo.g", "SELECT COALESCE({0}, {1}, {2}) AS z FROM dbo.g",
        ];
        var around = server.Those("vector(3)", "varchar(20)", "nvarchar(max)", "json", "int", "ntext", "varbinary(8)");
        var columns = Types.Select((_, i) => $"c{i}").ToList();
        var few = around.Select(t => columns[Array.IndexOf(Types, t)]).ToList();
        var ranked = Types.Select((t, i) => (Name: columns[i], Unranked: t is "json" or "vector(3)" || Clr.Contains(t))).ToList();
        List<string> statements =
        [
            .. from form in every from a in columns from b in columns select string.Format(CultureInfo.InvariantCulture, form, a, b),
            .. from form in unranked from a in ranked from b in ranked where a.Unranked || b.Unranked select string.Format(CultureInfo.InvariantCulture, form, a.Name, b.Name),
            .. from form in chains from a in few from b in few from c in few select string.Format(CultureInfo.InvariantCulture, form, a, b, c),
        ];
        var token = TestContext.Current.CancellationToken;
        var table = $"CREATE TABLE dbo.g ({string.Join(", ", Types.Select((t, i) => $"c{i} {t}{(t == "timestamp" ? "" : " NULL")}"))});";
        const string Stored = "CREATE TABLE dbo.k (i int NULL, d datetime NULL);";
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(table, token);
        await scratch.ExecuteAsync(Stored, token);
        await using var session = await scratch.SessionAsync(token);
        var errors = await RefusedStatements.OfAsync(session, statements);
        var warned = RefusedModules.Warned($"{table}\nGO\n{Stored}", statements.Select((s, i) => $"CREATE PROCEDURE dbo.p{i} AS {s};"), 170);

        var created = Enumerable.Range(0, statements.Count).Where(i => errors[i] is null && warned.ContainsKey($"dbo.p{i}")).Select(i => $"{statements[i]}: haruspex {warned[$"dbo.p{i}"]}").ToList();
        Assert.True(created.Count == 0, $"{created.Count} of {statements.Count} are warned of and created:\n" + string.Join("\n", created.Take(60)));
        Assert.InRange(warned.Count, statements.Count / 4, statements.Count - 1);
    }

    [Theory]
    [InlineData("SELECT {0} AS z FROM dbo.v UNION SELECT {1} FROM dbo.v")]
    [InlineData("SELECT {0} AS z FROM dbo.v UNION ALL SELECT {1} FROM dbo.v")]
    [InlineData("SELECT {0} AS z FROM dbo.v EXCEPT SELECT {1} FROM dbo.v")]
    [InlineData("SELECT {0} AS z FROM dbo.v INTERSECT SELECT {1} FROM dbo.v")]
    [InlineData("SELECT q.z FROM dbo.v CROSS APPLY (VALUES ({0}), ({1})) AS q (z)")]
    [InlineData("SELECT CASE WHEN id = 1 THEN {0} ELSE {1} END AS z FROM dbo.v")]
    [InlineData("SELECT COALESCE({0}, {1}) AS z FROM dbo.v")]
    [InlineData("SELECT IIF(id = 1, {0}, {1}) AS z FROM dbo.v")]
    [InlineData("SELECT CHOOSE(id, {0}, {1}) AS z FROM dbo.v")]
    [InlineData("SELECT ISNULL({0}, {1}) AS z FROM dbo.v")]
    public async Task A_vector_beside_a_string_becomes_the_string_and_beside_json_json_but_isnull_keeps_the_first(string form)
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        ArgumentNullException.ThrowIfNull(form);
        var isNull = form.Contains("ISNULL", StringComparison.Ordinal);

        // A set operation but UNION ALL compares its values, which json and a vector can't be.
        var compares = SetOperation().IsMatch(form);
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync("CREATE TABLE dbo.v (id int NULL, e vector(3) NULL, c char(5) NULL, vc varchar(20) NULL, vm varchar(max) NULL, nc nchar(5) NULL, nv nvarchar(20) NULL, nm nvarchar(max) NULL, j json NULL);", token);
        await using var session = await scratch.SessionAsync(token);

        var differences = new List<string>();
        foreach (var (other, own, together) in new[]
        {
            ("c", "char", "varchar"), ("vc", "varchar", "varchar"), ("vm", "varchar", "varchar"), ("nc", "nchar", "nvarchar"), ("nv", "nvarchar", "nvarchar"), ("nm", "nvarchar", "nvarchar"),
            ("'[1,2,3]'", "varchar", "varchar"), ("N'[1,2,3]'", "nvarchar", "nvarchar"), ("j", "json", "json"), ("NULL", "vector", "vector"),
        }.Where(o => !compares || o.Item3 is "varchar" or "nvarchar"))
        {
            foreach (var (first, second, expected) in new[] { ("e", other, isNull ? "vector" : together), (other, "e", isNull ? own : together) })
            {
                await using var command = session.Command(
                    $"DROP TABLE IF EXISTS #o; SELECT * INTO #o FROM ({string.Format(CultureInfo.InvariantCulture, form, first, second)}) AS d; "
                    + "SELECT TYPE_NAME(user_type_id) FROM tempdb.sys.columns WHERE object_id = OBJECT_ID('tempdb..#o');");
                var stored = (string?)await command.ExecuteScalarAsync(token);
                if (stored != expected)
                    differences.Add($"{first}, {second}: {stored}, not {expected}");
            }
        }

        Assert.Empty(differences);
    }

    /// <summary>Whether haruspex doesn't know what a date and time added to bytes gives.</summary>
    private static bool Unknown(string to, string from, string form) =>
        !form.Contains("{0} =", StringComparison.Ordinal) && form.Contains("= {1}", StringComparison.Ordinal) && to.Contains("binary", StringComparison.Ordinal) && from is "datetime" or "smalldatetime";

    private static List<(string Name, string Definition)> Modules()
    {
        var modules = new List<(string, string)>();
        foreach (var statement in Statements.Concat(Unsaid.Where(u => !u.StartsWith("CREATE ", StringComparison.Ordinal))))
        {
            modules.Add(($"dbo.p{modules.Count}", $"CREATE PROCEDURE dbo.p{modules.Count} AS {Declared}{statement}"));

            // A trigger's RETURN takes no value (178).
            if (!statement.Contains("RETURN ", StringComparison.Ordinal))
                modules.Add(($"dbo.p{modules.Count}", $"CREATE TRIGGER dbo.p{modules.Count} ON dbo.audit AFTER INSERT AS {Declared}{statement}"));
        }

        foreach (var definition in Definitions.Concat(Unsaid.Where(u => u.StartsWith("CREATE ", StringComparison.Ordinal))))
            modules.Add(($"dbo.p{modules.Count}", definition.Replace("{0}", $"dbo.p{modules.Count}", StringComparison.Ordinal)));
        return modules;
    }

    [GeneratedRegex("UNION SELECT|EXCEPT|INTERSECT")]
    private static partial Regex SetOperation();

    [GeneratedRegex(@"^GO\r?$", RegexOptions.Multiline)]
    private static partial Regex Batches();
}
