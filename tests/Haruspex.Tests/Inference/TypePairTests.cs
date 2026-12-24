using System.Globalization;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.Tests.Inference;

/// <summary>
/// Every ordered pair of the types the catalogue knows, meeting in each construct that gives its values one type, on its own and
/// nested in another. Five of them have no place in the order of precedence, and a pair the server refuses is still written in SQL that
/// haruspex must read, so what is held of every pair is that inference ends.
/// </summary>
public class TypePairTests
{
    /// <summary>A type as a column is declared of it.</summary>
    private static string Declared(BuiltInType type) => type.Arguments switch
    {
        TypeArgumentKind.Length => $"{type.Name}(8)",
        TypeArgumentKind.Dimensions => $"{type.Name}(3)",
        _ => type.Name,
    };

    /// <summary>A column of each type that is never null, <c>c0</c> and on, and one that may be, <c>n0</c> and on; a table holds one <c>timestamp</c>.</summary>
    private static readonly string Table = "CREATE TABLE dbo.g (id int NOT NULL, d date NULL"
        + string.Concat(BuiltInType.All.Select((t, i) => $", c{Number(i)} {Declared(t)} NOT NULL" + (t == BuiltInType.Timestamp ? "" : $", n{Number(i)} {Declared(t)} NULL"))) + ");";

    /// <summary>What two values meet in, <c>{0}</c> and <c>{1}</c>.</summary>
    private static readonly string[] Expressions =
    [
        "COALESCE({0}, {1})",
        "COALESCE(CASE WHEN d IS NULL THEN {0} END, {1})",
        "COALESCE({0}, CASE WHEN d IS NULL THEN {1} END)",
        "COALESCE(NULL, {0}, {1})",
        "CASE WHEN id = 1 THEN {0} ELSE {1} END",
        "CASE id WHEN 1 THEN {0} WHEN 2 THEN {1} END",
        "CASE WHEN id = 1 THEN COALESCE({0}, {1}) ELSE {0} END",
        "IIF(id = 1, {0}, {1})",
        "IIF(id = 1, IIF(id = 2, {0}, NULL), {1})",
        "CHOOSE(id, {0}, {1})",
        "CHOOSE(id, CASE WHEN d IS NULL THEN {0} END, {1})",
        "NULLIF({0}, {1})",
        "NULLIF(CASE WHEN d IS NULL THEN {0} END, {1})",
        "ISNULL({0}, {1})",
        "ISNULL(CASE WHEN d IS NULL THEN {0} END, {1})",
        "GREATEST({0}, {1})",
        "CASE WHEN COALESCE({0}, {1}) = {0} THEN 1 END",
        "COALESCE({0}, {1}) + {1}",
        "(SELECT COALESCE(v.e, {1}) FROM (VALUES ({0}), ({1})) AS v (e))",
        "(SELECT COALESCE(u.e, {1}) FROM (SELECT {0} AS e UNION ALL SELECT {1}) AS u)",
    ];

    /// <summary>
    /// What two values meet in as whole statements. Each is read as it stands and as a derived table whose other column an operator
    /// takes: haruspex works out the types of a derived table's columns, all of them, only where one is an operand.
    /// </summary>
    private static readonly string[] Bodies =
    [
        "SELECT {0} AS e FROM dbo.g UNION ALL SELECT {1} FROM dbo.g",
        "SELECT CASE WHEN d IS NULL THEN {0} END AS e FROM dbo.g UNION ALL SELECT {1} FROM dbo.g",
        "SELECT v.e FROM dbo.g CROSS APPLY (VALUES ({0}), ({1})) AS v (e)",
        "SELECT v.e FROM dbo.g CROSS APPLY (VALUES (CASE WHEN d IS NULL THEN {0} END), ({1})) AS v (e)",
        "SELECT CASE WHEN d IS NULL THEN {0} END AS e FROM dbo.g EXCEPT SELECT {1} FROM dbo.g",
    ];

    public static TheoryData<string> Places { get; } = [.. Expressions, .. Bodies];

