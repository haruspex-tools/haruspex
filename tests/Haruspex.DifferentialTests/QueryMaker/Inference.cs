using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference;
using Haruspex.SqlServer.Model;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Infers a generated procedure as the command line would from a folder holding the schema and the procedure, with no config
/// file, or one that declares the callers' options and the database's collation. Each procedure is read on its own, so one
/// haruspex refuses (a parse error, say) costs only itself.
/// </summary>
internal static class Inference
{
    // What CallerSession.Set sets.
    private static readonly SessionOptions Declared = new(AnsiWarnings: true, ArithAbort: true, ConcatNullYieldsNull: true, NumericRoundAbort: false);

    /// <summary>The collation of every database a generated procedure runs in.</summary>
    public const string Collation = "SQL_Latin1_General_CP1_CI_AS";

    public static Inferred Infer(string procedureText, string folder) => Infer(procedureText, folder, Schema.Script, declared: false);

    /// <summary>Infers a procedure over the schema <paramref name="schema"/> creates.</summary>
    /// <param name="procedureText">The procedure.</param>
    /// <param name="folder">A folder for the files, made and deleted here.</param>
    /// <param name="schema">The schema's script.</param>
    /// <param name="declared">Whether the callers' options are declared, as <see cref="CallerSession"/> sets them, and with
    /// them <see cref="Collation"/>, which the database's names are compared by too.</param>
    public static Inferred Infer(string procedureText, string folder, string schema, bool declared)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "schema.sql"), schema);
        File.WriteAllText(Path.Combine(folder, "procedure.sql"), procedureText);
        try
        {
            var project = SqlProject.Load(folder, declared ? Collation : null, catalogCollation: declared ? CatalogCollations.DatabaseDefault : null);
            if (project.Diagnostics.FirstOrDefault(d => d.IsError) is { } error)
                return new Inferred(null, error.Code.ToString());
            // The schema's own procedures are read for what they give a caller, and aren't asked about.
            List<ObjectName> asked = [.. project.Procedures.Where(p => !schema.Contains($"CREATE PROCEDURE {p}\n", StringComparison.Ordinal))];
            return project.Infer(asked, new HaruspexConfig { File = "", Directory = folder, Session = declared ? Declared : SessionOptions.NotKnown }) switch
            {
                Succeeded<IrDocument> succeeded => new Inferred(succeeded.Value, null)
                {
                    Refusals = [.. succeeded.Diagnostics.Where(d => d.At is not SourceLocation { File: "schema.sql" }).Select(d => d.Message).Where(RefusalCheck.Says)],
                    SeveralObjects = succeeded.Diagnostics.Any(d => d.Code == InferenceCodes.SeveralObjects),
                },
                Failed<IrDocument> failed => new Inferred(null, failed.Diagnostics.Count > 0 ? failed.Diagnostics[0].Code.ToString() : "failed"),
            };
        }
#pragma warning disable CA1031 // Whatever haruspex throws is a finding, and one procedure's; the batch goes on.
        catch (Exception e)
#pragma warning restore CA1031
        {
            var where = e.TargetSite is { } method ? $"{method.DeclaringType?.Name}.{method.Name}" : "an unknown method";
            return new Inferred(null, "crashed") { Crash = ($"crash: {e.GetType().Name} in {where}", $"haruspex threw {e.GetType().Name}: {e.Message.ReplaceLineEndings(" ")}") };
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
