using Haruspex.Config;
using Haruspex.Emit.TypeScript;
using Haruspex.SqlServer.Model;

namespace Haruspex.Cli;

/// <summary>
/// The schemas <c>haruspex init</c> writes: one block for each schema that has a procedure, with a <c>prefix</c> where two schemas
/// have procedures that would be given one name, which <c>generate</c> refuses (HAR4303).
/// </summary>
/// <remarks>
/// <para>A schema written in two cases is one block, as the config file reads it, in the spelling most of its procedures use.</para>
/// <para>Of the schemas that share a name, the one with the most procedures keeps its names, the first in ordinal order where they
/// have as many, and each other takes its own name as a prefix. So the same source always gives the same file.</para>
/// <para>Only procedures' names are compared, by the rules of the config layer. A name that a type inference finds also takes needs
/// the whole project inferred, and <c>generate</c> says that one.</para>
/// </remarks>
internal sealed class StarterSchemas
{
    private readonly ReservedWords reserved = new(TypeScriptNames.Language, TypeScriptNames.IsReserved);

    /// <summary>A schema's block.</summary>
    /// <param name="Name">The schema, as most of its procedures spell it.</param>
    /// <param name="Prefix">What its procedures' names begin with; null where they need none.</param>
    /// <param name="With">The schema that keeps the names it shares; null without a prefix.</param>
    /// <param name="Shared">A name they share; null without a prefix.</param>
    internal sealed record Block(string Name, string? Prefix, string? With, string? Shared);

    /// <summary>The blocks of a source's procedures.</summary>
    public StarterSchemas(IReadOnlyList<ObjectName> procedures)
    {
        var schemas = procedures.GroupBy(p => p.Schema, StringComparer.OrdinalIgnoreCase)
            .Select(g => (
                Name: g.GroupBy(p => p.Schema, StringComparer.Ordinal).OrderByDescending(s => s.Count()).ThenBy(s => s.Key, StringComparer.Ordinal).First().Key,
                Procedures: g.ToList()))
            .OrderByDescending(s => s.Procedures.Count)
            .ThenBy(s => s.Name, StringComparer.Ordinal)
            .ToList();

        var keeps = new Dictionary<string, string>(StringComparer.Ordinal);
        var blocks = new List<Block>();
        foreach (var (name, own) in schemas)
        {
            var names = own.Select(p => Named(p, "")).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var shared = names.FirstOrDefault(keeps.ContainsKey);
            var prefix = shared is null ? "" : NamingRules.Part(name);
            blocks.Add(shared is null ? new Block(name, null, null, null) : new Block(name, prefix, keeps[shared], shared));
            foreach (var given in own.Select(p => Named(p, prefix)).OfType<string>())
                keeps.TryAdd(given, name);
        }

        Blocks = [.. blocks.OrderBy(b => b.Name, StringComparer.Ordinal)];
        var prefixes = blocks.ToDictionary(b => b.Name, b => b.Prefix ?? "", StringComparer.OrdinalIgnoreCase);
        Unsettled =
        [
            .. procedures.GroupBy(p => Named(p, prefixes[p.Schema]), p => p)
                .Where(g => g.Key is null || g.Count() > 1)
                .Select(g => (g.Key, (IReadOnlyList<string>)[.. g.Select(p => p.ToString()).Order(StringComparer.Ordinal)]))
                .OrderBy(g => g.Item2[0], StringComparer.Ordinal),
        ];
    }

    /// <summary>The blocks, in the order of their schemas' names.</summary>
    public IReadOnlyList<Block> Blocks { get; }

    /// <summary>The procedures no prefix settles: those of one name, with it, and those the rules give none, with null.</summary>
    public IReadOnlyList<(string? Name, IReadOnlyList<string> Procedures)> Unsettled { get; }

    private string? Named(ObjectName procedure, string prefix) => NamingRules.Default.For(null, prefix).Name(procedure.Name, reserved, out _);
}
