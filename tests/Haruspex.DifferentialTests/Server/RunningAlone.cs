namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// The tests of the cryptographic functions, which xunit runs when no other test of the run is running: they decrypt with keys
/// they made, and many of their calls fail on purpose. On 12 Dec 2026, with several runs on one server, it ended seven
/// connections that were in use, each with error 4014 (a fatal error reading the connection's encrypted bytes, 0x80090304). It
/// recorded a failed decryption (0x80090010) at most 171 ms before six of them, and within 4 ms of the seventh, where it
/// recorded one in about 1% of the afternoon's seconds. That the one causes the other is likely, not proven: it did not happen
/// again in 300 tries. Run alone, these can't end a connection of another test of the same run; they still may one of another
/// run. Should it happen again, the failure says what the server recorded (<see cref="ServerRecordAttribute"/>).
/// </summary>
/// <remarks>
/// The sweeps decrypt beside the other tests: <c>CatalogueSweepGridTests</c>, over the expressions of <c>CatalogueSweep</c>, and
/// <c>ForJsonObservationTests</c> and <c>ExecObservationTests</c>, over those of <c>AutoPlacement</c>. They make no key and no
/// ciphertext, and the server recorded no 0x80090010 for any of the three, each run by itself, where it recorded 102 for the tests
/// here. The query maker's tests and batches decrypt beside the others too, with no key and no ciphertext, and left none by themselves
/// on 23 Dec 2026, where the tests here left 101, and again on 31 Dec, once it wrote calls and strings, where these left 102.
/// </remarks>
[CollectionDefinition(DisableParallelization = true)]
public sealed class RunningAlone;
