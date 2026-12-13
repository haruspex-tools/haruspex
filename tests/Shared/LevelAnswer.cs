namespace Haruspex.TestSupport;

/// <summary>What the server gives: the first value as text, or an error's number.</summary>
/// <param name="Value">The whole value.</param>
/// <param name="Short">The part of it, or the word for it, that the page shows.</param>
internal sealed record LevelAnswer(string Value, string Short)
{
    public LevelAnswer(string value)
        : this(value, value)
    {
    }
}