    [Theory]
    [MemberData(nameof(Places))]
    public void Inference_ends_for_every_type_beside_every_other(string place)
    {
        var whole = Bodies.Contains(place);
        var bodies = new List<string>();
        for (var i = 0; i < BuiltInType.All.Count; i++)
        {
            // The type beside itself is read of one column twice, and of one that is never null beside one that may be.
            List<string> seconds = [.. BuiltInType.All.Select((_, k) => $"c{Number(k)}"), .. BuiltInType.All[i] == BuiltInType.Timestamp ? Array.Empty<string>() : [$"n{Number(i)}"]];
            var met = seconds.Select(second => string.Format(CultureInfo.InvariantCulture, place, $"c{Number(i)}", second));
            bodies.AddRange(whole ? met : [$"SELECT {string.Join(", ", met.Select((m, k) => $"{m} AS e{Number(k)}"))} FROM dbo.g"]);
        }

        bodies.AddRange([.. bodies.Select(b => $"SELECT o.id FROM dbo.g AS o CROSS JOIN ({b}) AS q CROSS JOIN (SELECT 1 AS k) AS r WHERE q.{(whole ? "e" : "e0")} = o.id OR r.k + 1 > o.id")]);
        var procedures = bodies.Select((b, i) => $"CREATE PROCEDURE dbo.p{Number(i)} AS SET NOCOUNT ON; {b};");
        var document = InferProcedure.Inferred("dbo.*", ("g.sql", Table), ("p.sql", string.Join("\nGO\n", procedures))).Expected();
        Assert.Equal(bodies.Count, document.Objects.Count);
    }

    [Theory]
    [InlineData("1 = 1", "d.b > d.b", "json")]
    [InlineData("s.g2 IS NULL", "d.b > @d", "json")]
    [InlineData("s.g2 IS NULL", "d.b > @d", "vector(3)")]
    public void A_coalesce_of_a_case_and_its_own_column_ends_no_run_in_a_derived_table_whose_other_column_is_compared(string when, string where, string type)
    {
        // Only the comparison outside makes haruspex work out the derived table's types: the COALESCE alone never ended a run.
        var document = InferProcedure.Infer("dbo.*", ("g.sql", $"CREATE TABLE dbo.g (g1 {type} NOT NULL, g2 date NULL);"), ("p.sql", $"""
            CREATE PROCEDURE dbo.p @d date AS SET NOCOUNT ON;
            SELECT 0 AS c1 FROM (SELECT COALESCE(CASE WHEN {when} THEN s.g1 END, s.g1) AS a, s.g2 AS b FROM dbo.g AS s) AS d WHERE {where};
            """));
        Assert.Empty(document.Unknowns);
        Assert.IsType<IrScalar>(IrNavigation.Field(document, "c1").Type);
    }

    /// <summary>
    /// Every type that ranks nowhere beside one SQL Server combines it with, and what may then be asked of the two outside their derived
    /// table. Each is created at 170 (observed: <c>BuiltInTypeObservationTests.A_type_of_no_precedence_beside_one_it_converts_to_is_accepted</c>).
    /// Which of the two types the value has isn't known here, so no operator over it can be said to be refused.
    /// </summary>
    [Theory]
    [InlineData("vector(3)", "varchar(20) nvarchar(20) char(8) varchar(max) nvarchar(max)", "d.e = 'x'|d.e = d.e|d.e = 1|d.e LIKE 'x'")]
    [InlineData("hierarchyid", "varchar(20) nvarchar(20) char(8) varchar(max) nvarchar(max) varbinary(20) varbinary(max)", "d.e = 'x'|d.e = d.e")]
    public void A_type_of_no_precedence_beside_one_it_converts_to_refuses_no_operator(string unranked, string others, string conditions)
    {
        foreach (var other in others.Split(' '))
        {
            foreach (var (first, second) in new[] { (unranked, other), (other, unranked) })
            {
                foreach (var condition in conditions.Split('|'))
                {
                    var outcome = InferProcedure.InferredAtLevel(170, ("g.sql", $"CREATE TABLE dbo.g (id int NOT NULL, a {first} NULL, b {second} NULL);"), ("p.sql", $"""
                        CREATE PROCEDURE dbo.p AS SET NOCOUNT ON;
                        SELECT 1 AS z FROM (SELECT CASE g.id WHEN 1 THEN g.a ELSE g.b END AS e FROM dbo.g AS g) AS d WHERE {condition};
                        """));

                    Assert.True(outcome.Diagnostics.All(d => d.Code != InferenceCodes.RefusedObject), $"{first}, {second}, {condition}: {string.Join("; ", outcome.Diagnostics.Select(d => d.Message))}");
                    Assert.IsType<IrScalar>(IrNavigation.Field(outcome.Expected(), "z").Type);
                }
            }
        }
    }

    private static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);
}
