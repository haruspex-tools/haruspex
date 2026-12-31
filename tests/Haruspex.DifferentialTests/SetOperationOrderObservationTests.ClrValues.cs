namespace Haruspex.DifferentialTests;

public partial class SetOperationOrderObservationTests
{
    /// <summary>
    /// A CASE of a CLR value and another, whose type is known (docs/decisions/0301), ranks in a set operation as a column of that type does, by itself and as a derived table's column.
    /// </summary>
    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task A_clr_value_beside_another_ranks_as_a_column_of_the_type_it_takes(int level)
    {
        await server.RequireAsync();
        string[] clr = ["g", "gm", "h"], beside = ["vc", "nv", "vb", "t", "g", "gm", "h"], others = ["t", "x", "g", "gm", "h", "vc", "vm", "i", "sv"];
        string[] values =
        [
            .. from a in clr from b in beside where a != b
               from value in new[] { $"CASE WHEN id = 1 THEN {a} ELSE {b} END", $"CASE WHEN id = 1 THEN {b} ELSE {a} END", $"COALESCE({a}, {b})" } select $"SELECT {value} AS z FROM dbo.k",
            .. from a in clr from b in beside where a != b select $"SELECT e.z FROM (SELECT CASE WHEN id = 1 THEN {a} ELSE {b} END AS z FROM dbo.k) AS e",
        ];
        List<string> statements =
        [
            .. from how in Operations from value in values from other in others
               from statement in new[] { $"{value} {how} SELECT {other} FROM dbo.k", $"SELECT {other} AS z FROM dbo.k {how} {value}" } select statement,
        ];
        var (errors, said) = await Compared(statements, level);

        // A string beside a geography takes its type, so what refuses the set operation is said without a doubt.
        const string Mixed = "SELECT CASE WHEN id = 1 THEN g ELSE vc END AS z FROM dbo.k UNION SELECT vc FROM dbo.k";
        Assert.Equal(new Claim(errors[statements.IndexOf(Mixed)]!, false), said[statements.IndexOf(Mixed)]);
    }
}
