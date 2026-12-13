using System.Text;
using System.Text.Json;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;

namespace Haruspex.TestSupport;

/// <summary>
/// What the generated schemas say of JSON text a caller writes for a <c>json</c> parameter or a table type's <c>json</c> column: the
/// module each emitter writes for <see cref="Sql"/>, run in Node against the validator the emit-check package pins.
/// </summary>
internal static class JsonTextSchemas
{
    /// <summary>A procedure that takes a <c>json</c> parameter, <c>@j</c>, and one that takes rows of a <c>json</c> column, <c>j</c>.</summary>
    public static readonly string[] Sql =
    [
        "CREATE TYPE dbo.json_rows AS TABLE (j json NULL);",
        "CREATE PROCEDURE dbo.take_json @j json AS SELECT CAST(@j AS nvarchar(max)) AS kept;",
        "CREATE PROCEDURE dbo.take_rows @rows dbo.json_rows READONLY AS SELECT CAST(j AS nvarchar(max)) AS kept FROM @rows;",
    ];

    /// <summary>For each of <paramref name="texts"/>, the message it is refused with, or null where the schema accepts it.</summary>
    /// <param name="valibot">Whether the module is the Valibot emitter's, rather than the Zod one's.</param>
    /// <param name="column">Whether each text is a row's column, rather than the parameter.</param>
    /// <param name="texts">The texts.</param>
    /// <param name="engineFails">Whether the JavaScript engine fails to read any text, as on one past a limit of its own.</param>
    public static IReadOnlyList<string?> Says(bool valibot, bool column, IReadOnlyList<string> texts, bool engineFails = false)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the generated check of a json value's text was not run");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);
        var document = InferProcedure.Infer("dbo.*", [.. Sql.Select((sql, i) => ($"f{i}.sql", sql))]);
        var module = valibot ? ValibotEmitter.Emit(document).Expected() : ZodEmitter.Emit(document).Expected();

        // Under accept/, which git ignores, beside the package's own node_modules.
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "module.ts"), module);
            File.WriteAllText(Path.Combine(folder, "cases.json"), JsonSerializer.Serialize(new
            {
                schema = column ? "TakeRowsParamsSchema" : "TakeJsonParamsSchema",
                column,
                engineFails,
                texts = texts.Select(t => Convert.ToBase64String(Units(t))),
            }));
            Assert.True(
                EmitCheckPackage.TryRun("node", [Path.Combine("src", "json-texts.mjs"), folder], RepositoryPaths.EmitCheck, out var output, out var why),
                $"The texts were not run ({why}):\n{output}");
            return JsonSerializer.Deserialize<string?[]>(File.ReadAllText(Path.Combine(folder, "results.json")))!;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The text's UTF-16 code units as they are, a lone surrogate's too, which an <see cref="Encoding"/> would replace.</summary>
    private static byte[] Units(string text) => System.Runtime.InteropServices.MemoryMarshal.AsBytes(text.AsSpan()).ToArray();
}
