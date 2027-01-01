using System.Xml.Linq;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// Whether the source writes a name as neither of two that are declared, but as either in another case, where the collation may take one for the other in some case
/// (<see cref="NameComparison.MayMeet"/>): <c>Cafe</c> beside <c>dbo.cafe</c> and <c>dbo.[Café]</c>, which is the second where case counts and accents don't. Every lookup here finds
/// a name ignoring case, so it would take it for the first.
/// </summary>
/// <remarks>
/// The rule is coarse, since such names are rare: wherever the text is, a statement, a key's column, a string or another object of that name, neither object is trusted. So nothing
/// that reads or changes an object has to ask which one it means. The texts are searched only where a namespace holds such a pair.
/// </remarks>
/// <param name="names">How the database compares names.</param>
internal sealed class Spellings(NameComparison names)
{
    private readonly List<(string File, string Text)> texts = [];
    private readonly List<(string File, XElement Model)> packages = [];
    private Dictionary<string, SourceLocation>? written;

    /// <summary>Adds a text SQL Server receives.</summary>
    /// <param name="file">Its file, which names each place in it.</param>
    /// <param name="text">The text.</param>
    public void Add(string file, string text)
    {
        if (!names.IgnoresCase)
            texts.Add((file, text));
    }

    /// <summary>Adds a package's model, whose texts and names of what an element refers to are searched.</summary>
    public void Add(string package, XElement model)
    {
        if (!names.IgnoresCase)
            packages.Add((package, model));
    }

    /// <summary>For each of <paramref name="objects"/> that isn't known, by its name, the place that writes one that may be it or another.</summary>
    /// <param name="objects">What one set of names holds.</param>
    public Dictionary<ObjectName, Redefinition> Objects(IReadOnlyList<ObjectName> objects)
    {
        var found = new Dictionary<ObjectName, Redefinition>();
        foreach (var (one, other) in names.Meeting(objects, o => [o.Schema, o.Name]))
        {
            if (Written([one.Schema, one.Name], [other.Schema, other.Name], one.ToString(), other.ToString()) is not { } written)
                continue;
            found.TryAdd(one, Of(one, written));
            found.TryAdd(other, Of(other, written));
        }

        return found;
    }

    /// <summary>The first place that writes a name that may be either of two parts of <paramref name="owner"/>: a table's columns, or a module's parameters; null when none does.</summary>
    /// <param name="owner">What holds them.</param>
    /// <param name="parts">Their names.</param>
    public Redefinition? Parts(ObjectName owner, IReadOnlyList<string> parts)
    {
        foreach (var (one, other) in names.Meeting(parts, p => [p]))
        {
            if (Written([one], [other], $"{owner}'s {one}", $"its {other}") is { } written)
                return Of(owner, written);
        }

        return null;
    }

    private static Redefinition Of(ObjectName name, (Respelling Respelling, SourceLocation At) written) =>
        new(name, RedefiningStatement.OtherSpelling, written.At) { Respelling = written.Respelling };

    private (Respelling Respelling, SourceLocation At)? Written(string[] one, string[] other, string first, string second)
    {
        written ??= Read();
        foreach (var (a, b) in one.Zip(other).Where(p => !NameComparison.Folds(p.First, p.Second)))
        {
            foreach (var (name, at) in written)
            {
                if (NameComparison.IsNeither(name, a, b))
                    return (new Respelling(name, first, second, names.Describe, at), at);
            }
        }

        return null;
    }

    /// <summary>Every name the texts write, and where each is first.</summary>
    private Dictionary<string, SourceLocation> Read()
    {
        var found = new Dictionary<string, SourceLocation>(StringComparer.Ordinal);
        foreach (var (file, text) in texts)
        {
            foreach (var name in LiteralDynamicSql.NamesIn(text))
            {
                if (!found.ContainsKey(name))
                    found.Add(name, Place(file, text, name));
            }
        }

        foreach (var (package, model) in packages)
        {
            foreach (var value in model.DescendantsAndSelf().SelectMany(e => e.Attributes().Select(a => a.Value).Concat(e.Nodes().OfType<XText>().Select(t => t.Value))).Distinct(StringComparer.Ordinal))
            {
                foreach (var name in LiteralDynamicSql.NamesIn(value))
                    found.TryAdd(name, new SourceLocation(package, 1, 1));
            }
        }

        return found;
    }

    /// <summary>Where a text first holds a name.</summary>
    private static SourceLocation Place(string file, string text, string name)
    {
        var at = Math.Max(text.IndexOf(name, StringComparison.Ordinal), 0);
        var before = text.AsSpan(0, at);
        return new SourceLocation(file, before.Count('\n') + 1, at - before.LastIndexOf('\n'));
    }
}
