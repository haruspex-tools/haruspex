using System.Text.RegularExpressions;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// The batch an <c>EXEC (…)</c> or a call of <c>sp_executesql</c> runs when its SQL is written as literals, parsed: what it does is
/// as visible as a statement written in the body, so it is read as one (<see cref="WeakeningStatements"/>). SQL built at run time,
/// from a variable or an expression, isn't known, and isn't read.
/// </summary>
/// <remarks>
/// ScriptDom is told the offset, line and column at which the text's first character is in the file, so that what is
/// found in it is located in the file: exactly on the literal's first line and every line after it, and one column early on a line
/// for each quotation mark doubled before it there; and one line early for each line before it that the literal continues with a
/// backslash, which its value doesn't hold (<see cref="ServerReading"/>); and some columns late after a name that <see cref="Parsed"/> put in brackets. One run on a linked server (<c>EXEC (…) AT</c>) runs elsewhere, and isn't read.
/// </remarks>
internal static partial class LiteralDynamicSql
{
    /// <summary>The batch <paramref name="statement"/> runs as dynamic SQL, parsed; null when it runs none, or none written as literals that parses.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="surely">
    /// Whether the call must surely be of <c>sp_executesql</c>, for what a claim rests on. Otherwise one whose name may be it counts, as
    /// for a change that takes a claim away (<see cref="SystemNames"/>).
    /// </param>
    public static TSqlScript? Batch(TSqlStatement statement, bool surely = false)
    {
        if (Run(statement) is not { } run || Literals(run, surely ? NameComparison.Folds : SystemNames.May) is not { Count: > 0 } literals)
            return null;
        var first = literals[0];
        var quote = first is StringLiteral { IsNational: true } ? 2 : 1;
        return Parsed(string.Concat(literals.Select(TextOf)), first.StartOffset + quote, first.StartLine, first.StartColumn + quote);
    }

    /// <summary>The text <paramref name="statement"/> runs as dynamic SQL where it is written as literals, whether or not it parses; null for any other.</summary>
    /// <param name="statement">The statement.</param>
    public static string? Text(TSqlStatement statement) =>
        Run(statement) is { } run && Literals(run, SystemNames.May) is { Count: > 0 } literals ? string.Concat(literals.Select(TextOf)) : null;

    /// <summary>
    /// <paramref name="text"/> as the server parses it; null when it doesn't parse. A SQLCMD variable written in a name without brackets
    /// (<c>ALTER TABLE $(Schema).stock</c>) is no T-SQL until a deployment gives its value, so text that doesn't parse is tried again with each such name in brackets.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="offset">Where its first character is in the file.</param>
    /// <param name="line">The line that character is on.</param>
    /// <param name="column">The column it is at.</param>
    public static TSqlScript? Parsed(string text, int offset = 0, int line = 1, int column = 1)
    {
        return Parse(text) ?? (SqlcmdVariableReference.IsIn(text) ? Parse(NameWithVariable().Replace(text, m => m.Groups["name"].Success ? $"[{m.Value}]" : m.Value)) : null);

        TSqlScript? Parse(string sql)
        {
            using var reader = new StringReader(sql);
            return ServerReading.AsServer(new TSql170Parser(initialQuotedIdentifiers: true).Parse(reader, out var errors, offset, line, column)) is TSqlScript script && errors.Count == 0 ? script : null;
        }
    }

    /// <summary>A name with a variable in it, as the group <c>name</c>; or a comment, a string or a name already in brackets or quotation marks, passed over whole.</summary>
    [GeneratedRegex("""--[^\r\n]*|/\*.*?\*/|'[^']*'|"[^"]*"|\[[^\]]*\]|(?<name>(?>[\w@#]*(?:\$\([^\s"()$]+\)[\w@#]*)+))""", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex NameWithVariable();

    /// <summary>What <paramref name="statement"/> runs on this server by an <c>EXEC</c>, its own or one whose rows an <c>INSERT</c> takes; null when it has none.</summary>
    /// <param name="statement">The statement.</param>
    public static ExecutableEntity? Run(TSqlStatement statement) => statement switch
    {
        ExecuteStatement { ExecuteSpecification: { LinkedServer: null } execute } => execute.ExecutableEntity,
        InsertStatement { InsertSpecification.InsertSource: ExecuteInsertSource { Execute: { LinkedServer: null } execute } } => execute.ExecutableEntity,
        _ => null,
    };

    /// <summary>Whether <paramref name="statement"/> runs a procedure named with a database (<c>stock.sys.sp_executesql</c>), whose text then runs in that one.</summary>
    /// <param name="statement">The statement.</param>
    public static bool RunsElsewhere(TSqlStatement statement) =>
        Run(statement) is ExecutableProcedureReference { ProcedureReference.ProcedureReference.Name.DatabaseIdentifier: not null };

    /// <summary>
    /// The text an argument of a procedure is written as; null when it isn't literal. In quotation marks or brackets it is a name to the parser,
    /// which the server passes as text.
    /// </summary>
    /// <param name="argument">The argument.</param>
    public static string? TextOf(ScalarExpression? argument) => argument switch
    {
        StringLiteral text => text.Value,
        IdentifierLiteral name => name.Value,
        _ => null,
    };

    /// <summary>
    /// The literals the SQL is written as: every string of <c>EXEC (…)</c>, or the statement argument of <c>sp_executesql</c>, by
    /// position or as <c>@stmt</c>; null when any of it isn't a literal.
    /// </summary>
    private static List<Literal>? Literals(ExecutableEntity entity, Func<string, string, bool> isNamed) => entity switch
    {
        ExecutableStringList list when list.Strings.All(s => s is StringLiteral) => [.. list.Strings.Cast<Literal>()],
        ExecutableProcedureReference { ProcedureReference.ProcedureReference.Name: { } called } call
            when isNamed(called.BaseIdentifier.Value, "sp_executesql")
            && call.Parameters.FirstOrDefault(p => p.Variable is null || isNamed(p.Variable.Name, "@stmt")) is { ParameterValue: StringLiteral or IdentifierLiteral } statement =>
            [(Literal)statement.ParameterValue],
        _ => null,
    };
}
