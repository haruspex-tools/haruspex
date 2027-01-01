using System.Text;
using Corvus.Text.Json;
using Corvus.Text.Json.RuntimeEvaluator;
using Validator = Corvus.Text.Json.Validator.JsonSchema;

namespace Haruspex.Schemas;

/// <summary>
/// One of the JSON Schemas of the files haruspex writes, the committed file itself (embedded from <c>schemas/</c>), and the check of a
/// document against it, which every writer runs on the text it is about to write: a document that doesn't conform is never written
/// (docs/decisions/0164-every-file-haruspex-writes-is-checked-against-its-schema.md). A document that fails is haruspex's own
/// fault, not its user's, since haruspex wrote it.
/// </summary>
/// <remarks>
/// <para>
/// The check is Corvus.Text.Json's run-time validator: each schema is compiled once, on its first check, into an evaluator in
/// memory, with no code generated at run time (which Native AOT couldn't run) and nothing fetched (a <c>$ref</c> outside the file
/// fails to compile). Formats are asserted, as Ajv with <c>ajv-formats</c> asserts them for a consumer.
/// </para>
/// <para>
/// A <c>pattern</c> is matched with a time limit, and a match that runs out of it throws rather than failing; so does a schema
/// that doesn't compile, and a document that isn't JSON. Each is caught and given as <see cref="CheckUnfinished"/>, so a
/// check that couldn't finish refuses the file as one that failed does, and is never taken for a pass.
/// </para>
/// </remarks>
public sealed class HaruspexSchema
{
    /// <summary>How long one match of a <c>pattern</c> may run. No pattern in the schemas backtracks; this only bounds one that would.</summary>
    internal static readonly TimeSpan PatternTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How deep a document may nest: as deep as the IR's reader reads (<c>IrJsonReader</c>), so a file the reader would read is never
    /// refused for its depth alone.
    /// </summary>
    private const int MaxDepth = 1000;

    /// <summary>Held while a schema compiles (<see cref="Compile"/>).</summary>
    private static readonly Lock Compiling = new();

    private readonly Lazy<Validator> compiled;
    private readonly bool comments;

    private HaruspexSchema(string path, bool comments, Func<Validator> compile)
    {
        Path = path;
        this.comments = comments;
        compiled = new Lazy<Validator>(compile);
    }

    /// <summary>
    /// The IR's file, <c>haruspex.ir.json</c>, at each version the IR's reader reads, by version: <c>schemas/ir/&lt;version&gt;.schema.json</c>.
    /// A document is labelled by what it holds, so it is checked against the schema of its own label, never another's
    /// (docs/decisions/0166-a-side-may-say-optional.md).
    /// </summary>
    public static IReadOnlyDictionary<string, HaruspexSchema> IrByVersion { get; } = IrResources()
        .ToDictionary(r => r["ir/".Length..^".schema.json".Length], r => Embedded(r, comments: false), StringComparer.Ordinal);

    /// <summary>The IR's file at its newest version, <c>schemas/ir/&lt;version&gt;.schema.json</c>, which also reads every older label it lists.</summary>
    public static HaruspexSchema Ir { get; } = IrByVersion.MaxBy(v => Version.Parse(v.Key)).Value;

    /// <summary>The config file, <c>haruspex.json</c>, which <c>init</c> writes: <c>schemas/haruspex.schema.json</c>. It may hold comments.</summary>
    public static HaruspexSchema Config { get; } = Embedded("haruspex.schema.json", comments: true);

    /// <summary>The report <c>--format json</c> writes: <c>schemas/haruspex.output.schema.json</c>.</summary>
    public static HaruspexSchema Report { get; } = Embedded("haruspex.output.schema.json", comments: false);

    /// <summary>The list of the files <c>generate</c> wrote, <c>haruspex.files.json</c>: <c>schemas/haruspex.files.schema.json</c>.</summary>
    public static HaruspexSchema FileList { get; } = Embedded("haruspex.files.schema.json", comments: false);

    /// <summary>What <c>haruspex explain --json</c> writes: <c>schemas/haruspex.explain.schema.json</c>.</summary>
    public static HaruspexSchema Explain { get; } = Embedded("haruspex.explain.schema.json", comments: false);

    /// <summary>What <c>haruspex graph --json</c> writes: <c>schemas/haruspex.graph.schema.json</c>.</summary>
    public static HaruspexSchema Graph { get; } = Embedded("haruspex.graph.schema.json", comments: false);

    /// <summary>The schema's path in the repository (<c>schemas/haruspex.schema.json</c>), which a message names.</summary>
    public string Path { get; }

    /// <summary>The text of the schema as committed, for the tests that hold it to what is published and to the IR's model.</summary>
    internal string Text => Resource(Path["schemas/".Length..]);

