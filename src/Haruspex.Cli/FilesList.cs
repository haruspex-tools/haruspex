using Haruspex.Collections;

namespace Haruspex.Cli;

/// <summary>
/// What <c>haruspex.files.json</c> holds, built only by <see cref="Of"/>: each path once, sorted ordinally, each a path
/// <c>generate</c> writes (<see cref="OutputPath"/>), so a list its schema or its reader refuses can't be built
/// (docs/decisions/0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md). Its <c>about</c> is no value of the
/// list's but the writer's constant (<see cref="OutputList"/>), so it can't be missing or empty.
/// </summary>
/// <remarks>A class, not a record, so that no <c>with</c> or copy constructor makes one without <see cref="Of"/>.</remarks>
internal sealed class FilesList
{
    private FilesList(EquatableArray<OutputPath> files)
    {
        Files = files;
    }

    /// <summary>The paths, each once, sorted ordinally, so the same files always give the same list.</summary>
    public EquatableArray<OutputPath> Files { get; }

    /// <summary>The list of <paramref name="paths"/>, in any order, a path given twice taken once.</summary>
    /// <exception cref="ArgumentException">A path is null, which nullable annotations alone don't stop.</exception>
    public static FilesList Of(IEnumerable<OutputPath> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new FilesList([.. paths.Select(p => p ?? throw new ArgumentException("A list of files can't hold a null path.", nameof(paths))).Distinct().Order()]);
    }
}
