namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>The list of what the maker writes (<see cref="Written"/>), and that nothing else gets past it.</summary>
public class WrittenTests
{
    private const string Called = "CREATE SCHEMA qm;\nGO\nCREATE PROCEDURE qm.callee1 AS SELECT 1 AS c1;\nGO\n";

    [Theory]
    [InlineData("SELECT ABS(-1) AS c1;")]
    [InlineData("SELECT CAST(N'1' AS int) AS c1;")]
    [InlineData("SELECT t.a AS c1 FROM qm.t AS t WHERE t.a = 1;")]
    [InlineData("UPDATE qm.t SET a = 1;")]
    [InlineData("SELECT o.v AS c1 FROM OPENJSON(N'[]') WITH (v int) AS o;")]
    [InlineData("EXEC qm.callee1;")]
    [InlineData("EXEC qm.callee1 WITH RESULT SETS ((c1 int NULL));", "ResultColumnDefinition")]
    [InlineData("EXEC qm.callee1 WITH RESULT SETS ((c1 bigint NOT NULL));")]
    [InlineData("EXEC qm.callee1 WITH RESULT SETS ((c1 bigint));", "ResultColumnDefinition")]
    [InlineData("EXEC qm.callee1 WITH RESULT SETS ((c1 nvarchar(9) NULL));")]
    [InlineData("EXEC qm.callee1 WITH RESULT SETS ((c1 nvarchar(9) NOT NULL));", "ResultColumnDefinition")]
    [InlineData("EXEC qm.callee2;", "ExecuteSpecification")]
    [InlineData("EXEC other.callee1;", "ExecuteSpecification")]
    [InlineData("EXEC (N'SELECT 1 AS c1;');")]
    [InlineData("EXEC (N'EXEC qm.callee1;');", "ExecuteStatement")]
    [InlineData("EXEC (N'WAITFOR DELAY ''00:00'';');", "WaitForStatement")]
    [InlineData("DECLARE @s nvarchar(9) = N'x'; EXEC (@s);", "ExecuteSpecification")]
    [InlineData("EXEC sp_executesql N'SELECT @a AS c1;', N'@a int', @a = 1;")]
    [InlineData("EXEC sp_executesql N'SELECT @a AS c1;', N'@a xml', @a = 1;", "ProcedureParameter")]
    [InlineData("EXEC sp_executesql N'PRINT 1;';", "PrintStatement")]
    [InlineData("EXEC sp_executesql N'SELECT @a AS c1;', N'@a int, @b date', @a = 1, @b = NULL;")]
    [InlineData("EXEC sp_executesql N'SELECT @a AS c1;', N'@a int AS SELECT 2 AS c2;', @a = 1;", "text the parser can't read")]
    [InlineData("EXEC sp_executesql N'SELECT @a AS c1;', N'@a int AS SELECT 2 AS c2 --', @a = 1;", "text the parser can't read")]
    [InlineData("EXEC sp_executesql N'SELECT @a AS c1;', N'@a int AS SELECT 2 AS c2 /*', @a = 1;", "text the parser can't read")]
    [InlineData("EXEC sp_executesql N'SELECT @a AS c1;', N'@a int AS SELECT 2 AS c2; GOTO e; e: SELECT 3', @a = 1;", "text the parser can't read")]
    [InlineData("EXEC sp_executesql N'SELECT @a AS c1;', N'@a int AS' + N' SELECT 2 AS c2', @a = 1;", "text the parser can't read")]
    [InlineData("EXEC sp_executesql N'SELECT @a AS c1;', N'@a int WITH RECOMPILE', @a = 1;", "CreateProcedureStatement")]
    [InlineData("EXEC sp_executesql N'SELECT @a AS c1;', N'@a int\nAS SELECT 2 AS c2\nGO\nCREATE PROCEDURE q', @a = 1;", "ExecuteSpecification")]
    [InlineData("SELECT HOST_NAME() AS c1;", "FunctionCall")]
    [InlineData("SELECT dbo.f(1) AS c1;", "FunctionCall")]
    [InlineData("SELECT @@VERSION AS c1;", "GlobalVariableExpression")]
    [InlineData("SELECT CAST(N'<a/>' AS xml) AS c1;", "CastCall")]
    [InlineData("SELECT CAST(1 AS qm.kind) AS c1;", "CastCall")]
    [InlineData("SELECT t.a AS c1 FROM sys.objects AS t;", "NamedTableReference")]
    [InlineData("SELECT t.a AS c1 FROM qm.t AS t WITH (NOLOCK);", "NamedTableReference")]
    [InlineData("UPDATE qm.t SET a += 1;", "AssignmentSetClause")]
    [InlineData("SET NOCOUNT OFF;", "PredicateSetStatement")]
    [InlineData("PRINT 1;", "PrintStatement")]
    [InlineData("CREATE SCHEMA other;", "text the parser can't read")]
    [InlineData("SELECT 1 AS c1; SELECT FROM;", "text the parser can't read")]
    public void Only_what_is_listed_is_let_through(string body, string? outside = null)
    {
        var said = Written.Outside(Called, $"CREATE PROCEDURE qm.p0001 AS\n{body}");

        if (outside is null)
            Assert.Null(said);
        else
            Assert.StartsWith(outside, said, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CREATE TABLE qm.t (a int NULL);")]
    [InlineData("CREATE TABLE qm.t (a xml NULL);", "ColumnDefinition")]
    [InlineData("CREATE PROCEDURE qm.callee1 AS SELECT 1 AS c1;")]
    [InlineData("CREATE PROCEDURE qm.callee1 AS DECLARE @a int; SELECT 1 AS c1;", "DeclareVariableStatement")]
    [InlineData("CREATE SYNONYM qm.s FOR qm.t;", "CreateSynonymStatement")]
    [InlineData("SELECT 1 AS c1;", "SelectStatement")]
    [InlineData("CREATE TABLE qm.t (a int NULL", "text the parser can't read")]
    public void A_schema_holds_only_tables_and_the_procedures_to_call(string schema, string? outside = null)
    {
        var said = Written.Outside(schema, "CREATE PROCEDURE qm.p0001 AS SELECT 1 AS c1;");

        if (outside is null)
            Assert.Null(said);
        else
            Assert.StartsWith(outside, said, StringComparison.Ordinal);
    }

    [Fact]
    public void A_text_outside_the_list_fails_with_the_seed_it_came_of()
    {
        var schema = Schema.Whole with { Callees = [new Callee(new GeneratedProcedure("qm.callee1", [], Node.Text("PRINT 1;"), []), [])] };

        var thrown = Assert.Throws<InvalidOperationException>(() => new Generator(12, schema).Procedure(3));

        Assert.StartsWith("Seed 12, qm.p0003: not a form the maker writes: PrintStatement at line", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_procedure_of_many_seeds_is_of_forms_the_maker_writes()
    {
        // Making a procedure holds it to the list.
        for (var seed = 1; seed <= 40; seed++)
        {
            var generator = new Generator(seed, SchemaMaker.For(seed));
            Assert.All(Enumerable.Range(1, 50), i => generator.Procedure(i));
        }
    }
}
