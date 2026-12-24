using Haruspex.Diagnostics;

namespace Haruspex.Cli;

/// <summary>
/// The config file a run reads, read once (<see cref="RunRequest.ConfigFile"/>). It is kept by what decides the reading, so a copy of a
/// request that names another file reads that one.
/// </summary>
internal sealed class ConfigOnce : IEquatable<ConfigOnce>
{
    private readonly Dictionary<(string? Config, string WorkingDirectory, bool ReadsDocuments), Outcome<ModuleRun.Settings>> read = [];

    /// <summary>What <paramref name="read"/> gave for the request the first time it was asked.</summary>
    public Outcome<ModuleRun.Settings> Of(RunRequest request, Func<RunRequest, Outcome<ModuleRun.Settings>> read)
    {
        var key = (request.Config, request.WorkingDirectory, request.ReadsDocuments);
        if (!this.read.TryGetValue(key, out var outcome))
            this.read.Add(key, outcome = read(request));
        return outcome;
    }

    /// <summary>Always equal: what has been read so far is no part of what a request asks, so two requests are equal without it.</summary>
    public bool Equals(ConfigOnce? other) => other is not null;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as ConfigOnce);

    /// <inheritdoc/>
    public override int GetHashCode() => 0;
}
