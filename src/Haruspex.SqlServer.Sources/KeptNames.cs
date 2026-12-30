using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// Finds each object in <c>dbo</c> whose name SQL Server keeps for one of its own (<see cref="ServerNames"/>), each a warning (HAR1029), whether or
/// not anything names it. A name that is the server's only without a schema gets none, since <c>dbo.</c> means the project's.
/// </summary>
public static class KeptNames
{
    /// <summary>A warning at each such object, in source order.</summary>
    /// <param name="model">The model that types are inferred from: with the collations the config file declares, since those say which names match.</param>
    public static IEnumerable<Diagnostic> In(DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        IEnumerable<SchemaObject> objects = [.. model.Tables, .. model.Views, .. model.Synonyms, .. model.Functions, .. model.Procedures];
        return
        [
            .. from named in objects.OrderBy(o => o.Span, SourceSpan.InSourceOrder)
               let kept = model.ServerNames.Taking(named.Name)
               where kept is not null
               select SourceCodes.ServersName.At(named.Span.Start, Message(named, kept)),
        ];
    }

    private static string Message(SchemaObject named, ServerName kept)
    {
        var name = named.Name;
        var use = named switch
        {
            Procedure => "run",
            Function => "called",
            _ => "read",
        };
        var why = kept.Kind == ServerNameKind.View
            ? $"SQL Server uses its own view {kept.Name} by this name"
            : $"SQL Server has a procedure of its own named {kept.Name}, in some versions or all, and looks for that one by this name";
        var effect = named switch
        {
            Procedure when kept.IsSure => $"so {name} can't be {use}. It has no schemas and no function",
            Procedure => $"so {name} may not be what a call runs, which depends on how the database compares names. Its parameters and results have no type",
            _ when kept.IsSure => $"so {name} can't be {use}. What names it has no type",
            _ => $"so {name} may not be what is {use}, which depends on how the database compares names. What names it has no type",
        };
        return $"{why}, {effect}. Rename it, or move it to another schema.";
    }
}
