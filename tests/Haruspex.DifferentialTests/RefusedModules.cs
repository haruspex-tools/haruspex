using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Inference;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>What haruspex warns that SQL Server refuses each of many modules with, and what the server refuses it with.</summary>
internal static partial class RefusedModules
{
    /// <summary>How many modules are sent to the server at once, so that a grid doesn't wait for thousands of round trips.</summary>
    private const int EachTime = 200;

    /// <summary>
    /// The procedure <see cref="Warned"/> asks for, which no schema it is given may name: where two objects of a project have one name,
    /// haruspex doubts every table created in the batch of either, and warns of nothing over them.
    /// </summary>
    private const string Asked = "dbo.asked_for_by_refused_modules";

    /// <summary>The error haruspex warns that each module is refused with, by its name.</summary>
    /// <param name="schema">The project's other SQL.</param>
    /// <param name="definitions">The modules, each of <c>dbo</c>.</param>
    /// <param name="level">The compatibility level.</param>
    public static Dictionary<string, string> Warned(string schema, IEnumerable<string> definitions, int level) =>
        Messages(schema, definitions, level).Select(m => Warning().Match(m)).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);

    /// <summary>As <see cref="Warned"/>, each warning's message.</summary>
    /// <param name="schema">What the modules read, in batches with <c>GO</c> between them.</param>
    /// <param name="definitions">The modules' definitions.</param>
    /// <param name="level">The compatibility level.</param>
    public static IReadOnlyList<string> Messages(string schema, IEnumerable<string> definitions, int level)
    {
        var dir = Directory.CreateTempSubdirectory("haruspex-refused-");
        try
        {
            File.WriteAllText(Path.Join(dir.FullName, "schema.sql"), schema);
            File.WriteAllText(Path.Join(dir.FullName, "modules.sql"), string.Join("\nGO\n", definitions));
            File.WriteAllText(Path.Join(dir.FullName, "asked.sql"), $"CREATE PROCEDURE {Asked} AS SELECT 1 AS one;");
            var project = SqlProject.Load(dir.FullName, Collation, compatibilityLevel: level);
            var outcome = project.Infer(project.Select([ObjectPattern.Parse(Asked)]).Procedures);
            return [.. outcome.Diagnostics.Where(d => d.Code == InferenceCodes.RefusedObject).Select(d => d.Message)];
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    /// <summary>The first error the server refuses <paramref name="definition"/> with, or null where it creates it.</summary>
    public static async Task<string?> FirstError(DatabaseSession session, string definition, CancellationToken token)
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

    /// <summary>
    /// Those of <paramref name="modules"/> whose error haruspex names wrongly, as text. The number is right where it is the first the server gives, and where the module has two faults and the
    /// server gives it once the other is taken out (docs/decisions/0305). A module haruspex says nothing of isn't looked at.
    /// </summary>
    /// <param name="session">A session of a database with what the modules name, and not the modules.</param>
    /// <param name="modules">Each module's text, the error haruspex names, or two for one of either (<c>257 or 260</c>), and the same module with one of its two faults alone, none for a module of one fault.</param>
    /// <param name="token">Cancels it.</param>
    public static async Task<List<string>> Untrue(DatabaseSession session, IEnumerable<(string Definition, string? Said, IReadOnlyList<string> Alone)> modules, CancellationToken token)
    {
        var untrue = new List<string>();
        foreach (var (definition, said, alone) in modules)
        {
            if (said is null)
                continue;
            var first = await FirstError(session, definition, token);
            var named = said.Split(" or ");
            if (named.Contains(first))
                continue;
            var others = new List<string?>();
            foreach (var one in first is null ? [] : alone)
                others.Add(await FirstError(session, one, token));
            if (!others.Exists(named.Contains))
                untrue.Add($"{definition}: haruspex {said}, SQL Server {first ?? "creates it"}{string.Concat(others.Select(o => $", with one fault {o ?? "created"}"))}");
        }

        return untrue;
    }

    /// <summary>
    /// The error each definition is refused with, or null for one the server creates, for definitions that have at most one: a <c>CATCH</c>
    /// sees the last. Each is created alone, since some errors, 529 among them, end the server's checking of a body.
    /// </summary>
    public static async Task<IReadOnlyList<string?>> OnlyErrors(DatabaseSession session, IReadOnlyList<string> definitions, CancellationToken token)
    {
        var errors = new string?[definitions.Count];
        foreach (var some in Enumerable.Range(0, definitions.Count).Chunk(EachTime))
        {
            await using var command = session.Command(
                "SET NOCOUNT ON; DECLARE @e TABLE (i int, n int);\n"
                    + string.Join('\n', some.Select(i => $"BEGIN TRY EXEC (N'{definitions[i].Replace("'", "''", StringComparison.Ordinal)}'); END TRY BEGIN CATCH INSERT INTO @e VALUES ({i}, ERROR_NUMBER()); END CATCH;"))
                    + "\nSELECT i, n FROM @e;");
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
                errors[reader.GetInt32(0)] = reader.GetInt32(1).ToString(CultureInfo.InvariantCulture);
        }

        return errors;
    }

    /// <summary>
    /// The first error each statement is refused with in a procedure, or null for one the server takes. Those sent together are created
    /// again without the refused ones until none is, so that an error that ends the checking of a body hides no other.
    /// </summary>
    /// <param name="session">A session of a database with what the statements read.</param>
    /// <param name="statements">The statements, each of one line.</param>
    /// <param name="token">Cancels it.</param>
    public static async Task<IReadOnlyList<string?>> EachStatement(DatabaseSession session, IReadOnlyList<string> statements, CancellationToken token)
    {
        var errors = new string?[statements.Count];
        foreach (var some in Enumerable.Range(0, statements.Count).Chunk(EachTime))
        {
            var left = some.ToList();
            while (left.Count > 0)
            {
                await using var command = session.Command("CREATE OR ALTER PROCEDURE dbo.many AS\n" + string.Join('\n', left.Select(i => statements[i])));
                try
                {
                    await command.ExecuteNonQueryAsync(token);
                    break;
                }
                catch (SqlException e)
                {
                    foreach (SqlError error in e.Errors)
                        errors[left[error.LineNumber - 2]] ??= error.Number.ToString(CultureInfo.InvariantCulture);
                }

                left.RemoveAll(i => errors[i] is not null);
            }
        }

        return errors;
    }

    /// <summary>
    /// Asserts that the server's first error for each statement of a procedure is what haruspex warns of, and gives them. A statement that uses what the
    /// server lacks (<see cref="ServerFeature"/>) must be refused, for that or for what else is wrong with it.
    /// </summary>
    /// <param name="server">The server.</param>
    /// <param name="schema">What the statements read, in batches with <c>GO</c> between them.</param>
    /// <param name="statements">The statements, each a procedure's body.</param>
    /// <param name="level">The compatibility level.</param>
    /// <param name="least">How many of them the server must take at least.</param>
    /// <param name="unchecked">Errors haruspex doesn't look for, so that it says nothing.</param>
    public static async Task<IReadOnlyList<string?>> Compared(SqlServerFixture server, string schema, IReadOnlyList<string> statements, int level, int least, params string[] @unchecked)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        var warned = Warned(schema, statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {s}")), level);
        var errors = new List<string?>();
        foreach (var statement in statements)
            errors.Add(await FirstError(session, $"CREATE OR ALTER PROCEDURE dbo.many AS {statement}", token));

        // A rowset function the server lacks is a name that isn't there, as each is below its level, and what haruspex says is of that level: it is compared too.
        bool IsRead(string statement) => server.HasAllIn(statement) || ServerFeature.In(statement)?.Error == 208;
        Assert.DoesNotContain(statements.Zip(errors), c => c.Second is null && !IsRead(c.First));
        var differences = statements.Select((s, i) => (Statement: s, Said: warned.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}")), Error: errors[i]))
            .Where(c => IsRead(c.Statement))
            .Where(c => c.Said != (@unchecked.Contains(c.Error) ? null : c.Error) && !(c.Said == "257 or 260" && c.Error is "257" or "260"))
            .Select(c => $"{c.Statement} haruspex {c.Said ?? "says nothing"}, SQL Server {c.Error ?? "takes it"}").ToList();
        Assert.True(differences.Count == 0, $"{differences.Count} of {statements.Count} differ at {level}:\n" + string.Join("\n", differences));
        Assert.True(errors.Count(e => e is null) >= least, "The server refused more statements than it should.");

        // As query files too, whose warnings are of the same checks: at the server's highest level alone, since the order is the same at each. Of a file that writes through a view or CTE nothing is said, so the queries are counted.
        if (level == server.Version.TopLevel)
        {
            var refused = statements.Where((s, i) => server.HasAllIn(s) && s.StartsWith("SELECT", StringComparison.Ordinal) && errors[i] is { } e && !@unchecked.Contains(e)).Count();
            await ComparedAsFiles(session, schema, [.. statements.Where(server.HasAllIn)], level, least: refused / 2);
        }

        return errors;
    }

    /// <summary>
    /// Whether <paramref name="statement"/> has a value whose type haruspex may not know, of which it says nothing though the server refuses it (docs/decisions/0257): what a function off its list
    /// gives, or a call of one on it that a <c>+</c>, a <c>CASE</c> or the like, or a query, gives on.
    /// </summary>
    public static bool MayHaveNoKnownType(string statement) => OffTheList().IsMatch(statement) || (OnTheList().IsMatch(statement) && GivenOn().IsMatch(statement));

    [GeneratedRegex(@"\b(CHOOSE|LAG|JSON_VALUE|JSON_QUERY|JSON_MODIFY|STRING_ESCAPE)\(")]
    private static partial Regex OffTheList();

    [GeneratedRegex(@"\b(CONCAT|CONCAT_WS|REPLACE|REPLICATE|SOUNDEX|STUFF|TRANSLATE|TRIM)\(")]
    private static partial Regex OnTheList();

    [GeneratedRegex(@" \+ |\b(CASE|ISNULL|COALESCE|IIF)\b|\(SELECT ")]
    private static partial Regex GivenOn();

    [GeneratedRegex(@"^(\w+\.\w+): .*\(error ([^)]*?)(?:, or another for the same values)?\), so ")]
    private static partial Regex Warning();
}
