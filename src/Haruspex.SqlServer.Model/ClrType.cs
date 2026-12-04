using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>
/// A type whose values come from .NET code (<c>CREATE TYPE … EXTERNAL NAME</c>). It is recorded so that an unqualified type
/// name that could mean it is not resolved to an alias type of the same name in another schema, and with the assembly and class
/// its values come from, so that the IR can say two databases' types are the same (0.48).
/// </summary>
/// <param name="Name">Its name.</param>
/// <param name="Span">Where its declaration is.</param>
public sealed record ClrType(ObjectName Name, SourceSpan Span) : UserType(Name, Span)
{
    /// <summary>The assembly its values come from, as the database names it; null when the source doesn't say.</summary>
    public string? Assembly { get; init; }

    /// <summary>The class in the assembly that implements it, with its namespace (<c>Geo.Point</c>); null when the source doesn't say.</summary>
    public string? Class { get; init; }
}
