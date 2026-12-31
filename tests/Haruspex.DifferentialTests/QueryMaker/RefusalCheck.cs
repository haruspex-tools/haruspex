using System.Globalization;
using System.Text.RegularExpressions;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Holds what haruspex says of a module's creation to what the server does with its <c>CREATE</c>. A warning that the server
/// refuses it is a claim like any other: that it is refused, and for the error named.
/// </summary>
internal static partial class RefusalCheck
{
    /// <summary>Whether a warning's message says the server surely refuses to create the module it is about.</summary>
    public static bool Says(string message) =>
        message.Contains(" cannot be created; ", StringComparison.Ordinal) || message.StartsWith("SQL Server refuses to create the ", StringComparison.Ordinal);

    /// <param name="warnings">The messages of the warnings that say the server refuses the module (<see cref="Says"/>).</param>
    /// <param name="typed">Whether haruspex types every result of it.</param>
    /// <param name="error">The first error of the <c>CREATE</c>, or null when it succeeded.</param>
    public static Creation Of(IReadOnlyList<string> warnings, bool typed, int? error)
    {
        if (error is not { } number)
            return warnings.Count > 0 ? Creation.CreatedThoughWarned : Creation.Created;
        if (warnings.Count == 0)
            return typed ? Creation.RefusedThoughTyped : Creation.RefusedAndUnknown;
        return warnings.SelectMany(Errors).Contains(number) ? Creation.RefusedAsWarned : Creation.RefusedForAnotherError;
    }

    /// <summary>The finding a wrong claim of the creation is, by its signature and its message, or null for any other.</summary>
    public static (string Signature, string Message)? Finding(IReadOnlyList<string> warnings, int? error) =>
        Of(warnings, typed: false, error) switch
        {
            Creation.CreatedThoughWarned => ($"creation: warned of {Named(warnings)}, and created", $"SQL Server creates it, though haruspex says: {warnings[0]}"),
            Creation.RefusedForAnotherError => (string.Create(CultureInfo.InvariantCulture, $"creation: warned of {Named(warnings)}, and refused for {error}"),
                string.Create(CultureInfo.InvariantCulture, $"SQL Server refuses it for {error}, though haruspex says: {warnings[0]}")),
            _ => null,
        };

    private static string Named(IReadOnlyList<string> warnings) => string.Join(" or ", warnings.SelectMany(Errors).Distinct().Order());

    private static IEnumerable<int> Errors(string message) =>
        ErrorNumbers().Matches(message).SelectMany(m => m.Groups.Values.Skip(1)).Where(g => g.Success).Select(g => int.Parse(g.Value, CultureInfo.InvariantCulture));

    // Batches run at the server's own compatibility level, so an error given for another level isn't one it may give here. Nor is one given for 2022: the maker's tables have a column of the type json, so its server is 2025.
    [GeneratedRegex(@"\(error (?:[^,()]+ on SQL Server 2022, )?(\d+)(?: or (\d+)|, or \d+ at compatibility level \d+| on 2025)?\)")]
    private static partial Regex ErrorNumbers();
}
