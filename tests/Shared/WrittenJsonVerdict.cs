namespace Haruspex.TestSupport;

/// <summary>What a generated schema says of one value: the issues' messages and paths, and the text it sends where it accepts the value.</summary>
#pragma warning disable CA1812 // Made by the JSON reader, from what the script wrote, never by code.
internal sealed record WrittenJsonVerdict(string[] Messages, string[] Paths, string? Sent);
#pragma warning restore CA1812
