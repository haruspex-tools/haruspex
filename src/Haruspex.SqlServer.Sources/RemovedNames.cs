using System.Text.RegularExpressions;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// The objects that a statement may take away, or part of which it may: each it drops, renames or moves, and each table that it takes a constraint or an index from. A key that a
/// script added before may be gone with its table (<see cref="ModuleTransactions"/>).
/// </summary>
internal static partial class RemovedNames
{
    /// <summary>What stands for the rest of a name that a string only begins.</summary>
    private const string Rest = "$(Rest)";

    /// <summary>The names of what a statement takes away itself; <see cref="WrittenName.Any"/> where what it takes isn't named.</summary>
    /// <param name="statement">The statement.</param>
    public static IEnumerable<RemovedName> Of(TSqlStatement statement) => statement switch
    {
        DropObjectsStatement drop => drop.Objects.Where(IsPermanent).Select(o => new RemovedName(Written(o), drop is DropTableStatement)),
        DropIndexStatement drop => SyntaxReader.DroppedIndexes(drop).Select(d => d.Table).Where(IsPermanent).Select(Table),
        AlterTableDropTableElementStatement { SchemaObjectName: var table } => IsPermanent(table) ? [Table(table)] : [],
        CreateIndexStatement index when SyntaxReader.DropsExisting(index) => IsPermanent(index.OnName) ? [Table(index.OnName)] : [],
        AlterSchemaStatement transfer => [Table(transfer.ObjectName)],
        DropSchemaStatement => [AnyTable],
        _ when Renaming.Of(statement) is { } renaming => Renamed(renaming),
        _ => [],
    };

    /// <summary>
    /// The names of what a string may take away, where SQL that is built when the script runs holds it. One that parses names it, and where it doesn't end with a <c>;</c>, more of the
    /// last name may follow. Of any other, the word after <c>DROP</c> says whether it may be a table, or a module or the view that a trigger is on.
    /// </summary>
    /// <param name="text">The string.</param>
    public static IReadOnlyList<RemovedName> In(string text)
    {
        var removals = Removal().Matches(text);
        if (removals.Count == 0)
            return [];
        if (LiteralDynamicSql.Parsed(text) is not { } script)
            return [.. removals.SelectMany(OfWord).Select(n => n with { IsBegun = true }).Distinct()];
        var parts = new Parts();
        script.Accept(parts);
        var isWhole = text.TrimEnd().EndsWith(';');
        return [.. parts.Statements.SelectMany(Of).Select(n => isWhole ? n : n with { Name = Begun(n.Name) }).Concat(parts.Strings.SelectMany(In)).Distinct()];

        // What a name without a schema begins may be the schema.
        static ObjectName Begun(ObjectName name) => name.Schema == WrittenName.AnySchema ? WrittenName.Any : name with { Name = name.Name + Rest };
    }

    /// <summary>What a text that doesn't parse may take away, by the words it has; anything, where it isn't known or a variable in it may stand for a word.</summary>
    /// <param name="text">The text; null when it isn't known.</param>
    public static IEnumerable<RemovedName> InUnread(string? text) =>
        text is null || LiteralDynamicSql.HoldsVariable(text) ? [AnyTable] : Removal().Matches(text).SelectMany(OfWord).Distinct();

    /// <summary>What a removal that isn't followed by its whole name may take away; nothing for a kind of object that is neither a table, or part of one, nor a module.</summary>
    private static IEnumerable<RemovedName> OfWord(Match removal) =>
        removal.Groups["other"].Success ? [] : [new RemovedName(WrittenName.Any, !removal.Groups["module"].Success)];

    private static RemovedName AnyTable => new(WrittenName.Any, MayBeTable: true);

    private static RemovedName Table(SchemaObjectName name) => new(Written(name), MayBeTable: true);

    /// <summary>A name as it is written, which may be of any schema where it gives none.</summary>
    /// <param name="name">The name.</param>
    public static ObjectName Written(SchemaObjectName name) =>
        name.SchemaIdentifier is null ? SyntaxReader.Name(name) with { Schema = WrittenName.AnySchema } : SyntaxReader.Name(name);

    // A rename of a part of a table, a column or an index, takes no key away.
    private static IEnumerable<RemovedName> Renamed(Renaming renaming) => renaming switch
    {
        { Whole: { Name: var name } whole } => [new RemovedName(new ObjectName(whole.Schema ?? WrittenName.AnySchema, name), MayBeTable: true)],
        { Parts: [.., not null] } => [],
        _ => [AnyTable],
    };

    private static bool IsPermanent(SchemaObjectName name) => !name.BaseIdentifier.Value.StartsWith('#');

    [GeneratedRegex(@"\bDROP\b(\s+((?<module>PROC|PROCEDURE|TRIGGER|VIEW)|(?<other>DATABASE|FUNCTION|LOGIN|PERIOD|ROLE|SECURITY|SERVER|USER))\b)?|DROP_EXISTING|\bsp_rename\b|\bSCHEMA\b.*\bTRANSFER\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Removal();

    private sealed class Parts : TSqlFragmentVisitor
    {
        public List<TSqlStatement> Statements { get; } = [];

        public List<string> Strings { get; } = [];

        public override void Visit(TSqlStatement node) => Statements.Add(node);

        public override void Visit(StringLiteral node) => Strings.Add(node.Value);
    }
}
