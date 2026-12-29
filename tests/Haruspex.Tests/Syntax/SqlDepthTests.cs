using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Syntax;

/// <summary>How deep SQL is, counted from its tokens (docs/decisions/0274-sql-that-is-too-deep-is-an-error.md). To count too few levels is what must not happen: the reading then overflows the stack.</summary>
public partial class SqlDepthTests
{
    private static int Levels(string sql) => SqlDepth.Of(Tokens(sql)).Levels;

    private static IList<TSqlParserToken> Tokens(string sql) => new TSql170Parser(initialQuotedIdentifiers: true).GetTokenStream(new StringReader(sql), out _);

    private static string Times(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    /// <summary>SQL that is <paramref name="n"/> levels deep by one construct, by its name.</summary>
    private static string Deep(string construct, int n) => construct switch
    {
        "AND" => "SELECT 1 WHERE 1 = 1" + Times(" AND 1 = 1", n),
        "OR over lines" => "SELECT 1 WHERE 1 = 1" + Times("\n  -- or else\n  OR 1 = 1", n),
        "+" => "SELECT 1" + Times(" + 1", n),
        "||" => "SELECT 'a'" + Times(" || 'a'", n),
        "+ of calls" => "SELECT 1" + Times(" + abs(1)", n),
        "NOT" => "SELECT 1 WHERE " + Times("NOT ", n) + "1 = 1",
        "a sign" => "SELECT " + Times("- ", n) + "1",
        "IS DISTINCT FROM" => "SELECT 1 WHERE 1 = 1" + Times(" AND 1 IS DISTINCT FROM 2", n),
        "WITHIN GROUP" => "SELECT ''" + Times(" + string_agg(x, ',') WITHIN GROUP (ORDER BY x)", n) + " FROM t",
        "AT TIME ZONE" => "SELECT x" + Times(" AT TIME ZONE 'UTC'", n) + " FROM t",
        "a method" => "SELECT x.query('a')" + Times(".query('a')", n) + " FROM t",
        "a property" => "SELECT @g" + Times(".Lat", n),
        "a property of a method" => "SELECT x.query('a')" + Times(".Lat.query('a')", n / 2) + " FROM t",
        "brackets" => "SELECT " + Times("(", n) + "1" + Times(")", n),
        "ODBC's brackets" => "SELECT " + Times("{fn abs(", n) + "1" + Times(")}", n),
        "calls" => "SELECT " + Times("abs(", n) + "1" + Times(")", n),
        "a subquery" => "SELECT " + Times("(SELECT ", n) + "1" + Times(")", n),
        "a CASE in a THEN" => "SELECT " + Times("CASE WHEN 1 = 1 THEN ", n) + "1" + Times(" END", n),
        "a CASE in an ELSE" => "SELECT " + Times("CASE WHEN 1 = 1 THEN 0 ELSE ", n) + "1" + Times(" END", n),
        "BEGIN" => Times("BEGIN ", n) + "SELECT 1" + Times(" END", n),
        "BEGIN TRY" => Times("BEGIN TRY ", n) + "SELECT 1" + Times(" END TRY BEGIN CATCH SELECT 2 END CATCH", n),
        "IF" => Times("IF 1 = 1 ", n) + "SELECT 1",
        "IF of UPDATE()" => "CREATE TRIGGER r ON t AFTER UPDATE AS " + Times("IF UPDATE(x) ", n) + "SELECT 1",
        "IF of EXISTS" => Times("IF EXISTS (SELECT 1) ", n) + "SELECT 1",
        "WHILE" => Times("WHILE 1 = 1 ", n) + "SELECT 1",
        "ELSE IF" => "IF 1 = 1 SELECT 1" + Times(" ELSE IF 1 = 1 SELECT 1", n),
        "ELSE IF after a semicolon" => "IF 1 = 1 SELECT 1;" + Times(" ELSE IF 1 = 1 SELECT 1;", n),
        "ELSE IF with blocks" => "IF 1 = 1 BEGIN SELECT 1 END" + Times(" ELSE IF 1 = 1 BEGIN SELECT 1 END", n),
        "JOIN" => "SELECT 1 FROM t" + Times(" JOIN t AS u ON 1 = 1", n),
        "INNER MERGE JOIN" => "SELECT 1 FROM t" + Times(" INNER MERGE JOIN t AS u ON 1 = 1", n),
        "CROSS JOIN" => "SELECT 1 FROM t" + Times(" CROSS JOIN t AS u", n),
        "JOIN of a table's history" => "SELECT 1 FROM t" + Times(" JOIN t FOR SYSTEM_TIME FROM @d TO @e AS u ON 1 = 1", n),
        "CROSS JOIN of a table's history" => "SELECT 1 FROM t" + Times(" CROSS JOIN t FOR SYSTEM_TIME FROM @d TO @e AS u", n),
        "CROSS JOIN between two times" => "SELECT 1 FROM t" + Times(" CROSS JOIN t FOR SYSTEM_TIME BETWEEN @d AND @e AS u", n),
        "OUTER APPLY" => "SELECT 1 FROM t" + Times(" OUTER APPLY f(x) AS u", n),
        "UNION ALL" => "SELECT 1" + Times(" UNION ALL SELECT 1", n),
        "EXCEPT with a WHERE" => "SELECT 1" + Times(" EXCEPT SELECT 1 FROM t, u WHERE x = 1", n),
        "WITH" => "WITH a AS (SELECT 1 AS x)" + Times(", b AS (SELECT x FROM a)", n) + " SELECT x FROM b",
        "WITH, in double quotes" => "WITH \"a\" AS (SELECT 1 AS x)" + Times(", \"b\" AS (SELECT x FROM \"a\")", n) + " SELECT x FROM \"b\"",
        "WITH, in square brackets" => "WITH [a] AS (SELECT 1 AS x)" + Times(", [b] AS (SELECT x FROM [a])", n) + " SELECT x FROM [b]",
        "WITH, after XML's" => "WITH XMLNAMESPACES ('u' AS p), a AS (SELECT 1 AS x)" + Times(", b AS (SELECT x FROM a)", n) + " SELECT x FROM b",
        "WITH, inserted" => "WITH a (x) AS (SELECT 1)" + Times(", b (x) AS (SELECT x FROM a)", n) + " INSERT INTO t SELECT x FROM b",
        _ => throw new ArgumentOutOfRangeException(nameof(construct), construct, null),
    };

    public static TheoryData<string> Constructs =>
        ["AND", "OR over lines", "+", "||", "+ of calls", "NOT", "a sign", "IS DISTINCT FROM", "WITHIN GROUP", "AT TIME ZONE", "a method", "a property", "a property of a method", "brackets", "ODBC's brackets", "calls", "a subquery", "a CASE in a THEN",
            "a CASE in an ELSE", "BEGIN", "BEGIN TRY", "IF", "IF of UPDATE()", "IF of EXISTS", "WHILE", "ELSE IF", "ELSE IF after a semicolon", "ELSE IF with blocks", "JOIN", "INNER MERGE JOIN", "CROSS JOIN",
            "JOIN of a table's history", "CROSS JOIN of a table's history", "CROSS JOIN between two times", "OUTER APPLY", "UNION ALL", "EXCEPT with a WHERE", "WITH", "WITH, in double quotes", "WITH, in square brackets",
            "WITH, after XML's", "WITH, inserted"];

    [Theory]
    [MemberData(nameof(Constructs))]
    public void Every_construct_that_nests_is_counted_once_or_twice_for_each_level(string construct)
    {
        var sql = Deep(construct, 40);
        var tree = new TSql170Parser(initialQuotedIdentifiers: true).Parse(new StringReader(sql), out var errors);
        Assert.Empty(errors);
        Assert.InRange(Levels(sql), Math.Max(40, Depth(tree)), 90);
    }

    [Theory]
    [InlineData("SELECT {0} + 1 + 1 + 1 + 1 + 1")]
    [InlineData("SELECT 1 FROM (SELECT {0} AS x) AS t JOIN t ON 1 = 1 JOIN t ON 1 = 1 JOIN t ON 1 = 1 JOIN t ON 1 = 1 JOIN t ON 1 = 1")]
    [InlineData("SELECT {0} UNION SELECT 1 UNION SELECT 1 UNION SELECT 1 UNION SELECT 1 UNION SELECT 1")]
    [InlineData("SELECT 1 FROM t WHERE x = {0} UNION SELECT 1 UNION SELECT 1 UNION SELECT 1 UNION SELECT 1 UNION SELECT 1")]
    [InlineData("SELECT ({0} + 1 + 1 + 1, 1) + 1 + 1")]
    [InlineData("IF 1 = 1 IF 1 = 1 IF 1 = 1 IF 1 = 1 IF 1 = 1 SELECT {0}")]
    [InlineData("WITH a AS (SELECT {0} AS x), b AS (SELECT x FROM a), c AS (SELECT x FROM b), d AS (SELECT x FROM c) SELECT x FROM d")]
    [InlineData("WITH a AS (SELECT 1 AS x), b AS (SELECT x FROM a), c AS (SELECT x FROM b), d AS (SELECT x FROM c) SELECT x FROM d ORDER BY x OFFSET 0 ROWS FETCH NEXT {0} ROWS ONLY")]
    public void A_deep_part_is_deeper_for_the_chain_that_holds_it(string sql) =>
        Assert.InRange(Levels(sql.Replace("{0}", new string('(', 40) + "1" + new string(')', 40), StringComparison.Ordinal)), 44, 50);

    [Fact]
    public void A_balanced_tree_is_as_deep_as_it_is_and_no_deeper()
    {
        var sql = "1";
        for (var i = 0; i < 10; i++)
            sql = $"({sql}) + ({sql})";

        Assert.InRange(Levels("SELECT " + sql), 20, 22);
    }

    [Theory]
    [InlineData("SELECT 1 + 1, 1 + 1, 1 + 1")]
    [InlineData("SELECT 1 + 1; SELECT 1 + 1; SELECT 1 + 1;")]
    [InlineData("IF 1 = 1 SELECT 1 IF 1 = 1 SELECT 1 IF 1 = 1 SELECT 1")]
    [InlineData("IF 1 = 1 THROW; IF 1 = 1 THROW; IF 1 = 1 THROW;")]
    [InlineData("BEGIN SELECT 1 END BEGIN SELECT 1 END")]
    [InlineData("BEGIN TRAN; BEGIN TRANSACTION; BEGIN DISTRIBUTED TRAN; BEGIN DIALOG @a FROM SERVICE b TO SERVICE 'c'; END CONVERSATION @a;")]
    [InlineData("DROP TABLE IF EXISTS a; DROP TABLE IF EXISTS b; DROP TABLE IF EXISTS c;")]
    [InlineData("SELECT CASE WHEN 1 = 1 THEN 1 WHEN 1 = 2 THEN 2 WHEN 1 = 3 THEN 3 END")]
    [InlineData("SELECT 1 FROM a WITH (NOLOCK), b WITH (NOLOCK), c WITH (NOLOCK)")]
    [InlineData("SELECT 1 UNION SELECT 2\nGO\nSELECT 1 UNION SELECT 2\nGO\nSELECT 1 UNION SELECT 2")]
    [InlineData("WITH a AS (SELECT 1 AS x) SELECT x FROM a; WITH a AS (SELECT 1 AS x) SELECT x FROM a; WITH a AS (SELECT 1 AS x) SELECT x FROM a")]
    public void What_stands_side_by_side_is_no_deeper_for_being_long(string sql) => Assert.InRange(Levels(sql), 0, 2);

    /// <summary>The nodes that hold others of their own kind, and so make a tree deep. Any other between them is a constant number of levels.</summary>
    private static bool Nests(TSqlFragment node) => node is BinaryExpression or BooleanBinaryExpression or BooleanNotExpression or UnaryExpression or ParenthesisExpression or BooleanParenthesisExpression
        or CaseExpression or JoinTableReference or BinaryQueryExpression or IfStatement or WhileStatement or BeginEndBlockStatement or TryCatchStatement or ScalarSubquery or QueryParenthesisExpression or QueryDerivedTable
        or PrimaryExpression { Collation: not null } or AtTimeZoneCall or PivotedTableReference or UnpivotedTableReference or JoinParenthesisTableReference or ExpressionCallTarget;

    [Fact]
    public void No_script_of_the_fixtures_is_deeper_than_its_count()
    {
        var read = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepositoryPaths.Root, "tests"), "*.sql", SearchOption.AllDirectories))
        {
            var sql = File.ReadAllText(file);
            if (new TSql170Parser(initialQuotedIdentifiers: true).Parse(new StringReader(sql), out var errors) is not { } tree || errors.Count > 0)
                continue;
            read++;
            var deep = Depth(tree);
            Assert.True(deep <= Levels(sql), $"{file} is {deep} levels deep, and {Levels(sql)} are counted.");
        }

        Assert.InRange(read, 100, int.MaxValue);
    }

    /// <summary>How deep the nodes that nest go in a tree, found through every property that holds a node.</summary>
    private static int Depth(TSqlFragment tree)
    {
        var most = 0;
        var left = new Stack<(TSqlFragment Node, int Depth)>([(tree, 0)]);
        while (left.TryPop(out var at))
        {
            var depth = at.Depth + (Nests(at.Node) ? 1 : 0);
            most = Math.Max(most, depth);
            foreach (var property in at.Node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0 && p.Name != nameof(TSqlFragment.ScriptTokenStream)))
            {
                switch (property.GetValue(at.Node))
                {
                    case TSqlFragment one:
                        left.Push((one, depth));
                        break;
                    case IEnumerable many and not string:
                        foreach (var item in many.OfType<TSqlFragment>())
                            left.Push((item, depth));
                        break;
                }
            }
        }

        return most;
    }

    [Theory]
    [InlineData("brackets", "brackets inside brackets")]
    [InlineData("AND", "a chain of operators, such as AND, OR or +")]
    [InlineData("BEGIN", "BEGIN … END inside BEGIN … END")]
    [InlineData("a CASE in a THEN", "CASE inside CASE")]
    [InlineData("ELSE IF", "a chain of IF, ELSE IF or WHILE")]
    [InlineData("CROSS JOIN", "a chain of joins")]
    [InlineData("UNION ALL", "a chain of UNION, EXCEPT or INTERSECT")]
    [InlineData("WITH", "in common table expressions that may read each other")]
    public void Sql_past_the_limit_is_refused_by_the_parser_where_it_passes_it(string construct, string of)
    {
        Assert.Null(SqlDepth.Of(Tokens(Deep(construct, (SqlDepth.Most / 2) - 5))).Past);

        Assert.Null(new SqlParser(true).Parse(new StringReader("\n" + Deep(construct, SqlDepth.Most + 1)), out var errors));

        var error = Assert.Single(errors);
        Assert.Equal((SqlParser.TooDeep, 2), (error.Number, error.Line));
        Assert.StartsWith($"The SQL is more than {SqlDepth.Most} levels deep here, most of them {of}. That is a limit of haruspex's own", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_expression_alone_is_refused_too()
    {
        var parser = new SqlParser(true);

        Assert.Null(parser.ParseExpression(new StringReader(new string('(', SqlDepth.Most + 1) + "1" + new string(')', SqlDepth.Most + 1)), out var ofExpression));
        Assert.Null(parser.ParseBooleanExpression(new StringReader(Times("NOT ", SqlDepth.Most + 1) + "1 = 1"), out var ofCondition));

        Assert.Equal([SqlParser.TooDeep, SqlParser.TooDeep], [ofExpression[0].Number, ofCondition[0].Number]);
    }

    [Fact]
    public void Nothing_in_haruspex_makes_a_parser_that_reads_sql_of_any_depth()
    {
        var made = Directory.EnumerateFiles(Path.Combine(RepositoryPaths.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && OtherParser().IsMatch(File.ReadAllText(f)));
        Assert.Empty(made.Select(Path.GetFileName));
    }

    [GeneratedRegex(@"new TSql\d*Parser\(")]
    private static partial Regex OtherParser();
}
