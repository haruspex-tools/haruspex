using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Infers a generated procedure as the command line would from a folder holding the schema and the procedure, with no config
/// file. Each procedure is read on its own, so one haruspex refuses (a parse error, say) costs only itself.
/// </summary>
internal static class Inference
{
    public static Inferred Infer(string procedureText, string folder) => Infer(procedureText, folder, Schema.Script);

    /// <summary>Infers a procedure over the schema <paramref name="schema"/> creates.</summary>
    public static Inferred Infer(string procedureText, string folder, string schema)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "schema.sql"), schema);
        File.WriteAllText(Path.Combine(folder, "procedure.sql"), procedureText);
        try
        {
            var project = SqlProject.Load(folder);
            if (project.Diagnostics.FirstOrDefault(d => d.IsError) is { } error)
                return new Inferred(null, error.Code.ToString());
            return project.Infer(project.Procedures) switch
            {
                Succeeded<IrDocument> succeeded => new Inferred(succeeded.Value, null) { Refusals = [.. succeeded.Diagnostics.Select(d => d.Message).Where(RefusalCheck.Says)] },
                Failed<IrDocument> failed => new Inferred(null, failed.Diagnostics.Count > 0 ? failed.Diagnostics[0].Code.ToString() : "failed"),
            };
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
