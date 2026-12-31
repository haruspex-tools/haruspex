namespace Haruspex.Config;

/// <summary>What OpenAPI says of a key that isn't sent both ways: only read (sent in a reply) or only written (sent in a request).</summary>
[Flags]
internal enum KeyMarks
{
    None = 0,
    ReadOnly = 1,
    WriteOnly = 2,
}
