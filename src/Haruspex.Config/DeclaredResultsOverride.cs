using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;

namespace Haruspex.Config;

/// <summary>
/// A procedure's results declared (<c>results</c>, with its <c>why</c>), for results the project can't show. A procedure need
/// not be selected, or in the project, to have them: a call of it contributes them to its caller.
/// </summary>
public sealed record DeclaredResultsOverride : ProcedureOverride
{
    /// <summary>A declaration of a procedure's results.</summary>
    /// <param name="procedure">The procedure.</param>
    /// <param name="key">The key as written.</param>
    /// <param name="name">The generated name to use, or null.</param>
    /// <param name="results">The declared results.</param>
    /// <param name="at">Where its key is written.</param>
    /// <param name="nameAt">Where its name is written, when it has one.</param>
    public DeclaredResultsOverride(ObjectName procedure, string key, string? name, ResultsDeclaration results, JsonLocation at, JsonLocation? nameAt)
        : base(procedure, key, name, at, nameAt)
    {
        Results = results;
    }

    /// <summary>The declared results.</summary>
    public ResultsDeclaration Results { get; }

    /// <summary>
    /// Where the results are declared when the SQL declares them (<see cref="ResultsAnnotations"/>): the extended property
    /// <c>haruspex.results</c>, in a script or a package, which names their file. A problem with the declaration as a whole (it
    /// agrees or disagrees with the inference, or nothing uses it) is reported there, and one inside the file in the file. Null when
    /// the config file declares them.
    /// </summary>
    public DiagnosticLocation? DeclaredAt { get; init; }

    /// <summary>
    /// How a message names the declaration when the SQL makes it: the property and the file it names
    /// (<c>dir.apply_changes's haruspex.results, in schemas/apply-changes.results.json</c>). Null when the config file declares them.
    /// </summary>
    public string? DeclaredBy { get; init; }
}
