using System.CommandLine;
using System.CommandLine.Parsing;

namespace Haruspex.Cli;

/// <summary>
/// A word where the command should be that is no command of haruspex, such as <c>generated</c>. The parser says that a command is missing and then that each
/// word is unknown, which reads as several faults, the first untrue; and an option after the word would be read as <c>haruspex</c>'s own.
/// </summary>
internal static class MistypedCommand
{
    /// <summary>What to say of the word, with the nearest command, or all of them when none is near; null when the first word is a command or an option, or when the line parses.</summary>
    public static string? In(ParseResult parsed)
    {
        if (parsed.CommandResult.Command is not RootCommand root || parsed.Errors.Count == 0 || parsed.Tokens is not [{ Type: TokenType.Argument, Value: var word }, ..] || word.StartsWith('-'))
            return null;
        if (word is "help" or "version")
            return $"{word} is not a command of haruspex: write haruspex --{word}.";
        var commands = root.Subcommands.Where(c => !c.Hidden).Select(c => c.Name).ToList();
        var typed = word.ToLowerInvariant();
        var nearest = commands.Where(name => EditDistance.Between(typed, name) <= EditDistance.Near).MinBy(name => EditDistance.Between(typed, name));
        return $"{word} is not a command of haruspex; {(nearest is null ? $"its commands are {EnglishList.Of(commands)}" : $"the nearest is {nearest}")}.";
    }
}
