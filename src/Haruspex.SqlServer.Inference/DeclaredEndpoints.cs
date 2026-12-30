using Haruspex.Diagnostics;
using Haruspex.Ir;
using static Haruspex.SqlServer.Inference.Typer;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The responses declared for external REST endpoints, and which one a call reads: the one declaration every URL and method the
/// call may send matches where no other may match one, or none, saying why. Each match is recorded as its reader's (<see cref="DeclarationReads"/>), so that an
/// object's claims list every declaration its results may rest on
/// (docs/decisions/0140-a-rest-response-is-typed-from-a-schema-declared-for-its-endpoint.md).
/// </summary>
internal sealed class DeclaredEndpoints
{
    private readonly List<(UrlTemplate Url, DeclaredEndpoint Declared)> endpoints = [];
    private readonly Dictionary<DeclaredEndpoint, Shape> contents = [];
    private readonly DeclarationReads reads;

    /// <param name="endpoints">The declarations; one whose URL is not a template is never matched (the config layer refuses it).</param>
    /// <param name="reads">Where each match is recorded.</param>
    public DeclaredEndpoints(IReadOnlyList<DeclaredEndpoint> endpoints, DeclarationReads reads)
    {
        this.reads = reads;
        foreach (var declared in endpoints)
        {
            var address = declared.Record.Address;
            var template = declared switch
            {
                { AnyPath: true, Record.Document: { } service } => UrlTemplate.Under(service.Address),
                { PathUnread: true } => UrlTemplate.Any(address),
                _ => UrlTemplate.Parse(address, out _, anyQuery: declared.Operation),
            };
            if (template is { } url)
                this.endpoints.Add((url, declared));
        }
    }

    /// <summary>
    /// What <c>result</c> holds when a call sends one of <paramref name="urls"/> with one of <paramref name="methods"/> (upper case)
    /// and accepts JSON: the declared response, narrowed to the objects and arrays it may be, since any other body fails the call
    /// (11558); or an unknown saying why no one declaration is certain, without the URL, which may hold a key.
    /// </summary>
    /// <param name="reader">The walk that makes the call.</param>
    /// <param name="call">The call, as the SQL writes it, for a reason.</param>
    /// <param name="at">Where it is.</param>
    public Shape Result(IReadOnlyList<SentText> urls, IReadOnlyList<string> methods, DeclarationReads.Walk reader, string call, SourceLocation at)
    {
        if (endpoints.Count == 0)
            return Unknown("no endpoint is declared in the config file");
        DeclaredEndpoint? found = null;
        foreach (var url in urls)
        {
            foreach (var method in methods)
            {
                // Those that may be sent this URL. A number in it may be the digits another declaration's URL holds, so one that surely matches is
                // taken only where no other may (docs/decisions/0286-a-number-in-a-url-may-be-a-fixed-path-s-digits.md).
                var matched = endpoints.Where(e => e.Declared.Record.Method == method && e.Url.MayMatch(url)).ToList();

                // An endpoint the config file declares is the person's word on every URL it matches, where the document's isn't known.
                if (matched.Any(m => !m.Declared.Operation && m.Url.Matches(url)))
                    matched.RemoveAll(m => m.Declared.PathUnread);
                switch (matched)
                {
                    case []:
                        return Unknown("it may send a request that no endpoint declared in the config file matches");
                    case var some when !some.Any(m => m.Url.Matches(url)):
                        return Unknown($"it may send a request that {string.Join(" or ", some.Select(m => m.Declared.Record.Endpoint))} matches, but not surely, since a number in its URL may be another");
                    case [var (_, one)] when found is null || found == one:
                        found = one;
                        break;
                    case [var (_, one)]:
                        return Unknown($"it may send to {found.Record.Endpoint} and to {one.Record.Endpoint}, two endpoints declared in the config file");
                    default:
                        return Unknown($"it may send a request that {string.Join(" and ", matched.Select(m => m.Declared.Record.Endpoint))} all match");
                }
            }
        }

        if (found is null)
            return Unknown("it sends nothing that can be read");
        if (found.Unknown is { } why)
        {
            return Unknown(found.Operation
                ? $"it sends to {found.Record.Endpoint}, an operation of {found.Record.Schema} whose response is not known: {why}"
                : $"it sends to {found.Record.Endpoint}, whose declared response is not known: {why}");
        }
        reads.Read(reader, IrOverrideSetting.EndpointJson, found.Record.Endpoint);
        if (!contents.TryGetValue(found, out var content))
        {
            // An operation's response is what its document lists for every status, which explain says, since a status it doesn't list
            // is one only a default or the service's unlisted speaks for.
            var source = found.Operation
                ? $"The responses {found.Record.Schema} lists for {found.Record.Endpoint}, for every status"
                : $"The response declared for {found.Record.Endpoint}";
            contents[found] = content = Narrowed(IrShapes.ToShape(found.Content, found.Types, source, at), found.Record.Endpoint, at);
        }

        return content;

        UnknownShape Unknown(string why) =>
            Unsupported(IrUnknownReason.JsonShapeUnknown, $"The body of the reply to {call} is the service's, and is not known: {why}.", at);
    }

    /// <summary>
    /// The objects and arrays among what a declared response may be: under JSON, a body that is anything else fails the call
    /// (observed: Under_json_a_body_that_is_not_an_object_or_an_array_fails_the_call_and_leaves_response_as_it_was).
    /// </summary>
    private static Shape Narrowed(Shape shape, string endpoint, SourceLocation at)
    {
        var kept = Kept(shape);
        return kept switch
        {
            [] => Unsupported(IrUnknownReason.JsonShapeUnknown, $"The response declared for {endpoint} is never an object or an array, which is all a call that accepts JSON receives: any other body fails the call (11558).", at),
            [var one] => one,
            _ => new UnionShape([.. kept]),
        };

        static List<Shape> Kept(Shape shape) => shape switch
        {
            ObjectShape or RecordShape or TupleShape or ArrayShape or UnknownShape or RecursiveShape => [shape],
            AnyJsonShape => [new AnyJsonShape(ObjectOrArray: true)],
            UnionShape union => [.. union.Variants.SelectMany(Kept)],
            _ => [],
        };
    }
}
