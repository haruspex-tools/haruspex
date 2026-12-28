using System.Runtime.InteropServices;
using Haruspex.Cli;
using Haruspex.Tests.Config;

namespace Haruspex.Tests.Cli;

/// <summary>
/// A document fetched over <c>http</c> comes from this machine and is asked for on this machine: a proxy the environment names never sees
/// the request, whose URL and answer are the service's own. .NET reads the environment's proxy once in a process, so the command runs in
/// one of its own.
/// </summary>
public class LoopbackProxyTests
{
    private const string Document = """{ "openapi": "3.0.3", "info": { "title": "t", "version": "1" }, "paths": {} }""";

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    public void A_document_on_this_machine_is_never_asked_of_a_proxy(string host)
    {
        using var service = new LocalServer(_ => (200, Document));
        using var proxy = new LocalServer(_ => (200, Document));
        using var folder = new TempDirectory();
        var url = service.Url.Replace("127.0.0.1", host, StringComparison.Ordinal) + "openapi.json";
        folder.File("haruspex.json", $$"""{ "source": "db", "out": "generated", "schemas": { "dbo": { "include": ["*"] } }, "services": [{ "url": "https://rates.example.com", "openapi": "{{url}}" }] }""");
        folder.File("db/tables.sql", "CREATE TABLE dbo.rate (rate_id int NOT NULL PRIMARY KEY);");
        folder.File("db/procedures.sql", "CREATE PROCEDURE dbo.get_rates AS SELECT rate_id FROM dbo.rate;");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["NO_PROXY"] = "", ["no_proxy"] = "" };
        foreach (var name in (string[])["HTTP_PROXY", "http_proxy", "HTTPS_PROXY", "https_proxy", "ALL_PROXY", "all_proxy"])
            environment[name] = proxy.Url;

        var ran = EmitCheckPackage.TryRun(DotNet, [typeof(HaruspexCli).Assembly.Location, "generate"], folder.Path, environment, out var output, out var why);

        Assert.True(ran, $"{why}\n{output}");
        Assert.Equal((1, 0), (service.Paths.Count, proxy.Paths.Count));
    }

    /// <summary>The host of the runtime the tests run on, found beside it.</summary>
    private static string DotNet =>
        Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
}
