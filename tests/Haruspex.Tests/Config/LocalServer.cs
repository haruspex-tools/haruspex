using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Haruspex.Tests.Config;

/// <summary>
/// A server on this machine that answers each request with what <c>answer</c> gives for its path, or misbehaves as a test needs
/// (<see cref="HangingUp"/>, <see cref="Resetting"/>, <see cref="Replying"/>); no test reaches the network.
/// </summary>
/// <remarks>
/// It listens on port 0, so the system gives it a free port and it keeps that port from the start. Choosing a free port first
/// and binding to it afterwards (as an <see cref="HttpListener"/> must, since it can't bind port 0) left a gap in which another
/// process could take the port, and the test failed with "Address already in use". It speaks only as much HTTP/1.1 as the
/// fetcher needs: one GET per connection, answered with a status, a content type, a <c>Location</c> for a redirect and a body,
/// and the connection closed. Every read and write has a timeout, so a client that stops can't hang the run, and disposing the
/// server ends its wait for the next connection.
/// </remarks>
internal sealed class LocalServer : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly TcpListener listener = new(IPAddress.Loopback, 0);

    /// <summary>The whole reply, status line to body, for a request's path; null to hang up without one.</summary>
    private readonly Func<string, string>? reply;

    /// <summary>Whether each connection is reset as soon as it is accepted, before the request is read.</summary>
    private readonly bool resets;

    private readonly Thread thread;

    public LocalServer(Func<string, (int Status, string Body)> answer, string contentType = "application/json")
        : this(path => Reply(answer(path), contentType), resets: false)
    {
    }

    private LocalServer(Func<string, string>? reply, bool resets)
    {
        this.reply = reply;
        this.resets = resets;
        thread = Start();
    }

    /// <summary>
    /// A server that reads each request and closes the connection without answering, so a request to it gets no answer at all.
    /// It reads the request first because closing with unread bytes would reset the connection rather than close it.
    /// </summary>
    public static LocalServer HangingUp() => new(null, resets: false);

    /// <summary>
    /// A server that resets each connection as soon as it accepts it, as a firewall or a crashing service may: it closes the socket
    /// with a linger of zero, which sends a reset rather than closing in order.
    /// </summary>
    public static LocalServer Resetting() => new(null, resets: true);

    /// <summary>A server that reads each request and writes <paramref name="text"/> as the reply, whether or not it is HTTP.</summary>
    public static LocalServer Replying(string text) => new(_ => text, resets: false);

    public string Url => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";

    public List<string> Paths { get; } = [];

    public bool SawCredentials { get; private set; }

    public void Dispose()
    {
        listener.Dispose();
        thread.Join(Patience);
    }

    private Thread Start()
    {
        listener.Start();
        var serving = new Thread(Serve) { IsBackground = true };
        serving.Start();
        return serving;
    }

    private void Serve()
    {
        while (true)
        {
            Socket socket;
            try
            {
                socket = listener.AcceptSocket();
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            using (socket)
            {
                if (resets)
                {
                    socket.LingerState = new LingerOption(enable: true, seconds: 0);
                    continue;
                }

                try
                {
                    Answer(socket);
                }
                catch (Exception e) when (e is IOException or SocketException)
                {
                    // The client went away or stopped sending: the next connection is served as usual.
                }
            }
        }
    }

    private void Answer(Socket socket)
    {
        socket.ReceiveTimeout = socket.SendTimeout = (int)Patience.TotalMilliseconds;
        using var stream = new NetworkStream(socket);
        using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var line = (reader.ReadLine() ?? throw new IOException("The connection closed before a request.")).Split(' ');
        if (line.Length != 3)
            throw new IOException("The request line is not a method, a target and a version.");
        var path = line[1].Split('?')[0];
        for (var header = reader.ReadLine(); !string.IsNullOrEmpty(header); header = reader.ReadLine())
        {
            var name = header[..Math.Max(header.IndexOf(':', StringComparison.Ordinal), 0)];
            SawCredentials |= name.StartsWith("Auth", StringComparison.OrdinalIgnoreCase) || name.Equals("Cookie", StringComparison.OrdinalIgnoreCase);
        }

        lock (Paths)
            Paths.Add(path);
        if (reply is not null)
            stream.Write(Encoding.UTF8.GetBytes(reply(path)));
    }

    /// <summary>
    /// An HTTP/1.1 reply of <paramref name="answer"/>'s status and body, served as <paramref name="contentType"/>; for a redirect, the
    /// body is where it points, sent as <c>Location</c>, and the reply has no body.
    /// </summary>
    private static string Reply((int Status, string Body) answer, string contentType)
    {
        var (status, body) = answer;
        var redirect = status is >= 300 and < 400;
        var content = redirect ? "" : body;
        return new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {status} {Reason(status)}\r\n")
            .Append(CultureInfo.InvariantCulture, $"Content-Type: {contentType}\r\n")
            .Append(CultureInfo.InvariantCulture, $"Content-Length: {Encoding.UTF8.GetByteCount(content)}\r\n")
            .Append(redirect ? $"Location: {body}\r\n" : "")
            .Append("Connection: close\r\n\r\n")
            .Append(content)
            .ToString();
    }

    /// <summary>
    /// The reason phrase for a status, which the fetcher's messages name. Any other status gets a phrase of its own rather than an
    /// exception, since an exception on the server's thread would end the whole test run.
    /// </summary>
    private static string Reason(int status) => status switch
    {
        200 => "OK",
        302 => "Found",
        404 => "Not Found",
        _ => "Other",
    };
}
