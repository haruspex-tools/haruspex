using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// The batch an <c>EXEC (…)</c> or a call of <c>sp_executesql</c> runs when its SQL is written as literals, parsed: what it does is
/// as visible as a statement written in the body, so it is read as one (<see cref="WeakeningStatements"/>). SQL built at run time,
/// from a variable or an expression, isn't known, and isn't read.
/// </summary>
/// <remarks>
/// The text is parsed after as many line breaks and spaces as put its first character where it is in the file, so that what is
/// found in it is located in the file: exactly on the literal's first line and every line after it, and one column early on a line
/// for each quotation mark doubled before it there; and one line early for each line before it that the literal continues with a
/// backslash, which its value doesn't hold (<see cref="ServerReading"/>). One run on a linked server (<c>EXEC (…) AT</c>) runs elsewhere, and isn't read.
/// </remarks>
internal static class LiteralDynamicSql
{
    /// <summary>The batch <paramref name="statement"/> runs as dynamic SQL, parsed; null when it runs none, or none written as literals that parses.</summary>
    /// <param name="statement">The statement.</param>
    public static TSqlScript? Batch(TSqlStatement statement)
    {
        if (statement is not ExecuteStatement { ExecuteSpecification: { LinkedServer: null } execute } || Literals(execute.ExecutableEntity) is not { Count: > 0 } literals)
            return null;
        var first = literals[0];
        var padding = new string('\n', first.StartLine - 1) + new string(' ', first.StartColumn - 1 + (first.IsNational ? 2 : 1));
        using var reader = new StringReader(padding + string.Concat(literals.Select(l => l.Value)));
        return ServerReading.AsServer(new TSql170Parser(initialQuotedIdentifiers: true).Parse(reader, out var errors)) is TSqlScript script && errors.Count == 0 ? script : null;
    }

    /// <summary>
    /// The literals the SQL is written as: every string of <c>EXEC (…)</c>, or the statement argument of <c>sp_executesql</c>, by
    /// position or as <c>@stmt</c>; null when any of it isn't a literal.
    /// </summary>
    private static List<StringLiteral>? Literals(ExecutableEntity entity) => entity switch
    {
        ExecutableStringList list when list.Strings.All(s => s is StringLiteral) => [.. list.Strings.Cast<StringLiteral>()],
        ExecutableProcedureReference { ProcedureReference.ProcedureReference.Name: { } called } call
            when called.BaseIdentifier.Value.Equals("sp_executesql", StringComparison.OrdinalIgnoreCase)
            && call.Parameters.FirstOrDefault(p => p.Variable is null || p.Variable.Name.Equals("@stmt", StringComparison.OrdinalIgnoreCase)) is { ParameterValue: StringLiteral statement } =>
            [statement],
        _ => null,
    };
}
