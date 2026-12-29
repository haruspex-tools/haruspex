using System.Globalization;
using Haruspex.Cli;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;

namespace Haruspex.Tests.Cli;

/// <summary>
/// A run over SQL as deep as haruspex reads, and deeper (docs/decisions/0274-sql-that-is-too-deep-is-an-error.md). A stack that overflowed would end the test run itself, on the system whose stack is too small.
/// </summary>
public class DeepSqlTests
{
    private const string Plant = "CREATE TABLE garden.plant (id int NOT NULL PRIMARY KEY, height int NULL);\nGO\n";
    private const string Procedure = "CREATE PROCEDURE garden.p @a int AS ";

    private static string Times(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    private static string Each(int count, Func<int, string> text) => string.Concat(Enumerable.Range(1, count).Select(text));

    private static string Deep(string construct, int n) => Plant + construct switch
    {
        "AND" => Procedure + "SELECT id FROM garden.plant WHERE id = 1" + Each(n, i => string.Create(CultureInfo.InvariantCulture, $" AND height <> {i}")),
        "NOT" => Procedure + "SELECT id FROM garden.plant WHERE " + Times("NOT ", n) + "id = 1",
        "+" => Procedure + "SELECT height" + Times(" + height", n) + " AS v FROM garden.plant",
        "brackets" => Procedure + "SELECT " + Times("(", n) + "height" + Times(")", n) + " AS v FROM garden.plant",
        "CASE" => Procedure + "SELECT " + Times("CASE WHEN height = 1 THEN ", n) + "1" + Times(" END", n) + " AS v FROM garden.plant",
        "calls" => Procedure + "SELECT " + Times("abs(", n) + "height" + Times(")", n) + " AS v FROM garden.plant",
        "subqueries" => Procedure + "SELECT " + Times("(SELECT ", n) + "1" + Times(")", n) + " AS v",
        "derived tables" => Procedure + "SELECT v FROM " + Times("(SELECT v FROM ", n) + "(SELECT height AS v FROM garden.plant) AS z" + Times(") AS z", n),
        "JSON" => Procedure + "SELECT " + Times("(SELECT 1 AS a, ", n) + "1 AS v" + Times(" FOR JSON PATH) AS v", n) + " FOR JSON PATH",
        "BEGIN" => Procedure + Times("IF @a = 1 BEGIN ", n) + "SELECT id FROM garden.plant" + Times(" END", n),
        "WHILE" => Procedure + Times("WHILE @a = 1 ", n) + "SELECT id FROM garden.plant",
        "IF" => Procedure + Times("IF @a = 1 ", n) + "SELECT id FROM garden.plant",
        "ELSE IF" => Procedure + "IF @a = 0 PRINT 'x'" + Each(n, i => string.Create(CultureInfo.InvariantCulture, $" ELSE IF @a = {i} PRINT 'x'")),
        "CROSS JOIN" => Procedure + "SELECT t.id FROM garden.plant AS t" + Each(n, i => string.Create(CultureInfo.InvariantCulture, $" CROSS JOIN garden.plant AS t{i}")),
        "CROSS APPLY" => Procedure + "SELECT t0.id FROM garden.plant AS t0" + Each(n, i => string.Create(CultureInfo.InvariantCulture, $" CROSS APPLY (SELECT t{i - 1}.id) AS t{i}")),
        "UNION ALL" => Procedure + "SELECT id FROM garden.plant" + Times(" UNION ALL SELECT id FROM garden.plant", n),
        "WITH" => Procedure + "WITH c0 AS (SELECT id FROM garden.plant)" + Each(n, i => string.Create(CultureInfo.InvariantCulture, $", c{i} AS (SELECT id FROM c{i - 1})")) + string.Create(CultureInfo.InvariantCulture, $" SELECT id FROM c{n}"),
        "views" => "CREATE VIEW garden.v0 AS SELECT id FROM garden.plant;" + Each(n, i => string.Create(CultureInfo.InvariantCulture, $"\nGO\nCREATE VIEW garden.v{i} AS SELECT id FROM garden.v{i - 1};")) + string.Create(CultureInfo.InvariantCulture, $"\nGO\n{Procedure}SELECT id FROM garden.v{n}"),
        "table-valued functions" => "CREATE FUNCTION garden.f0() RETURNS TABLE AS RETURN SELECT id FROM garden.plant;" + Each(n, i => string.Create(CultureInfo.InvariantCulture, $"\nGO\nCREATE FUNCTION garden.f{i}() RETURNS TABLE AS RETURN SELECT id FROM garden.f{i - 1}();")) + string.Create(CultureInfo.InvariantCulture, $"\nGO\n{Procedure}SELECT id FROM garden.f{n}()"),
        "procedures" => Procedure + "SELECT id FROM garden.plant;" + Each(n, i => string.Create(CultureInfo.InvariantCulture, $"\nGO\nCREATE PROCEDURE garden.p{i} AS EXEC garden.p{(i == 1 ? " @a = 1" : $"{i - 1}")};")),
        _ => throw new ArgumentOutOfRangeException(nameof(construct), construct, null),
    };

    private static (int ExitCode, string Error) Run(string sql)
    {
        using var folder = new TempDirectory();
        folder.File("db/a.sql", sql);
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(["generate", "db", "--include", "garden.p", "--out", "out"], TextWriter.Null, error, folder.Path);
        Assert.Equal(exitCode == 0, File.Exists(Path.Combine(folder.Path, "out", "haruspex.ir.json")));
        return (exitCode, error.ToString());
    }

    /// <summary>Those of a thousand levels or more are deeper than a stack of 1.5 MB holds, which is what Windows gives a program. The others take too long to read as deep as that.</summary>
    [Theory]
    [InlineData("AND", 3000)]
    [InlineData("NOT", 3000)]
    [InlineData("+", 500)]
    [InlineData("brackets", 1500)]
    [InlineData("CASE", 1000)]
    [InlineData("calls", 1000)]
    [InlineData("subqueries", 150)]
    [InlineData("derived tables", 60)]
    [InlineData("JSON", 150)]
    [InlineData("BEGIN", 1000)]
    [InlineData("IF", 1000)]
    [InlineData("ELSE IF", 1000)]
    [InlineData("CROSS JOIN", 1500)]
    [InlineData("CROSS APPLY", 200)]
    [InlineData("UNION ALL", 600)]
    [InlineData("WITH", 1000)]
    [InlineData("views", 1000)]
    [InlineData("table-valued functions", 1000)]
    [InlineData("procedures", 1000)]
    public void Deep_sql_is_read_on_every_system(string construct, int levels) => Assert.Equal(0, Run(Deep(construct, levels)).ExitCode);

    /// <summary>The two whose reading takes the least time for each level; WHILE is among those that take the most stack.</summary>
    [Theory]
    [InlineData("NOT")]
    [InlineData("WHILE")]
    public void Sql_is_read_up_to_the_limit_and_refused_past_it(string construct)
    {
        // The procedure and the table it reads are a chain of two objects.
        Assert.Equal(0, Run(Deep(construct, SqlDepth.Most - (2 * ObjectChains.ForEach))).ExitCode);

        var (exitCode, error) = Run(Deep(construct, SqlDepth.Most + 1));

        Assert.Equal(HaruspexCli.ExitCodes.Failed, exitCode);
        Assert.StartsWith("db/a.sql:3:", error, StringComparison.Ordinal);
        Assert.Contains(" error HAR1028: The SQL is more than 25000 levels deep here, most of them ", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("views")]
    [InlineData("table-valued functions")]
    public void A_chain_of_objects_past_the_limit_is_refused_by_name(string construct)
    {
        var (exitCode, error) = Run(Deep(construct, SqlDepth.Most / 2));

        Assert.Equal(HaruspexCli.ExitCodes.Failed, exitCode);
        Assert.Contains("error HAR1028: These objects use each other in too deep a chain: garden.p, which uses garden.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Dynamic_sql_too_deep_to_read_is_unknown_and_ends_nothing()
    {
        var (exitCode, _) = Run(Plant + Procedure + $"EXEC (N'SELECT {Times("(", SqlDepth.Most + 1)}1{Times(")", SqlDepth.Most + 1)}');");

        Assert.Equal(0, exitCode);
    }

    [Theory]
    [InlineData("views", "p")]
    [InlineData("table-valued functions", "p")]
    [InlineData("procedures", "p1000")]
    public void A_chain_the_stack_is_too_small_for_is_stopped_before_it_ends(string construct, string procedure)
    {
        // The chain is within the limit and the stack is smaller than a run's, as if the count had missed most of the chain.
        using var folder = new TempDirectory();
        folder.File("a.sql", construct == "procedures"
            ? Plant + "CREATE PROCEDURE garden.p0 AS SELECT id FROM garden.plant;" + Each(1000, i => string.Create(CultureInfo.InvariantCulture, $"\nGO\nCREATE PROCEDURE garden.p{i} AS EXEC garden.p{i - 1};"))
            : Deep(construct, 1000));
        var project = SqlProject.Load(folder.Path);
        Exception? fault = null;
        var thread = new Thread(() => fault = Record.Exception(() => project.Infer([new ObjectName("garden", procedure)], new HaruspexConfig { File = "haruspex.json", Directory = "/work" })), maxStackSize: 1024 * 1024);

        thread.Start();
        thread.Join();

        Assert.IsType<InsufficientExecutionStackException>(fault);
    }
}
