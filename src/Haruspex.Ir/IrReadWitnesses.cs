namespace Haruspex.Ir;

/// <summary>
/// Values that may show what a changed read of a key of a parameter's JSON loses, each as <c>JSON.stringify</c> writes it and at the edge of some type:
/// what each read does with one is <see cref="IrSqlTypes.Reading"/>'s to say.
/// Why: docs/decisions/0185-a-baseline-s-json-content-is-judged-by-a-witness.md.
/// </summary>
internal static class IrReadWitnesses
{
    /// <summary>Text no number or date is written as, which some types read all the same: a loss of it alone is a warning.</summary>
    public const string Nothing = "\"\"";

    /// <summary>The values to try where a key is now read as <paramref name="types"/>, plainest first; <see cref="Nothing"/> isn't one.</summary>
    public static IEnumerable<string> For(IEnumerable<IrScalar> types)
    {
        foreach (var value in Fixed)
            yield return value;
        foreach (var length in types.Select(t => t.Facets?.Length?.Value).OfType<int>().Where(n => n < Longest).Distinct().Order())
        {
            // A number JavaScript holds has 15 digits at most.
            if (length < 15)
                yield return "123456789012345"[..(length + 1)];
            yield return $"\"{new string('x', length + 1)}\"";
            yield return $"\"{Convert.ToBase64String(new byte[length + 1])}\"";
        }
    }

    /// <summary>The longest length a value one past is written for, so that a message stays one that can be read.</summary>
    private const int Longest = 8000;

    private const string Day = "2024-01-31";

    private const string Time = "10:20:30";

    private static readonly string[] Fixed =
    [
        "1", "-1", "256", "32768", "100000", "2147483648", "1.5", "0.1", "16777217", "true", "false", "\"x\"", "\"9007199254740993\"",
        $"\"{Day}\"", "\"0001-01-01\"", "\"6f9619ff-8b86-4011-b42d-00c04fd430c8\"",
        .. from places in Enumerable.Range(1, 7).Reverse()
           let fraction = "." + "1234567"[..places]
           from moment in new[] { $"{Day}T{Time}{fraction}", $"{Day}T{Time}{fraction}+02:00", $"{Time}{fraction}" }
           select $"\"{moment}\"",
        $"\"{Day}T{Time}\"", $"\"{Time}\"",

        // One byte in base64, which a varbinary of any length keeps.
        "\"AA==\"",
    ];
}
