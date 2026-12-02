using Haruspex.Cli;

namespace Haruspex.Tests.Architecture;

/// <summary>Writes planted for <see cref="CheckedWritesTests"/> to find: never called.</summary>
internal static class PlantedWrites
{
    public static void Unchecked(string path) => File.WriteAllText(path, "{}");

    public static void Checked(string path)
    {
        if (OwnSchemas.Refusal(OwnSchemas.Published.FileList, path, "{}", "") is null)
            File.WriteAllText(path, "{}");
    }

    public static Action InALambda(string path) => () => File.WriteAllText(path, "{}");

    public static void InALocalFunction(string path)
    {
        Write();

        void Write()
        {
            using var stream = new FileStream(path, FileMode.CreateNew);
        }
    }
}
