namespace Haruspex.Config;

/// <param name="Name">The key, as the reader knows it: for a key renamed (<see cref="Deprecations"/>), its new name.</param>
/// <param name="Line">Where the key is written.</param>
internal sealed record JsonMember(string Name, JsonValue Value, int Line, int Column)
{
    /// <summary>
    /// The key as the file writes it, which every problem's path names, so that a problem in a key written under its old name
    /// names what the person wrote: <see cref="Name"/>, unless the key was renamed.
    /// </summary>
    public string Written { get; init; } = Name;
}
