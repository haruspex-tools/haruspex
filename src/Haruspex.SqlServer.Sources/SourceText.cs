using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Unicode;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// The one reader of a file of SQL: a script, a query file, a deployment script and what it includes, and a package's
/// deployment scripts. A file is UTF-16 or UTF-32 when it starts with that byte order mark, and UTF-8 otherwise, and is refused when any of it isn't
/// (<c>docs/decisions/0244-a-file-of-sql-is-decoded-strictly.md</c>).
/// </summary>
/// <remarks>
/// It decodes the bytes itself. <see cref="StreamReader"/> and <c>File.ReadAllText</c> put U+FFFD where a byte can't be decoded, and
/// a strict encoding given to either is set aside for a lenient one when the file has a byte order mark. No other method may read
/// such a file, which <c>SourceReadsTests</c> checks in the compiled code.
/// </remarks>
public static class SourceText
{
    private const string CutShort = "the file ends in the middle of a character here, as one cut short does";

    /// <summary>Whether the file at <paramref name="path"/> has a text, given without its byte order mark, or else why it has none.</summary>
    public static bool TryRead(string path, [NotNullWhen(true)] out string? text, [NotNullWhen(false)] out SourceFault? fault)
    {
        ArgumentNullException.ThrowIfNull(path);
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            text = null;
            fault = new SourceFault(Why(e), 1, 1, Opened: false);
            return false;
        }

        return TryDecode(bytes, out text, out fault);
    }

    /// <summary>Whether <paramref name="bytes"/> are a text, given without their byte order mark, or else why they are none.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> bytes, [NotNullWhen(true)] out string? text, [NotNullWhen(false)] out SourceFault? fault)
    {
        // UTF-32's mark first: with the low byte first it starts with UTF-16's.
        var (read, why) = bytes switch
        {
            [0xFF, 0xFE, 0, 0, .. var rest] => Utf32(rest, bigEndian: false),
            [0, 0, 0xFE, 0xFF, .. var rest] => Utf32(rest, bigEndian: true),
            [0xFF, 0xFE, .. var rest] => Utf16(rest, bigEndian: false),
            [0xFE, 0xFF, .. var rest] => Utf16(rest, bigEndian: true),
            [0xEF, 0xBB, 0xBF, .. var rest] => Utf8Text(rest, "which the file's byte order mark says it is"),
            _ => Utf8Text(bytes, "and the file doesn't start with a byte order mark"),
        };

        // SQL's keywords are ASCII, so UTF-16 without its mark always holds a NUL, and is otherwise valid UTF-8 when all of it is ASCII.
        if (read.IndexOf('\0', StringComparison.Ordinal) is var nul and >= 0)
        {
            why = bytes is [0xEF, 0xBB, 0xBF, ..] or [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..] or [0, 0, 0xFE, 0xFF, ..]
                ? "it holds a NUL character here"
                : "it holds a NUL character here, as a UTF-16 file without its byte order mark does";
            read = read[..nul];
        }

        if (why is null)
        {
            (text, fault) = (read, null);
            return true;
        }

        var lines = SourceLines.Of(read);
        (text, fault) = (null, new SourceFault(why, lines.Count, lines[^1].Length + 1, Opened: true));
        return false;
    }

    /// <summary>
    /// Why a file can't be opened, in words that are the same on every platform (the exception's own message names the full path,
    /// and in the platform's words).
    /// </summary>
    private static string Why(Exception e) => e switch
    {
        FileNotFoundException or DirectoryNotFoundException => "it isn't there, as a link to nothing isn't",
        UnauthorizedAccessException => "the user running haruspex may not open it",
        _ => "it can't be opened, as when another program holds it",
    };

    /// <summary>The text up to the first byte that isn't UTF-8, and why it stops there; null when it is all UTF-8.</summary>
    private static (string Text, string? Why) Utf8Text(ReadOnlySpan<byte> bytes, string whose)
    {
        // UTF-8 never takes more UTF-16 units than bytes.
        var units = ArrayPool<char>.Shared.Rent(bytes.Length);
        try
        {
            var status = Utf8.ToUtf16(bytes, units, out var read, out var written, replaceInvalidSequences: false);
            return (new string(units, 0, written), status == OperationStatus.Done ? null : $"the byte {bytes[read]:X2} here isn't UTF-8, {whose}");
        }
        finally
        {
            ArrayPool<char>.Shared.Return(units);
        }
    }

    private static (string Text, string? Why) Utf16(ReadOnlySpan<byte> bytes, bool bigEndian)
    {
        var text = new StringBuilder(bytes.Length / 2);
        for (; bytes.Length >= 2; bytes = bytes[2..])
        {
            var unit = Unit(bytes, bigEndian);
            if (char.IsSurrogate(unit))
            {
                if (bytes.Length < 4 || !char.IsSurrogatePair(unit, Unit(bytes[2..], bigEndian)))
                    return (text.ToString(), "half of a surrogate pair is alone here, which is no character");
                text.Append(unit);
                bytes = bytes[2..];
                unit = Unit(bytes, bigEndian);
            }

            text.Append(unit);
        }

        return (text.ToString(), bytes.IsEmpty ? null : CutShort);

        static char Unit(ReadOnlySpan<byte> at, bool bigEndian) =>
            (char)(bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(at) : BinaryPrimitives.ReadUInt16LittleEndian(at));
    }

    private static (string Text, string? Why) Utf32(ReadOnlySpan<byte> bytes, bool bigEndian)
    {
        var text = new StringBuilder(bytes.Length / 4);
        for (; bytes.Length >= 4; bytes = bytes[4..])
        {
            if (!Rune.TryCreate(bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes), out var character))
                return (text.ToString(), "the four bytes here are no character in UTF-32, which the file's byte order mark says it is");
            text.Append(character.ToString());
        }

        return (text.ToString(), bytes.IsEmpty ? null : CutShort);
    }
}
