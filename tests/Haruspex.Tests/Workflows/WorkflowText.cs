using System.Text.RegularExpressions;

namespace Haruspex.Tests.Workflows;

/// <summary>
/// Reads what the tests of the workflows hold them to from a workflow file's text: the permissions each job asks for, and each
/// job's <c>needs</c>, <c>if</c> and <c>run</c> lines. actionlint and zizmor check that a workflow is correct and safe in
/// general; these say what this repository's workflows must do, which neither knows. A form the reader doesn't take is reported
/// rather than skipped, so that a test fails rather than passing what it can't read.
/// </summary>
internal static partial class WorkflowText
{
    /// <summary>
    /// Every permission the workflow names, with its job (empty at the top level) and its level, from the file's text. A
    /// <c>permissions:</c> line in any other form than a block below it or <c>{}</c> (<c>write-all</c>, a flow mapping) is not read
    /// but given as a permission of its own whose level says so.
    /// </summary>
    public static List<(string Job, string Name, string Level)> Permissions(string workflow)
    {
        var found = new List<(string, string, string)>();
        var job = "";
        var block = "";
        var indent = -1;
        foreach (var line in workflow.ReplaceLineEndings("\n").Split('\n'))
        {
            if (JobLine().Match(line) is { Success: true } j && block == "jobs")
            {
                job = j.Groups["job"].Value;
                indent = -1;
            }
            else if (TopLine().Match(line) is { Success: true } top)
            {
                block = top.Groups["key"].Value;
                job = "";
                indent = -1;
            }

            if (PermissionsLine().Match(line) is { Success: true } p)
            {
                indent = p.Groups["indent"].Length;
                continue;
            }

            if (AnyPermissionsLine().IsMatch(line))
            {
                found.Add((job, "permissions", "not read: write each permission on a line of its own, under permissions:"));
                indent = -1;
                continue;
            }

            if (indent >= 0 && EntryLine().Match(line) is { Success: true } e && e.Groups["indent"].Length > indent)
                found.Add((job, e.Groups["name"].Value, e.Groups["level"].Value));
            else if (indent >= 0 && line.Trim().Length > 0)
                indent = -1;
        }

        return found;
    }

    /// <summary>
    /// Each job's own lines, by its name: what lies between <c>  name:</c> under <c>jobs:</c> and the next job, so that a test can
    /// look at one job's <c>needs</c>, <c>if</c> and steps without another's.
    /// </summary>
    public static Dictionary<string, string> Jobs(string workflow)
    {
        var jobs = new Dictionary<string, string>(StringComparer.Ordinal);
        string? job = null;
        var inJobs = false;
        var body = new List<string>();
        foreach (var line in workflow.ReplaceLineEndings("\n").Split('\n'))
        {
            if (TopLine().Match(line) is { Success: true } top)
            {
                Close();
                inJobs = top.Groups["key"].Value == "jobs";
                continue;
            }

            if (inJobs && JobLine().Match(line) is { Success: true } j)
            {
                Close();
                job = j.Groups["job"].Value;
                continue;
            }

            if (job is not null)
                body.Add(line);
        }

        Close();
        return jobs;

        void Close()
        {
            if (job is not null)
                jobs[job] = string.Join('\n', body);
            job = null;
            body.Clear();
        }
    }

    /// <summary>The jobs a job's <c>needs:</c> names, written as one name or a list on its line; none when it has no such line.</summary>
    public static IReadOnlyList<string> Needs(string job) =>
        NeedsLine().Match(job) is { Success: true } m
            ? m.Groups["needs"].Value.Trim('[', ']', ' ').Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            : [];

    /// <summary>A job's own <c>if:</c> condition, the one at the job's level, not a step's; empty when it has none.</summary>
    public static string Condition(string job) => JobIfLine().Match(job) is { Success: true } m ? m.Groups["if"].Value.Trim() : "";

    [GeneratedRegex(@"^(?<key>[a-z-]+):")]
    private static partial Regex TopLine();

    [GeneratedRegex(@"^  (?<job>[a-z-]+):\s*$")]
    private static partial Regex JobLine();

    [GeneratedRegex(@"^(?<indent>\s*)permissions:\s*(\{\})?\s*(#.*)?$")]
    private static partial Regex PermissionsLine();

    [GeneratedRegex(@"^\s*permissions:")]
    private static partial Regex AnyPermissionsLine();

    [GeneratedRegex(@"^(?<indent>\s+)(?<name>[a-z-]+):\s*(?<level>read|write|none)\s*(#.*)?$")]
    private static partial Regex EntryLine();

    [GeneratedRegex(@"^    needs:\s*(?<needs>[^#\n]+)", RegexOptions.Multiline)]
    private static partial Regex NeedsLine();

    [GeneratedRegex(@"^    if:\s*(?<if>[^#\n]+)", RegexOptions.Multiline)]
    private static partial Regex JobIfLine();
}
