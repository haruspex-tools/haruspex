using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Syntax;

/// <summary>
/// How deep SQL's syntax tree may be, counted from its tokens before anything reads it. What is written inside something else is deeper than it (brackets, <c>BEGIN</c>, <c>CASE</c>), and the parser makes a chain
/// (<c>a AND b AND c</c>, <c>ELSE IF</c>, <c>JOIN</c>, <c>UNION</c>) a tree as deep as the chain is long. The parser and every reader of its tree call themselves once for each level, so SQL that is too deep would
/// overflow the stack, which ends the process and can't be caught (docs/decisions/0274-sql-that-is-too-deep-is-an-error.md).
/// </summary>
/// <remarks>
/// <para>
/// Counting makes no call for each level, so it can't overflow. Where the tokens leave a doubt it counts too many: a <c>BETWEEN … AND</c> counts as an <c>AND</c>, and a chain runs on where the word that ends it isn't
/// known here. That matters only to SQL near <see cref="Most"/>. A word that isn't surely the end of a chain must never be taken for one, or deep SQL would pass (<c>SqlDepthTests</c>).
/// </para>
/// <para>
/// An <c>IF</c> or <c>WHILE</c> without a <c>BEGIN</c> holds the statement after it, so a run of them is as deep as it is long, and so is a chain of <c>ELSE IF</c>s. One that follows a complete statement starts again.
/// </para>
/// <para>
/// A common table expression may read each one before it, so the depth of every one is added to what comes after them in the statement.
/// </para>
/// </remarks>
public static class SqlDepth
{
    /// <summary>
    /// The deepest SQL haruspex reads, and the deepest that objects reading each other may be, with their depths added up. The stack a run has (<c>HaruspexCli</c>) holds this many levels of whatever takes the most of it.
    /// </summary>
    public const int Most = 25_000;

    /// <summary>What makes a level.</summary>
    private enum Level
    {
        /// <summary>A round or curly bracket.</summary>
        Bracket,

        /// <summary>A <c>BEGIN … END</c>.</summary>
        Block,

        /// <summary>A <c>CASE</c>.</summary>
        Case,

        /// <summary>An operator, a <c>NOT</c>, a sign, a <c>COLLATE</c>, or a method or property of what stands before it.</summary>
        Operator,

        /// <summary>An <c>IF</c> or a <c>WHILE</c>.</summary>
        Branch,

        /// <summary>A <c>JOIN</c>, an <c>APPLY</c>, a <c>PIVOT</c> or an <c>UNPIVOT</c>.</summary>
        Join,

        /// <summary>A <c>UNION</c>, an <c>EXCEPT</c> or an <c>INTERSECT</c>.</summary>
        Set,

        /// <summary>What a common table expression before this place holds.</summary>
        CommonTable,
    }

    /// <summary>How deep the tokens from <paramref name="first"/> to <paramref name="last"/> go.</summary>
    /// <param name="tokens">A script's tokens.</param>
    /// <param name="first">The first to count.</param>
    /// <param name="last">The last to count; the last there is when null.</param>
    public static SqlDepthFound Of(IList<TSqlParserToken> tokens, int first = 0, int? last = null)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        List<TSqlParserToken> written = [];
        for (var i = Math.Max(first, 0); i < tokens.Count && i <= (last ?? int.MaxValue); i++)
        {
            if (tokens[i].TokenType is not (TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment))
                written.Add(tokens[i]);
        }

        var counter = new Counter();
        var most = 0;
        for (var i = 0; i < written.Count; i++)
        {
            counter.Read(i > 0 ? written[i - 1] : null, written[i], i + 1 < written.Count ? written[i + 1] : null, i + 2 < written.Count ? written[i + 2] : null);
            most = Math.Max(most, counter.Levels);
            if (most > Most)
                return new SqlDepthFound(most, (written[i].Offset, written[i].Line, written[i].Column), counter.Mostly());
        }

