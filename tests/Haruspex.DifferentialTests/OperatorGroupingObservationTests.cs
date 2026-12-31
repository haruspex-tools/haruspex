using System.Globalization;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The operators of an expression are grouped as SQL Server groups them (<see cref="OperatorGrouping"/>): each chain is run as written and
/// with parentheses around every operator haruspex reads, and the two give the same value and type, or the same error. A chain's type
/// as haruspex infers it is the server's. Every pair of operators, and chains of three and four drawn from a fixed seed, with a sign and <c>~</c>
/// before any operand and parentheses written here and there.
/// </summary>
public class OperatorGroupingObservationTests(SqlServerFixture server)
{
    private const string Table = "CREATE TABLE dbo.g (id int NOT NULL PRIMARY KEY, i int NOT NULL, ti tinyint NOT NULL, si smallint NOT NULL, bi bigint NOT NULL, v varchar(4) NOT NULL, d decimal(9,2) NOT NULL);";

    private static readonly string[] Operators = ["*", "/", "%", "+", "-", "&", "|", "^", "<<", ">>", "||"];

    private static readonly string[] Signs = ["-", "~"];

    private static readonly string[] Numbers = ["i", "ti", "si", "bi", "5", "2"];

    private static readonly string[] Any = [.. Numbers, "v", "d", "'3'"];

#pragma warning disable CA5394 // A seeded Random gives the same chains on every run, which is the point; nothing here is secret.
    private static List<string> Chains()
    {
        // Every pair of operators, over the same three values; then longer chains.
        var random = new Random(17);
        var chains = new List<string>();
        foreach (var one in Operators)
        {
            foreach (var two in Operators)
                chains.AddRange([$"i {one} ti {two} 2", $"bi {one} 2 {two} si", $"ti {one} bi {two} 1", $"v {one} i {two} 2"]);
        }

        foreach (var (length, count, pool) in new[] { (3, 700, Numbers), (4, 700, Numbers), (3, 300, Any), (4, 300, Any) })
        {
            for (var n = 0; n < count; n++)
                chains.Add(Chain(random, length, pool));
        }

        return [.. chains.Distinct(StringComparer.Ordinal)];
    }

    private static string Chain(Random random, int length, string[] pool)
    {
        string Pick(string[] from) => from[random.Next(from.Length)];
        string Operand() => random.Next(8) switch
        {
            0 => "~" + Pick(pool),
            1 => $"({Pick(pool)} {Pick(Operators)} {Pick(pool)})",
            _ => Pick(pool),
        };
        return string.Concat(Enumerable.Range(0, length).Select(_ => $"{Operand()} {Pick(Operators)} ")) + Operand();
    }
#pragma warning restore CA5394

    /// <summary>The expression as haruspex reads it, with parentheses around each operator.</summary>
    private static string Grouped(ScalarExpression? expression) => expression switch
    {
        BinaryExpression binary => $"({Grouped(binary.FirstExpression)} {Symbol(binary.BinaryExpressionType)} {Grouped(binary.SecondExpression)})",
        UnaryExpression unary => $"({(unary.UnaryExpressionType == UnaryExpressionType.BitwiseNot ? "~" : "-")}{Grouped(unary.Expression)})",
        ParenthesisExpression inner => $"({Grouped(inner.Expression)})",
        { } other => FragmentText.Normalised(other),
        null => "",
    };

    private static string Symbol(BinaryExpressionType type) => type switch
    {
        BinaryExpressionType.Multiply => "*",
        BinaryExpressionType.Divide => "/",
        BinaryExpressionType.Modulo => "%",
        BinaryExpressionType.Add => "+",
        BinaryExpressionType.Subtract => "-",
        BinaryExpressionType.BitwiseAnd => "&",
        BinaryExpressionType.BitwiseOr => "|",
        BinaryExpressionType.BitwiseXor => "^",
        BinaryExpressionType.LeftShift => "<<",
        BinaryExpressionType.RightShift => ">>",
        _ => "||",
    };

    private static ScalarExpression Parsed(string text)
    {
        using var reader = new StringReader(text);
        var parsed = OperatorGrouping.AsServer(new TSql170Parser(initialQuotedIdentifiers: true).ParseExpression(reader, out var errors));
        Assert.Empty(errors);
        return parsed ?? throw new InvalidOperationException(text);
    }

