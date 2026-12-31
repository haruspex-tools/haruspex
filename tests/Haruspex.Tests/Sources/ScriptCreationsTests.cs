using Haruspex.SqlServer.Sources;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Sources;

/// <summary>What <c>ScriptCreations</c> says a script leaves, asked of it alone: for a script that reading refuses for another reason.</summary>
public class ScriptCreationsTests
{
    [Theory]
    [InlineData("DROP TYPE loft.grade;\nGO\nCREATE TYPE loft.grade FROM tinyint;", "")]
    [InlineData("CREATE TYPE loft.grade FROM tinyint;\nGO\nDROP TYPE loft.grade;", "grade")]
    // The last definition decides, wherever the first is. Reading refuses such a script, which defines the type twice (HAR1002).
    [InlineData("CREATE TYPE loft.grade FROM tinyint;\nGO\nDROP TYPE loft.grade;\nGO\nCREATE TYPE loft.grade FROM tinyint;", "")]
    [InlineData("CREATE TYPE loft.grade FROM tinyint;\nGO\nDROP TYPE loft.grade;\nGO\nCREATE TYPE loft.grade FROM tinyint;\nGO\nDROP TYPE loft.grade;", "grade")]
    // sp_droptype drops dbo's type of the whole name, and any where it isn't a literal.
    [InlineData("CREATE TYPE dbo.grade FROM tinyint;\nGO\nEXEC sp_droptype 'grade';", "grade")]
    [InlineData("CREATE TYPE dbo.grade FROM tinyint;\nGO\nEXEC (N'EXEC sp_droptype ''grade''');", "grade")]
    [InlineData("EXEC sp_droptype 'grade';\nGO\nCREATE TYPE dbo.grade FROM tinyint;", "")]
    [InlineData("CREATE TYPE dbo.grade FROM tinyint;\nGO\nEXEC sp_droptype NULL;", "")]
    public void A_name_dropped_is_taken_away_unless_it_is_created_after(string text, string taken)
    {
        var script = Assert.IsType<TSqlScript>(new TSql170Parser(initialQuotedIdentifiers: true).Parse(new StringReader(text), out var errors));
        Assert.Empty(errors);

        Assert.Equal(taken, string.Join(", ", new ScriptCreations(script).TakenAway.Distinct()));
    }
}
