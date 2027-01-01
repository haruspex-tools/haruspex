using System.Collections;
using System.Globalization;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Sources;

/// <summary>
/// What reading a long script does once for each of its statements, counted and not timed: how many definitions are looked at to
/// find the one around a statement, and how much text is parsed for dynamic SQL far down a script.
/// </summary>
public class ReadingCostTests
{
    private static List<TSqlStatement> Statements(string text)
    {
        var script = Assert.IsType<TSqlScript>(new TSql170Parser(initialQuotedIdentifiers: true).Parse(new StringReader(text), out var errors));
        Assert.Empty(errors);
        return [.. script.Batches.SelectMany(b => b.Statements)];
    }

    [Fact]
    public void The_body_around_a_statement_is_found_without_asking_every_body()
    {
        var text = string.Concat(Enumerable.Range(0, 1000).Select(i => string.Create(CultureInfo.InvariantCulture, $"PRINT 'between';\nGO\nCREATE PROCEDURE dbo.p{i} AS PRINT 'inside';\nGO\n")));
        var written = Statements(text);
        var definitions = new Counted([.. written.OfType<ProcedureStatementBody>()]);
        var bodies = new ModuleBodies(definitions);

        foreach (var statement in written)
        {
            definitions.Looked = 0;
            if (statement is ProcedureStatementBody procedure)
            {
                Assert.Same(procedure, bodies.Around(procedure));
                Assert.False(bodies.Holds(procedure));
                var inside = procedure.StatementList.Statements[0];
                Assert.Same(procedure, bodies.Around(inside));
                Assert.True(bodies.Holds(inside));
                Assert.InRange(definitions.Looked, 4, 4 * 10);
            }
            else
            {
                Assert.Null(bodies.Around(statement));
                Assert.InRange(definitions.Looked, 1, 10);
            }
        }
    }

    [Fact]
    public void No_body_holds_a_statement_where_there_is_none() =>
        Assert.Null(new ModuleBodies([]).Around(Statements("PRINT 'alone';")[0]));

    [Fact]
    public void Dynamic_sql_is_parsed_from_its_own_text_and_placed_in_the_script()
    {
        // At line 5,001, with nothing parsed for the lines above it: a script that runs one such batch after another would
        // otherwise cost the square of its length.
        var above = new string('\n', 5000);
        var text = above + "  EXEC (N'SELECT 1 AS a;\r\n DROP TABLE dbo.t;');";

        var dynamic = Assert.IsType<TSqlScript>(LiteralDynamicSql.Batch(Statements(text)[0]));

        Assert.Equal(
            [(5001, 11, text.IndexOf("SELECT", StringComparison.Ordinal)), (5002, 2, text.IndexOf("DROP", StringComparison.Ordinal))],
            dynamic.Batches[0].Statements.Select(s => (s.StartLine, s.StartColumn, s.StartOffset)));
        Assert.InRange(dynamic.ScriptTokenStream.Count, 1, 20);
    }

    /// <summary>A list that counts how often one of its items is asked for.</summary>
    private sealed class Counted(List<TSqlStatement> items) : IReadOnlyList<TSqlStatement>
    {
        public int Looked { get; set; }

        public int Count => items.Count;

        public TSqlStatement this[int index]
        {
            get
            {
                Looked++;
                return items[index];
            }
        }

        public IEnumerator<TSqlStatement> GetEnumerator() => throw new InvalidOperationException("Every item was asked for.");

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
