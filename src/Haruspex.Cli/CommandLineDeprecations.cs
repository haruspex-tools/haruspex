using System.CommandLine;
using System.CommandLine.Parsing;
using Haruspex.Config;
using Haruspex.Diagnostics;

namespace Haruspex.Cli;

/// <summary>
/// The command line and the environment read under the names they had: each command, option and variable the table of
/// deprecations replaces (<see cref="Deprecations"/>) still works as its new name does, and each use warns (HAR6047). Why:
/// docs/decisions/0171-a-name-is-deprecated-before-it-is-removed.md.
/// </summary>
/// <remarks>
/// <para>
/// An old command or option is an alias of the new one while the command line is parsed, so the parser reads it exactly as it reads
/// the new one: its value, <c>--old=value</c>, a short alias bundled with others. A use is found among the parser's own tokens, so a
/// word after <c>--</c>, which is always an argument, is never taken for one. The aliases are taken off once the command line is
/// parsed, so <c>--help</c>, which reads the tree after the parse, never shows one, and neither does the nearest option an unknown
/// one is told of.
/// </para>
/// <para>
/// An old variable's value is read under the new name, unless the new one is set too: then the new one is read and the old one
/// ignored, with the warning saying so, rather than refusing the run, since a CI service may set a variable the person can't unset.
/// </para>
/// </remarks>
internal static class CommandLineDeprecations
{
    /// <summary>Adds each old command and option in <paramref name="table"/> to <paramref name="root"/>'s tree, as an alias of its new name.</summary>
    public static void Alias(RootCommand root, Deprecations table)
    {
        foreach (var entry in table.Of(DeprecatedKind.Command))
            Command(root, entry.Where).Subcommands.Single(c => c.Name == entry.New).Aliases.Add(entry.Old);
        foreach (var entry in table.Of(DeprecatedKind.Option))
            Option(Command(root, entry.Where), entry.New).Aliases.Add(entry.Old);
    }

    /// <summary>Takes the aliases <see cref="Alias"/> added off <paramref name="root"/>'s tree, once the command line is parsed.</summary>
    public static void RemoveAliases(RootCommand root, Deprecations table)
    {
        foreach (var entry in table.Of(DeprecatedKind.Command))
            Command(root, entry.Where).Subcommands.Single(c => c.Name == entry.New).Aliases.Remove(entry.Old);
        foreach (var entry in table.Of(DeprecatedKind.Option))
            Option(Command(root, entry.Where), entry.New).Aliases.Remove(entry.Old);
    }

    /// <summary>
    /// A warning for each old command and option the command line uses, in the order written; and an error for each option given
    /// under both its names, which are one option, so one of the two would be read and the other dropped.
    /// </summary>
    public static (List<Diagnostic> Warnings, List<Diagnostic> Errors) Found(ParseResult parsed, Deprecations table)
    {
        var warnings = new List<Diagnostic>();
        var errors = new List<Diagnostic>();
        var command = parsed.CommandResult.Command;
        var path = Path(parsed.CommandResult);
        var tokens = parsed.Tokens.TakeWhile(t => t.Type != TokenType.DoubleDash).ToList();
        foreach (var token in tokens)
        {
            if (token.Type == TokenType.Command && table.Of(DeprecatedKind.Command).FirstOrDefault(e => e.Old == token.Value) is { } renamed)
                warnings.Add(CliCodes.DeprecatedName.At(null, $"the command {renamed.Old} is deprecated: run haruspex {Joined(renamed.Where, renamed.New)} instead. haruspex {renamed.RemovedIn} removes it."));
            if (token.Type != TokenType.Option || table.Of(DeprecatedKind.Option).FirstOrDefault(e => e.Old == token.Value && e.Where == path) is not { } entry)
                continue;
            warnings.Add(CliCodes.DeprecatedName.At(null, $"{entry.Old} is deprecated: write {entry.New} instead. haruspex {entry.RemovedIn} removes it."));
            var option = Option(command, entry.New);
            var names = new[] { option.Name }.Concat(option.Aliases).Where(n => n != entry.Old).ToHashSet(StringComparer.Ordinal);
            if (tokens.Any(t => t.Type == TokenType.Option && names.Contains(t.Value)) && !errors.Any(e => e.Message.StartsWith(entry.Old + " ", StringComparison.Ordinal)))
                errors.Add(CliCodes.OptionsApart.At(null, $"{entry.Old} and {entry.New} are one option, {entry.Old} its old name, so one of the two would be dropped: give {entry.New} alone."));
        }

        return (warnings, errors);
    }

    /// <summary>
    /// <paramref name="terminal"/> with each old variable's value under its new name, unless the new one is set; and a warning for
    /// each old variable set.
    /// </summary>
    public static (Terminal Terminal, List<Diagnostic> Warnings) Environment(Terminal terminal)
    {
        var warnings = new List<Diagnostic>();
        Dictionary<string, string>? environment = null;
        foreach (var entry in terminal.Deprecations.Of(DeprecatedKind.EnvironmentVariable))
        {
            if (terminal.Variable(entry.Old) is not { } value)
                continue;
            if (terminal.Variable(entry.New) is not null)
            {
                warnings.Add(CliCodes.DeprecatedName.At(null, $"the variable {entry.Old} is deprecated, and ignored since {entry.New} is set: unset {entry.Old}. haruspex {entry.RemovedIn} removes it."));
                continue;
            }

            warnings.Add(CliCodes.DeprecatedName.At(null, $"the variable {entry.Old} is deprecated: set {entry.New} instead. haruspex {entry.RemovedIn} removes it."));
            environment ??= new Dictionary<string, string>(terminal.Environment, StringComparer.Ordinal);
            environment[entry.New] = value;
        }

        return (environment is null ? terminal : terminal.WithEnvironment(environment), warnings);
    }

    /// <summary>The command a table's entry names by its place: <c>""</c> for <c>haruspex</c> itself, otherwise its subcommands' names, by spaces.</summary>
    private static Command Command(RootCommand root, string where)
    {
        Command command = root;
        foreach (var name in where.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            command = command.Subcommands.Single(c => c.Name == name);
        return command;
    }

    /// <summary>The option of <paramref name="command"/> that <paramref name="name"/> names, by its name or an alias.</summary>
    private static Option Option(Command command, string name) =>
        command.Options.Single(o => o.Name == name || o.Aliases.Contains(name));

    /// <summary>The command a parse ran, as a table's entry names it: its subcommands' names below <c>haruspex</c>, by spaces.</summary>
    private static string Path(CommandResult result)
    {
        var names = new List<string>();
        for (SymbolResult? at = result; at is CommandResult { Command: not RootCommand } command; at = command.Parent)
            names.Insert(0, command.Command.Name);
        return string.Join(' ', names);
    }

    private static string Joined(string where, string name) => where.Length == 0 ? name : $"{where} {name}";
}
