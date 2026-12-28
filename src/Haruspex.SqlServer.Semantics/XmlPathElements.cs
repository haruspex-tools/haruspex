namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The element <c>FOR XML PATH</c> writes a row as, taken a column at a time: a name's steps open elements, one left open by the column before
/// is gone on with, and its last step is an attribute or content of the innermost. The server writes an element's attributes before its content, so it refuses an attribute that
/// comes after any; names are compared exactly (observed: <c>A_document_s_attributes_come_before_its_content_and_once_each</c>).
/// </summary>
public sealed class XmlPathElements
{
    private const string Instruction = "processing-instruction(";

    private static readonly string[] Contents = ["*", "node()", "text()", "data()", "comment()"];

    private readonly Element row = new("");

    /// <summary>Whether a column's name makes it an attribute of the row's own element.</summary>
    /// <param name="name">The column's name, null for a column without one.</param>
    public static bool IsOfRow(string? name) => name is not null && Path(name) is [['@', ..]];

    /// <summary>Whether a column's name makes it an attribute.</summary>
    /// <param name="name">The column's name, null for a column without one.</param>
    public static bool IsAttribute(string? name) => name is not null && Path(name) is [.., ['@', ..]];

    /// <summary>Takes the next column's name, and says whether it fits those before it. Once one doesn't, the rest mean nothing.</summary>
    /// <param name="name">The column's name, null for a column without one, which is content of the row.</param>
    public XmlPathName Add(string? name)
    {
        if (name is null)
        {
            row.Write();
            return XmlPathName.Fits;
        }

        if (Path(name) is not { } path)
            return XmlPathName.NotRead;
        var element = path[..^1].Aggregate(row, (around, step) => around.Open(step));
        var last = path[^1];
        if (last[0] == '@')
        {
            return element.HasContent ? XmlPathName.AttributeAfterContent
                : element.Attributes.Add(last) ? XmlPathName.Fits
                : XmlPathName.AttributeTwice;
        }

        if (IsContent(last))
            element.Write();
        else
            element.Open(last).Write();
        return XmlPathName.Fits;
    }

    /// <summary>The steps of a name, or null where one is none the server surely takes.</summary>
    private static string[]? Path(string name)
    {
        var steps = name.Split('/');
        var last = steps[^1];
        return steps[..^1].All(IsName) && (IsContent(last) || IsName(last.StartsWith('@') ? last[1..] : last)) ? steps : null;
    }

    private static bool IsContent(string step) =>
        Contents.Contains(step, StringComparer.Ordinal)
        || (step.StartsWith(Instruction, StringComparison.Ordinal) && step.EndsWith(')') && IsName(step[Instruction.Length..^1]));

    /// <summary>
    /// Whether <paramref name="step"/> is an XML name the server takes as it is: without a prefix, which needs a declaration (6846), and not <c>xmlns</c>,
    /// which it refuses (6867). A name with a letter beyond Latin-1 isn't taken for one, as which of those XML allows isn't looked up here.
    /// </summary>
    /// <param name="step">A step of a column's name, or the name of the row's or the root's element.</param>
    public static bool IsName(string step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.Length > 0 && step != "xmlns" && (IsLetter(step[0]) || step[0] == '_') && step.All(c => IsLetter(c) || char.IsAsciiDigit(c) || c is '_' or '-' or '.');

        // The letters of Latin-1, whose × and ÷ are none.
        static bool IsLetter(char c) => char.IsAsciiLetter(c) || c is >= 'À' and <= 'ÿ' and not ('×' or '÷');
    }

    private sealed class Element(string name)
    {
        private Element? open;

        public bool HasContent { get; private set; }

        public HashSet<string> Attributes { get; } = new(StringComparer.Ordinal);

        /// <summary>The element of this name inside, the last one where it is still open.</summary>
        public Element Open(string inner)
        {
            HasContent = true;
            return open is not null && open.Is(inner) ? open : open = new Element(inner);
        }

        /// <summary>Writes content of this element's own, which closes the one inside.</summary>
        public void Write()
        {
            HasContent = true;
            open = null;
        }

        private bool Is(string other) => name.Equals(other, StringComparison.Ordinal);
    }
}
