using System.Text.RegularExpressions;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// Reads a query file of the application: one batch, as the application sends it through <c>sp_executesql</c>, and its
/// parameters' declaration comments (<c>-- @param @order_id int</c>) and its sets comment (<c>-- @sets order, lines</c>). README.md in this folder ("Query files") says what a file
/// may hold; <c>docs/decisions/0059-a-query-file-s-parameters-are-typed-from-their-uses.md</c> why a declaration is a comment.
/// </summary>
public static partial class QueryFileReader
{
    /// <summary>
    /// The query file at <paramref name="path"/>, or every reason it can't be one: a file that can't be read, SQL that doesn't parse, a file that isn't one
    /// batch, a declaration that can't be taken.
    /// </summary>
    /// <param name="path">The file on disk.</param>
    /// <param name="relative">Its path relative to the folder of the config file it belongs to, with <c>/</c> between folders.</param>
    public static Outcome<QueryFile> Read(string path, string relative)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(relative);

        // The text is sent as it is but for its line endings,
        // which are LF so that the IR, which holds it, is the same on every machine; it is parsed so too, so that what is typed
        // is what runs. A string literal spanning lines is the one thing that sees the difference. Only CR and CRLF are line
        // endings here: a form feed, NEL, U+2028 or U+2029 is kept, since SQL Server keeps each in a literal and ends no line or
        // comment at one, and the parser counts no line at one either (QueryTextObservationTests).
        return SourceText.TryRead(path, out var text, out var fault)
            ? Parse(SourceLines.WithLineFeeds(text), relative)
            : new Failed<QueryFile>([ScriptFile.Unread(relative, fault)]);
    }

    /// <summary>The query file whose text is <paramref name="text"/>, read as <see cref="Read"/> reads a file's.</summary>
    /// <param name="text">The text, with LF line endings.</param>
    /// <param name="relative">Its path, which every location in it names.</param>
    public static Outcome<QueryFile> Parse(string text, string relative)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(relative);

        // QUOTED_IDENTIFIER on, as the file's function sets it before the file's text, so "x" is a name, as it is when the function
        // runs it; ANSI_NULLS too is set on, as the walk takes it
        // (docs/decisions/0221-a-query-file-s-function-sets-ansi-nulls-and-quoted-identifier.md).
        var separators = Separators(text, relative);
        var parsed = separators?.Text ?? text;
        using var reader = new StringReader(parsed);
        if (ServerReading.AsServer(new TSql170Parser(initialQuotedIdentifiers: true).Parse(reader, out var errors)) is not TSqlScript script || errors.Count > 0)
            return new Failed<QueryFile>([.. SyntaxErrors.Shown(errors, parsed).Select(e => new Diagnostic(SourceCodes.ParseError, e.Message, new SourceLocation(relative, e.Error.Line, e.Error.Column)))]);

        if (script.Batches is not [var batch])
        {
            var why = script.Batches.Count == 0
                ? "it holds no statement, so it runs nothing"
                : $"GO splits it into {script.Batches.Count} batches; GO is no part of SQL, but a client's separator, and a query file is run as one batch";
            return new Failed<QueryFile>([SourceCodes.QueryNotOneBatch.At(new SourceLocation(relative, 1, 1), $"{relative} isn't one batch: {why}.")]);
        }

        if (separators is { Counted: [var counted, ..] })
        {
            var at = script.ScriptTokenStream.First(t => t.Offset == counted.End);
            return new Failed<QueryFile>([SourceCodes.QueryNotOneBatch.At(new SourceLocation(relative, at.Line, at.Column),
                $"{relative} isn't one batch: this GO has a count, which runs the batch several times; GO is no part of SQL, but a client's separator, and a query file is run once.")]);
        }

        var statements = new StatementList { ScriptTokenStream = batch.ScriptTokenStream, FirstTokenIndex = batch.FirstTokenIndex, LastTokenIndex = batch.LastTokenIndex };
        foreach (var statement in batch.Statements)
            statements.Statements.Add(statement);

        var problems = new List<Diagnostic>();
        if (batch.Statements is [var first, ..] && MustStartBatch(first) is { } starts)
        {
            problems.Add(SourceCodes.QueryMustStartBatch.At(new SourceLocation(relative, first.StartLine, first.StartColumn),
                $"{relative} begins with {starts}, which SQL Server runs only as the first statement of a batch (error 111), but a query file's function sends the file after SET ANSI_NULLS ON and SET QUOTED_IDENTIFIER ON, so every call would fail. Move the definition into the project, or run it some other way than as a query file."));
        }

        foreach (var early in BatchVariables.UsedBeforeDeclared(statements))
        {
            problems.Add(SourceCodes.UsedBeforeDeclared.At(new SourceLocation(relative, early.StartLine, early.StartColumn),
                $"{early.Name} is used before the DECLARE of it, which SQL Server refuses (error 137); declare it first, or rename one of them."));
        }

        foreach (var returned in Returns(statements))
        {
            problems.Add(SourceCodes.QueryReturnsValue.At(new SourceLocation(relative, returned.StartLine, returned.StartColumn),
                "a batch run through sp_executesql may RETURN, but SQL Server refuses RETURN with a value there (error 178), so every call would fail; write RETURN alone."));
        }

        var declared = Declarations(script, relative, statements, problems);
        problems.AddRange(CaseVariants.InQuery(relative, declared, statements));
        var sets = Sets(script, relative, problems);
        var module = Module(script, relative, problems);
        if (problems.Count > 0)
            return new Failed<QueryFile>([.. problems]);

        var end = SyntaxReader.Span(relative, batch);
        var span = new SourceSpan(relative, 1, 1, end.EndLine, end.EndColumn);
        return new Succeeded<QueryFile>(new QueryFile(relative, span, Sent(parsed, batch), statements, [.. declared]) { Sets = sets?.Names, SetsAt = sets?.At, Module = module?.Name, ModuleAt = module?.At });
    }

    /// <summary>
    /// The separators of the file, read as a project's build reads them, for no client sends the file; null when the text doesn't split into tokens, or for a
    /// <c>GO</c> whose line can't be read, which leaves it to the parser.
    /// </summary>
    private static BatchSeparators? Separators(string text, string relative)
    {
        var tokens = new TSql170Parser(initialQuotedIdentifiers: true).GetTokenStream(new StringReader(text), out var errors);
        return errors.Count > 0 ? null : BatchSeparators.Read(text, tokens, relative, ScriptUse.Project, []);
    }

    /// <summary>
    /// What the file's function sends: the text without the separators around its one batch, which the server would refuse (102), or take for a name (observed:
    /// <c>QueryFileSeparatorObservationTests</c>). From a <c>GO</c> after the batch on, nothing is sent, comments included. One before the batch becomes
    /// spaces, so that every position in the text is still the file's.
    /// </summary>
    /// <param name="text">The file's text, with a space for each character of a count.</param>
    /// <param name="batch">The one batch, as parsed from it.</param>
    private static string Sent(string text, TSqlBatch batch)
    {
        var tokens = batch.ScriptTokenStream;
        var first = batch.Statements[0].StartOffset;
        if (tokens.FirstOrDefault(t => t.TokenType == TSqlTokenType.Go && t.Offset > first) is { } after)
            text = text[..after.Offset];
        foreach (var before in tokens.Where(t => t.TokenType == TSqlTokenType.Go && t.Offset < first))
            text = $"{text[..before.Offset]}{new string(' ', before.Text.Length)}{text[(before.Offset + before.Text.Length)..]}";
        return text;
    }

    /// <summary>
    /// The words that begin <paramref name="statement"/> up to the kind of object it makes (<c>CREATE OR ALTER VIEW</c>), when it is
    /// one SQL Server runs only first in a batch, and so not after the two SET statements a query file's function sends before the
    /// file (observed, error 111: <c>A_statement_that_must_start_a_batch_is_refused_after_the_options</c>); null for any other.
    /// </summary>
    private static string? MustStartBatch(TSqlStatement statement)
    {
        if (statement is not (ViewStatementBody or ProcedureStatementBody or FunctionStatementBody or TriggerStatementBody
            or CreateSchemaStatement or CreateDefaultStatement or CreateRuleStatement))
        {
            return null;
        }

        var words = new List<string>();
        for (var i = statement.FirstTokenIndex; i <= statement.LastTokenIndex; i++)
        {
            var token = statement.ScriptTokenStream[i];
            if (token.TokenType is TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment)
                continue;
            var word = token.Text.ToUpperInvariant();
            words.Add(word);
            if (word is "VIEW" or "PROCEDURE" or "PROC" or "FUNCTION" or "TRIGGER" or "SCHEMA" or "DEFAULT" or "RULE")
                break;
        }

        return string.Join(' ', words);
    }

    /// <summary>
    /// The names the file's sets comment gives its result sets, in order: a line comment that starts <c>@sets</c>, then names
    /// between commas, written once in the file. Null when there is none. The names themselves are checked where a procedure's
    /// are, in the config layer.
    /// </summary>
    private static (EquatableArray<string> Names, SourceLocation At)? Sets(TSqlScript script, string file, List<Diagnostic> problems)
    {
        (EquatableArray<string> Names, SourceLocation At)? sets = null;
        foreach (var token in script.ScriptTokenStream.Where(t => t.TokenType == TSqlTokenType.SingleLineComment))
        {
            var comment = token.Text[2..].Trim();
            if (!SetsKeyword().IsMatch(comment))
                continue;

            var at = new SourceLocation(file, token.Line, token.Column);
            void Refuse(string why) => problems.Add(SourceCodes.BadSetsDeclaration.At(at, $"-- {comment}: {why}"));
            var names = comment["@sets".Length..].Split(',').Select(n => n.Trim()).ToList();
            if (sets is { } earlier)
                Refuse($"the sets are named already, at line {earlier.At.Line}; name them once.");
            else if (names.Any(n => n.Length == 0))
                Refuse("the sets are named between commas, in order, such as -- @sets order, lines.");
            else
                sets = ([.. names], at);
        }

        return sets;
    }

    /// <summary>
    /// The module the file's module comment puts it in, for a config file that splits its output into modules: a line comment that
    /// starts <c>@module</c>, then one word, written once in the file. Null when there is none. Whether the word can name a module,
    /// and whether the config file has one so named, is the config layer's to check
    /// (<c>docs/decisions/0074-a-config-may-split-its-output-into-modules.md</c>).
    /// </summary>
    private static (string Name, SourceLocation At)? Module(TSqlScript script, string file, List<Diagnostic> problems)
    {
        (string Name, SourceLocation At)? module = null;
        foreach (var token in script.ScriptTokenStream.Where(t => t.TokenType == TSqlTokenType.SingleLineComment))
        {
            var comment = token.Text[2..].Trim();
            if (!ModuleKeyword().IsMatch(comment))
                continue;

            var at = new SourceLocation(file, token.Line, token.Column);
            void Refuse(string why) => problems.Add(SourceCodes.BadModuleDeclaration.At(at, $"-- {comment}: {why}"));
            var words = comment["@module".Length..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (module is { } earlier)
                Refuse($"the module is named already, at line {earlier.At.Line}; name it once.");
            else if (words is not [var name])
                Refuse("the module is named by one word, such as -- @module reports.");
            else
                module = (name, at);
        }

        return module;
    }

    /// <summary>
    /// The parameters the file's declaration comments give a type, in the order written: each line comment that starts
    /// <c>@param</c> is one, and must read as a name and a type that the file uses as a parameter, once.
    /// </summary>
    private static List<Parameter> Declarations(TSqlScript script, string file, StatementList statements, List<Diagnostic> problems)
    {
        var parameters = new List<Parameter>();
        var used = BatchVariables.Undeclared(statements).Select(v => v.Name).ToHashSet(NameComparison.Folded);
        var declared = BatchVariables.Declared(statements);
        foreach (var token in script.ScriptTokenStream.Where(t => t.TokenType == TSqlTokenType.SingleLineComment))
        {
            var comment = token.Text[2..].Trim();
            if (!Keyword().IsMatch(comment))
                continue;

            var at = new SourceLocation(file, token.Line, token.Column);
            void Refuse(string why) => problems.Add(SourceCodes.BadParameterDeclaration.At(at, $"-- {comment}: {why}"));
            if (Declaration().Match(comment) is not { Success: true } match)
            {
                Refuse("a declaration is written -- @param @name type, such as -- @param @order_id int.");
                continue;
            }

            var name = match.Groups["name"].Value;
            if (Typed(name, match.Groups["type"].Value) is not { } type)
            {
                Refuse($"\"{match.Groups["type"].Value}\" doesn't read as a type of {name}; write it as DECLARE would.");
                continue;
            }

            if (parameters.Any(p => NameComparison.Folds(p.Name, name)))
                Refuse($"{name} is declared already; declare a parameter once.");
            else if (declared.Contains(name))
                Refuse($"the file declares {name} itself, with DECLARE, so it is a variable of the batch, not a parameter.");
            else if (!used.Contains(name))
                Refuse($"the file doesn't use {name}, so it isn't a parameter; check its spelling.");
            else
                parameters.Add(new Parameter(name, type, IsOutput: false, Default: null, at));
        }

        return parameters;
    }

    /// <summary>
    /// The type <paramref name="type"/> names for the variable <paramref name="name"/>, read as a <c>DECLARE</c> of it reads, so that
    /// a declaration is written in SQL's own words; null when that doesn't read, or declares anything more.
    /// </summary>
    private static SqlType? Typed(string name, string type)
    {
        if (name.StartsWith("@@", StringComparison.Ordinal))
            return null;
        using var reader = new StringReader($"DECLARE {name} {type};");
        var parsed = new TSql170Parser(initialQuotedIdentifiers: true).Parse(reader, out var errors) as TSqlScript;
        return errors.Count == 0
            && parsed?.Batches is [{ Statements: [DeclareVariableStatement { Declarations: [{ Value: null, DataType: { } dataType } element] }] }]
            && string.Equals(element.VariableName.Value, name, StringComparison.Ordinal)
                ? SyntaxReader.Type(dataType)
                : null;
    }

    /// <summary>Each <c>RETURN</c> with a value in the batch, at any depth, in the order of the text.</summary>
    private static List<ReturnStatement> Returns(StatementList statements)
    {
        var finder = new ReturnFinder();
        statements.Accept(finder);
        return finder.Found;
    }

    private sealed class ReturnFinder : TSqlFragmentVisitor
    {
        public List<ReturnStatement> Found { get; } = [];

        public override void Visit(ReturnStatement node)
        {
            if (node.Expression is not null)
                Found.Add(node);
        }
    }

    /// <summary>A comment that names the sets, or is meant to: <c>@sets</c> as a word of its own at its start.</summary>
    [GeneratedRegex(@"^@sets(\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex SetsKeyword();

    /// <summary>A comment that names the module, or is meant to: <c>@module</c> as a word of its own at its start.</summary>
    [GeneratedRegex(@"^@module(\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex ModuleKeyword();

    /// <summary>A comment that is a declaration, or meant as one: <c>@param</c> as a word of its own at its start.</summary>
    [GeneratedRegex(@"^@param(\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex Keyword();

    /// <summary>A declaration: <c>@param</c>, a variable's name, and its type, which runs to the end of the line.</summary>
    [GeneratedRegex(@"^@param\s+(?<name>@\S+)\s+(?<type>\S.*?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Declaration();
}
