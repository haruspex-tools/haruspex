namespace Haruspex.SqlServer.Model;

/// <summary>
/// Whether a name written in a call may be a system procedure's, or a parameter's of one. A collation of the server's compares them, which
/// no source records, and most take full-width letters for the plain ones (observed: RenamedObjectObservationTests).
/// </summary>
public static class SystemNames
{
    /// <summary>Whether <paramref name="written"/> may be <paramref name="name"/>: for what takes a claim away, never for what gives one.</summary>
    /// <param name="written">The name as the call writes it.</param>
    /// <param name="name">The procedure's or parameter's own, in ASCII.</param>
    public static bool May(string written, string name)
    {
        ArgumentNullException.ThrowIfNull(written);
        // Full-width characters are made plain first, or a name all in them may be any other as long.
        return NameComparison.Server.May(string.Concat(written.Select(c => c is >= '\uFF01' and <= '\uFF5E' ? (char)(c - '\uFF01' + '!') : c)), name);
    }
}
