using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.TestSupport;

/// <summary>
/// Infers procedures from SQL a test writes out: how a unit test of the inference states its input. Each test class keeps
/// its own invented tables and wraps this with them, so a test reads as the body of one procedure.
/// </summary>
internal static class InferProcedure
{
    /// <summary>
    /// Writes each file into a temporary folder, reads the folder as haruspex reads a database project (failing the test on
    /// any diagnostic, and listing them), and infers the procedures <paramref name="include"/> selects, such as <c>dbo.p</c> or <c>*.*</c>.
    /// </summary>
    public static IrDocument Infer(string include, params (string File, string Sql)[] files) => Inferred(include, files).Expected();

    /// <summary>As <c>Infer</c>, with what inference found: the document and its warnings, or why there is none.</summary>
    public static Outcome<IrDocument> Inferred(string include, params (string File, string Sql)[] files) =>
        Inferred(include, SessionOptions.NotKnown, files);

    /// <summary>As <c>Infer</c> without a session, for callers whose sessions are declared to set <paramref name="session"/>.</summary>
    public static IrDocument Infer(string include, SessionOptions session, params (string File, string Sql)[] files) =>
        Inferred(include, session, files).Expected();

    /// <summary>As <c>Inferred</c> without a session, for callers whose sessions are declared to set <paramref name="session"/>.</summary>
    public static Outcome<IrDocument> Inferred(string include, SessionOptions session, params (string File, string Sql)[] files)
    {
        using var dir = new TempDirectory();
        foreach (var (file, sql) in files)
            dir.File(file, sql);

        var project = SqlProject.Load(dir.Path);
        Assert.True(project.Diagnostics.Count == 0, string.Join("\n", project.Diagnostics));
        return project.Infer(project.Select([ObjectPattern.Parse(include)]).Procedures, HaruspexConfig.None(".") with { Session = session });
    }

    /// <summary>
    /// As <c>Infer</c>, of a folder whose config file declares the database's collation <paramref name="collation"/>, as a project
    /// that names it does; null for none.
    /// </summary>
    public static IrDocument InferUnder(string? collation, string include, params (string File, string Sql)[] files)
    {
        using var dir = new TempDirectory();
        foreach (var (file, sql) in files)
            dir.File(file, sql);

        var project = SqlProject.Load(dir.Path, collation);
        Assert.True(project.Diagnostics.Count == 0, string.Join("\n", project.Diagnostics));
        return project.Infer(project.Select([ObjectPattern.Parse(include)]).Procedures, HaruspexConfig.None(".")).Expected();
    }

    /// <summary>
    /// As <c>Infer</c>, of every procedure in a <c>.sqlproj</c> whose <c>CompatibilityMode</c> is <paramref name="level"/>: a
    /// folder of scripts gives no level.
    /// </summary>
    public static IrDocument InferAtLevel(int level, params (string File, string Sql)[] files) => InferredAtLevel(level, files).Expected();

    /// <summary>As <c>InferAtLevel</c>, with the run's diagnostics.</summary>
    public static Outcome<IrDocument> InferredAtLevel(int level, params (string File, string Sql)[] files)
    {
        using var dir = new TempDirectory();
        foreach (var (file, sql) in files)
            dir.File($"db/{file}", sql);
        var project = SqlProject.LoadProject(
            dir.File("db/db.sqlproj", $"""
                <Project Sdk="Microsoft.Build.Sql/2.3.0">
                  <PropertyGroup>
                    <Name>db</Name>
                    <DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP>
                    <CompatibilityMode>{level}</CompatibilityMode>
                  </PropertyGroup>
                </Project>
                """),
            []);
        Assert.True(project.Diagnostics.Count == 0, string.Join("\n", project.Diagnostics));
        return project.Infer(project.Procedures);
    }
}