    /// <summary>Whether <paramref name="document"/>, the text about to be written, conforms to the schema.</summary>
    public Conformance Check(string document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Check(() => compiled.Value, document, comments);
    }

    /// <summary>
    /// A schema the writers don't use, from its <paramref name="text"/> under the name <paramref name="path"/>: an older IR version's,
    /// which the tests hold to its version's file, or one a test plants in a writer's place, which a correct file breaks, to see the
    /// file refused. The writers use only <see cref="IrByVersion"/>, <see cref="Config"/>, <see cref="Report"/>, <see cref="FileList"/>,
    /// <see cref="Explain"/> and <see cref="Graph"/>.
    /// </summary>
    internal static HaruspexSchema FromText(string path, string text, bool comments = false) =>
        new(path, comments, () => Compile(text, PatternTimeout));

    /// <summary>
    /// Whether <paramref name="document"/> conforms to the schema <paramref name="schema"/>, compiled with <paramref name="timeout"/>
    /// for each pattern's match: the tests' way to plant a schema, or a timeout, that the writers never use.
    /// </summary>
    internal static Conformance Check(string schema, string document, TimeSpan timeout) =>
        Check(() => Compile(schema, timeout), document, comments: false);

    private static Conformance Check(Func<Validator> compile, string document, bool comments)
    {
        try
        {
            var validator = compile();
            using var parsed = ParsedJsonDocument<JsonElement>.Parse(
                Encoding.UTF8.GetBytes(document),
                new JsonDocumentOptions { CommentHandling = comments ? JsonCommentHandling.Skip : JsonCommentHandling.Disallow, AllowTrailingCommas = comments, MaxDepth = MaxDepth });
            var root = parsed.RootElement;
            using var results = JsonSchemaResultsCollector.Create(JsonSchemaResultsLevel.Detailed);
            return validator.Validate(in root, results) ? new Conformant() : First(results);
        }
#pragma warning disable CA1031 // Whatever stops the check (a pattern's time running out, a schema that doesn't compile, text that isn't JSON) refuses the file, never passes it.
        catch (Exception e)
#pragma warning restore CA1031
        {
            return new CheckUnfinished($"{e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// The first failure the validator gives, made as precise as it goes: the validator reports a failing keyword, then each object
    /// and property that holds it as failing too, from the innermost out, so the first failure is followed by the failures inside it.
    /// Of those, the one deepest in the schema names the rule itself (<c>/properties/kind/type</c>, not <c>/properties/kind</c>).
    /// </summary>
    private static RuleBroken First(JsonSchemaResultsCollector results)
    {
        RuleBroken? first = null;
        foreach (var result in results.EnumerateResults())
        {
            if (result.IsMatch)
                continue;
            var found = new RuleBroken(result.GetDocumentEvaluationLocationText(), result.GetSchemaEvaluationLocationText(), result.GetMessageText());
            if (first is null)
                first = found;
            else if (found.At.StartsWith(first.At, StringComparison.Ordinal) && found.Rule.StartsWith(first.Rule, StringComparison.Ordinal) && found.Rule.Length > first.Rule.Length)
                first = found;
        }

        // A validator that says the document fails gives at least one failure; were it ever to give none, the whole document fails.
        return first ?? new RuleBroken("", "", "The document doesn't conform.");
    }

    private static HaruspexSchema Embedded(string resource, bool comments) =>
        new("schemas/" + resource, comments, () => Compile(Resource(resource), PatternTimeout));

    /// <summary>
    /// The schema <paramref name="text"/>, compiled one at a time: the validator keeps what it compiles by <c>$id</c>, in one cache
    /// for the process with no way to ask for another, and two schemas with one <c>$id</c> compiled at the same moment can each be
    /// given the other. Asking it to refresh the cache doesn't prevent that. A compiled schema is checked against without the lock.
    /// </summary>
    private static Validator Compile(string text, TimeSpan timeout)
    {
        lock (Compiling)
            return Validator.FromText(text, null, Options(timeout), refreshCache: true);
    }

    private static Validator.Options Options(TimeSpan timeout) => new(
        additionalSchemaFiles: null,
        allowFileSystemAndHttpResolution: false,
        defaultDialect: JsonSchemaDialect.Draft202012,
        alwaysAssertFormat: true,
        additionalDocumentResolver: null,
        codeGeneration: JsonSchemaCodeGeneration.Disabled,
        regexMatchTimeout: timeout);

    /// <summary>The names of the IR schemas embedded, one for each version the project file names.</summary>
    private static IEnumerable<string> IrResources() =>
        typeof(HaruspexSchema).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("ir/", StringComparison.Ordinal));

    private static string Resource(string name)
    {
        using var stream = typeof(HaruspexSchema).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The schema {name} isn't embedded in {typeof(HaruspexSchema).Assembly.GetName().Name}.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
