using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which operand types each operator is refused, and with which error, is what <see cref="OperandPairs"/> says, over every built-in
/// type beside every other and beside the NULL literal, both ways round, at the levels its grids are for: 100, whose <c>+</c> and
/// <c>-</c> differ, and the ends of 110 to 170 with 160 between.
/// </summary>
public class OperandPairGridTests(SqlServerFixture server)
{
    private static readonly string[] AllTypes =
    [
        "bit", "tinyint", "smallint", "int", "bigint", "decimal(9,2)", "numeric(9,2)", "money", "smallmoney", "float", "real", "char(5)", "varchar(20)", "varchar(max)", "nchar(5)", "nvarchar(20)", "nvarchar(max)",
        "binary(8)", "varbinary(8)", "varbinary(max)", "date", "time(3)", "datetime", "smalldatetime", "datetime2(3)", "datetimeoffset(3)", "uniqueidentifier", "text", "ntext", "image", "xml", "json",
        "sql_variant", "timestamp", "vector(3)", "geography", "geometry", "hierarchyid",
    ];

    private static readonly (string Symbol, PairOperator Group, bool Compares)[] Operators =
    [
        ("+", PairOperator.Plus, false), ("-", PairOperator.Minus, false), ("*", PairOperator.Product, false), ("/", PairOperator.Product, false), ("%", PairOperator.Modulo, false),
        ("&", PairOperator.Bitwise, false), ("|", PairOperator.Bitwise, false), ("^", PairOperator.Bitwise, false), ("<<", PairOperator.Shift, false), (">>", PairOperator.Shift, false),
        ("||", PairOperator.Bars, false), ("=", PairOperator.Equality, true), ("<>", PairOperator.Equality, true), ("<", PairOperator.Order, true), ("<=", PairOperator.Order, true),
        (">", PairOperator.Order, true), (">=", PairOperator.Order, true), ("LIKE", PairOperator.Like, true),
    ];

    private static readonly (string Symbol, UnaryExpressionType Sign)[] Signs = [("~", UnaryExpressionType.BitwiseNot), ("-", UnaryExpressionType.Negative), ("+", UnaryExpressionType.Positive)];

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task Each_pair_of_operand_types_is_refused_as_the_table_says(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        var types = server.Those(AllTypes);
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await scratch.ExecuteAsync($"CREATE TABLE dbo.g ({string.Join(", ", types.Select((t, i) => $"c{i} {t}{(t == "timestamp" ? "" : " NULL")}"))});", token);
        await using var session = await scratch.SessionAsync(token);

        // Each operand as written, and its type; the literal has none.
        (string Written, string Type, ScalarType? Scalar)[] operands = [.. types.Select((t, i) => ($"c{i}", t, (ScalarType?)Parsed(t))), ("NULL", "NULL", null)];
        var forms = new List<(string Form, string Statement, string? Table)>();
        foreach (var (symbol, group, compares) in Operators)
        {
            foreach (var a in operands)
            {
                foreach (var b in operands)
                {
                    var text = $"{a.Written} {symbol} {b.Written}";
                    forms.Add(($"{a.Type} {symbol} {b.Type}", compares ? $"SELECT 1 FROM dbo.g WHERE {text}" : $"SELECT {text} FROM dbo.g", OperandPairs.Refusal(group, a.Scalar, b.Scalar, level)));
                }
            }
        }

        foreach (var (symbol, sign) in Signs)
            forms.AddRange(operands.Select(a => ($"{symbol}{a.Type}", $"SELECT {symbol}{a.Written} FROM dbo.g", OperandPairs.Refusal(sign, a.Scalar, level))));

        // What the server has no such operator for is refused as it is read, which ends its reading of a body: each is created alone.
        List<string> unread = [.. forms.Select(f => f.Statement).Where(s => !server.HasAllIn(s))];
        Assert.All(await RefusedModules.OnlyErrors(session, [.. unread.Select(s => $"CREATE PROCEDURE dbo.one AS {s};")], token), e => Assert.Equal("102", e));
        forms.RemoveAll(f => !server.HasAllIn(f.Statement));

        var errors = await RefusedStatements.OfAsync(session, [.. forms.Select(f => f.Statement)]);

        // The operands are columns, so of 257 and 260 the server gives 260.
        var differences = forms.Zip(errors, (f, e) => (f.Form, Table: f.Table == "257 or 260" ? "260" : f.Table, Server: e?.ToString(CultureInfo.InvariantCulture)))
            .Where(f => f.Table != f.Server)
            .Select(f => $"{f.Form}: the table {f.Table ?? "takes it"}, SQL Server {f.Server ?? "takes it"}")
            .ToList();
        Assert.True(differences.Count == 0, $"{differences.Count} of {forms.Count} differ:\n" + string.Join("\n", differences));

        // The grid holds both, pairs taken and pairs refused, and as many of the first as it had when it was made.
        Assert.InRange(errors.Count(e => e is null), server.Has(ServerFeature.JsonType) ? 7757 : 7478, forms.Count - 1);
    }

    private static ScalarType Parsed(string type) => ScalarType.Parse(type) ?? throw new InvalidOperationException(type);
}
