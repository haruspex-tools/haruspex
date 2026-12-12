using System.Reflection;
using System.Security.Cryptography;

namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// The .NET Framework assembly the CLR observations run on the server, compiled from <see cref="ClrSources"/> by the C# compiler
/// of the SDK that built the tests.
/// </summary>
/// <param name="Bytes">The assembly.</param>
internal sealed record ClrAssembly(byte[] Bytes)
{
    /// <summary>
    /// The public key of ECMA-335's standard libraries, which <c>mscorlib</c> and <c>System.Data</c> are named with. It is
    /// public, and has no private half: a reference names it, and nothing is signed.
    /// </summary>
    private static readonly byte[] StandardKey = [0, 0, 0, 0, 0, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0];

    /// <summary>
    /// Why the assembly can't be compiled where the tests run; null when it can. The csproj records the <c>dotnet</c> that ran the
    /// build (<c>DOTNET_HOST_PATH</c>) and its C# compiler, and a build by Visual Studio's MSBuild sets no host, so the tests that
    /// need the assembly are skipped, saying so, rather than failing to compile it.
    /// </summary>
    public static string? WhyNotCompiled => WhyNotCompiledWith(Recorded("DotNetHost"), Recorded("CSharpCompiler"), File.Exists);

    /// <summary>Why the assembly can't be compiled with this host and compiler; null when it can.</summary>
    /// <param name="host">The <c>dotnet</c> the build recorded, empty when it recorded none.</param>
    /// <param name="compiler">The C# compiler it recorded.</param>
    /// <param name="exists">Whether a file is there.</param>
    internal static string? WhyNotCompiledWith(string? host, string? compiler, Func<string, bool> exists) =>
        string.IsNullOrEmpty(host) ? "The build recorded no dotnet host (DOTNET_HOST_PATH, which Visual Studio's MSBuild doesn't set), so the CLR test assembly can't be compiled and these observations did not run. Build the tests with dotnet build."
        : !exists(host) ? $"The dotnet host the build recorded, {host}, isn't there, so the CLR test assembly can't be compiled and these observations did not run."
        : string.IsNullOrEmpty(compiler) || !exists(compiler) ? $"The C# compiler the build recorded, {compiler}, isn't there, so the CLR test assembly can't be compiled and these observations did not run."
        : null;

    /// <summary>The assembly as a T-SQL binary literal.</summary>
    public string Literal => "0x" + Convert.ToHexString(Bytes);

    /// <summary>Its SHA-512 hash as a T-SQL binary literal, which the server trusts it by.</summary>
    public string Hash => "0x" + Convert.ToHexString(SHA512.HashData(Bytes));

    /// <summary>
    /// The assembly, compiled now from a source no other is compiled from, so its hash is its own: each database trusts one of its
    /// own (<see cref="ClrRoom"/>), and withdrawing that trust takes nothing from another.
    /// </summary>
    /// <param name="name">The assembly's name.</param>
    public static ClrAssembly Compile(string name = "Shelf")
    {
        using var folder = new TempDirectory();
        File.WriteAllBytes(Path.Combine(folder.Path, "standard.snk"), StandardKey);
        string[] reference = ["-refOnly", "-publicSign", "-keyFile:standard.snk", "-noWarn:626,824"];
        Run(folder, "mscorlib", ClrSources.Mscorlib, [.. reference, "-runtimeMetadataVersion:v4.0.30319"]);
        Run(folder, "System.Data", ClrSources.SystemData, [.. reference, "-r:mscorlib.dll"]);
        Run(folder, name, ClrSources.Assembly(Guid.NewGuid().ToString("N")), ["-r:mscorlib.dll", "-r:System.Data.dll", "-o"]);
        return new ClrAssembly(File.ReadAllBytes(Path.Combine(folder.Path, name + ".dll")));
    }

    private static void Run(TempDirectory folder, string name, string source, string[] options)
    {
        File.WriteAllText(Path.Combine(folder.Path, name + ".cs"), source);
        string[] arguments = [Built("CSharpCompiler"), "-nologo", "-noConfig", "-noStdLib", "-target:library", "-deterministic", $"-out:{name}.dll", .. options, name + ".cs"];
        if (!EmitCheckPackage.TryRun(Built("DotNetHost"), arguments, folder.Path, out var output, out var why))
            throw new InvalidOperationException($"{name} did not compile: {why}\n{output}");

        static string Built(string key) => Recorded(key) ?? throw new InvalidOperationException($"The build did not record {key}.");
    }

    private static string? Recorded(string key) =>
        typeof(ClrAssembly).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value;
}
