using System.Text;
using Haruspex.SqlServer.Sources;

namespace Haruspex.Tests.Sources;

/// <summary>
/// How the bytes of a file of SQL become text (docs/decisions/0244-a-file-of-sql-is-decoded-strictly.md): by its byte order mark, or as
/// UTF-8 without one, and never with a byte replaced.
/// </summary>
public class SourceTextTests
{
    private const string Text = "SELECT N'crème 😀' AS label;\r\n-- café\n";

    public static TheoryData<string, Encoding> Encodings => new()
    {
        { "UTF-8", new UTF8Encoding(false) },
        { "UTF-8 with its mark", new UTF8Encoding(true) },
        { "UTF-16", new UnicodeEncoding(false, true) },
        { "UTF-16, the high byte first", new UnicodeEncoding(true, true) },
        { "UTF-32", new UTF32Encoding(false, true) },
        { "UTF-32, the high byte first", new UTF32Encoding(true, true) },
    };

    [Theory]
    [MemberData(nameof(Encodings), DisableDiscoveryEnumeration = true)]
    public void A_file_is_decoded_by_its_mark_and_as_utf_8_without_one(string name, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        Assert.Equal((name, Text, null), (name, Decoded([.. encoding.GetPreamble(), .. encoding.GetBytes(Text)], out var fault), fault));
    }

    [Fact]
    public void Only_the_first_mark_is_taken_off() =>
        Assert.Equal((char)0xFEFF + "SELECT 1;", Decoded([0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, .. "SELECT 1;"u8], out _));

    [Fact]
    public void An_empty_file_and_one_of_a_mark_alone_are_empty()
    {
        Assert.Equal("", Decoded([], out _));
        Assert.Equal("", Decoded([0xEF, 0xBB, 0xBF], out _));
        Assert.Equal("", Decoded([0xFF, 0xFE], out _));
    }

    [Fact]
    public void A_byte_that_is_no_utf_8_is_a_fault_at_its_line_and_column()
    {
        // The line and column count as the parser's do: CRLF, CR and LF each end one line, and 😀 is two columns.
        Assert.Equal((4, 8), Fault([.. "a\r\nb\rc\n-- é😀 "u8, 0xE9, .. "t"u8]).At);
        Assert.Equal((1, 1), Fault([0xE9]).At);
        Assert.Equal((3, 1), Fault([.. "a\r\n\r\n"u8, 0x80]).At);
        Assert.Equal(
            "the byte E9 here isn't UTF-8, and the file doesn't start with a byte order mark",
            Fault([.. "caf"u8, 0xE9]).Why);
        Assert.Equal(
            "the byte E9 here isn't UTF-8, which the file's byte order mark says it is",
            Fault([0xEF, 0xBB, 0xBF, .. "caf"u8, 0xE9]).Why);
    }

    [Theory]
    [InlineData(new byte[] { 0xC3 })] // Cut short at the end of the file.
    [InlineData(new byte[] { 0xC0, 0xAF })] // Longer than the character needs.
    [InlineData(new byte[] { 0xED, 0xA0, 0xBD })] // Half a surrogate pair, encoded alone.
    [InlineData(new byte[] { 0xF4, 0x90, 0x80, 0x80 })] // Past the last character.
    public void What_only_a_lenient_reader_takes_for_utf_8_is_a_fault(byte[] bytes) => Assert.Equal((1, 3), Fault([.. "ab"u8, .. bytes]).At);

    [Fact]
    public void A_bad_byte_far_into_a_file_is_a_fault()
    {
        // Past any buffer a reader would decode at a time.
        byte[] lines = [.. Enumerable.Repeat("SELECT 1 AS a;\n"u8.ToArray(), 20_000).SelectMany(b => b)];
        Assert.Equal((20_001, 1), Fault([.. lines, 0xE9]).At);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Half_a_surrogate_pair_in_utf_16_is_a_fault(bool bigEndian)
    {
        foreach (var half in new[] { "\uD83D", "\uDE00", "\uDE00\uD83D" })
            Assert.Equal((2, 2, "half of a surrogate pair is alone here, which is no character"), Of(Fault(Utf16(bigEndian, $"\na{half}b"))));
    }

    [Fact]
    public void An_odd_last_byte_in_utf_16_is_a_fault() =>
        Assert.Equal((1, 3, "the file ends in the middle of a character here, as one cut short does"), Of(Fault([.. Utf16(false, "ab"), 0x20])));

    [Fact]
    public void What_is_no_character_in_utf_32_is_a_fault()
    {
        Assert.Equal((1, 2, "the four bytes here are no character in UTF-32, which the file's byte order mark says it is"), Of(Fault([0xFF, 0xFE, 0, 0, 0x61, 0, 0, 0, 0, 0xD8, 0, 0])));
        Assert.Equal((1, 2, "the file ends in the middle of a character here, as one cut short does"), Of(Fault([0xFF, 0xFE, 0, 0, 0x61, 0, 0, 0, 0x61, 0])));
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public void Utf_16_without_its_mark_is_a_fault_at_its_first_nul(bool bigEndian, int column) =>
        Assert.Equal((1, column, "it holds a NUL character here, as a UTF-16 file without its byte order mark does"), Of(Fault(Utf16(bigEndian, "SELECT 1;")[2..])));

    [Fact]
    public void A_nul_in_any_encoding_is_a_fault()
    {
        Assert.Equal((2, 1, "it holds a NUL character here"), Of(Fault([0xEF, 0xBB, 0xBF, .. "a\n\0"u8])));
        Assert.Equal((2, 1, "it holds a NUL character here"), Of(Fault(Utf16(false, "a\n\0"))));
    }

    [Fact]
    public void A_file_that_is_not_there_is_a_fault_that_says_so()
    {
        using var dir = new TempDirectory();
        Assert.False(SourceText.TryRead(Path.Combine(dir.Path, "none.sql"), out var text, out var fault));
        Assert.Null(text);
        Assert.Equal(new SourceFault("it isn't there, as a link to nothing isn't", 1, 1, Opened: false), fault);
    }

    private static string? Decoded(ReadOnlySpan<byte> bytes, out SourceFault? fault)
    {
        Assert.Equal(SourceText.TryDecode(bytes, out var text, out fault), fault is null);
        return text;
    }

    private static byte[] Utf16(bool bigEndian, string text)
    {
        // By hand: an encoder would replace half a pair.
        var bytes = new List<byte>(bigEndian ? [0xFE, 0xFF] : [0xFF, 0xFE]);
        foreach (var c in text)
            bytes.AddRange(bigEndian ? [(byte)(c >> 8), (byte)c] : [(byte)c, (byte)(c >> 8)]);
        return [.. bytes];
    }

    private static (int Line, int Column, string Why) Of(((int Line, int Column) At, string Why) fault) => (fault.At.Line, fault.At.Column, fault.Why);

    private static ((int Line, int Column) At, string Why) Fault(byte[] bytes)
    {
        Assert.Null(Decoded(bytes, out var fault));
        Assert.True(fault!.Opened);
        return ((fault.Line, fault.Column), fault.Why);
    }
}
