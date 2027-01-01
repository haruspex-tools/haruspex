using System.Text.RegularExpressions;
using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Syntax;

/// <summary>
/// The batch an <c>EXEC (…)</c> or a call of <c>sp_executesql</c> runs when its SQL is written as literals, parsed: what it does is
/// as visible as a statement written in the body, so it is read as one. SQL built at run time,
/// from a variable or an expression, isn't known, and isn't read.
/// </summary>
/// <remarks>
/// ScriptDom is told the offset, line and column at which the text's first character is in the file, so that what is
/// found in it is located in the file: exactly on the literal's first line and every line after it, and one column early on a line
/// for each quotation mark doubled before it there; and one line early for each line before it that the literal continues with a
/// backslash, which its value doesn't hold (<see cref="ServerReading"/>); and some columns late after a name that <see cref="Parsed"/> put in brackets. One run on a linked server (<c>EXEC (…) AT</c>) runs elsewhere, and isn't read.
/// </remarks>
public static partial class LiteralDynamicSql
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
        return ParsedFrom(literals);
    }

    /// <summary>The batches that <paramref name="literals"/> hold together, parsed and placed in the file that they are in; null when they don't parse.</summary>
    /// <param name="literals">The literals that the SQL is written as, in order; at least one.</param>
    public static TSqlScript? ParsedFrom(IReadOnlyList<Literal> literals)
    {
        ArgumentNullException.ThrowIfNull(literals);
        var (offset, line, column) = Start(literals[0]);
        return Parsed(string.Concat(literals.Select(TextOf)), offset, line, column);
    }

    /// <summary>The parameters that the second argument of <c>sp_executesql</c> declares, placed in the file that it is in; null when it doesn't parse.</summary>
    /// <param name="literal">The argument.</param>
    public static IReadOnlyList<ProcedureParameter>? Parameters(Literal literal)
    {
        ArgumentNullException.ThrowIfNull(literal);
        const string Before = "CREATE PROCEDURE p ";
        var (offset, line, column) = Start(literal);
        return Parsed($"{Before}{TextOf(literal)}\nAS RETURN", offset - Before.Length, line, column - Before.Length) is { Batches: [{ Statements: [CreateProcedureStatement { StatementList.Statements.Count: 1 } procedure] }] }
            ? [.. procedure.Parameters]
            : null;
    }

    /// <summary>Where the first character that a literal holds is.</summary>
    private static (int Offset, int Line, int Column) Start(Literal literal)
    {
        var quote = literal is StringLiteral { IsNational: true } ? 2 : 1;
        return (literal.StartOffset + quote, literal.StartLine, literal.StartColumn + quote);
    }

    /// <summary>The text <paramref name="statement"/> runs as dynamic SQL where it is written as literals, whether or not it parses; null for any other.</summary>
    /// <param name="statement">The statement.</param>
    public static string? Text(TSqlStatement statement) =>
        Run(statement) is { } run && Literals(run, SystemNames.May) is { Count: > 0 } literals ? string.Concat(literals.Select(TextOf)) : null;

    /// <summary>
    /// <paramref name="text"/> as the server parses it; null when it doesn't parse. A SQLCMD variable written in a name without brackets
    /// (<c>ALTER TABLE $(Schema).stock</c>) is no T-SQL until a deployment gives its value, so text that doesn't parse is tried again with each such name in brackets,
    /// and one where no name can go (<c>SET ROWCOUNT $(Rows)</c>) as a number.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="offset">Where its first character is in the file.</param>
    /// <param name="line">The line that character is on.</param>
    /// <param name="column">The column it is at.</param>
    public static TSqlScript? Parsed(string text, int offset = 0, int line = 1, int column = 1)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Parse(text, offset, line, column, out _)
            ?? (HoldsVariable(text) && Readable(text) is { Parses: true } readable ? Parse(readable.Text, offset, line, column, out _) : null);
    }

    /// <summary>
    /// The names that <paramref name="text"/> holds, in the strings it holds too, where a SQLCMD variable keeps it from parsing whatever its place is read as (<c>SET $(Option) ON</c>), so that
    /// what it does isn't known; null for any other text, which either parses or is refused by the server whatever a variable's value is.
    /// </summary>
    /// <param name="text">The text.</param>
    public static IReadOnlySet<string>? NamesUnread(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!HoldsVariable(text) || Parse(text, 0, 1, 1, out _) is not null || Readable(text) is not { Parses: false } unread)
            return null;
        return NamesIn(unread.Text);
    }

    /// <summary>
    /// A text that doesn't parse, without its comments, which run nothing: the template of a post-deployment script has a variable in one. The whole text where its tokens can't be told.
    /// A backslash, as the path of a file it includes has, is no token of T-SQL and would end them there, so it is read as a space.
    /// </summary>
    /// <param name="text">The text.</param>
    public static string WithoutComments(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        using var reader = new StringReader(text.Replace('\\', ' '));
        var tokens = new SqlParser(true).GetTokenStream(reader, out var errors);
        return errors.Count > 0 ? text : string.Concat(tokens.Select(t => t.TokenType is TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment ? " " : t.Text));
    }

    /// <summary>
    /// Every name in the tokens of <paramref name="text"/>, without its brackets or quotation marks, and in those of each string it holds, which it may run: <c>EXEC ('ALTER VIEW dbo.stock …')</c>,
    /// <c>sp_rename 'dbo.stock', …</c>. Each word of such a string counts, since what it is for isn't known.
    /// </summary>
    /// <param name="text">Text that can't be read as statements.</param>
    public static HashSet<string> NamesIn(string text)
    {
        using var reader = new StringReader(text);
        // Each as written: one in another case may be another name.
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var token in new SqlParser(true).GetTokenStream(reader, out _))
        {
            if (token.TokenType is TSqlTokenType.Identifier or TSqlTokenType.Variable)
            {
                names.Add(token.Text);
            }
            else if (token.TokenType is TSqlTokenType.QuotedIdentifier or TSqlTokenType.AsciiStringOrQuotedIdentifier)
            {
                // With QUOTED_IDENTIFIER off it is a string where it is in quotation marks, and the name of an argument is its text either way.
                // A name in brackets that Readable writes holds no space, so this ends.
                var value = Identifier.DecodeIdentifier(token.Text, out _);
                names.UnionWith(Parts(value));
                if (value.Any(char.IsWhiteSpace))
                    Inside(value);
            }
            else if (token.TokenType is TSqlTokenType.AsciiStringLiteral or TSqlTokenType.UnicodeStringLiteral)
            {
                // Its value is shorter than the text, so this ends.
                var value = token.Text[(token.Text.IndexOf('\'', StringComparison.Ordinal) + 1)..^1].Replace("''", "'", StringComparison.Ordinal);
                names.UnionWith(Parts(value));
                Inside(value);
            }
        }

        return names;

        void Inside(string value)
        {
            names.UnionWith(Word().Matches(value).Select(m => m.Value));
            names.UnionWith(NamesIn(HoldsVariable(value) ? Readable(value).Text : value));
        }

        // sp_rename 'dbo.stock level', …: the server takes a name in a string without its brackets, whatever it holds.
        static IEnumerable<string> Parts(string value) => value.Split('.', StringSplitOptions.TrimEntries).Append(value);
    }

    /// <summary>A word of a string that may be a name: letters, digits and the signs a name may hold.</summary>
    [GeneratedRegex(@"[\p{L}\p{Nd}_@#$]+", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    /// <summary>Whether <paramref name="text"/> holds a SQLCMD variable, as a script writes it or as a deployment script's is read (<see cref="SqlcmdVariableReference.Unset"/>).</summary>
    /// <param name="text">The text.</param>
    public static bool HoldsVariable(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return SqlcmdVariableReference.IsIn(text) || text.Contains(SqlcmdVariableReference.Unset, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// <paramref name="text"/> with each name that holds a variable in brackets, but for a variable at which it then doesn't parse, which is a number; and
    /// whether that parses. A value stands in its place as one expression (<c>docs/decisions/0046-a-sqlcmd-variable-in-a-body-is-unknown.md</c>), so where no name can go it is a number or a string.
    /// </summary>
    private static (string Text, bool Parses) Readable(string text)
    {
        var names = NameWithVariable().Matches(text).Where(m => m.Groups["name"].Success).ToList();
        var numbers = new HashSet<int>();
        while (true)
        {
            var read = new System.Text.StringBuilder();
            var places = new List<(int Start, int End)>();
            var from = 0;
            for (var i = 0; i < names.Count; i++)
            {
                read.Append(text, from, names[i].Index - from);
                var start = read.Length;
                read.Append(numbers.Contains(i) ? "1".PadRight(names[i].Length) : $"[{names[i].Value}]");
                places.Add((start, read.Length));
                from = names[i].Index + names[i].Length;
            }

            read.Append(text, from, text.Length - from);
            if (Parse(read.ToString(), 0, 1, 1, out var errors) is not null)
                return (read.ToString(), true);

            // Each pass makes one more of them a number, so there are no more passes than names.
            var at = places.FindIndex(p => errors.Count > 0 && errors[0].Offset >= p.Start && errors[0].Offset < p.End);
            if (at < 0 || !WholeVariable(names[at].Value) || !numbers.Add(at))
                return (read.ToString(), false);
        }
    }

    /// <summary>Whether a name is one variable and nothing else, so that its value may be a number.</summary>
    private static bool WholeVariable(string name) =>
        SqlcmdVariableReference.IsUnset(name) || (SqlcmdVariableReference.At(name, 0) is { Success: true } whole && whole.Length == name.Length);

    /// <summary>
    /// The text parsed with <c>QUOTED_IDENTIFIER</c> on, and where it then doesn't parse, off: a string that is run takes the setting of what runs it
    /// (observed: A_string_in_quotation_marks_in_a_string_is_run_with_the_setting_off).
    /// </summary>
    private static TSqlScript? Parse(string sql, int offset, int line, int column, out IList<ParseError> errors)
    {
        return With(quotedIdentifiers: true, out errors) ?? (sql.Contains('"', StringComparison.Ordinal) ? With(quotedIdentifiers: false, out _) : null);

        TSqlScript? With(bool quotedIdentifiers, out IList<ParseError> found)
        {
            using var reader = new StringReader(sql);
            if (ServerReading.AsServer(new SqlParser(quotedIdentifiers).Parse(reader, out found, offset, line, column)) is not TSqlScript script || found.Count > 0)
                return null;
            SqlcmdVariableReference.PlaceAsWritten(script.ScriptTokenStream);
            return script;
        }
    }

    /// <summary>A name with a variable in it, as the group <c>name</c>; or a comment, a string or a name already in brackets or quotation marks, passed over whole.</summary>
    [GeneratedRegex("""--[^\r\n]*|/\*.*?\*/|'[^']*'|"[^"]*"|\[[^\]]*\]|(?<name>(?>[\w@#]*(?:\$\([^\s"()$]+\)[\w@#]*)+)|\b""" + SqlcmdVariableReference.Unset + """\w+\b)""", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex NameWithVariable();

    /// <summary><paramref name="text"/> with each name that holds a SQLCMD variable in brackets, but for one already in them or in quotation marks.</summary>
    /// <param name="text">The text.</param>
    public static string InBrackets(string text) => NameWithVariable().Replace(text, m => m.Groups["name"].Success ? $"[{m.Value}]" : m.Value);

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
    /// The literals the SQL is written as: every string of <c>EXEC (…)</c>, or the first argument of <c>sp_executesql</c>, which
    /// the server takes for the text whatever name it is given (observed: A_call_of_sp_executesql_takes_its_text_by_its_place); null when any of it isn't a literal.
    /// </summary>
    private static List<Literal>? Literals(ExecutableEntity entity, Func<string, string, bool> isNamed) => entity switch
    {
        ExecutableStringList list when list.Strings.All(s => s is StringLiteral) => [.. list.Strings.Cast<Literal>()],
        ExecutableProcedureReference { ProcedureReference.ProcedureReference.Name: { } called } call
            when isNamed(called.BaseIdentifier.Value, "sp_executesql")
            && call.Parameters is [{ ParameterValue: StringLiteral or IdentifierLiteral } statement, ..] =>
            [(Literal)statement.ParameterValue],
        _ => null,
    };
}
