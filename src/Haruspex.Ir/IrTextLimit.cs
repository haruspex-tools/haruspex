using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// The limit on a number or a boolean that a caller sends in a parameter's inferred JSON where the procedure reads the place as text:
/// <c>varchar(5)</c> cuts <c>1234567</c> to <c>12345</c>, and <c>varchar(3)</c> cuts <c>true</c> to <c>tru</c>, without an error. Read from the <c>json</c> type, an integer too long is <c>*</c>.
/// A value is outside the limit only where no read of the place keeps it.
/// </summary>
/// <remarks>
/// It is read from the list of the key's reads (<see cref="IrField.Reads"/>), each of which says what it keeps, so an <c>int</c> read beside a
/// <c>varchar(3)</c> one keeps its own numbers and no boolean (docs/decisions/0253-each-key-of-a-parameter-s-json-lists-its-reads.md). Where there is
/// no list, it is read from the string beside the number: in inferred content a string has a length only where every read of the place
/// gives it as text of at most that length, since a read as any other type takes a string of any length; so what is true of the
/// string's text is true of the number's and the boolean's. Declared content and results have no such rule: a string beside a number there says
/// nothing of the number.
/// </remarks>
public sealed class IrTextLimit
{
    private IrTextLimit(IrScalar text, int most, EquatableArray<IrScalar> numbers, bool anyNumber, bool anyBoolean)
    {
        Text = text;
        Most = most;
        Numbers = numbers;
        AnyNumber = anyNumber;
        AnyBoolean = anyBoolean;
    }

    /// <summary>The longest text the place is read as.</summary>
    public IrScalar Text { get; }

    /// <summary>The most characters of a number's or a boolean's text it keeps. Each is ASCII, so a byte and a code unit are one.</summary>
    public int Most { get; }

    /// <summary>The number types the place is also read as, each keeping its own numbers however long their text; one whose every number fits the text isn't listed.</summary>
    public EquatableArray<IrScalar> Numbers { get; }

    /// <summary>Whether a read may keep a number the text cuts, though which isn't known.</summary>
    private bool AnyNumber { get; }

    /// <summary>Whether a read keeps both booleans, however long their text.</summary>
    private bool AnyBoolean { get; }

    /// <summary>
    /// The longest text <c>JSON.stringify</c> writes of a number, such as <c>-0.0000012345678901234567</c>: a sign, <c>0.</c>, five
    /// zeros and seventeen digits. A smaller number is written with an exponent, and a larger one with fewer zeros.
    /// </summary>
    public const int LongestNumber = 25;

    /// <summary>
    /// The limit on a number or a boolean of <paramref name="union"/>, a union in inferred content, whose value is read as <paramref name="reads"/>
    /// say, or as its strings say where that is empty; null where there is none.
    /// </summary>
    public static IrTextLimit? Of(IrUnion union, EquatableArray<IrKeyRead> reads)
    {
        ArgumentNullException.ThrowIfNull(union);
        ArgumentNullException.ThrowIfNull(reads);

        // A read whose type isn't known, or that returns an object around the value whole, may keep anything.
        if (reads.Any(r => r.Type is null))
            return null;
        var types = (reads.Count == 0 ? union.Variants.OfType<IrScalar>().Where(s => s.Kind == IrScalarKind.String) : reads.Select(r => r.Type).OfType<IrScalar>()).ToList();
        if (Longest([.. types.Where(t => t.Kind == IrScalarKind.String)]) is not { } longest)
            return null;
        return new IrTextLimit(
            longest.Text,
            longest.Most,
            [.. types.Where(t => IsExact(t) && LongestText(t) > longest.Most).Distinct()],
            anyNumber: types.Any(t => t.Kind is not (IrScalarKind.String or IrScalarKind.Uuid) && !IsExact(t)),
            anyBoolean: types.Any(t => t.Kind is IrScalarKind.Boolean or IrScalarKind.Bytes or IrScalarKind.Xml));
    }

    /// <summary>The longest of <paramref name="texts"/>; null where there is none, or one is of any length.</summary>
    private static (IrScalar Text, int Most)? Longest(List<IrScalar> texts)
    {
        if (texts.Count == 0 || texts.Any(t => t.Facets?.Length is null))
            return null;
        var longest = texts.MaxBy(t => t.Facets?.Length?.Value) ?? throw new InvalidOperationException("there is one");
        return (longest, longest.Facets?.Length?.Value ?? throw new InvalidOperationException("each has a length"));
    }

    /// <summary>
    /// Whether a column of <paramref name="type"/> keeps the numbers of its range and digits alone. A <c>float</c> or a <c>real</c> takes any number JSON writes, and a
    /// <c>bit</c> or a date some that nothing here says.
    /// </summary>
    private static bool IsExact(IrScalar type) => type is { Kind: IrScalarKind.Number, Format: not (null or IrFormat.Float) };

    /// <summary>The most characters of the text of a number a column of <paramref name="type"/> keeps.</summary>
    private static int LongestText(IrScalar type) =>
        type.Format is { } format && IrIntegers.IsInteger(format) && IrIntegers.Range(format) is var (least, most) ? Math.Max(least.Length, most.Length) : LongestNumber;

    /// <summary>Whether a number may be one no read keeps, so that it needs a check: one that is none of <see cref="Numbers"/>, whose text is longer than <see cref="Most"/>.</summary>
    public bool CutsANumber => !AnyNumber && Most < LongestNumber;

    /// <summary>Whether a read keeps the whole of <paramref name="value"/>, <c>true</c> or <c>false</c>.</summary>
    public bool Keeps(bool value) => AnyBoolean || Most >= (value ? 4 : 5);
}
