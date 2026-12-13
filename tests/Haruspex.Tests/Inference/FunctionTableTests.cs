using System.Text.RegularExpressions;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.Tests.Inference;

/// <summary>
/// The function table (<c>Typer.FunctionTable</c>) as data: a row for each function of the catalogue and no other;
/// each row's observation tests exist and call its function in its form; the reasons to be NULL the sweep finds for a call are
/// among those its row declares; and a function's name is read only through the catalogue, so the table is the one path a call
/// is typed by.
/// </summary>
public partial class FunctionTableTests
{
    /// <summary>Every test method of the differential tests' observation and grid classes, in any of their parts, by name, with its body.</summary>
    private static readonly Dictionary<string, string> Observations = Directory
        .EnumerateFiles(Path.Combine(RepositoryPaths.Root, "tests", "Haruspex.DifferentialTests"), "*.cs")
        .Where(f => Path.GetFileName(f).Split('.')[0] is var type && (type.EndsWith("ObservationTests", StringComparison.Ordinal) || type.EndsWith("GridTests", StringComparison.Ordinal)))
        .SelectMany(f => Methods(File.ReadAllText(f)))
        .ToDictionary(m => m.Name, m => m.Body, StringComparer.Ordinal);

    private static readonly string[] SqlLayers = ["Haruspex.SqlServer.Inference", "Haruspex.SqlServer.Semantics"];

    private static IReadOnlyList<FunctionTyping> Table => Typer.FunctionTable;

    [Fact]
    public void Every_function_of_the_catalogue_has_one_row_and_every_row_a_function_of_it()
    {
        Assert.Equal(Table.Count, Table.Select(t => t.Function).Distinct().Count());
        Assert.Empty(BuiltInFunctions.All.Except(Table.Select(t => t.Function)).Select(f => f.Code));
        Assert.Empty(Table.Select(t => t.Function).Except(BuiltInFunctions.All).Select(f => f.Code));
    }

