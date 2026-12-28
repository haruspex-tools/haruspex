using System.Text;
using System.Text.RegularExpressions;

namespace Haruspex.Cli;

/// <summary>
/// What a fault in haruspex prints: each exception's type and where it was thrown, which a bug report needs. A message is left out, since .NET's name the value at fault, with
/// quotation marks or without, and it may be a string the SQL holds (docs/decisions/0267-a-message-shows-no-string-the-sql-holds.md). The message of an error of the file system
/// is given, since it says what the user can put right, without what it quotes.
/// </summary>
internal static partial class CrashReport
{
    /// <summary>The report of an exception, those inside it included.</summary>
    public static string Of(Exception fault)
    {
        var text = new StringBuilder();
        for (var e = fault; e is not null; e = e.InnerException)
        {
            text.Append(text.Length == 0 ? "" : "\n ---> ").Append(e.GetType()).Append(": ")
                .Append(e is IOException or UnauthorizedAccessException ? Quoted().Replace(e.Message, "'…'") : "(its message isn't shown, since it may hold a string of the SQL)");
            if (e.StackTrace is { } trace)
                text.Append('\n').Append(trace);
        }

        return text.ToString();
    }

    /// <summary>From a message's first quotation mark to its last, whatever is between: a value may hold marks and line breaks of its own.</summary>
    [GeneratedRegex("""['"].*['"]""", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Quoted();
}
