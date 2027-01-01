using Haruspex.Diagnostics;
using Haruspex.Schemas;

namespace Haruspex.Cli;

/// <summary>
/// The schemas the files haruspex writes are checked against before they are written, so that a file that breaks its schema is
/// never written, not even in part (docs/decisions/0164-every-file-haruspex-writes-is-checked-against-its-schema.md): haruspex's
/// own (<see cref="Published"/>), unless a test plants one that a correct file breaks, to see the file refused. A class, not a
/// record: a schema is compared by what it is, not by its text, so two sets of schemas have no equality to give.
/// </summary>
internal sealed class OwnSchemas
{
    /// <summary>The schemas haruspex publishes, in <c>schemas/</c>.</summary>
    public static OwnSchemas Published { get; } = new();

    /// <summary>
    /// The IR's, <c>haruspex.ir.json</c>, by version: a document is checked against the schema of the label it is written with
    /// (<c>IrDocument.Version</c>).
    /// </summary>
    public IReadOnlyDictionary<string, HaruspexSchema> Ir { get; init; } = HaruspexSchema.IrByVersion;

    /// <summary>The config file's, which <c>init</c> writes.</summary>
    public HaruspexSchema Config { get; init; } = HaruspexSchema.Config;

    /// <summary>The JSON report's.</summary>
    public HaruspexSchema Report { get; init; } = HaruspexSchema.Report;

    /// <summary>The list of the files <c>generate</c> wrote, <c>haruspex.files.json</c>.</summary>
    public HaruspexSchema FileList { get; init; } = HaruspexSchema.FileList;

    /// <summary>What <c>explain --json</c> writes.</summary>
    public HaruspexSchema Explain { get; init; } = HaruspexSchema.Explain;

    /// <summary>What <c>graph --json</c> writes.</summary>
    public HaruspexSchema Graph { get; init; } = HaruspexSchema.Graph;

    /// <summary>
    /// Why <paramref name="text"/>, about to be written as <paramref name="file"/>, can't be (<see cref="CliCodes.NotConformant"/>),
    /// with what was done instead; null when it conforms to <paramref name="schema"/>.
    /// </summary>
    /// <param name="schema">The file's schema.</param>
    /// <param name="file">The file as the message names it, and where the diagnostic is placed.</param>
    /// <param name="text">The text about to be written.</param>
    /// <param name="instead">What the run does instead of writing it, as a sentence: "Nothing is written."</param>
    public static Diagnostic? Refusal(HaruspexSchema schema, string file, string text, string instead)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var problem = schema.Check(text) switch
        {
            Conformant => null,
            RuleBroken broken => $"it would break its schema, {schema.Path}, at {Pointer(broken.At)} (the rule at {Pointer(broken.Rule)}): {broken.Message}",
            CheckUnfinished unfinished => $"the check against its schema, {schema.Path}, couldn't finish ({unfinished.Why})",
        };
        return problem is null ? null : Fault(file, problem, instead);
    }

    /// <summary>
    /// A file haruspex would write that breaks its schema (<see cref="CliCodes.NotConformant"/>), found by the check or before it,
    /// as a fault in haruspex.
    /// </summary>
    /// <param name="file">The file as the message names it, and where the diagnostic is placed.</param>
    /// <param name="problem">What breaks the schema, as a clause: "it would break its schema, …".</param>
    /// <param name="instead">What the run does instead of writing it, as a sentence: "Nothing is written."</param>
    public static Diagnostic Fault(string file, string problem, string instead)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return CliCodes.NotConformant.At(new FileLocation(file), $"{problem.TrimEnd('.')}. {instead} This is a fault in haruspex, not in its input: please report it, with the command that was run.");
    }

    /// <summary>A JSON pointer as a message shows it: the whole document's, which is empty, as <c>/</c>.</summary>
    private static string Pointer(string pointer) => pointer.Length == 0 ? "/" : pointer;
}
