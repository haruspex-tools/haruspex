using System.Collections.Concurrent;

namespace Haruspex.SqlServer.Model;

/// <summary>
/// The names that mean the server's own object though the database defines one of the name
/// (docs/decisions/0290-a-name-the-server-keeps-for-itself-is-never-the-project-s.md).
/// </summary>
/// <remarks>
/// <para>
/// What was observed, on SQL Server 2025 (<c>ServerNameObservationTests</c>), whichever the statement and whatever object of the name the database has:
/// </para>
/// <list type="bullet">
/// <item>One of the 38 compatibility views, or an <c>sp_</c> procedure of <c>sys</c>: the name is the server's in <c>dbo</c> and without a schema.</item>
/// <item>An <c>xp_</c> procedure or an <c>fn_</c> function of <c>sys</c>: it is the server's without a schema only, and <c>dbo.</c> means the database's.</item>
/// <item>In any other schema, the name is the database's.</item>
/// </list>
/// <para>
/// A use that the server's object doesn't fit, such as <c>EXEC dbo.sysfiles</c> or a read of <c>dbo.sp_who</c>, is refused, and doesn't reach the
/// database's either. A statement that defines or changes an object (<c>TRUNCATE</c>, <c>ALTER</c>, <c>DROP</c>, a key, an index, a trigger) means the database's
/// whatever its name, so it asks nothing of this.
/// </para>
/// <para>
/// The database's collation compares the names. The list is of SQL Server 2019, 2022 and 2025 as haruspex's authors could read them, and another version or build may have
/// a name it lacks.
/// </para>
/// </remarks>
/// <param name="names">How the database compares names.</param>
public sealed class ServerNames(NameComparison names)
{
    private const string Resource = "Haruspex.SqlServer.Model.ServerNames.txt";

    private static readonly Dictionary<string, string> Listed = Read();

    private readonly ConcurrentDictionary<string, (string Name, NameMatch Match)?> known = new(StringComparer.Ordinal);

    /// <summary>Every name of the list, in order.</summary>
    public static IReadOnlyCollection<string> All => Listed.Keys;

    /// <summary>
    /// The name of the server's that a name read, written or run is, or may be, instead of the database's; null where it surely is the database's. A
    /// match that isn't sure takes a claim away and gives none.
    /// </summary>
    /// <param name="schema">The schema as written, or null.</param>
    /// <param name="name">The name as written.</param>
    public ServerName? Taking(string? schema, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var inDbo = schema is null ? NameMatch.Same : names.Compare(schema, "dbo");
        if (inDbo == NameMatch.Different || known.GetOrAdd(name, Find) is not { } found)
            return null;
        var kind = KindOf(found.Name);

        // The server takes no trailing blank for none in a view's name, as it does in a procedure's (observed).
        if (kind == ServerNameKind.View && name.EndsWith(' '))
            return null;
        return schema is not null && kind is ServerNameKind.ExtendedProcedure or ServerNameKind.Function
            ? null
            : new ServerName(found.Name, kind, found.Match == NameMatch.Same && inDbo == NameMatch.Same);
    }

    /// <summary>The name of the server's that a name of the database in its schema is, or may be: <see cref="Taking(string?, string)"/> of it as written in full.</summary>
    /// <param name="name">The name.</param>
    public ServerName? Taking(ObjectName name) => Taking(name.Schema, name.Name);

    /// <summary>
    /// Whether a name begins as a system procedure's does, <c>sp_</c> or <c>xp_</c>, or may as the collation compares: one the list lacks may be of
    /// another version's.
    /// </summary>
    /// <param name="name">The procedure's name as written.</param>
    public bool MayBeSystemProcedure(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        name = SystemNames.Plain(name);
        // A character outside ASCII may stand for none, so the beginning may be longer than three characters.
        for (var length = 1; length <= name.Length; length++)
        {
            if (names.May(name[..length], "sp_") || names.May(name[..length], "xp_"))
                return true;
            if (length >= 3 && char.IsAscii(name[length - 1]) && name.AsSpan(0, length).IndexOfAnyExceptInRange('\0', '\x7F') < 0)
                return false;
        }

        return false;
    }

    private (string Name, NameMatch Match)? Find(string name)
    {
        // A collation may take a full-width character for the plain one or not.
        if (SystemNames.Plain(name) is var plain && plain != name)
            return Find(plain) is { } like ? (like.Name, NameMatch.Unsure) : null;
        if (Listed.TryGetValue(name, out var folded) && names.Compare(folded, name) is var match && match != NameMatch.Different)
            return (folded, match);

        // The server compares these by the collation's case alone (observed), so a name another way of comparing takes for one, as by an accent, only may be it.
        if (names.TellsAsciiNamesApart && !name.AsSpan().ContainsAnyExceptInRange('\0', '\x7F'))
            return null;
        (string, NameMatch)? may = null;
        foreach (var listed in Listed.Keys)
        {
            switch (names.Compare(listed, name))
            {
                case NameMatch.Same or NameMatch.Unsure:
                    may ??= (listed, NameMatch.Unsure);
                    break;
                case NameMatch.Different:
                    break;
            }
        }

        return may;
    }

    private static ServerNameKind KindOf(string listed) => listed[..3] switch
    {
        "sp_" => ServerNameKind.Procedure,
        "xp_" => ServerNameKind.ExtendedProcedure,
        "fn_" => ServerNameKind.Function,
        _ => ServerNameKind.View,
    };

    private static Dictionary<string, string> Read()
    {
        using var stream = typeof(ServerNames).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException("The list of the server's names is not in the assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).ToDictionary(n => n, NameComparison.Folded);
    }
}