    [Fact]
    public async Task An_expression_is_grouped_as_the_server_groups_it()
    {
        var token = TestContext.Current.CancellationToken;
        // A sign before an operand is a reader's to group (Typer.SignedProduct), so it is beside a shift and a sum alone here.
        List<string> chains = [.. Chains(), .. from two in Operators.Except(["*", "/", "%"]) from sign in Signs from form in new[] { $"{sign}i {two} 2", $"bi {two} {sign}2", $"bi << {sign}2 {two} i", $"bi {two} {sign}2 << i" } select form];
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(Table, token);
        await scratch.ExecuteAsync("INSERT INTO dbo.g VALUES (1, 13, 3, 9, 6, '7', 1.50);", token);
        await using var session = await scratch.SessionAsync(token);

        var written = await Values(session, chains, token);
        var grouped = await Values(session, [.. chains.Select(c => Grouped(Parsed(c)))], token);

        var differences = chains.Select((c, i) => (c, w: written[i], g: grouped[i])).Where(x => x.w != x.g).Select(x => $"{x.c}: as written {x.w}, as haruspex groups it {Grouped(Parsed(x.c))} {x.g}").ToList();
        Assert.True(differences.Count == 0, $"{differences.Count} of {chains.Count} differ:\n" + string.Join("\n", differences));
        Assert.InRange(written.Count(w => w.StartsWith('!')), 1, written.Count / 2);
    }

    [Fact]
    public async Task An_expression_s_type_is_the_server_s_however_its_operators_are_grouped()
    {
        await server.RequireAsync();
        var chains = Chains().Where(server.HasAllIn).ToList();
        await using var session = await server.WriteAsync(TestContext.Current.CancellationToken);
        const string row = "(SELECT CAST(1 AS int) AS i, CAST(1 AS tinyint) AS ti, CAST(1 AS smallint) AS si, CAST(1 AS bigint) AS bi, CAST('1' AS varchar(4)) AS v, CAST(1 AS decimal(9,2)) AS d) AS g";
        var described = await DescribedQueries.DescribeAsync(session, [.. chains.Select(c => $"SELECT {c} AS x FROM {row}")]);
        var inferred = Inferred(chains);

        // Only what haruspex types is compared: what it leaves unknown claims nothing.
        var typed = chains.Select((c, i) => (c, Said: inferred.GetValueOrDefault(i), Server: described[i])).Where(x => x.Said is not null).ToList();
        var differences = typed.Where(x => !string.Equals(x.Said, x.Server, StringComparison.OrdinalIgnoreCase)).Select(x => $"{x.c}: haruspex {x.Said}, SQL Server {x.Server}").ToList();
        Assert.True(differences.Count == 0, $"{differences.Count} of {typed.Count} differ:\n" + string.Join("\n", differences));
        Assert.True(typed.Count(x => x.c.Contains("<<", StringComparison.Ordinal)) > 200, "too few shifts are typed to compare");
    }

    /// <summary>Each expression's value and base type over the table's row, or its error.</summary>
    private static async Task<List<string>> Values(DatabaseSession session, List<string> expressions, CancellationToken token)
    {
        var values = new List<string>();
        foreach (var some in expressions.Chunk(100))
        {
            // Each runs as a batch of its own, so that one's error leaves the others.
            var sql = "DECLARE @r TABLE (n int NOT NULL, x varchar(200) NOT NULL);\n" + string.Concat(some.Select((e, i) => string.Create(CultureInfo.InvariantCulture,
                $"BEGIN TRY INSERT INTO @r EXEC (N'SELECT {i}, ISNULL(CONVERT(varchar(80), x) + '' '' + CONVERT(varchar(40), SQL_VARIANT_PROPERTY(x, ''BaseType'')), ''NULL'') FROM (SELECT {e.Replace("'", "''", StringComparison.Ordinal)} AS x FROM dbo.g) AS y'); END TRY BEGIN CATCH INSERT INTO @r VALUES ({i}, CONCAT('! ', ERROR_NUMBER())); END CATCH;\n")))
                + "SELECT x FROM @r ORDER BY n;";
            await using var command = session.Command(sql);
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
                values.Add(reader.GetString(0));
        }

        Assert.Equal(expressions.Count, values.Count);
        return values;
    }

    private static Dictionary<int, string> Inferred(List<string> expressions)
    {
        var dir = Directory.CreateTempSubdirectory("haruspex-grouping-");
        try
        {
            File.WriteAllText(Path.Join(dir.FullName, "t.sql"), Table);
            File.WriteAllText(Path.Join(dir.FullName, "p.sql"), string.Join("\nGO\n", expressions.Select((e, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS SELECT {e} AS x FROM dbo.g;"))));
            var project = SqlProject.Load(dir.FullName);
            Assert.Empty(project.Diagnostics);
            var document = project.Infer(project.Procedures).Expected();
            return document.Objects.Where(o => o.Results is not null)
                .Select(o => (Id: int.Parse(o.Id["dbo.p".Length..], CultureInfo.InvariantCulture), Row: (IrRef)((IrArray)Assert.Single(o.Results!).Type).Items))
                .Select(o => (o.Id, (Assert.Single(document.Types[o.Row.Name].Fields).Type as IrScalar)?.Sql))
                .Where(o => o.Sql is not null)
                .ToDictionary(o => o.Id, o => o.Sql!);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