    [Fact]
    public void Every_row_cites_observation_tests_that_exist_and_call_its_function_in_its_form()
    {
        var problems = Table
            .SelectMany(t => t.ObservedIn.Count == 0 ? [$"{t.Function.Code}: cites no observation test"] : t.ObservedIn.Select(name =>
                !Observations.TryGetValue(name, out var body) ? $"{t.Function.Code}: no observation test {name}"
                : !Calls(body, t.Function) ? $"{t.Function.Code}: {name} doesn't call {t.Function.Name.ToUpperInvariant()} as {t.Function.Form.ToString().ToLowerInvariant()}"
                : null))
            .OfType<string>()
            .ToList();
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void Every_clause_a_row_reads_is_observed_with_it_in_a_test_the_row_cites()
    {
        // OVER is not a clause a window function's rule chooses to read: it is the form, which the test above checks.
        var written = new Dictionary<Clause, string>
        {
            [Clause.Distinct] = @"\(\s*DISTINCT\b",
            [Clause.WithinGroup] = @"\bWITHIN\s+GROUP\b",
            [Clause.NullTreatment] = @"\b(IGNORE|RESPECT)\s+NULLS\b",
            [Clause.TrimSide] = @"\bTRIM\s*\(\s*(LEADING|TRAILING|BOTH)\b",
            [Clause.KeyValuePairs] = @"'\s*:",
            [Clause.JsonOrderBy] = @"\bjson_\w+agg\s*\([^()]*\bORDER\s+BY\b",
            [Clause.NullOnNull] = @"\b(NULL|ABSENT)\s+ON\s+NULL\b",
            [Clause.Returning] = @"\bRETURNING\b",
            [Clause.ArrayWrapper] = @"\bWITH\s+ARRAY\s+WRAPPER\b",
            [Clause.GraphPath] = @"\bGRAPH\s+PATH\b",
        };
        Assert.Equal(CallClauses.All.Select(c => c.Clause).Where(c => c != Clause.Over), written.Keys);
        var problems = Table
            .SelectMany(t => written.Where(w => (t.Reads & w.Key) != Clause.None)
                .Where(w => !t.ObservedIn.Any(name => Observations.TryGetValue(name, out var body) && Calls(body, t.Function) && Regex.IsMatch(body, w.Value, RegexOptions.IgnoreCase)))
                .Select(w => $"{t.Function.Code}: reads {CallClauses.Written(w.Key)}, but no test it cites calls it with the clause"))
            .ToList();
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void Every_reason_the_sweep_finds_a_call_may_be_null_is_one_its_row_declares()
    {
        // The sweep's arguments are never-null columns and literals, so each reason a call gives is its own.
        var wire = Enum.GetValues<IrNullRule>().ToDictionary(IrWireNames.Of, r => r, StringComparer.Ordinal);
        var problems = new List<string>();
        var reached = new HashSet<BuiltInFunction>();
        foreach (var form in new[] { "function", "window", "aggregate", "cast", "isnull" })
        {
            var path = Path.Combine(RepositoryPaths.Root, "tests", "Haruspex.Tests", "Snapshots", $"CatalogueSweepTests.{form}.verified.txt");
            foreach (var line in File.ReadAllLines(path))
            {
                var arrow = line.IndexOf(" -> ", StringComparison.Ordinal);
                if (arrow < 0 || CalledIn(line[..arrow]) is not { } function)
                    continue;
                reached.Add(function);
                var row = Table.Single(t => t.Function == function);
                var because = Regex.Match(line[(arrow + 4)..], @"null:(?<rules>[a-z,-]+)").Groups["rules"].Value;
                problems.AddRange(because.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Where(r => !row.MayBeNullBecause.Contains(wire[r]))
                    .Select(r => $"{line[..arrow]}: {r}, which {function.Code} doesn't declare"));
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct()));

        // The sweep reaches every function the table types, but GROUPING and GROUPING_ID, which need a GROUP BY, NEXT VALUE FOR,
        // which needs a sequence (FunctionTests.Session.cs types it from each kind of sequence), AI_GENERATE_EMBEDDINGS, which
        // needs an external model (VectorTests types it; VectorObservationTests makes one in a database of its own), UPDATE(),
        // which the server refuses outside a trigger (Update_of_a_column_is_refused_outside_a_trigger), and REGEXP_LIKE, which it
        // refuses as a value (Regexp_like_is_a_condition_refused_as_a_value).
        Assert.Empty(Table.Where(t => t.Type is not null && !reached.Contains(t.Function))
            .Select(t => t.Function.Code).Except(["aggregate.grouping", "aggregate.grouping_id", "scalar.next value for", "scalar.ai_generate_embeddings", "scalar.update", "scalar.regexp_like"]));
    }

    [Fact]
    public void A_functions_name_is_read_only_through_the_catalogue()
    {
        // One read that names nothing to type by: a user's function, called with its schema. An xml value's methods are a catalogue
        // of their own (XmlMethods), read the same way.
        const string allowed = "new ObjectName(schema.Value, call.FunctionName.Value)";
        var problems = SqlLayers
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(RepositoryPaths.Root, "src", p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadAllLines(f).Select((l, i) => (File: Path.GetFileName(f), Line: i + 1, Text: l.Trim())))
            .Where(l => l.Text.Contains("FunctionName.Value", StringComparison.Ordinal)
                && !l.Text.Contains("BuiltInFunctions.Named(", StringComparison.Ordinal) && !l.Text.Contains("F.Named(", StringComparison.Ordinal)
                && !l.Text.Contains("XmlMethods.Named(", StringComparison.Ordinal)
                && !l.Text.Contains(allowed, StringComparison.Ordinal))
            .Select(l => $"{l.File}:{l.Line}: {l.Text}")
            .ToList();
        Assert.True(problems.Count == 0, "A function's name read outside the catalogue:\n" + string.Join("\n", problems));
    }

    /// <summary>
    /// Whether a test's body calls the function in its form: a window function's name, its arguments, and <c>OVER</c> (after
    /// any <c>WITHIN GROUP</c>); any other's name and its arguments with no <c>OVER</c> after them; a keyword alone, or an operator
    /// (<c>AT TIME ZONE</c>).
    /// </summary>
    private static bool Calls(string body, BuiltInFunction function)
    {
        // The forms ScriptDom parses as nodes of their own, without parentheses.
        BuiltInFunction[] bare = [ScalarFunctions.CurrentTimestamp, ScalarFunctions.CurrentDate, ScalarFunctions.AtTimeZone, RowsetFunctions.OpenJson, ScalarFunctions.CurrentUser, ScalarFunctions.SessionUser, ScalarFunctions.SystemUser, ScalarFunctions.User];
        if (bare.Contains(function))
            return Regex.IsMatch(body, $@"\b{function.Name}\b", RegexOptions.IgnoreCase);
        if (function == ScalarFunctions.NextValueFor)
            return Regex.IsMatch(body, @"\bNEXT\s+VALUE\s+FOR\b", RegexOptions.IgnoreCase);
        if (function.Name.StartsWith("@@", StringComparison.Ordinal))
            return Regex.IsMatch(body, $@"(?<![\w@]){function.Name}(?!\w)", RegexOptions.IgnoreCase);
        return Regex.Matches(body, $@"\b{function.Name}\s*\(", RegexOptions.IgnoreCase)
            .Any(m => Windowed(body, m.Index + m.Length - 1) == (function.Form == FunctionForm.Window));
    }

    /// <summary>
    /// Whether the arguments opening at <paramref name="open"/> are followed by <c>OVER</c>, after any <c>WITHIN GROUP</c> and any
    /// <c>IGNORE NULLS</c> or <c>RESPECT NULLS</c>.
    /// </summary>
    private static bool Windowed(string body, int open)
    {
        var rest = body[(Closing(body, open) + 1)..];
        var within = Regex.Match(rest, @"^\s*WITHIN\s+GROUP\s*\(", RegexOptions.IgnoreCase);
        if (within.Success)
            rest = rest[(Closing(rest, within.Length - 1) + 1)..];
        return Regex.IsMatch(rest, @"^\s*((IGNORE|RESPECT)\s+NULLS\s+)?OVER\b", RegexOptions.IgnoreCase);
    }

    /// <summary>The index of the parenthesis that closes the one at <paramref name="open"/>, or the text's last index.</summary>
    private static int Closing(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            depth += text[i] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth == 0)
                return i;
        }

        return text.Length - 1;
    }

