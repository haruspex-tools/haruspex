using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// A wrong claim the query maker found, kept as one script in <c>cases/</c>: a header, the schema, the rows, the procedure and its
/// call, as a finding prints it (<see cref="Finding.Script"/>). An open case is one haruspex still gets wrong; a fixed one guards
/// its fix. The suite replays each (<see cref="CaseReplay"/>), so an open case that starts passing can't stay on the list.
/// </summary>
/// <param name="Name">The file's name, without its extension.</param>
/// <param name="Claim">The claim broken, as <see cref="Batch.Signature"/> or <see cref="Batch.TypeDifferences"/> writes it.</param>
/// <param name="IsOpen">Whether haruspex still makes the claim.</param>
/// <param name="Reason">Why the claim is wrong.</param>
/// <param name="Server">What SQL Server gives instead.</param>
/// <param name="Schema">The batches that make the schema, as haruspex reads them.</param>
/// <param name="Rows">The batch that inserts the rows, or an empty text.</param>
/// <param name="Create">The procedure's <c>CREATE PROCEDURE</c>.</param>
/// <param name="Call">The <c>EXEC</c> that breaks the claim.</param>
/// <param name="Script">The whole script.</param>
internal sealed partial record KnownCase(
    string Name, string Claim, bool IsOpen, string Reason, string Server, string Schema, string Rows, string Create, string Call, string Script)
{
    /// <summary>Whether the callers' options are declared to haruspex (<see cref="CallerSession"/>); a header without the line says they aren't.</summary>
    public bool Declared { get; init; }

    public static string Folder => Path.Combine(RepositoryPaths.Root, "tests", "Haruspex.DifferentialTests", "QueryMaker", "cases");

    public static IReadOnlyList<KnownCase> All { get; } =
        [.. Directory.EnumerateFiles(Folder, "*.sql").Order(StringComparer.Ordinal).Select(f => Parse(Path.GetFileNameWithoutExtension(f), File.ReadAllText(f)))];

    /// <summary>The procedure's name.</summary>
    public string Procedure => CreatedName().Match(Create).Groups[1].Value;

    /// <exception cref="FormatException">The script has no claim, reason or answer in its header, another status, or not the batches a case has.</exception>
    public static KnownCase Parse(string name, string script)
    {
        script = script.ReplaceLineEndings("\n");
        string Header(string key) =>
            Regex.Match(script, $"^-- {key}:[ ]*(\\S.*)$", RegexOptions.Multiline) is { Success: true } line
                ? line.Groups[1].Value.TrimEnd()
                : throw new FormatException($"The case {name} has no '-- {key}:' with something after it.");
        var status = Header("status");
        if (status is not ("open" or "fixed"))
            throw new FormatException($"The case {name} has the status '{status}': it must be open or fixed.");

        var batches = Deployer.Batches(script).ToList();
        var create = batches.FindIndex(b => CreatedName().IsMatch(b));
        if (create < 1 || create != batches.Count - 2)
            throw new FormatException($"The case {name} must end with its CREATE PROCEDURE and then its EXEC, each a batch of its own.");
        var before = batches.Take(create).ToList();
        var rows = before.Where(b => b.TrimStart().StartsWith("INSERT ", StringComparison.Ordinal)).ToList();
        return new KnownCase(
            name, Header("claim"), status == "open", Header("reason"), Header("server"),
            string.Join("GO\n", before.Except(rows)), string.Join("\n", rows), batches[create].TrimStart('\n'), batches[^1].Trim(), script)
        {
            Declared = script.Contains("\n-- session: declared\n", StringComparison.Ordinal),
        };
    }

    [GeneratedRegex(@"^CREATE PROCEDURE (\S+)", RegexOptions.Multiline)]
    private static partial Regex CreatedName();
}
