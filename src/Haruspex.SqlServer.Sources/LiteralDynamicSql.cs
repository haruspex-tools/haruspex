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
/// backslash, which its value doesn't hold (<see cref="ServerReading"/>). One run on a linked server (<c>EXEC (…) AT</c>) runs elsewhere, and isn't read.
/// </remarks>
internal static class LiteralDynamicSql
{
    /// <summary>The batch <paramref name="statement"/> runs as dynamic SQL, parsed; null when it runs none, or none written as literals that parses.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="surely">
    /// Whether the call must surely be of <c>sp_executesql</c>, for what a claim rests on. Otherwise one whose name may be it counts, as
    /// for a change that takes a claim away (<see cref="SystemNames"/>).
    /// </param>
    public static TSqlScript? Batch(TSqlStatement statement, bool surely = false)
    {
        if (statement is not ExecuteStatement { ExecuteSpecification: { LinkedServer: null } execute } || Literals(execute.ExecutableEntity, surely ? NameComparison.Folds : SystemNames.May) is not { Count: > 0 } literals)
            return null;
        var first = literals[0];
        var quote = first.IsNational ? 2 : 1;
        using var reader = new StringReader(string.Concat(literals.Select(l => l.Value)));
        return ServerReading.AsServer(new TSql170Parser(initialQuotedIdentifiers: true).Parse(reader, out var errors, first.StartOffset + quote, first.StartLine, first.StartColumn + quote)) is TSqlScript script && errors.Count == 0 ? script : null;
    }

    /// <summary>
    /// The literals the SQL is written as: every string of <c>EXEC (…)</c>, or the statement argument of <c>sp_executesql</c>, by
    /// position or as <c>@stmt</c>; null when any of it isn't a literal.
    /// </summary>
    private static List<StringLiteral>? Literals(ExecutableEntity entity, Func<string, string, bool> isNamed) => entity switch
    {
        ExecutableStringList list when list.Strings.All(s => s is StringLiteral) => [.. list.Strings.Cast<StringLiteral>()],
        ExecutableProcedureReference { ProcedureReference.ProcedureReference.Name: { } called } call
            when isNamed(called.BaseIdentifier.Value, "sp_executesql")
            && call.Parameters.FirstOrDefault(p => p.Variable is null || isNamed(p.Variable.Name, "@stmt")) is { ParameterValue: StringLiteral statement } =>
            [statement],
        _ => null,
    };
}
