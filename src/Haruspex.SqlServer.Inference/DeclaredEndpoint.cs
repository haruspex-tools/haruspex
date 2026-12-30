using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// An external REST endpoint the config file declares a response for, in the IR's terms: the type of the body a call of it reads
/// into <c>result</c>. Inference takes it as given, as it takes the model; where it comes from (the config file, in
/// Haruspex.Config) is not its concern (docs/decisions/0140-a-rest-response-is-typed-from-a-schema-declared-for-its-endpoint.md).
/// </summary>
/// <param name="Content">What the body parses to.</param>
/// <param name="Types">The object types <paramref name="Content"/> refers to.</param>
/// <param name="Record">The declaration as the IR records it: its method, its URL and the schema it read.</param>
public sealed record DeclaredEndpoint(IrType Content, EquatableMap<string, IrObjectType> Types, IrEndpointDeclaration Record)
{
    /// <summary>
    /// Why a call of it reads an unknown body, for an operation of a service's OpenAPI document whose responses can't be read
    /// exactly, or an endpoint whose schema can't be; null when <see cref="Content"/> is its type
    /// (docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md).
    /// </summary>
    public string? Unknown { get; init; }

    /// <summary>
    /// Whether it is an operation of a service's OpenAPI document: its URL is followed by any query, which an operation's path never
    /// holds, and the IR records it only where a call reads it.
    /// </summary>
    public bool Operation { get; init; }

    /// <summary>
    /// Whether it isn't known which URLs an operation's path stands for, so that it is matched with any it may
    /// (<see cref="UrlTemplate.Any"/>), and an endpoint the config file declares speaks for each URL both match
    /// (docs/decisions/0278-an-operation-that-can-t-be-read-answers-for-its-url.md).
    /// </summary>
    public bool PathUnread { get; init; }

    /// <summary>
    /// Whether the path of an operation whose path is unread (<see cref="PathUnread"/>) may be any of the service's, so that it is matched with every URL under the service's
    /// (<see cref="UrlTemplate.Under"/>).
    /// </summary>
    public bool AnyPath { get; init; }

    /// <summary>
    /// Why <paramref name="address"/> can't be an endpoint's URL; null when it can: an absolute <c>https</c> URL with its host, each
    /// <c>{name}</c> in its path or query, no two side by side (<see cref="UrlTemplate"/>).
    /// </summary>
    public static string? Problem(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return UrlTemplate.Parse(address, out var problem) is null ? problem : null;
    }
}
