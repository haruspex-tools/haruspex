using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>Infers the IR for procedures of a model, and for query files read against it.</summary>
public static class IrInference
{
    /// <summary>Infers the IR for the given procedures of <paramref name="model"/>.</summary>
    /// <param name="model">The model.</param>
    /// <param name="procedures">The procedures to infer.</param>
    /// <param name="declarations">
    /// The results declared for procedures whose results cannot be inferred: a call of one contributes these instead of
    /// making its caller's results unknown. A procedure's own declaration is not applied to it here; that is the config
    /// layer's, which also checks it against what is inferred.
    /// </param>
    /// <param name="session">
    /// The options the callers' connections are declared to set; not known when null, so every rule that depends on one claims
    /// what holds under any value. The document records it.
    /// </param>
    /// <returns>
    /// The document, with what could not be checked, once each: a write to a table the project does not define, whose
    /// triggers (which could return result sets) are not in the project; and a note for each place the project builds JSON as
    /// text, in every module and query file. Inference always gives a document, since what it
    /// can't type is an unknown in it, so it returns a success, and says so in its type.
    /// </returns>
    /// <param name="queries">
    /// The application's query files to infer beside the procedures, each read against <paramref name="model"/>; none when null.
    /// </param>
    /// <param name="columns">
    /// The columns declared to hold JSON of a schema, part of each column's type, read wherever the column is; none when null. The
    /// document records each, and lists a claim on each object whose results may rest on one.
    /// </param>
    /// <param name="endpoints">
    /// The external REST endpoints declared to send a response of a schema, read where a call of
    /// <c>sys.sp_invoke_external_rest_endpoint</c> matches one; none when null. The document records each, and lists a claim on each
    /// object whose results may rest on one.
    /// </param>
    /// <param name="parameters">
    /// The procedures' and functions' parameters declared to hold JSON of a schema, what each body takes the parameter to hold until
    /// it is assigned, and what a caller is to send; none when null. The document records each, gives each parameter its content,
    /// and lists a claim on each object whose results may rest on one.
    /// </param>
    /// <param name="functions">
    /// The CLR functions' values and table functions' columns declared to return JSON of a schema, what every call or read of one is
    /// taken to hold; none when null. The document records each an object reads, and lists a claim on each object whose results may
    /// rest on one.
    /// </param>
    /// <param name="assumed">What the config file has haruspex assume, though SQL Server doesn't promise it; nothing when null. The document records each.</param>
    /// <param name="called">Where to add the procedures with declared results that the bodies read call; not kept when null.</param>
    /// <exception cref="ArgumentException">A name is not a procedure of the model: a fault of the caller, which selected it.</exception>
    public static Succeeded<IrDocument> Infer(
        DatabaseModel model,
        IReadOnlyList<ObjectName> procedures,
        IReadOnlyDictionary<ObjectName, DeclaredResults>? declarations = null,
        SessionOptions? session = null,
        IReadOnlyList<QueryFile>? queries = null,
        IReadOnlyList<DeclaredColumn>? columns = null,
        IReadOnlyList<DeclaredEndpoint>? endpoints = null,
        IReadOnlyList<DeclaredParameter>? parameters = null,
        IReadOnlyList<DeclaredFunction>? functions = null,
        Assumptions? assumed = null,
        CalledDeclarations? called = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(procedures);
        queries ??= [];
        declarations ??= new Dictionary<ObjectName, DeclaredResults>();
        session ??= SessionOptions.NotKnown;
        columns ??= [];
        endpoints ??= [];
        parameters ??= [];
        functions ??= [];
        assumed ??= Assumptions.None;
        OwnRowsetFunctions.Settle(model, queries);
        var warnings = new List<Diagnostic>();
        var summaries = new Summaries(model, declarations, warnings, session, columns, endpoints, parameters, functions, queries, assumed) { CalledDeclarations = called ?? new() };

        // UNMASK declared, but a module runs as another user, whose permissions decide what it reads: every mask is kept.
        if (session.MasksAreLifted && summaries.RunsAsAnother is { } another)
        {
            warnings.Add(InferenceCodes.UnmaskNotApplied.At(
                another.Span.Start,
                $"The session declares that the callers hold UNMASK, but {another.Name} runs as another user, by WITH EXECUTE AS or an EXECUTE AS statement, whose permissions decide what it and whatever it calls read, so masked columns are still read as masked everywhere."));
        }

        // A procedure whose name surely means the server's own has nothing to say of any call: HAR1029 says so where the source is read
        // (docs/decisions/0290-a-name-the-server-keeps-for-itself-is-never-the-project-s.md).
        var analysed = procedures
            .Distinct()
            .Where(name => !IsServers(model, name))
            .Select(name => model.FindProcedure(name)
                ?? throw new ArgumentException($"No procedure named {name} in the project.", nameof(procedures)))
            .Select(procedure => (procedure, summaries.Analyse(procedure)))
            .ToList();
        var files = new QueryFiles(model, summaries);
        var queried = queries.Select(query => (query, files.Analyse(query))).ToList();
        var document = new IrBuilder(summaries.Nodes, model.Descriptions, summaries.Assigned).Build(analysed, queried, session, assumed);

        // A caller's results that include a callee's declared results rest on that declaration, so the claim is listed.
        var claims = analysed.Select(a => (Object: a.procedure.Name.ToString(), Analysis: a.Item2))
            .Concat(queried.Select(q => (Object: q.query.Path, Analysis: q.Item2)))
            .Where(a => a.Analysis.Results is not null)
            .SelectMany(a => a.Analysis.Declared.Select(callee => (a.Object, Callee: callee)))
            .Select(c => new IrOverride(c.Object, "results", IrOverrideSetting.Results, declarations[c.Callee].Why) { Via = c.Callee.ToString() })
            .ToList();

        // Results that may hold a declared column's JSON, a declared endpoint's response, a declared parameter's JSON or a CLR
        // function's declared JSON rest on its declaration: listed for each object whose body, or a body it reaches, reads it (a
        // parameter's: takes it). Results that can't be listed claim nothing to rest on.
        claims.AddRange(analysed.Select(a => (Object: a.procedure.Name.ToString(), a.procedure.Span, Analysis: a.Item2))
            .Concat(queried.Select(q => (Object: q.query.Path, q.query.Span, Analysis: q.Item2)))
            .Where(a => a.Analysis.Results is not null)
            .SelectMany(a => ((IrOverrideSetting[])[IrOverrideSetting.ColumnJson, IrOverrideSetting.EndpointJson, IrOverrideSetting.ParameterJson, IrOverrideSetting.FunctionJson]).SelectMany(setting =>
                summaries.Reads.ReadFrom(a.Span, setting).Select(name => new IrOverride(a.Object, "results", setting, null) { Via = name }))));

        // JSON built as text, wherever the project writes it, whether or not anything reads it as JSON
        // (docs/decisions/0085-json-built-as-text-is-a-note-wherever-it-is-written.md).
        warnings.AddRange(JsonTextNotes.In(model, queries, summaries.JsonText));

        // A query of more than one row, perhaps, whose JSON is claimed as one object (docs/decisions/0240-json-without-its-array-wrapper-is-claimed-as-one-object.md).
        var several = warnings.Count;

        // A result set returned as FOR XML, which FOR JSON would build typed (docs/decisions/0133-an-xml-value-is-a-kind-of-its-own-a-branded-string.md).
        warnings.AddRange(XmlResultNotes.In(model, queries));

        // An object SQL Server refuses to create, whether or not anything reads it (docs/decisions/0225-an-object-sql-server-refuses-to-create-is-warned-of.md).
        warnings.AddRange(RefusedObjects.In(model, summaries));

        // A query file SQL Server refuses to run (docs/decisions/0266-a-query-file-sql-server-refuses-to-run-is-warned-of.md).
        warnings.AddRange(RefusedFiles.In(summaries, queries));

        // A column SQL Server can't find that reaches no output: no claim rests on it, but the server refuses it, which a warning says
        // (docs/decisions/0230-a-column-sql-server-can-t-find-is-a-warning-where-it-reaches-no-output.md).
        warnings.AddRange(summaries.NotFound.Warnings(document, queries, RefusedObjects.Readable(model, summaries)));
        warnings.InsertRange(several, SeveralObjects.In(model, queries, summaries));

        // A statement that fails whenever it runs, which the results only show by leaving out what follows it (docs/decisions/0263-a-statement-that-always-fails-is-warned-of.md).
        warnings.AddRange(summaries.Failing.Warnings(summaries.NotFound.SaidRefused));

        // A parameter's declaration is recorded where the document says something it rests on: a parameter of one of its objects,
        // which a caller is to send JSON of, or a claim that one of its objects reads it. One of another procedure says nothing of
        // these objects, and would only move the document's version.
        var taken = analysed.SelectMany(a => a.procedure.Parameters.Select(p => (Owner: a.procedure.Name, p.Name))).ToList();
        var recorded = parameters
            .Where(p => taken.Any(t => t.Owner == p.Owner && NameComparison.Folds(t.Name, p.Parameter))
                || claims.Any(c => c.Setting == IrOverrideSetting.ParameterJson && c.Via == p.Record.Parameter))
            .Select(p => p.Record);

        // A function's declaration is recorded where an object's claim rests on it, for the same reason: one nothing here reads would
        // only move the document's version.
        var read = functions.Select(f => f.Record).Where(f => claims.Any(c => c.Setting == IrOverrideSetting.FunctionJson && c.Via == f.Declared));

        // An endpoint the config file declares is recorded always, as a declared column is, but where its schema can't be read: no claim
        // rests on that (docs/decisions/0289-a-schema-is-read-by-the-draft-it-names.md). An operation of a service's OpenAPI
        // document is recorded where a claim rests on it: a document may hold hundreds, of which the SQL calls a few
        // (docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md).
        var requested = endpoints.Where(e => (!e.Operation && e.Unknown is null) || claims.Any(c => c.Setting == IrOverrideSetting.EndpointJson && c.Via == e.Record.Endpoint)).Select(e => e.Record);
        var declared = new IrDeclarations { Columns = [.. columns.Where(c => c.Unknown is null).Select(c => c.Record)], Endpoints = [.. requested], Parameters = [.. recorded], Functions = [.. read] };
        return new Succeeded<IrDocument>(document with { Overrides = [.. claims], Declarations = declared }, [.. warnings]);
    }

