using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Haruspex.Diagnostics;
using Haruspex.Yaml;

namespace Haruspex.Config;

/// <summary>
/// The documents a service's OpenAPI document reads: the document itself and every one a <c>$ref</c> reaches, each a local file
/// or a URL fetched once, parsed, and hashed as a schema file is (<see cref="SchemaFiles.Text"/>), so that the IR records what was
/// read and <c>check</c> reports a change. A document that can't be read, fetched or parsed is an error naming it: never an unknown,
/// and never a copy kept from an earlier run
/// (docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md).
/// </summary>
/// <param name="directory">The config file's folder, which a file's name in the IR is relative to.</param>
/// <param name="problems">Where a document that can't be read is reported, once.</param>
internal sealed class OpenApiDocuments(string directory, List<Diagnostic> problems)
{
    /// <summary>How long a fetch may take before it fails.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, (JsonValue? Root, string? Sha256)> read = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether <paramref name="location"/> names a document on the network, which is fetched: an <c>https</c> URL, or an <c>http</c>
    /// one of the machine itself (<c>localhost</c>, <c>127.0.0.1</c>, <c>::1</c>), which never leaves it. Any other URL is refused
    /// (<see cref="Refused"/>).
    /// </summary>
    public static bool IsUrl(string location) =>
        Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.Scheme != Uri.UriSchemeFile && !Path.IsPathRooted(location);

    /// <summary>Why a URL can't be fetched; null when it can.</summary>
    public static string? Refused(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)
            ? null
            : $"{uri} is not an https URL: a document is fetched only over https, or over http from this machine itself.";

    /// <summary>
    /// The document <paramref name="key"/> names (a full path, or an absolute URL), parsed; null when it can't be read (reported at
    /// <paramref name="at"/> the first time). With <paramref name="mayBeYaml"/>, as for an OpenAPI document and the documents it
    /// refers to, one named <c>.yaml</c> or <c>.yml</c>, or fetched with a YAML content type, is read as YAML
    /// (<see cref="YamlDocumentReader"/>); every other document is JSON. The hash is of the bytes as read, whichever they are.
    /// </summary>
    public JsonValue? Load(string key, DiagnosticLocation at, bool mayBeYaml)
    {
        if (read.TryGetValue(key, out var known))
            return known.Root;
        var (bytes, mediaType) = IsUrl(key) ? Fetch(new Uri(key), at) : (ReadFile(key, at), null);
        if (bytes is null)
        {
            read[key] = (null, null);
            return null;
        }

        JsonValue? root = null;
        var text = bytes;
        if (mayBeYaml && IsYaml(key, mediaType))
        {
            var reading = YamlDocumentReader.Read(bytes);
            text = reading.Json is { } json ? System.Text.Encoding.UTF8.GetBytes(json) : null;
            if (text is null)
                problems.Add(ConfigCodes.NotYaml.At(at, $"the OpenAPI document {Shown(key)} is YAML haruspex can't read: {reading.Problem}."));
        }

        if (text is not null)
        {
            var parsed = ConfigJson.Parse(text, key);
            if (parsed is Succeeded<JsonValue> { Value: var value })
                root = value;
            else if (mayBeYaml)
                problems.Add(ConfigCodes.NotJson.At(at, $"the OpenAPI document {Shown(key)} is not JSON ({Why(parsed)}). A document written in YAML is read as YAML when its name ends in .yaml or .yml, or it is served as YAML."));
            else
                problems.Add(ConfigCodes.NotJson.At(at, $"the schema {Shown(key)} is not JSON ({Why(parsed)})."));
        }

        read[key] = (root, root is null ? null : Convert.ToHexStringLower(SHA256.HashData(SchemaFiles.Text(bytes))));
        return root;
    }

