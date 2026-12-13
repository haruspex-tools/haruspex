using System.Reflection;
using Haruspex.DifferentialTests.Server;
using Xunit.Sdk;
using Xunit.v3;

[assembly: ServerRecord]

namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// Adds to the failure of a test that lost its connection what the server recorded of the connections it ended, which the
/// client is not told: whether a session was killed, or its bytes could not be read, and the error. The server keeps few such
/// records, so it is asked at once. The test fails as it did, with its own error first; it is not run again.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class ServerRecordAttribute : BeforeAfterTestAttribute
{
    // What SqlClient and the server say of a connection that ended under a command.
    private static readonly string[] Lost =
    [
        "A severe error occurred on the current command", "A transport-level error has occurred", "the session is in the kill state",
        "The connection is broken", "The connection was not closed. The connection's current state is", "A connection was successfully established with the server, but then an error",
    ];

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        var context = TestContext.Current;
        if (context.TestState is { Result: TestResult.Failed, ExceptionMessages: { } messages } && IsLost(messages)
            && context.GetFixture<SqlServerFixture>().AsTask().Result is { } server)
        {
            throw new XunitException("The test lost its connection. " + server.EndedConnections());
        }
    }

    /// <summary>Whether a failure's messages say that a connection ended while the test used it.</summary>
    internal static bool IsLost(IEnumerable<string> messages) =>
        messages.Any(message => Lost.Any(lost => message.Contains(lost, StringComparison.OrdinalIgnoreCase)));
}
