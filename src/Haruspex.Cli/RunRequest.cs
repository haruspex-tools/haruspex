using Haruspex.Collections;
using Haruspex.Config;
using Haruspex.Ir;

namespace Haruspex.Cli;

/// <summary>What <c>haruspex generate</c> or <c>haruspex check</c> was asked for one module, as the command line gave it.</summary>
/// <param name="Sources">
/// The folder of <c>.sql</c> files, the project file or the DACPAC, or several folders, as given; empty to take the config file's
/// <c>source</c>.
/// </param>
/// <param name="Config">The config file, as given or as <c>--all</c> found it, or null to look for one.</param>
/// <param name="Include">The <c>--include</c> patterns, as given.</param>
/// <param name="Out">The folder <c>--out</c> names, as given, or null to take the config file's <c>out</c>.</param>
/// <param name="WorkingDirectory">Where relative paths start, and the config file is looked for.</param>
internal sealed record RunRequest(EquatableArray<string> Sources, string? Config, EquatableArray<string> Include, string? Out, string WorkingDirectory)
{
    /// <summary>The baseline <c>--baseline</c> names, as given, or null to take the config file's <c>baseline</c>, if any.</summary>
    public string? Baseline { get; init; }

    /// <summary>
    /// The build of haruspex that runs, which each document it infers names as its writer (<see cref="IrSource.WrittenBy"/>): the
    /// terminal's (<see cref="Terminal.Build"/>), so that a test fixes it as it fixes the version the command says.
    /// </summary>
    public required IrBuild Build { get; init; }

    /// <summary>The schemas the files a run writes are checked against before they are written: the terminal's (<see cref="Terminal.Schemas"/>).</summary>
    public OwnSchemas Schemas { get; init; } = OwnSchemas.Published;

    /// <summary>The names the config file is still read under, though replaced: the terminal's (<see cref="Terminal.Deprecations"/>).</summary>
    public Deprecations Deprecations { get; init; } = Deprecations.Shipped;

    /// <summary>
    /// Whether the config file's services have their OpenAPI documents read, and fetched where one is a URL: a run that infers needs
    /// them. <c>explain</c> doesn't, so it never waits on a service, nor fails where one is stopped.
    /// </summary>
    public bool ReadsDocuments { get; init; } = true;

    /// <summary>
    /// The config file as this request, or a copy of it, first read it. A run asks for it several times (for the folder it writes, for
    /// the run itself, and again for a baseline given as its source), and reading it again would fetch each service's document again,
    /// which may have changed between the two. A copy made by <c>with</c> shares it.
    /// </summary>
    public ConfigOnce ConfigFile { get; } = new();

    /// <summary>Whether <c>--fit-only</c> asks <c>check</c> for the fit with the baseline alone, without the output folder.</summary>
    public bool FitOnly { get; init; }

    /// <summary>A path given on the command line, made full against the working directory.</summary>
    public string Resolve(string path) => Path.GetFullPath(Path.Combine(WorkingDirectory, path));
}
