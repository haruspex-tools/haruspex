using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>
/// A trigger on the database or on the server: a DDL trigger, which fires for the statements that define objects, or a logon
/// trigger, which fires for none of them. It is the database's or the server's, not a schema's, so its name has one part and it is
/// no <see cref="Module"/>.
/// </summary>
/// <remarks>
/// Every one a source defines is kept, a disabled one too, since what enables it again may run anywhere, and one
/// <c>ON ALL SERVER</c>, which a project may hold and a package extracted from a database never does. One the source doesn't have
/// isn't accounted for (docs/decisions/0216-a-ddl-trigger-counts-where-the-project-has-it.md).
/// </remarks>
/// <param name="Name">Its name.</param>
/// <param name="Span">Where its definition is.</param>
/// <param name="OnServer">Whether it is <c>ON ALL SERVER</c>, rather than <c>ON DATABASE</c>.</param>
/// <param name="Events">Which of the events haruspex follows it fires for.</param>
/// <param name="Body">What it runs.</param>
public sealed record DdlTrigger(string Name, SourceSpan Span, bool OnServer, DdlEvents Events, ModuleBody Body)
{
    /// <summary>Whether its body, or part of it, runs as anyone but the caller (<see cref="Module.RunsAsAnother"/>).</summary>
    public bool RunsAsAnother { get; init; }
}
