namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// The tests that decrypt, which xunit runs when no other test of the run is running. On 12 Dec 2026, with several runs on one
/// server, it ended four connections that were in use, each with error 4014 (a fatal error reading the connection's encrypted
/// bytes, 0x80090304) and each within 139 ms of a decryption that failed, as many here do on purpose. That the failed decryption
/// causes it is likely, not proven: it did not happen again in 300 tries. Run alone, these can't end a connection of another test
/// of the same run; they still may one of another run. Should it happen again, the failure says what the server recorded
/// (<see cref="ServerRecordAttribute"/>).
/// </summary>
[CollectionDefinition(DisableParallelization = true)]
public sealed class RunningAlone;
