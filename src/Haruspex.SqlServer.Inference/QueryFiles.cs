using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Infers a query file as a procedure's body is inferred, once its parameters have types: the variables it uses without
/// declaring, each typed by its declaration comment, or else by what its uses decide (<see cref="ParameterUses"/>), or else
/// unknown. README.md in this folder ("Query files") says how, and
/// <c>docs/decisions/0059-a-query-file-s-parameters-are-typed-from-their-uses.md</c> why.
/// </summary>
/// <remarks>
/// Two walks: the first with every undeclared variable undeclared, so that the uses are read where the server reads them, the
/// second with the parameters typed, which is the walk of what runs. A parameter accepts NULL unless the body proves it can't
/// be, as a procedure's does.
/// </remarks>
/// <param name="model">The model the file is read against.</param>
/// <param name="summaries">What the file's body may ask of the objects it reads or calls.</param>
internal sealed class QueryFiles(DatabaseModel model, Summaries summaries)
{
    /// <summary>The file's parameters, in the order its text first uses them, and its results.</summary>
    public ProcedureAnalysis Analyse(QueryFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        summaries.NotFound.File = file;
        try
        {
            return Walked(file);
        }
        finally
        {
            summaries.NotFound.File = null;
        }
    }

    private ProcedureAnalysis Walked(QueryFile file)
    {
        var (parameters, undecided) = Parameters(file);
        var shapes = parameters.Select(p => undecided.TryGetValue(new LocalName(p.Name), out var why)
            ? new ParameterShape(p.Name, why, HasDefault: false, IsOutput: false)
            : Typer.WithUserType(model, p.Type, new ParameterShape(p.Name, SqlTypes.ToParameterShape(model, p.Type, p.At), HasDefault: false, IsOutput: false))).ToList();

        var walked = new Walker(model, file.Span, SchemaSearch.Caller, summaries, context: CallContext.Top).Walk(parameters, file.Statements, undecided: undecided);

        // sp_executesql compiles the whole text before it runs any of it, so what refuses a module refuses the file, after a RETURN
        // too, and no result set comes back (ModuleRefusals, decision 0232). Where the walk reached a WITH that repeats a name, its
        // block already says why, naming the statement, as for a procedure (ProcedureCalls.NotCreated).
        UnknownShape Unknown(string detail) => new(IrUnknownReason.Refused, detail, file.Span.Start);
        IReadOnlyList<Parameter> decided = [.. parameters.Where(p => !undecided.ContainsKey(new LocalName(p.Name)))];
        var found = ModuleRefusals.Of(summaries, file, decided);
        if (ModuleRefusals.WithItsDocuments(summaries, file, decided) is { } first)
        {
            summaries.FirstInFiles[file] = first;
            if (RefusedFiles.Of(summaries, file, decided, first) is { } surely)
                summaries.RefusedFiles[file] = surely;
        }

        if (found is { Why.RepeatsCte: false } || (found is not null && walked.Blocker is null))
            walked = new Walked(null, [], Unknown(found.Sure ? found.Why.Detail(file.Path, "file") : found.Why.Either(file.Path, "file", resolvedAtCreate: false)), walked.Declared);
        else if (found is null && walked.Blocker is null && RepeatedCte.In(file.Statements, model.Names) is { } repeated)
            walked = new Walked(null, [], Unknown(repeated.Detail(file.Path, "the file cannot be run", model.Names)), walked.Declared);
        else if (walked.NotCreated is { } refused)
            walked = new Walked(null, [], refused, walked.Declared);
        if (walked.Blocker is { } blocker)
            return new ProcedureAnalysis([.. shapes], null, blocker, walked.Declared);
        if (walked.End is null)
            return new ProcedureAnalysis([.. shapes], [], null, walked.Declared);
        var (results, varying) = Walker.Results(walked.End.Results);
        return new ProcedureAnalysis([.. shapes], results is null ? null : [.. results], varying, walked.Declared);
    }

    /// <summary>Each parameter as the call declares it, and why each one nothing decides is unknown.</summary>
    private (List<Parameter> Parameters, Dictionary<LocalName, UnknownShape> Undecided) Parameters(QueryFile file)
    {
        var uses = Uses(file);
        var parameters = new List<Parameter>();
        var undecided = new Dictionary<LocalName, UnknownShape>();
        foreach (var first in BatchVariables.Undeclared(file.Statements))
        {
            var name = new LocalName(first.Name);
            var at = file.Span.At(first.First);
            if (file.Declared.FirstOrDefault(p => new LocalName(p.Name) == name) is { } declared)
            {
                // The declaration's name, though spelt as the text first uses it, so that a key the caller passes has one spelling.
                parameters.Add(declared with { Name = first.Name, At = at });
                continue;
            }

            var types = uses.Found.Where(u => u.Name == name).ToList();
            var distinct = types.Select(u => u.Type).Distinct().ToList();
            if (distinct is [var type])
            {
                parameters.Add(new Parameter(first.Name, type.Declaration, IsOutput: false, Default: null, at));
                continue;
            }

            parameters.Add(new Parameter(first.Name, null, IsOutput: false, Default: null, at));
            undecided[name] = new UnknownShape(IrUnknownReason.UndecidedParameter, Undecided(first.Name, types, uses.Doubt(name)), at);
        }

        return (parameters, undecided);
    }

    /// <summary>
    /// What the uses of the file's undeclared variables say of their types, read in a walk where they are undeclared. Its
    /// declared parameters are declared there, so that what they hold types what they are used with.
    /// </summary>
    private ParameterUses Uses(QueryFile file)
    {
        // The walk reads a copy of the statement list: what a body declares is bound once for each list (Bindings), and the walk
        // of what runs declares more of it.
        var copy = new StatementList { ScriptTokenStream = file.Statements.ScriptTokenStream, FirstTokenIndex = file.Statements.FirstTokenIndex, LastTokenIndex = file.Statements.LastTokenIndex };
        foreach (var statement in file.Statements.Statements)
            copy.Statements.Add(statement);

        var uses = new ParameterUses(model, file.Span, summaries.Bindings.For(file.Span, SchemaSearch.Caller));
        new Walker(model, file.Span, SchemaSearch.Caller, summaries, context: CallContext.Top, uses: uses).Walk(file.Declared, copy);

        // A key compared with a parameter that has no type yet fixes no row, so what this walk says of the file's rows isn't kept: the walk
        // of what runs says it again, with the types.
        summaries.Several.RemoveWhere(at => at.File == file.Span.Start.File);
        return uses;
    }

    /// <summary>Why a parameter is unknown: no use decides it, one passed to a changed object among them, or its uses decide it differently, each named with where.</summary>
    private static string Undecided(string name, List<ParameterUses.ParameterUse> uses, string? doubt)
    {
        var declare = $"Declare it in the file: -- @param {name} <type>.";
        if (uses.Count == 0)
        {
            return doubt is null
                ? $"No use of {name} decides its type: none is one that haruspex infers a type from. {declare}"
                : $"No use of {name} decides its type: {doubt} {declare}";
        }

        var each = uses.GroupBy(u => u.Type).Select(g => $"{g.Key} where it is {g.First().How} ({g.First().At})");
        return $"The uses of {name} decide different types: {string.Join("; ", each)}. {declare}";
    }
}
