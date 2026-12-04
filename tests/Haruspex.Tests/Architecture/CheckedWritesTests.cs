using Haruspex.Cli;

namespace Haruspex.Tests.Architecture;

/// <summary>
/// No file is written that hasn't been checked against its schema (docs/decisions/0164-every-file-haruspex-writes-is-checked-against-its-schema.md),
/// held by the compiled code rather than by care: every method of a shipped assembly that writes a file also asks
/// <see cref="OwnSchemas.Refusal"/> first, and so do the two that write JSON with a schema to standard output, the report and
/// <c>explain</c>'s. A new path that
/// writes the IR, a config file, a report or a list of files without the check fails here, as does any other new write, which
/// must then say why it needs no check.
/// </summary>
public class CheckedWritesTests
{
    /// <summary>
    /// The framework's members that write a file's contents. Moving or replacing a file (<c>File.Move</c>, <c>File.Replace</c>) isn't
    /// among them: it puts in place a file written, and so checked, before.
    /// </summary>
    private static readonly string[] FileWrites =
    [
        "System.IO.File.WriteAllText", "System.IO.File.WriteAllTextAsync", "System.IO.File.WriteAllBytes", "System.IO.File.WriteAllBytesAsync",
        "System.IO.File.WriteAllLines", "System.IO.File.WriteAllLinesAsync", "System.IO.File.AppendAllText", "System.IO.File.AppendAllTextAsync",
        "System.IO.File.AppendAllLines", "System.IO.File.AppendAllLinesAsync", "System.IO.File.AppendText", "System.IO.File.Create",
        "System.IO.File.CreateText", "System.IO.File.Open", "System.IO.File.OpenWrite", "System.IO.File.OpenHandle", "System.IO.File.Copy",
        "System.IO.FileInfo.Create", "System.IO.FileInfo.CreateText", "System.IO.FileInfo.Open", "System.IO.FileInfo.OpenWrite",
        "System.IO.FileInfo.AppendText", "System.IO.FileInfo.CopyTo", "System.IO.FileStream..ctor", "System.IO.StreamWriter..ctor",
    ];

    /// <summary>The check every writer asks first.</summary>
    private const string Check = "OwnSchemas.Refusal";

    /// <summary>
    /// Methods that use a member above and need no check, each with why. Every file haruspex writes is one of the four that have a
    /// schema, or an emitted module written beside the IR by the method that checks the IR.
    /// </summary>
    private static readonly Dictionary<string, string> Unchecked = new(StringComparer.Ordinal)
    {
        ["Program.Utf8"] = "Wraps standard output and standard error in UTF-8 writers: it opens no file. The documents with a schema written there, the JSON report and explain's JSON, are checked by JsonReport.Write and ExplainWriter.Json (the tests below).",
    };

    /// <summary>The assemblies the command ships: every one of haruspex's beside the tests, but the tests' own and the analysers'.</summary>
    private static IEnumerable<string> Shipped() =>
        Directory.GetFiles(AppContext.BaseDirectory, "Haruspex.*.dll")
            .Where(f => Path.GetFileNameWithoutExtension(f) is not ("Haruspex.Tests" or "Haruspex.Analysers"))
            .Append(typeof(HaruspexCli).Assembly.Location)
            .Distinct(StringComparer.Ordinal);

    [Fact]
    public void Every_method_that_writes_a_file_checks_it_against_its_schema_first()
    {
        var found = Shipped().SelectMany(a => Writers(a, _ => true)).ToList();
        var unlisted = found.Where(m => !Unchecked.ContainsKey(m)).ToList();
        var stale = Unchecked.Keys.Where(m => !found.Contains(m)).ToList();

        Assert.True(unlisted.Count == 0, $"These methods write a file without asking {Check} first:\n{string.Join("\n", unlisted)}");
        Assert.True(stale.Count == 0, $"Listed as writing a file with no check, but no longer do:\n{string.Join("\n", stale)}");
    }

    [Fact]
    public void The_method_that_writes_the_json_report_checks_it_against_its_schema_first() =>
        Assert.Contains($"JsonReport.Write: {Check}", MemberReads.Own(typeof(HaruspexCli).Assembly.Location, t => t.StartsWith("JsonReport", StringComparison.Ordinal)));

    [Fact]
    public void The_method_that_writes_explain_s_json_checks_it_against_its_schema_first() =>
        Assert.Contains($"ExplainWriter.Json: {Check}", MemberReads.Own(typeof(HaruspexCli).Assembly.Location, t => t.StartsWith("ExplainWriter", StringComparison.Ordinal)));

    [Fact]
    public void The_check_finds_a_write_without_the_schemas_in_a_method_a_lambda_and_a_local_function()
    {
        // So that the check can't pass by seeing nothing: each place a compiler puts code writes once, and one method checks first.
        var found = Writers(typeof(CheckedWritesTests).Assembly.Location, t => t.StartsWith(nameof(PlantedWrites), StringComparison.Ordinal)).ToList();

        Assert.Equal(["PlantedWrites.InALambda", "PlantedWrites.InALocalFunction", "PlantedWrites.Unchecked"], found);
    }

    /// <summary>The methods of <paramref name="assembly"/> whose types <paramref name="types"/> takes that write a file and don't ask <see cref="Check"/>.</summary>
    private static IEnumerable<string> Writers(string assembly, Func<string, bool> types)
    {
        var calls = MemberReads.Of(assembly, types).Concat(MemberReads.Own(assembly, types)).ToList();
        var checking = calls.Where(c => c.EndsWith(Check, StringComparison.Ordinal)).Select(Method).ToHashSet(StringComparer.Ordinal);
        return calls
            .Where(c => FileWrites.Any(w => c.EndsWith(": " + w, StringComparison.Ordinal)))
            .Select(Method)
            .Where(m => !checking.Contains(m))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
    }

    private static string Method(string call) => call[..call.IndexOf(':', StringComparison.Ordinal)];
}
