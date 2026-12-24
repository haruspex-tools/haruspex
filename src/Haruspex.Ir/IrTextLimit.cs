namespace Haruspex.Ir;

/// <summary>
/// The limit on a number or a boolean that a caller sends in a parameter's inferred JSON where the procedure reads the place as text:
/// <c>varchar(5)</c> cuts <c>1234567</c> to <c>12345</c>, and <c>varchar(3)</c> cuts <c>true</c> to <c>tru</c>, without an error. Read from the <c>json</c> type, an integer too long is <c>*</c>.
/// </summary>
/// <remarks>
/// It is read from the string beside the number, and needs no fact of its own. In inferred content a string has a length only where
/// every read of the place gives it as text of at most that length, since a read as any other type takes a string of any length; so
/// what is true of the string's text is true of the number's and the boolean's. Where the place is also read as another type, such as
/// <c>int</c>, the string has no length and there is no limit to read, though a text read of it may still cut a number
/// (docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md). Declared content and results have no
/// such rule: a string beside a number there says nothing of the number.
/// </remarks>
public sealed class IrTextLimit
{
    private IrTextLimit(IrScalar text, int most)
    {
        Text = text;
        Most = most;
    }

    /// <summary>The string read from the place.</summary>
    public IrScalar Text { get; }

    /// <summary>The most characters of a number's or a boolean's text it keeps. Each is ASCII, so a byte and a code unit are one.</summary>
    public int Most { get; }

    /// <summary>
    /// The longest text <c>JSON.stringify</c> writes of a number, such as <c>-0.0000012345678901234567</c>: a sign, <c>0.</c>, five
    /// zeros and seventeen digits. A smaller number is written with an exponent, and a larger one with fewer zeros.
    /// </summary>
    public const int LongestNumber = 25;

    /// <summary>The limit the strings of <paramref name="union"/>, a union in inferred content, set; null where they set none.</summary>
    public static IrTextLimit? Of(IrUnion union)
    {
        ArgumentNullException.ThrowIfNull(union);
        var strings = union.Variants.OfType<IrScalar>().Where(s => s.Kind == IrScalarKind.String).ToList();
        var limits = strings.Where(s => s.Facets?.Length is not null).Select(s => new IrTextLimit(s, s.Facets?.Length?.Value ?? 0)).ToList();
        return limits.Count == strings.Count ? limits.MaxBy(l => l.Most) : null;
    }

    /// <summary>Whether a number's text may be longer than the limit, so that it needs a check.</summary>
    public bool CutsANumber => Most < LongestNumber;

    /// <summary>Whether the text keeps the whole of <paramref name="value"/>, <c>true</c> or <c>false</c>.</summary>
    public bool Keeps(bool value) => Most >= (value ? 4 : 5);
}
