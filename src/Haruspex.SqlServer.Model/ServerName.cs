namespace Haruspex.SqlServer.Model;

/// <summary>A name of the server's that a written name is, or may be.</summary>
/// <param name="Name">The server's name.</param>
/// <param name="Kind">What it names.</param>
/// <param name="IsSure">Whether the collation surely takes the written name for it, and the written schema for <c>dbo</c>.</param>
public sealed record ServerName(string Name, ServerNameKind Kind, bool IsSure)
{
    /// <summary>Why a name read, written or called as a function means no object of the project's.</summary>
    /// <param name="written">The name as written.</param>
    public string Why(string written)
    {
        var own = Kind switch
        {
            ServerNameKind.View => $"view {Name}",
            ServerNameKind.Function => $"function {Name}",
            ServerNameKind.Procedure or ServerNameKind.ExtendedProcedure => $"procedure {Name}",
        };
        return IsSure
            ? $"{written} is SQL Server's own {own}, whatever the project defines by that name."
            : $"{written} may be SQL Server's own {own}, whatever the project defines by that name: which depends on how the database compares names.";
    }
}
