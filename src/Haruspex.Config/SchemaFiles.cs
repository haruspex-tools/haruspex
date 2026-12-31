using System.Security.Cryptography;
using Haruspex.Diagnostics;

namespace Haruspex.Config;

/// <summary>
/// The schema files a config file's declarations read, each read and parsed once, with the SHA-256 of its bytes: a column's
/// declaration records the hash of every file it read, so that a change to one is a change to the IR
/// (docs/decisions/0093-a-column-s-json-is-part-of-its-type-completed-by-the-config.md).
/// </summary>
/// <param name="directory">The config file's folder, which the IR writes a file's path relative to.</param>
/// <param name="problems">Where a file that can't be read or parsed is reported, once.</param>
internal sealed class SchemaFiles(string directory, List<Diagnostic> problems)
{
    private readonly Dictionary<string, (SchemaDocument? Document, string? Sha256)> read = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether a path may name a file: it holds no NUL character, which .NET's path code refuses by throwing, on every platform. Any other character a
    /// platform doesn't allow gives an error where the file is read.
    /// </summary>
    public static bool MayName(string path) => !path.Contains('\0', StringComparison.Ordinal);

    /// <summary>A path or a reference as a message shows it: a NUL character as JSON escapes it.</summary>
    public static string Shown(string path) => path.Replace("\0", "\\u0000", StringComparison.Ordinal);

    /// <summary>
    /// The file at <paramref name="path"/>, read and parsed, or null when it can't be (reported once, at
    /// <paramref name="location"/>, the place that named it first) or may not be (<see cref="OnShare"/>, reported at each place).
    /// </summary>
    /// <param name="folder">The folder <paramref name="path"/> is relative to.</param>
    /// <param name="path">The path, with any escapes of a URI taken out.</param>
    /// <param name="location">What names the file.</param>
    /// <param name="named">The path as written there, for the message.</param>
    /// <param name="byUser">Whether the config file names it, and not the SQL or a file either refers to: only then is a share looked at.</param>
    public SchemaDocument? Load(string folder, string path, DiagnosticLocation location, string named, bool byUser)
    {
        if (!byUser && SharePath.Is(path))
        {
            problems.Add(ConfigCodes.ForeignReference.At(location, OnShare(named)));
            return null;
        }

        if (!MayName(path))
        {
            problems.Add(ConfigCodes.Unreadable.At(location, $"cannot read the schema {Shown(named)}: a path can't hold a NUL character."));
            return null;
        }

        var fullPath = Path.GetFullPath(Path.Combine(folder, path));
        if (read.TryGetValue(fullPath, out var known))
            return known.Document;
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(fullPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problems.Add(ConfigCodes.Unreadable.At(location, $"cannot read the schema {named}: {e.Message}"));
            read[fullPath] = (null, null);
            return null;
        }

        var parsed = ConfigJson.Parse(bytes, fullPath);
        problems.AddRange(parsed.Diagnostics);
        var document = parsed is Succeeded<JsonValue> { Value: var root } ? new SchemaDocument(fullPath, root, "") : null;
        read[fullPath] = (document, Convert.ToHexStringLower(SHA256.HashData(Text(bytes))));
        return document;
    }

    /// <summary>
    /// The file at <paramref name="fullPath"/> as <see cref="Load"/> gives it, for a question whose answer needs no report: null, with nothing
    /// said and nothing kept, when it can't be read, has a problem, or is on a share.
    /// </summary>
    public SchemaDocument? Peek(string fullPath)
    {
        if (SharePath.Is(fullPath))
            return null;
        if (read.TryGetValue(fullPath, out var known))
            return known.Document;
        try
        {
            var bytes = File.ReadAllBytes(fullPath);
            if (ConfigJson.Parse(bytes, fullPath) is not Succeeded<JsonValue> { Value: var root, Diagnostics.Count: 0 })
                return null;
            var document = new SchemaDocument(fullPath, root, "");
            read[fullPath] = (document, Convert.ToHexStringLower(SHA256.HashData(Text(bytes))));
            return document;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Why a path to a share or a device (<see cref="SharePath"/>) is refused where a file or the SQL names it: whoever wrote that may be
    /// anyone, and looking there contacts the server. One the config file names is the user's own, and is read.
    /// </summary>
    private static string OnShare(string location) =>
        $"refers to {location}, which names a share or a device: haruspex looks there only where the config file or the command line names it, so keep a copy with your own files and refer to that.";

    /// <summary>
    /// A file's bytes as the hash reads them: without a UTF-8 byte order mark, and with each CRLF and each lone CR as LF. The same
    /// schema checked out on Windows, where git may write CRLF, and elsewhere then gives the same hash, so the IR is the same.
    /// </summary>
    internal static byte[] Text(byte[] bytes)
    {
        var start = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0;
        var text = new List<byte>(bytes.Length);
        for (var i = start; i < bytes.Length; i++)
        {
            if (bytes[i] != (byte)'\r')
                text.Add(bytes[i]);
            else if (i + 1 >= bytes.Length || bytes[i + 1] != (byte)'\n')
                text.Add((byte)'\n');
        }

        return [.. text];
    }

    /// <summary>The file at <paramref name="fullPath"/> as it was read, or null when it wasn't, or couldn't be.</summary>
    public SchemaDocument? Loaded(string fullPath) => read.TryGetValue(fullPath, out var known) ? known.Document : null;

    /// <summary>The SHA-256 of a file read, of its text with LF line endings and no byte order mark, as 64 lower-case hexadecimal digits.</summary>
    public string Sha256(string fullPath) => read[fullPath].Sha256 ?? throw new InvalidOperationException($"{fullPath} was not read.");

    /// <summary>A file's path as the IR writes it: relative to the config file's folder, with <c>/</c> between folders.</summary>
    public string Relative(string fullPath) => Path.GetRelativePath(directory, fullPath).Replace('\\', '/');
}
