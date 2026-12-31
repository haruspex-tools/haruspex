using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.SqlServer.Inference;

namespace Haruspex.DifferentialTests;

/// <summary>What haruspex says of objects made at random, each named by a letter and its place among them: <c>dbo.t12</c>.</summary>
internal static partial class RefusalsSaid
{
    [GeneratedRegex(@"^dbo\.(?<letter>[a-z])(?<place>\d+): .*\(error (?:[^,()]+ on SQL Server 2022, )?(?<error>\d+( or \d+)*)")]
    private static partial Regex Warning { get; }

    [GeneratedRegex(@"\b(CHECK|DEFAULT|k AS|q AS)\b")]
    private static partial Regex Expression { get; }

    /// <summary>
    /// Whether the server refuses the object as haruspex says: with an error it names, one of the few in <c>257 or 260</c>, or with any where the object holds expressions, of
    /// which another may have an error haruspex doesn't look for (docs/diagnostics/HAR2109.md).
    /// </summary>
    /// <param name="sql">What creates the object.</param>
    /// <param name="said">The error haruspex says.</param>
    /// <param name="given">The server's error, or null.</param>
    public static bool IsRight(string sql, string said, string? given) => given is not null && (said.Split(" or ").Contains(given) || Expression.IsMatch(sql));

    /// <summary>The place of each object of <paramref name="letter"/> that a warning says the server refuses, and the error it says: 2025's, where it names 2022's too, since no caller compares a statement that uses what 2022 lacks.</summary>
    /// <param name="project">The project.</param>
    /// <param name="letter">The letter its name starts with.</param>
    public static Dictionary<int, string> Of(SqlProject project, char letter) =>
        project.Infer(project.Procedures).Diagnostics.Where(d => d.Code == InferenceCodes.RefusedObject)
            .Select(d => Warning.Match(d.Message)).Where(m => m.Success && m.Groups["letter"].Value[0] == letter)
            .ToDictionary(m => int.Parse(m.Groups["place"].Value, CultureInfo.InvariantCulture), m => m.Groups["error"].Value);
}
