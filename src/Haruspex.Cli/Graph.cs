using Haruspex.Cli.Output;
using Haruspex.Diagnostics;
using Haruspex.GraphDocument;

namespace Haruspex.Cli;

/// <summary>
/// <c>haruspex graph</c>: what each object, script and query file of a database's source reads, writes, runs and names, from the source alone. As text it says how much there is and what can't be told,
/// and with <c>--json</c> it writes the whole document. Why it is so: docs/decisions/0309-the-graph-has-a-command-of-its-own.md.
/// </summary>
internal static class Graph
{
    /// <summary>Runs the command.</summary>
    /// <param name="request">What to read: the source, or the config file's.</param>
    /// <param name="json">Whether to write the document rather than the counts.</param>
    /// <param name="settings">How much to say, and how each stream is styled.</param>
    /// <param name="output">Standard output, which gets the document or the counts, and nothing where the source has an error.</param>
    /// <param name="error">Standard error, which gets every diagnostic.</param>
    /// <param name="terminal">The terminal it runs in, for the schema that the document is checked against and named by.</param>
    /// <returns>
    /// The exit code: 0, whatever can't be told; 1 when the source has an error; 2 when the command line or the config file is wrong; 3 when the document would break its own schema.
    /// </returns>
    public static int Run(RunRequest request, bool json, OutputSettings settings, TextWriter output, TextWriter error, Terminal terminal)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(terminal);
        Outcome<DependencyGraph> read;
        using (var progress = Progress.On(error, settings, terminal))
            read = ModuleRun.Graphed(request, progress);
        new TextReport(settings.Detail, settings.Output, settings.Error, request.WorkingDirectory).Write(read.Diagnostics, error);

        // A graph without the file that didn't parse would look whole, so none is written.
        if (read is not Succeeded<DependencyGraph> { Value: var graph })
            return ModuleRun.ExitCode(read.Diagnostics);
        if (json)
        {
            var text = GraphJsonWriter.Write(graph, SchemaAddress.Of(SchemaAddress.Graph, terminal));
            if (OwnSchemas.Refusal(terminal.Schemas.Graph, "graph's JSON", text, "Nothing is written to standard output.") is { } refused)
            {
                error.WriteLine(Visible.Of(refused.ToString()));
                return HaruspexCli.ExitCodes.Internal;
            }

            output.Write(text);
        }
        else if (settings.Detail != OutputDetail.Quiet)
        {
            output.Write(GraphSummary.Of(graph));
        }

        return HaruspexCli.ExitCodes.Success;
    }
}
