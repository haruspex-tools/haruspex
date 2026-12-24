namespace Haruspex.Diagnostics;

/// <summary>
/// Whether a path names a share or a device, by its text. haruspex looks at such a path only where the user names it, on the command
/// line or in the config file: one a package records, a schema or an OpenAPI document refers to, or an extended property in the SQL
/// gives is refused.
/// </summary>
/// <remarks>
/// <para>
/// On Windows, asking whether a file on a share exists connects to the share's host, and Windows offers that host the user's
/// credentials. A path recorded in a package is written by whoever built it, where no one sees it without unzipping the
/// package, and packages are followed transitively, a NuGet package's included; a schema may be copied from anywhere. So following one
/// would let a stranger's file choose a host for haruspex to contact, against <c>SECURITY.md</c>'s promise that it follows no
/// path to a share the user didn't name. A device path may also name a share (<c>\\?\UNC\…</c>), or something that isn't a file at
/// all, such as a pipe.
/// </para>
/// <para>
/// The two beginnings are the ones .NET's own path code treats as other than a drive or a folder, its <c>IsUnc</c> and
/// <c>IsDevice</c> (which takes <c>\??\</c> only as written, with backslashes): so the rule is complete for the paths .NET
/// hands to Windows. Every other path is a drive path, rooted or relative, or relative to the drive in use; observed
/// on Windows, <c>/??/…</c>, <c>\??/…</c> and a path with a leading space are local.
/// </para>
/// <para>
/// The test is on the text, the same on every platform, so that the rule can be tested anywhere and a file gives the same answer
/// everywhere. Elsewhere <c>//host/share</c> is the local folder <c>/host/share</c>, and refusing it costs only a path that is almost
/// never meant so. A project file can't reach a share this way: each path it gives is joined to its own folder.
/// </para>
/// </remarks>
public static class SharePath
{
    /// <summary>
    /// Whether <paramref name="path"/> begins the way .NET on Windows recognises a share or a device: with two separators,
    /// of either kind (<c>\\host\share\…</c>, <c>//host/share/…</c>, <c>\\?\UNC\…</c>, <c>\\?\C:\…</c>, <c>\\.\pipe\…</c>), or with
    /// <c>\??\</c>, the NT object manager's own prefix (<c>\??\UNC\host\share\…</c>, <c>\??\GLOBALROOT\Device\Mup\…</c>).
    /// </summary>
    /// <param name="path">A path as written, with any escapes of a URI taken out.</param>
    public static bool Is(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return (path.Length >= 2 && (path[0] is '\\' or '/') && (path[1] is '\\' or '/')) || path.StartsWith(@"\??\", StringComparison.Ordinal);
    }
}
