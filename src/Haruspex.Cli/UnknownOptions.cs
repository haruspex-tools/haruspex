using System.CommandLine;
using System.CommandLine.Parsing;

namespace Haruspex.Cli;

/// <summary>
/// The options on a command line that its command doesn't have, each named as one with the nearest it does have, rather than read
/// as the source, the object or the field; and those it does have that are written before the command, where the parser knows none.
/// </summary>
/// <remarks>
/// Every command has an optional positional argument (<c>generate</c>'s and <c>check</c>'s source, <c>init</c>'s, and
/// <c>explain</c>'s field), and the parser gives such an argument any token it can't match to an option. So <c>check
/// --verse</c> was read as a source called <c>--verse</c> and answered with "directory not found", which sent the person
/// looking for the wrong thing. A token is an option haruspex doesn't know when it starts with <c>-</c>, comes before any
/// <c>--</c> (after which every token is an argument, as on every command line), and is no option's value (<c>--out -x</c> writes
/// to a folder called <c>-x</c>), unless the option may be given without a value: <c>check --all --verse</c> is an unknown option,
/// not a folder for <c>--all</c>, which a folder whose name starts with <c>-</c> is written as <c>./-x</c> for. A lone <c>-</c> is
/// left as an argument, as it conventionally names a standard stream.
/// </remarks>
internal static class UnknownOptions
{
    /// <summary>One message for each option on the command line that its command doesn't have, in the order written.</summary>
    public static List<string> In(ParseResult parsed)
    {
        var command = parsed.CommandResult.Command;
        // By the token itself, not its text: in --out -x -x the first is the value and the second is not. An option whose value may
        // be left out (--all) takes a token it can't match only because nothing else claims it, so its value never counts.
        var values = parsed.CommandResult.Children.OfType<OptionResult>()
            .Where(o => o.Option.Arity.MinimumNumberOfValues > 0)
            .SelectMany(o => o.Tokens)
            .ToHashSet(ReferenceEqualityComparer.Instance);
        var unknown = new List<string>();
        var before = true;
        foreach (var token in parsed.Tokens)
        {
            if (token.Type == TokenType.DoubleDash)
                break;
            before = before && token.Type != TokenType.Command;
            if (token.Type != TokenType.Argument || token.Value.Length < 2 || token.Value[0] != '-' || values.Contains(token))
                continue;
            if (before && Owner(token.Value, command) is { } owner)
            {
                unknown.Add($"{Written(token.Value)} goes after the command: {Name(owner)} {Written(token.Value)}.");
                continue;
            }

            var nearest = Nearest(token.Value, command);
            unknown.Add($"{token.Value} is not an option of {Name(command)}{(nearest is null ? "" : $"; the nearest is {nearest}")}.");
        }

        return unknown;
    }

    /// <summary>
    /// The command that has the option <paramref name="written"/>, for one written before any command: the one on the command line, or where that
    /// is <c>haruspex</c> alone, the first that has it. Null when none has.
    /// </summary>
    private static Command? Owner(string written, Command command) =>
        (command is RootCommand ? command.Subcommands.Where(c => !c.Hidden) : [command])
            .FirstOrDefault(c => c.Options.Any(o => !o.Hidden && (o.Name == Written(written) || o.Aliases.Contains(Written(written)))));

    /// <summary>An option's name as written, without the value after <c>=</c>.</summary>
    private static string Written(string token) => token.Split('=', 2)[0];

    /// <summary>The command as it is typed, <c>haruspex check</c>.</summary>
    private static string Name(Command command) => command is RootCommand ? "haruspex" : $"haruspex {command.Name}";

    /// <summary>
    /// The command's option whose name is fewest edits from <paramref name="written"/>'s (its value after <c>=</c> left out), and at
    /// most two: a British spelling is one from the American, and <c>--verse</c> two from <c>--verbose</c>. None when none is that close,
    /// since a guess further off would mislead more than it helps.
    /// </summary>
    private static string? Nearest(string written, Command command)
    {
        var name = Written(written);
        return command.Options
            .Where(o => !o.Hidden)
            .SelectMany(o => new[] { o.Name }.Concat(o.Aliases))
            .Where(n => n.StartsWith("--", StringComparison.Ordinal))
            .Select(n => (Name: n, Distance: EditDistance.Between(name, n)))
            .Where(c => c.Distance <= EditDistance.Near)
            .OrderBy(c => c.Distance)
            .ThenBy(c => c.Name, StringComparer.Ordinal)
            .Select(c => c.Name)
            .FirstOrDefault();
    }
}
