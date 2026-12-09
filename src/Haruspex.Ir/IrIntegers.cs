namespace Haruspex.Ir;

/// <summary>The range of values each integer format allows, as decimal text.</summary>
internal static class IrIntegers
{
    /// <summary>The least and the greatest value <paramref name="format"/>, an integer format, allows.</summary>
    public static (string Least, string Most) Range(IrFormat format) => format switch
    {
        IrFormat.Uint8 => ("0", "255"),
        IrFormat.Int16 => ("-32768", "32767"),
        IrFormat.Int32 => ("-2147483648", "2147483647"),
        IrFormat.Int64 => ("-9223372036854775808", "9223372036854775807"),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "not an integer format"),
    };

    /// <summary>Whether <paramref name="format"/> is an integer format.</summary>
    public static bool IsInteger(IrFormat? format) => format is IrFormat.Uint8 or IrFormat.Int16 or IrFormat.Int32 or IrFormat.Int64;
}
