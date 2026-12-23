using System.Text.RegularExpressions;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.DifferentialTests;

/// <summary>A call of a built-in function that the server takes, each argument whose type is varied in braces (<see cref="ArgumentCalls"/>).</summary>
/// <param name="Function">The function.</param>
/// <param name="Count">How many arguments it has, the braced ones and the rest.</param>
/// <param name="Text">The call.</param>
internal sealed partial record ArgumentCall(BuiltInFunction Function, int Count, string Text)
{
    /// <summary>Whether it has <c>DISTINCT</c>.</summary>
    public bool Distinct { get; init; }

    /// <summary>The call's text split at its arguments in braces: each odd element is one.</summary>
    public string[] Parts => Braces().Split(Text);

    [GeneratedRegex(@"\{((?:'[^']*'|[^}'])*)\}")]
    private static partial Regex Braces();
}
