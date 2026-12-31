using System.Globalization;
using Haruspex.DifferentialTests.Server;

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
            await RefusedModules.Compared(server, schema, statements, level, least: 140);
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

    private static string Filled(string form, params string[] values) => string.Format(CultureInfo.InvariantCulture, form, [.. values]);
}
