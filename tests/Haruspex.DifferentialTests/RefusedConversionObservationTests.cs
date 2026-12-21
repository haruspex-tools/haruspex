using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Inference;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Where a module has SQL Server convert a value to a type it doesn't convert to unasked (257), or at all (206), the server refuses to create it, and
/// haruspex warns of it with the server's first error: in each position that takes a value, beside other refusals, and over every
/// pair of types (docs/decisions/0234).
/// </summary>
public partial class RefusedConversionObservationTests(SqlServerFixture server)
{
    /// <summary>The types haruspex gives no expression, so that it says nothing of them.</summary>
    private static readonly string[] Clr = ["geography", "geometry", "hierarchyid"];

    private static readonly string[] Types =
    [
        "bit", "tinyint", "smallint", "int", "bigint", "decimal(9,2)", "numeric(9,2)", "money", "smallmoney", "float", "real", "char(5)", "varchar(20)", "varchar(max)", "nchar(5)", "nvarchar(20)", "nvarchar(max)",
        "binary(8)", "varbinary(8)", "varbinary(max)", "date", "time(3)", "datetime", "smalldatetime", "datetime2(3)", "datetimeoffset(3)", "uniqueidentifier", "text", "ntext", "image", "xml", "json",
        "sql_variant", "timestamp", "vector(3)", .. Clr,
    ];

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

        var warned = Warned(Schema, modules, level);
        var differences = new List<string>();
        foreach (var (name, definition) in modules)
        {
            var error = await Created(session, definition, token);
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

        Assert.Equal(expected, await Created(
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
        var table = $"CREATE TABLE dbo.g ({string.Join(", ", Types.Select((t, i) => $"c{i} {t}{(t == "timestamp" ? "" : " NULL")}"))});";
        var pairs = Types.SelectMany((_, a) => Types.Select((_, b) => (To: a, From: b))).ToList();
        var statements = pairs.Select(p => string.Format(CultureInfo.InvariantCulture, form, $"c{p.To}", $"c{p.From}").TrimEnd(';')).ToList();
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await scratch.ExecuteAsync(table, token);
        await using var session = await scratch.SessionAsync(token);
        var errors = await RefusedStatements.OfAsync(session, statements);
        var warned = Warned(table, [.. statements.Select((s, i) => ($"dbo.p{i}", $"CREATE PROCEDURE dbo.p{i} AS {s};"))], level);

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

    /// <summary>Whether haruspex doesn't know one of the types, or what a date and time added to bytes gives.</summary>
    private static bool Unknown(string to, string from, string form) =>
        Clr.Contains(to) || Clr.Contains(from) || (!form.Contains("{0} =", StringComparison.Ordinal) && form.Contains("= {1}", StringComparison.Ordinal) && to.Contains("binary", StringComparison.Ordinal) && from is "datetime" or "smalldatetime");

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

    private static async Task<string?> Created(DatabaseSession session, string definition, CancellationToken token)
    {
        await using var command = session.Command(definition);
        try
        {
            await command.ExecuteNonQueryAsync(token);
            return null;
        }
        catch (SqlException e)
        {
            return e.Errors[0].Number.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>The error haruspex warns that each module is refused with, by its name.</summary>
    private static Dictionary<string, string> Warned(string schema, List<(string Name, string Definition)> modules, int level)
    {
        var dir = Directory.CreateTempSubdirectory("haruspex-conversions-");
        try
        {
            File.WriteAllText(Path.Join(dir.FullName, "schema.sql"), schema);
            File.WriteAllText(Path.Join(dir.FullName, "modules.sql"), string.Join("\nGO\n", modules.Select(m => m.Definition)));
            File.WriteAllText(Path.Join(dir.FullName, "one.sql"), "CREATE PROCEDURE dbo.one AS SELECT 1 AS one;");
            var project = SqlProject.Load(dir.FullName, "Latin1_General_100_CI_AS", compatibilityLevel: level);
            var outcome = project.Infer(project.Select([ObjectPattern.Parse("dbo.one")]).Procedures);
            return outcome.Diagnostics.Where(d => d.Code == InferenceCodes.RefusedObject).Select(d => Warning().Match(d.Message)).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [GeneratedRegex(@"^GO\r?$", RegexOptions.Multiline)]
    private static partial Regex Batches();

    [GeneratedRegex(@"^(dbo\.\w+): .*\(error ([^)]*)\), so ")]
    private static partial Regex Warning();
}