    /// <summary>
    /// The function an expression of the sweep is one call of, written as a call or as <c>AT TIME ZONE</c> after one operand, or null
    /// when it is anything else.
    /// </summary>
    private static BuiltInFunction? CalledIn(string expression)
    {
        if (expression is "CURRENT_TIMESTAMP" or "CURRENT_DATE" or "CURRENT_USER" or "SESSION_USER" or "SYSTEM_USER" or "USER")
            return BuiltInFunctions.Named(expression, FunctionForm.Scalar);
        if (expression.StartsWith("@@", StringComparison.Ordinal))
            return BuiltInFunctions.Named(expression, FunctionForm.Scalar);
        if (Regex.IsMatch(expression, @"^\w+ AT TIME ZONE [\w']+$"))
            return ScalarFunctions.AtTimeZone;
        var open = expression.IndexOf('(', StringComparison.Ordinal);
        if (open <= 0 || !Regex.IsMatch(expression[..open], "^[A-Z_0-9]+$"))
            return null;
        var depth = 0;
        var close = -1;
        for (var i = open; i < expression.Length && close < 0; i++)
        {
            depth += expression[i] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth == 0)
                close = i;
        }

        var rest = expression[(close + 1)..];
        if (rest.Length > 0 && !rest.StartsWith(" OVER (", StringComparison.Ordinal) && !rest.StartsWith(" WITHIN GROUP (", StringComparison.Ordinal))
            return null;
        var name = expression[..open];
        return rest.Contains(" OVER (", StringComparison.Ordinal) ? BuiltInFunctions.Named(name, FunctionForm.Window)
            : BuiltInFunctions.Named(name, FunctionForm.Aggregate) ?? BuiltInFunctions.Named(name, FunctionForm.Scalar);
    }

    /// <summary>Each test method in a source file: its name, and its body up to the brace that closes it.</summary>
    private static IEnumerable<(string Name, string Body)> Methods(string source) =>
        TestMethod().Matches(source).Select(m =>
        {
            var end = source.IndexOf("\n    }\n", m.Index, StringComparison.Ordinal);
            return (m.Groups["name"].Value, source[m.Index..(end < 0 ? source.Length : end)]);
        });

    // Between the attributes, a comment, and inside one a string that may hold a bracket ([InlineData("$.k[3]")]).
    [GeneratedRegex(@"\[(?:Fact|Theory)[^\]]*\]\s*(?:(?://[^\n]*\n|\[(?:""(?:[^""\\]|\\.)*""|[^\]""])*\])\s*)*public (?:async Task|void) (?<name>\w+)\(")]
    private static partial Regex TestMethod();
}
