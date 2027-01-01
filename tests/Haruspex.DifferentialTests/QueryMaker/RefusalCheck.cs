using System.Globalization;
using System.Text.RegularExpressions;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Holds what haruspex says of a module's creation to what the server does with its <c>CREATE</c>. A warning that the server
/// refuses it is a claim like any other: that it is refused, and that the error named is the one of what it names (docs/decisions/0305).
/// </summary>
internal static partial class RefusalCheck
{
    private const string RefusedFor = ", and refused for ";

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
        return warnings.Any(w => w.Contains(", or another for the same values)", StringComparison.Ordinal)) || Names(warnings, number) ? Creation.RefusedAsWarned : Creation.RefusedForAnotherError;
    }

    /// <summary>The finding a wrong claim of the creation is, by its signature and its message, or null for any other.</summary>
    public static (string Signature, string Message)? Finding(IReadOnlyList<string> warnings, int? error) =>
        Of(warnings, typed: false, error) switch
        {
            Creation.CreatedThoughWarned => ($"creation: warned of {Named(warnings)}, and created", $"SQL Server creates it, though haruspex says: {warnings[0]}"),
            Creation.RefusedForAnotherError => (string.Create(CultureInfo.InvariantCulture, $"creation: warned of {Named(warnings)}{RefusedFor}{error}"),
                string.Create(CultureInfo.InvariantCulture, $"SQL Server refuses it for {error}, though haruspex says: {warnings[0]}")),
            _ => null,
        };

    /// <summary>Whether a finding is of a module refused for another error than the one named, which two faults of one module may be too.</summary>
    /// <param name="signature">The finding's signature.</param>
    public static bool IsOfAnotherError(string signature) => signature.Contains(RefusedFor, StringComparison.Ordinal);

    /// <summary>Whether two findings are one claim: the same error named, whatever the server gives in its place.</summary>
    /// <param name="signature">A finding's signature.</param>
    /// <param name="other">Another's.</param>
    public static bool IsSame(string signature, string other) =>
        IsOfAnotherError(signature) ? IsOfAnotherError(other) && Claim(signature) == Claim(other) : signature == other;

    /// <summary>
    /// Whether a module that the server refuses with another error than the one named has two faults, as two smaller ones show: one that both give the error named for, and one that the server
    /// still gives its own for, and haruspex no longer gives the error named. With neither or one of them the error named may be wrong for the fault itself.
    /// </summary>
    /// <param name="warnings">The messages of the module's warnings.</param>
    /// <param name="error">The server's first error.</param>
    /// <param name="smaller">The module's forms one step smaller, each judged as it is asked for: its warnings and the server's first error.</param>
    public static async Task<bool> HasTwoFaultsAsync(IReadOnlyList<string> warnings, int error, IAsyncEnumerable<(IReadOnlyList<string> Warnings, int? Error)> smaller)
    {
        var named = warnings.SelectMany(Errors).ToHashSet();
        var (ofTheOneNamed, ofTheOther) = (false, false);
        await foreach (var (said, given) in smaller.ConfigureAwait(false))
        {
            var isNamed = said.SelectMany(Errors).Any(named.Contains);
            ofTheOneNamed |= isNamed && given is { } number && named.Contains(number) && Names(said, number);
            ofTheOther |= !isNamed && given == error;
            if (ofTheOneNamed && ofTheOther)
                return true;
        }

        return false;
    }

    private static string Claim(string signature) => signature[..signature.IndexOf(RefusedFor, StringComparison.Ordinal)];

    private static bool Names(IReadOnlyList<string> warnings, int number) => warnings.SelectMany(Errors).Contains(number);

    private static string Named(IReadOnlyList<string> warnings) => string.Join(" or ", warnings.SelectMany(Errors).Distinct().Order());

    private static IEnumerable<int> Errors(string message) =>
        ErrorNumbers().Matches(message).SelectMany(m => m.Groups.Values.Skip(1)).Where(g => g.Success).Select(g => int.Parse(g.Value, CultureInfo.InvariantCulture));

    // Batches run at the server's own compatibility level, so an error given for another level isn't one it may give here. Nor is one given for 2022: the maker's tables have a column of the type json, so its server is 2025.
    [GeneratedRegex(@"\(error (?:[^,()]+ on SQL Server 2022, )?(\d+)(?: or (\d+)|, or \d+ at compatibility level \d+| on 2025|, or another for the same values)?\)")]
    private static partial Regex ErrorNumbers();
}
