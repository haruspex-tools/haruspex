namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The element <c>FOR XML PATH</c> writes a row as, taken a column at a time: a name's steps open elements, one left open by the column before
/// is gone on with, and its last step is an attribute or content of the innermost. The server writes an element's attributes before its content, so it refuses an attribute that
/// comes after any; names are compared exactly (observed: <c>A_document_s_attributes_come_before_its_content_and_once_each</c>).
/// </summary>
/// <param name="names">How the names in the document are read.</param>
public sealed class XmlPathElements(XmlNames names)
{
    private const string Instruction = "processing-instruction(";

    private static readonly string[] Contents = ["*", "node()", "text()", "data()", "comment()"];

    private readonly Element row = new("");

    /// <summary>Whether a column's name makes it an attribute of the row's own element, whatever follows its <c>@</c>.</summary>
    /// <param name="name">The column's name, null for a column without one.</param>
    public static bool IsOfRow(string? name) => name?.StartsWith('@') == true && !name.Contains('/', StringComparison.Ordinal);

    /// <summary>Whether a column's name makes it an attribute.</summary>
    /// <param name="name">The column's name, null for a column without one.</param>
    public bool IsAttribute(string? name) => name is not null && name.Split('/') is [.., ['@', ..]] && Reading(name) == XmlPathName.Fits;

    /// <summary>Whether a column's name writes it where an element's text, a comment or an instruction is, none of which holds an <c>xml</c> (6853). <c>*</c> and <c>node()</c> do.</summary>
    /// <param name="name">The column's name, null for a column without one.</param>
    public bool IsText(string? name) => name?.Split('/') is [.., var last] && last is not ("*" or "node()") && IsContent(last) && Reading(name) == XmlPathName.Fits;

    /// <summary>Takes the next column's name, and says whether it fits those before it. Once one doesn't, the rest mean nothing.</summary>
    /// <param name="name">The column's name, null for a column without one, which is content of the row.</param>
    public XmlPathName Add(string? name)
    {
        if (name is null)
        {
            row.Write();
            return XmlPathName.Fits;
        }

        var reading = Reading(name);
        if (reading != XmlPathName.Fits)
            return reading;
        var path = name.Split('/');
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

    /// <summary>What a column's name is refused for by itself: a slash that starts or ends it, and then its steps from the first (observed: <c>A_path_is_refused_for_the_first_of_its_steps_that_is_none</c>).</summary>
    private XmlPathName Reading(string name)
    {
        if (name.StartsWith('/') || name.EndsWith('/'))
            return XmlPathName.EmptyStep;
        var steps = name.Split('/');
        for (var i = 0; i < steps.Length; i++)
        {
            var step = Step(steps[i], last: i == steps.Length - 1);
            if (step != XmlPathName.Fits)
                return step;
        }

        return XmlPathName.Fits;
    }

    private XmlPathName Step(string step, bool last)
    {
        if (step.Length == 0)
            return XmlPathName.EmptyStep;
        if (last && IsContent(step))
            return XmlPathName.Fits;

        // An instruction's own name has more it can't be, such as xml (6879), and a prefix may be looked for before what else is wrong with a step.
        if (step.StartsWith(Instruction, StringComparison.Ordinal) || (step[0] == '@' && !last && step.Contains(':', StringComparison.Ordinal)))
            return XmlPathName.NotRead;
        return names.Read(last && step[0] == '@' ? step[1..] : step) switch
        {
            XmlNameKind.Taken => XmlPathName.Fits,
            XmlNameKind.None => XmlPathName.NoName,
            XmlNameKind.Undeclared => XmlPathName.Undeclared,
            XmlNameKind.IsXmlns => XmlPathName.IsXmlns,
            _ => XmlPathName.NotRead,
        };
    }

    private bool IsContent(string step) =>
        Contents.Contains(step, StringComparer.Ordinal)
        || (step.StartsWith(Instruction, StringComparison.Ordinal) && step.EndsWith(')') && step[Instruction.Length..^1] is var target
            && !target.Equals("xml", StringComparison.OrdinalIgnoreCase) && !target.Contains(':', StringComparison.Ordinal) && names.Read(target) == XmlNameKind.Taken);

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
