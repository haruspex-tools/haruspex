namespace Haruspex.Tests.Architecture;

/// <summary>Reads planted for <see cref="SourceReadsTests"/> to find: never called.</summary>
internal static class PlantedReads
{
    public static string Whole(string path) => File.ReadAllText(path);

    public static async Task<string> Later(string path) => await File.ReadAllTextAsync(path);

    public static Func<byte[]> InALambda(string path) => () => File.ReadAllBytes(path);

    public static string InALocalFunction(string path)
    {
        return Read();

        string Read()
        {
            using var reader = new StreamReader(path);
            return reader.ReadToEnd();
        }
    }

    public static IEnumerable<string> InAnIterator(string path)
    {
        foreach (var line in File.ReadLines(path))
            yield return line;
    }

    public static Stream Opened(string path) => File.Open(path, FileMode.Open);
}