    /// <summary>
    /// Whether a procedure's name surely means the server's own object, so that no call runs the project's and the document leaves it out
    /// (<see cref="ServerNames"/>).
    /// </summary>
    /// <param name="model">The model.</param>
    /// <param name="procedure">The procedure's name.</param>
    public static bool IsServers(DatabaseModel model, ObjectName procedure)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model.ServerNames.Taking(procedure) is { IsSure: true };
    }

    /// <summary>
    /// The table columns a view's column reads, as <c>schema.table.column</c>: what a declaration of the view's column should name
    /// instead, since a view's column holds what it reads. Empty when the view or the column isn't there, or reads no column.
    /// </summary>
    /// <param name="model">The model.</param>
    /// <param name="view">The view.</param>
    /// <param name="column">The view's column, by name, ignoring case.</param>
    public static IReadOnlyList<string> ViewColumnSources(DatabaseModel model, ObjectName view, string column)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(column);
        if (model.FindReadable(view) is not View found)
            return [];
        OwnRowsetFunctions.Settle(model);
        var read = new Summaries(model, new Dictionary<ObjectName, DeclaredResults>(), [], SessionOptions.NotKnown, [], [], [], [], [], Assumptions.None).View(found, default, found.Span);
        var index = read.Names?.ToList().FindIndex(n => NameComparison.Folds(n, column)) ?? -1;
        return index >= 0 && read.From is { } from && index < from.Count ? [.. from[index].Select(c => c.Column).Distinct(StringComparer.Ordinal)] : [];
    }
}
