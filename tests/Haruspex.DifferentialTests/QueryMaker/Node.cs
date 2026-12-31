using System.Collections.Immutable;
using System.Text;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// A node of a generated procedure: text with holes, each filled by a child. The tree is generic on purpose, so the shrinker
/// can make any part smaller by the same few moves (drop an optional clause or a list item, put a child or a NULL in a node's
/// place) without knowing every form the generator writes. Whether a smaller tree is still a valid procedure is the server's
/// to say: the shrinker keeps a change only while the procedure still compiles, runs and breaks the same claim.
/// </summary>
/// <param name="Role">What the node is.</param>
/// <param name="Family">An expression's family; null for anything else.</param>
/// <param name="Parts">
/// The text around the children: one more than there are children, so <c>Parts[0]</c>, child 0, <c>Parts[1]</c>, child 1 and so
/// on. A list has two parts whatever its length: the text before it, its separator, and a third, the text after it.
/// </param>
/// <param name="Kids">The children, in order.</param>
internal sealed record Node(Role Role, Family? Family, ImmutableArray<string> Parts, ImmutableArray<Node> Kids)
{
    public static readonly Node Empty = new(Role.Optional, null, [""], []);

    /// <summary>A node from text and children in the order written: each string is text, each node a child.</summary>
    public static Node Of(Role role, Family? family, params object[] pieces)
    {
        var parts = ImmutableArray.CreateBuilder<string>();
        var kids = ImmutableArray.CreateBuilder<Node>();
        var text = new StringBuilder();
        foreach (var piece in pieces)
        {
            switch (piece)
            {
                case string s:
                    text.Append(s);
                    break;
                case Node n:
                    parts.Add(text.ToString());
                    text.Clear();
                    kids.Add(n);
                    break;
                default:
                    throw new ArgumentException($"A piece of a node is text or a node, not {piece?.GetType().Name}.", nameof(pieces));
            }
        }

        parts.Add(text.ToString());
        return new Node(role, family, parts.ToImmutable(), kids.ToImmutable());
    }

    public static Node Text(string text) => new(Role.Fixed, null, [text], []);

    public static Node Expr(Family family, params object[] pieces) => Of(Role.Expression, family, pieces);

    public static Node Condition(params object[] pieces) => Of(Role.Predicate, null, pieces);

    public static Node Optional(params object[] pieces) => Of(Role.Optional, null, pieces);

    /// <summary>A list of <paramref name="items"/> between <paramref name="before"/> and <paramref name="after"/>, separated by <paramref name="separator"/>.</summary>
    public static Node List(string before, string separator, string after, IEnumerable<Node> items) =>
        new(Role.List, null, [before, separator, after], [.. items]);

    /// <summary>A string whose text is <paramref name="text"/>, with each quote in it doubled as it is written, so the tree inside is one of the procedure's own.</summary>
    public static Node Quoted(Node text) => Of(Role.Quoted, null, text);

    public bool IsEmpty => Kids.IsEmpty && Parts.All(p => p.Length == 0);

    /// <summary>The node with child <paramref name="index"/> replaced.</summary>
    public Node With(int index, Node kid) => this with { Kids = Kids.SetItem(index, kid) };

    /// <summary>Every node of the tree, this one first, depth first in the order written.</summary>
    public IEnumerable<Node> Descendants()
    {
        yield return this;
        foreach (var kid in Kids)
        {
            foreach (var d in kid.Descendants())
                yield return d;
        }
    }

    public override string ToString()
    {
        var text = new StringBuilder();
        Write(text);
        return text.ToString();
    }

    public void Write(StringBuilder text)
    {
        if (Role == Role.List)
        {
            text.Append(Parts[0]);
            for (var i = 0; i < Kids.Length; i++)
            {
                if (i > 0)
                    text.Append(Parts[1]);
                Kids[i].Write(text);
            }

            text.Append(Parts[2]);
            return;
        }

        if (Role == Role.Quoted)
        {
            text.Append("N'").Append(Kids[0].ToString().Replace("'", "''", StringComparison.Ordinal)).Append('\'');
            return;
        }

        for (var i = 0; i < Kids.Length; i++)
        {
            text.Append(Parts[i]);
            Kids[i].Write(text);
        }

        text.Append(Parts[^1]);
    }

    // Records compare their arrays by reference; the shrinker needs no equality, so a node is equal only to itself.
    public bool Equals(Node? other) => ReferenceEquals(this, other);

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}
