using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Config;

/// <summary>
/// The config file's declarations of a column's, a parameter's or a function's JSON, as a baseline read from its source takes them.
/// The file describes the release, so an entry the deployed project can't hold (a column the release adds, or one of a type that
/// can't hold JSON text there) isn't an error on the baseline: it is left out, as a path override the baseline's results can't take
/// is, and the baseline's inference stands. A plain run refuses it as ever (HAR4113, HAR4117, HAR4118).
/// Why: docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
/// </summary>
public static class BaselineDeclarations
{
    /// <summary>The config file with the entries the baseline can't hold left out, and each one left out.</summary>
    /// <param name="config">The config file, applied to a baseline.</param>
    /// <param name="model">The baseline's project.</param>
    /// <param name="viewSources">The table columns a view's column reads, as <see cref="ColumnDeclarationCheck"/> takes them.</param>
    public static (HaruspexConfig Config, IReadOnlyList<BaselineLeftOut> LeftOut) Taken(HaruspexConfig config, DatabaseModel model, Func<ObjectName, string, IReadOnlyList<string>> viewSources)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(viewSources);
        var leftOut = new List<BaselineLeftOut>();
        var columns = config.Columns.Where(c =>
        {
            if (ColumnDeclarationCheck.Problem(c.Table, c.Column, model, viewSources) is not { } problem)
                return true;
            var present = ColumnDeclarationCheck.Find(c.Table, c.Column, model) is not null || model.FindReadable(c.Table) is View;
            leftOut.Add(new BaselineLeftOut(Entry(c.At, $"columns[\"{c.Table}.{c.Column}\"]"), c.Record.Column, IrOverrideSetting.ColumnJson, problem, present));
            return false;
        }).ToList();
        var parameters = config.Parameters.Where(p =>
        {
            if (ParameterDeclarationCheck.Find(p.Owner, p.Parameter, model) is not (null, { } problem))
                return true;
            var present = (model.FindProcedure(p.Owner)?.Parameters ?? model.FindFunction(p.Owner)?.Parameters)?.Any(q => q.Name.Equals(p.Parameter, StringComparison.OrdinalIgnoreCase)) == true;
            leftOut.Add(new BaselineLeftOut(Entry(p.At, $"parameters[\"{p.Owner}.{p.Parameter}\"]"), p.Record.Parameter, IrOverrideSetting.ParameterJson, problem, present));
            return false;
        }).ToList();
        var functions = config.Functions.Where(f =>
        {
            if (f.Column is not null || FunctionDeclarationCheck.Find(f.Function, model) is not (null, { } problem))
                return true;
            leftOut.Add(new BaselineLeftOut(Entry(f.At, $"functions[\"{f.Function}\"]"), f.Record.Declared, IrOverrideSetting.FunctionJson, problem, model.FindFunction(f.Function) is not null));
            return false;
        }).ToList();
        return (config with { Columns = [.. columns], Parameters = [.. parameters], Functions = [.. functions] }, leftOut);
    }

    /// <summary>
    /// The config file with the declared results of procedures that aren't selected left out where the baseline infers other
    /// results for them (HAR4201 in a plain run), and each one left out. Such a declaration is there for its callers, and inference
    /// stands a callee's declaration in for its results only where a call's results can't be inferred; left out, no caller in the
    /// baseline rests on it in any call, and a call whose results can't be inferred is unknown, saying why. The combination says
    /// what of the release's claims through it that leaves out (HAR6048).
    /// </summary>
    /// <param name="config">The config file, applied to a baseline.</param>
    /// <param name="inferred">The baseline's procedures that aren't selected and whose results the config file declares, inferred.</param>
    public static (HaruspexConfig Config, IReadOnlyList<BaselineLeftOut> LeftOut) TakenOfCallees(HaruspexConfig config, IrDocument inferred)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(inferred);
        var leftOut = new List<BaselineLeftOut>();
        var procedures = config.Procedures.Where(entry =>
        {
            if (entry is not DeclaredResultsOverride { Name: null, Sets: null, Results: var declared } declaring
                || inferred.Objects.FirstOrDefault(o => string.Equals(o.Id, declaring.Procedure.ToString(), StringComparison.OrdinalIgnoreCase)) is not { Results: { } results } obj
                || ResultsComparison.Difference(results, inferred.Types, declared) is not { } difference)
            {
                return true;
            }

            leftOut.Add(new BaselineLeftOut(Entry(declared.At, $"procedures[\"{declaring.Key}\"].results"), obj.Id, IrOverrideSetting.Results,
                $"it infers the results of {obj.Id}, which differ from the declaration at {difference.TrimEnd('.')}", Present: true));
            return false;
        }).ToList();
        return (config with { Procedures = [.. procedures] }, leftOut);
    }

    /// <summary>An entry as a message names it: its path in the file, where it has one.</summary>
    internal static string Entry(DiagnosticLocation? at, string otherwise) => at is JsonLocation { Path: var path } ? path : otherwise;
}
