using System.Globalization;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The types haruspex gives the bitwise operators, the shifts and <c>||</c> are the ones SQL Server describes, over every pair of
/// a grid of types, and where the server refuses a pair, haruspex leaves it unknown. The rules are in
/// <c>Typing/Bitwise.cs</c> (Haruspex.SqlServer.Inference's README.md, "Bitwise operators, shifts and the concatenation operator"); this checks them through the
/// whole pipeline: a procedure is inferred from SQL and each column's type compared with the server's description of the same
/// expression, or its refusal. Binary types are beside every operator, a rowversion beside all but <c>||</c>, where it isn't modelled.
/// </summary>
public class BitwiseGridTests(SqlServerFixture server)
{
    /// <summary>The operand columns: name and type.</summary>
    private static readonly (string Name, string Type)[] Columns =
    [
        ("ti", "tinyint"), ("si", "smallint"), ("i", "int"), ("bi", "bigint"), ("bt", "bit"), ("d52", "decimal(5,2)"), ("n380", "numeric(38,0)"),
        ("m", "money"), ("sm", "smallmoney"), ("f", "float"), ("r", "real"), ("c3", "char(3)"), ("v10", "varchar(10)"), ("nc2", "nchar(2)"),
        ("nv10", "nvarchar(10)"), ("v8k", "varchar(8000)"), ("nv4k", "nvarchar(4000)"), ("vm", "varchar(max)"), ("nvm", "nvarchar(max)"),
        ("dd", "date"), ("t3", "time(3)"), ("dt", "datetime"), ("dt2", "datetime2(0)"), ("dto", "datetimeoffset"), ("g", "uniqueidentifier"),
    ];

    /// <summary>The binary columns, of each kind and of the lengths at either side of where varbinary(max) is cut to 8000.</summary>
    private static readonly (string Name, string Type)[] Binaries = [("b4", "binary(4)"), ("vb8", "varbinary(8)"), ("vb8k", "varbinary(8000)"), ("vbm", "varbinary(max)")];

    /// <summary>A rowversion, which beside a bitwise operator is read as a binary value is, and beside a shift is refused.</summary>
    private static readonly (string Name, string Type)[] Others = [.. Binaries, ("rv", "rowversion")];

    private static readonly string[] Operators = ["&", "|", "^", "<<", ">>", "||"];

    private static readonly string[] OnBits = ["&", "|", "^", "<<", ">>"];

    private static List<string> Expressions() =>
    [
        .. Operators.SelectMany(op => Columns.SelectMany(a => Columns.Select(b => $"{a.Name} {op} {b.Name}"))),
        .. OnBits.SelectMany(op => Others.SelectMany(a => Columns.Concat(Others).Select(b => $"{a.Name} {op} {b.Name}"))),
        .. OnBits.SelectMany(op => Columns.SelectMany(a => Others.Select(b => $"{a.Name} {op} {b.Name}"))),
        .. Binaries.SelectMany(a => Columns.Concat(Binaries).Select(b => $"{a.Name} || {b.Name}")),
        .. Columns.SelectMany(a => Binaries.Select(b => $"{a.Name} || {b.Name}")),
        .. Columns.Concat(Others).Select(a => $"~{a.Name}"),
    ];

    [Fact]
    public async Task Each_operator_has_the_type_sql_server_describes_or_is_unknown_where_it_refuses()
    {
        await server.RequireAsync();
        var expressions = Expressions();
        var inferred = Infer(expressions);
        var described = await Describe(expressions);

        // Where the server has no ||, it refuses each, whatever haruspex says of it.
        Assert.DoesNotContain(expressions.Select((e, i) => (e, Name: Name(i))), x => !server.HasAllIn(x.e) && described.ContainsKey(x.Name));
        var differences = expressions.Select((e, i) => (e, Name: Name(i)))
            .Where(x => server.HasAllIn(x.e))
            .Where(x => !string.Equals(inferred.GetValueOrDefault(x.Name), described.GetValueOrDefault(x.Name), StringComparison.OrdinalIgnoreCase))
            .Select(x => $"{x.e}: haruspex {inferred.GetValueOrDefault(x.Name) ?? "(unknown)"}, SQL Server {described.GetValueOrDefault(x.Name) ?? "(refused)"}")
            .ToList();
        Assert.True(differences.Count == 0, $"{differences.Count} of {expressions.Count} differ:\n" + string.Join("\n", differences));

        // The grid holds both: pairs typed and pairs refused.
        Assert.InRange(described.Count, server.Has(ServerFeature.DoubleBar) ? 870 : 534, expressions.Count - 1);
    }

    private static string Name(int i) => $"e{i.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The server's description of each expression over one row of the columns, by name; a refused one is missing (<see cref="DescribedQueries"/>).</summary>
    private async Task<Dictionary<string, string>> Describe(List<string> expressions)
    {
        var row = "(SELECT " + string.Join(", ", Columns.Concat(Others).Select(c => $"CAST(NULL AS {c.Type}) AS {c.Name}")) + ") AS g";
        await using var session = await server.WriteAsync(TestContext.Current.CancellationToken);
        var types = await DescribedQueries.DescribeAsync(session, [.. expressions.Select(e => $"SELECT {e} AS x FROM {row}")]);
        return types.Select((type, i) => (type, Name: Name(i))).Where(d => !d.type.StartsWith('!')).ToDictionary(d => d.Name, d => d.type, StringComparer.Ordinal);
    }

    /// <summary>
    /// The SQL type haruspex infers for each expression, by name; one it leaves unknown is missing. Each is in a procedure of its own,
    /// since a pair the server refuses refuses its procedure.
    /// </summary>
    private static Dictionary<string, string> Infer(List<string> expressions)
    {
        var dir = Directory.CreateTempSubdirectory("haruspex-grid-");
        try
        {
            var columns = string.Join(", ", Columns.Concat(Others).Select(c => $"{c.Name} {c.Type} NOT NULL"));
            File.WriteAllText(Path.Join(dir.FullName, "tables.sql"), $"CREATE TABLE dbo.g (id int NOT NULL PRIMARY KEY, {columns});\n");
            File.WriteAllText(Path.Join(dir.FullName, "p.sql"), string.Join("\nGO\n", expressions.Select((e, i) => $"CREATE PROCEDURE dbo.{Name(i)} AS\nSELECT {e} AS x FROM dbo.g;")));

            var project = SqlProject.Load(dir.FullName);
            Assert.Empty(project.Diagnostics);
            var document = project.Infer(project.Procedures).Expected();
            return document.Objects.Where(o => o.Results is not null)
                .Select(o => (Name: o.Id["dbo.".Length..], Row: Assert.IsType<IrRef>(Assert.IsType<IrArray>(Assert.Single(o.Results!).Type).Items)))
                .Select(o => (o.Name, Field: Assert.Single(document.Types[o.Row.Name].Fields)))
                .Where(o => o.Field.Type is IrScalar { Sql: not null })
                .ToDictionary(o => o.Name, o => ((IrScalar)o.Field.Type).Sql!, StringComparer.Ordinal);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