    /// <summary>Why a document isn't JSON and where in it, since the problem is placed in the config file, at the document's name.</summary>
    private static string Why(Outcome<JsonValue> parsed) => string.Join("; ", parsed.Diagnostics.Select(d => d.At is JsonLocation { Line: var line, Column: var column }
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"line {line}, column {column}: {d.Message}")
        : d.Message));

    /// <summary>
    /// Whether a document is YAML: its name, or its URL's path, ends in <c>.yaml</c> or <c>.yml</c>, or it was fetched as
    /// <c>application/yaml</c>, <c>text/yaml</c> or a type of either (<c>application/vnd.oai.openapi</c>, OpenAPI's own, is YAML too).
    /// </summary>
    private static bool IsYaml(string key, string? mediaType)
    {
        var path = IsUrl(key) ? new Uri(key).AbsolutePath : key;
        if (path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
            return true;
        var type = mediaType?.Split(';')[0].Trim().ToUpperInvariant();
        return type is "APPLICATION/YAML" or "APPLICATION/X-YAML" or "TEXT/YAML" or "TEXT/X-YAML" or "APPLICATION/VND.OAI.OPENAPI"
            || (type is not null && type.EndsWith("+YAML", StringComparison.Ordinal));
    }

    /// <summary>The SHA-256 of a document read, as <see cref="SchemaFiles.Sha256"/> gives a file's.</summary>
    public string Sha256(string key) => read[key].Sha256 ?? throw new InvalidOperationException($"{key} was not read.");

    /// <summary>A document's name as the IR writes it: a file relative to the config file's folder, <c>/</c>-separated; a URL as it is.</summary>
    public string Shown(string key) => IsUrl(key) ? key : Path.GetRelativePath(directory, key).Replace('\\', '/');

    private byte[]? ReadFile(string fullPath, DiagnosticLocation at)
    {
        try
        {
            return File.ReadAllBytes(fullPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problems.Add(ConfigCodes.Unreadable.At(at, $"cannot read the OpenAPI document {Shown(fullPath)}: {e.Message}"));
            return null;
        }
    }

    /// <summary>The document's bytes, and the media type it was served as; null bytes when it can't be fetched (reported).</summary>
    private (byte[]? Bytes, string? MediaType) Fetch(Uri uri, DiagnosticLocation at)
    {
        if (Refused(uri) is { } why)
        {
            problems.Add(ConfigCodes.Unreadable.At(at, why));
            return (null, null);
        }

        try
        {
            // The one network connection haruspex opens: SECURITY.md says what a fetch does and doesn't do, so a change here changes it too.
            // No credentials and no cookies are ever sent: the document is fetched as anyone may fetch it.
            // No redirect is followed: the IR names the document by the URL the config file writes, so a document served from another
            // is named there instead.
            // Over http, which Refused allows only on this machine, no proxy is used: one the environment names would be sent the URL, and
            // its answer taken for the service's.
            using var handler = new SocketsHttpHandler
            {
                Credentials = null,
                UseCookies = false,
                PreAuthenticate = false,
                AllowAutoRedirect = false,
                UseProxy = uri.Scheme != Uri.UriSchemeHttp,
            };
            using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout };
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = client.Send(request);
            if (response.StatusCode is >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest)
            {
                var location = response.Headers.Location is { } to ? new Uri(uri, to).AbsoluteUri : "nowhere it says";
                problems.Add(ConfigCodes.Unreadable.At(at, $"cannot fetch the OpenAPI document {uri}: it answered {(int)response.StatusCode} {response.ReasonPhrase}, pointing to {location}. A redirect is not followed, since the IR names a document by the URL written: name the URL it points to instead."));
                return (null, null);
            }

            if (response.StatusCode is < HttpStatusCode.OK or >= HttpStatusCode.MultipleChoices)
            {
                problems.Add(ConfigCodes.Unreadable.At(at, $"cannot fetch the OpenAPI document {uri}: it answered {(int)response.StatusCode} {response.ReasonPhrase}. A run never falls back to an earlier copy: keep a copy beside the config file and name that to work without it."));
                return (null, null);
            }

            using var body = response.Content.ReadAsStream();
            using var copy = new MemoryStream();
            body.CopyTo(copy);
            return (copy.ToArray(), response.Content.Headers.ContentType?.MediaType);
        }
        // What a fetch can throw: an HttpRequestException for most failures, a reply that isn't HTTP and a body cut short included; an
        // IOException reading the body; a bare SocketException when the server resets the connection before the client has asked the
        // socket for its remote end, which HttpClient doesn't wrap; and, for a fetch that takes too long, an exception whose inner one
        // is a TimeoutException. Each is a fetch that failed, never an exception out of the config reader
        // (docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md).
        catch (Exception e) when (e is HttpRequestException or IOException or SocketException or InvalidOperationException || e.InnerException is TimeoutException)
        {
            problems.Add(ConfigCodes.Unreadable.At(at, $"cannot fetch the OpenAPI document {uri}: {WhatWentWrong(e)} A run never falls back to an earlier copy: keep a copy beside the config file and name that to work without the network."));
            return (null, null);
        }
    }

    /// <summary>
    /// What went wrong in a fetch, as one sentence: the exception's message, and, after an <see cref="HttpRequestException"/>'s, its
    /// innermost cause's. An <see cref="HttpRequestException"/> often says only that sending or reading failed ("An error occurred
    /// while sending the request."), and what failed is in the exception it wraps ("Connection reset by peer"). When its own message
    /// already names the cause, as for a refused connection or an unknown host ("Connection refused (127.0.0.1:9)"), the cause is
    /// not said twice.
    /// </summary>
    internal static string WhatWentWrong(Exception e)
    {
        var cause = e;
        while (cause.InnerException is { } inner)
            cause = inner;
        var said = e.Message.TrimEnd('.');
        var why = cause.Message.TrimEnd('.');
        if (e is HttpRequestException && cause != e && !said.Contains(why, StringComparison.Ordinal))
            said += $": {why}";
        return said + ".";
    }
}