        return new SqlDepthFound(most, null, "");
    }

    /// <summary>What is open where the count has come to, and the chains running in it.</summary>
    private sealed class Counter
    {
        private readonly Stack<Frame> open = new();
        private Frame frame;
        private int outside;
        private bool inMembers;

        /// <summary>How deep the text read so far goes, as far as what is open now holds it.</summary>
        public int Levels => outside + frame.Deepest;

        /// <summary>Counts one token.</summary>
        public void Read(TSqlParserToken? before, TSqlParserToken token, TSqlParserToken? next, TSqlParserToken? afterNext)
        {
            Count(before, token, next, afterNext);
            frame.Most = Math.Max(frame.Most, frame.Deepest);
        }

        private void Count(TSqlParserToken? before, TSqlParserToken token, TSqlParserToken? next, TSqlParserToken? afterNext)
        {
            // Whether this dot, or the name after one, belongs to a run of members: x.nodes('…').value('…'), or @g.Lat.Lat. A name's own parts, a.b.c, make no level.
            inMembers = token.TokenType switch
            {
                TSqlTokenType.Dot => inMembers || before?.TokenType is TSqlTokenType.RightParenthesis or TSqlTokenType.Variable,
                TSqlTokenType.Identifier or TSqlTokenType.QuotedIdentifier or TSqlTokenType.AsciiStringOrQuotedIdentifier => inMembers && before?.TokenType == TSqlTokenType.Dot,
                _ => false,
            };
            switch (token.TokenType)
            {
                case TSqlTokenType.LeftParenthesis or TSqlTokenType.LeftCurly:
                    Open(Level.Bracket);
                    break;
                case TSqlTokenType.RightParenthesis or TSqlTokenType.RightCurly:
                    Close(Level.Bracket);
                    break;
                case TSqlTokenType.Case:
                    Open(Level.Case);
                    break;

                // WITH c AS (…), d AS (…), however the names are quoted, but not WITH (NOLOCK).
                case TSqlTokenType.With when next is { TokenType: not TSqlTokenType.LeftParenthesis } && afterNext?.TokenType is TSqlTokenType.As or TSqlTokenType.LeftParenthesis:
                    frame.IsWith = true;
                    frame.CommonTables = 0;
                    break;

                // BEGIN TRANSACTION and BEGIN DIALOG open no block.
                case TSqlTokenType.Begin when next is not { TokenType: TSqlTokenType.Tran or TSqlTokenType.Transaction or TSqlTokenType.Distributed } && !Says(next, "DIALOG") && !Says(next, "CONVERSATION"):
                    Starts();
                    Open(Level.Block);
                    break;
                case TSqlTokenType.End when !Says(next, "CONVERSATION"):
                    Close(frame.Opened == Level.Case ? Level.Case : Level.Block);
                    break;

                case TSqlTokenType.When or TSqlTokenType.Then:
                    frame.EndOperators();
                    break;
                case TSqlTokenType.Else:
                    frame.EndSets();
                    frame.IsHeld = false;
                    break;

                // DROP TABLE IF EXISTS t is no branch.
                case TSqlTokenType.If when next?.TokenType == TSqlTokenType.Exists && afterNext?.TokenType != TSqlTokenType.LeftParenthesis:
                    break;
                case TSqlTokenType.If or TSqlTokenType.While:
                    var complete = frame.IsHeld;
                    Starts();
                    frame.CommonTables = 0;
                    frame.Branches = complete ? 1 : frame.Branches + 1;
                    frame.IsHeld = false;
                    break;

                // A member of what stands before it, and one AT TIME ZONE after another.
                case TSqlTokenType.Dot when inMembers:
                case TSqlTokenType.Identifier when Says(token, "ZONE"):
                case TSqlTokenType.And or TSqlTokenType.Or or TSqlTokenType.Not or TSqlTokenType.Plus or TSqlTokenType.Minus or TSqlTokenType.Star or TSqlTokenType.Divide
                    or TSqlTokenType.PercentSign or TSqlTokenType.Ampersand or TSqlTokenType.VerticalLine or TSqlTokenType.Circumflex or TSqlTokenType.Tilde or TSqlTokenType.Concat
                    or TSqlTokenType.LeftShift or TSqlTokenType.RightShift or TSqlTokenType.Collate:
                    frame.Operators++;
                    break;

                case TSqlTokenType.Join or TSqlTokenType.Pivot or TSqlTokenType.Unpivot:
                case TSqlTokenType.Identifier when Says(token, "APPLY"):
                    frame.EndOperators();
                    frame.Joins++;
                    break;
                case TSqlTokenType.Union or TSqlTokenType.Except or TSqlTokenType.Intersect:
                    frame.EndJoins();
                    frame.Sets++;
                    break;

                // a IS DISTINCT FROM b goes on, and so do the joins that t FOR SYSTEM_TIME FROM @a TO @b is one of.
                case TSqlTokenType.From when before?.TokenType != TSqlTokenType.Distinct && !Says(before, "SYSTEM_TIME"):
                case TSqlTokenType.Comma:
                    frame.EndJoins();
                    break;

                // So does string_agg(x, ',') WITHIN GROUP (…) + y.
                case TSqlTokenType.Group when next?.TokenType == TSqlTokenType.By:
                case TSqlTokenType.On or TSqlTokenType.Where or TSqlTokenType.Having or TSqlTokenType.Order:
                    frame.EndOperators();
                    break;

                // The next query of a set operation is part of it.
                case TSqlTokenType.Select when before?.TokenType is TSqlTokenType.Union or TSqlTokenType.Except or TSqlTokenType.Intersect or TSqlTokenType.All:
                    break;

                // UPDATE(c) in a trigger is a test, and INNER MERGE JOIN a hint.
                case TSqlTokenType.Update when next?.TokenType == TSqlTokenType.LeftParenthesis:
                case TSqlTokenType.Merge when next?.TokenType == TSqlTokenType.Join:
                    break;
                case TSqlTokenType.Select or TSqlTokenType.Insert or TSqlTokenType.Update or TSqlTokenType.Delete or TSqlTokenType.Merge or TSqlTokenType.Set or TSqlTokenType.Exec or TSqlTokenType.Execute:
                    Starts();
                    break;

                // OFFSET 0 ROWS FETCH NEXT … is still the statement that its common table expressions belong to.
                case TSqlTokenType.Fetch when Says(before, "ROWS") || Says(before, "ROW"):
                    frame.EndOperators();
                    break;
                case TSqlTokenType.Declare or TSqlTokenType.Print or TSqlTokenType.Raiserror or TSqlTokenType.Return or TSqlTokenType.Create or TSqlTokenType.Alter
                    or TSqlTokenType.Drop or TSqlTokenType.Truncate or TSqlTokenType.Break or TSqlTokenType.Continue or TSqlTokenType.GoTo or TSqlTokenType.Commit or TSqlTokenType.Rollback
                    or TSqlTokenType.Fetch or TSqlTokenType.Deallocate or TSqlTokenType.WaitFor or TSqlTokenType.Begin
                    or TSqlTokenType.Open or TSqlTokenType.Close or TSqlTokenType.Use or TSqlTokenType.Grant or TSqlTokenType.Revoke or TSqlTokenType.Deny or TSqlTokenType.Save or TSqlTokenType.Revert:
                case TSqlTokenType.Semicolon:
                    Starts();
                    frame.CommonTables = 0;
                    break;
                case TSqlTokenType.Go:
                    open.Clear();
                    frame = default;
                    outside = 0;
                    break;
                default:
                    break;
            }
        }

        /// <summary>What most of the levels are, as a message names it.</summary>
        public string Mostly()
        {
            var frames = open.Append(frame).ToList();
            return Enum.GetValues<Level>().MaxBy(level => frames.Sum(f => f.Of(level))) switch
            {
                Level.Bracket => "brackets inside brackets",
                Level.Block => "BEGIN … END inside BEGIN … END",
                Level.Case => "CASE inside CASE",
                Level.Operator => "a chain of operators, such as AND, OR or +",
                Level.Branch => "a chain of IF, ELSE IF or WHILE",
                Level.Join => "a chain of joins",
                Level.Set => "a chain of UNION, EXCEPT or INTERSECT",
                _ => "in common table expressions that may read each other",
            };
        }

        /// <summary>A statement's first word, or a clause's that is also one. An <c>IF</c> or <c>WHILE</c> before it holds it, so that chain isn't over until another starts.</summary>
        private void Starts()
        {
            frame.EndSets();
            frame.IsHeld = true;
            frame.IsWith = false;
        }

        private void Open(Level level)
        {
            open.Push(frame);
            outside += frame.Levels;
            frame = new Frame { Opened = level };
        }

        private void Close(Level level)
        {
            if (frame.Opened != level)
                return;
            var inside = frame.Most;
            frame = open.Pop();
            outside -= frame.Levels;
            if (frame.IsWith)
                frame.CommonTables += inside;
            else
                frame.InOperators = Math.Max(frame.InOperators, inside);
        }

        private static bool Says(TSqlParserToken? token, string word) => string.Equals(token?.Text, word, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A bracket, a block or a <c>CASE</c> that is open, or the text itself, and how long each chain in it is.</summary>
    private struct Frame
    {
        public Level? Opened;
        public int Operators;
        public int Branches;
        public int Joins;
        public int Sets;
        public int CommonTables;

        /// <summary>How deep what the operators running now stand between goes, such as a bracket before a <c>+</c>. The next operator holds it.</summary>
        public int InOperators;

        /// <summary>How deep what the joins running now stand between goes.</summary>
        public int InJoins;

        /// <summary>How deep what the set operations running now stand between goes.</summary>
        public int InSets;

        /// <summary>The deepest this has been.</summary>
        public int Most;

        /// <summary>Whether the brackets that open here are common table expressions'.</summary>
        public bool IsWith;

        /// <summary>Whether the statement that the last <c>IF</c> or <c>WHILE</c> holds has begun, so that one after it isn't inside it unless an <c>ELSE</c> comes first.</summary>
        public bool IsHeld;

        /// <summary>How deep what opens here is.</summary>
        public readonly int Levels => (Opened is null ? 0 : 1) + Operators + Branches + Joins + Sets + CommonTables;

        /// <summary>How deep this goes, with what its chains hold: the first operand of a chain is the deepest, so a link after a deep one makes that deeper.</summary>
        public readonly int Deepest =>
            (Opened is null ? 0 : 1) + Branches + CommonTables + Sets + Math.Max(InSets, Joins + Math.Max(InJoins, Operators + InOperators));

        /// <summary>A chain of operators is over; a join or a set operation after it holds it.</summary>
        public void EndOperators()
        {
            InJoins = Math.Max(InJoins, Operators + InOperators);
            Operators = InOperators = 0;
        }

        /// <summary>A chain of joins is over, and with it the operators in it.</summary>
        public void EndJoins()
        {
            EndOperators();
            InSets = Math.Max(InSets, Joins + InJoins);
            Joins = InJoins = 0;
        }

        /// <summary>A chain of set operations is over, and with it the joins in it.</summary>
        public void EndSets()
        {
            EndJoins();
            Sets = InSets = 0;
        }

        public readonly int Of(Level level) => level switch
        {
            Level.Operator => Operators,
            Level.Branch => Branches,
            Level.Join => Joins,
            Level.Set => Sets,
            Level.CommonTable => CommonTables,
            _ => Opened == level ? 1 : 0,
        };
    }
}
