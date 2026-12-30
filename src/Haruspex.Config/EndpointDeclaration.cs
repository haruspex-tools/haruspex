using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Config;

/// <summary>
/// An external REST endpoint the config file declares a response for (<c>endpoints[]</c>), translated into the IR: the type of the
/// body a call of <c>sys.sp_invoke_external_rest_endpoint</c> reads into its envelope's <c>result</c> when it calls that endpoint
/// (docs/decisions/0140-a-rest-response-is-typed-from-a-schema-declared-for-its-endpoint.md). Whether its URL is a template the
/// inference reads is checked where the inference is (<c>DeclaredEndpoint.Problem</c>).
/// </summary>
/// <param name="Content">What the body parses to.</param>
/// <param name="Types">The object types <paramref name="Content"/> refers to.</param>
/// <param name="Record">The declaration as the IR records it: its method, its URL, the schema file and pointer, and every file's hash.</param>
/// <param name="At">Where the declaration is written.</param>
/// <param name="UrlAt">Where its URL is written, for a problem with it.</param>
public sealed record EndpointDeclaration(IrType Content, EquatableMap<string, IrObjectType> Types, IrEndpointDeclaration Record, JsonLocation At, JsonLocation UrlAt)
{
    /// <summary>
    /// Why the response is unknown, for an operation of a service's OpenAPI document whose responses can't be read exactly
    /// (<c>services</c>), or an endpoint whose schema is in a dialect haruspex doesn't read; null when <see cref="Content"/> is its type. Its <see cref="Content"/> is then any JSON, and never read.
    /// </summary>
    public string? Unknown { get; init; }

    /// <summary>
    /// Whether it is an operation of a service's OpenAPI document (<c>services</c>), whose path is followed by any query, and which
    /// the IR records only where a call reads it; false for an endpoint the config file declares (<c>endpoints</c>).
    /// </summary>
    public bool Operation { get; init; }

    /// <summary>
    /// Whether it isn't known which URLs an operation's path stands for, so that it is matched with any it may. An endpoint the config file
    /// declares then speaks for each URL both match.
    /// </summary>
    public bool PathUnread { get; init; }

    /// <summary>Whether the path of an operation whose path is unread (<see cref="PathUnread"/>) may be any of the service's.</summary>
    public bool AnyPath { get; init; }
}
