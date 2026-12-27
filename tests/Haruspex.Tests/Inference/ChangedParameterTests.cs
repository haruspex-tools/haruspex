using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// What is said of the parameters of a procedure that a script changes after its <c>CREATE</c>: no type, since a value of the old one may be cut
/// or rounded with no error, while a name, a default and an <c>OUTPUT</c> stay, since the server refuses a call where one is wrong
/// (ChangedParameterObservationTests). Why: docs/decisions/0261-a-changed-procedure-s-parameters-have-no-type.md.
/// </summary>
public class ChangedParameterTests
{
    private const string Pair = "CREATE PROCEDURE dbo.get_plant @id int, @near int = 0, @seen datetime2(0) OUTPUT AS SELECT @id AS id;\nGO\n"
        + "CREATE PROCEDURE dbo.find_plant @id nvarchar(20) AS SELECT @id AS id;\nGO\n";

    /// <summary>Each parameter: its name, its type's kind or why it is unknown, and whether it may be left out or comes back.</summary>
    private static string Say(IrDocument document) => string.Join(", ", document.Objects.Single(o => o.Kind == IrObjectKind.Procedure).Parameters.Select(p =>
        $"{p.Name} {(p.Type is IrUnknownType unknown ? unknown.Reason.ToString() : p.Type.GetType().Name)}{(p.HasDefault ? " default" : "")}{(p.IsOutput ? " output" : "")}"));

    [Theory]
    [InlineData("ALTER PROCEDURE dbo.get_plant @id nvarchar(20) AS SELECT @id AS id;", "ALTER PROCEDURE")]
    [InlineData("DROP PROCEDURE dbo.get_plant;", "DROP PROCEDURE")]
    [InlineData("EXEC sp_rename 'dbo.get_plant', 'spare';\nGO\nEXEC sp_rename 'dbo.find_plant', 'get_plant';", "sp_rename")]
    [InlineData("DECLARE @old sysname = 'dbo.get_plant'; EXEC sp_rename @old, 'spare';", "sp_rename")]
    [InlineData("ALTER SCHEMA spare TRANSFER dbo.get_plant;", "ALTER SCHEMA … TRANSFER")]
    [InlineData("EXEC sp_changeobjectowner 'dbo.get_plant', 'spare';", "sp_changeobjectowner")]
    public void A_changed_procedure_s_parameters_have_no_type_and_keep_the_rest(string change, string statement)
    {
        var document = InferProcedure.Infer("dbo.get_plant", ("a.sql", Pair), ("b.sql", change));

        Assert.Equal("@id Redefined, @near Redefined default, @seen Redefined output", Say(document));
        Assert.All(["@id", "@near", "@seen"], name => Assert.Contains(document.Unknowns, u =>
            u.Path == $"parameters.{name}" && u.Detail.Contains($"{statement} at b.sql:", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_procedure_no_script_changes_keeps_its_parameters_types()
    {
        var document = InferProcedure.Infer("dbo.get_plant", ("a.sql", Pair), ("b.sql", "ALTER PROCEDURE dbo.find_plant @id int AS SELECT @id AS id;"));

        Assert.Equal("@id IrScalar, @near IrScalar default, @seen IrScalar output", Say(document));
    }

    [Fact]
    public void A_changed_procedure_s_table_valued_parameter_is_not_said_to_be_of_its_table_type()
    {
        const string Tables = "CREATE TYPE dbo.ids AS TABLE (id int NOT NULL);\nGO\nCREATE PROCEDURE dbo.read_plants @ids dbo.ids READONLY AS SELECT id FROM @ids;";

        var document = InferProcedure.Infer("dbo.read_plants", ("a.sql", Tables), ("b.sql", "DROP PROCEDURE dbo.read_plants;"));

        Assert.Equal("@ids Redefined default", Say(document));
        Assert.Null(document.Objects[0].Parameters[0].TableType);
        Assert.Empty(document.TableTypes);
    }

    /// <summary>An encrypted procedure's results have a reason of their own, which mustn't hide that its parameters are another definition's.</summary>
    [Fact]
    public void A_changed_procedure_whose_body_is_not_read_loses_its_parameters_types_too()
    {
        const string Clr = "CREATE ASSEMBLY tools FROM 0x4D5A;\nGO\nCREATE PROCEDURE dbo.graft @id int AS EXTERNAL NAME tools.[Tools].graft;";

        var document = InferProcedure.Infer("dbo.graft", ("a.sql", Clr), ("b.sql", "DROP PROCEDURE dbo.graft;"));

        Assert.Equal("@id Redefined", Say(document));
    }

    [Fact]
    public void A_changed_procedure_is_not_said_to_read_json_or_to_refuse_null()
    {
        const string Json = "CREATE PROCEDURE dbo.graft @plan nvarchar(max), @id int AS IF @id IS NULL THROW 50001, N'none', 1; SELECT h FROM OPENJSON(@plan) WITH (h int);";

        var document = InferProcedure.Infer("dbo.graft", ("a.sql", Json), ("b.sql", "DROP PROCEDURE dbo.graft;"));

        Assert.All(document.Objects[0].Parameters, p => Assert.True(p is { JsonContent: null, RefusesNull: false }));
    }

    private const string Callees = "CREATE FUNCTION dbo.tall(@h int) RETURNS int AS BEGIN RETURN 1; END;\nGO\n"
        + "CREATE FUNCTION dbo.taller(@h int) RETURNS TABLE AS RETURN SELECT 1 AS n;\nGO\nCREATE PROCEDURE dbo.graft @h int AS SELECT 1 AS n;\nGO\n"
        + "CREATE TABLE dbo.plant (height decimal(5,1) NOT NULL);\nGO\n";

    [Theory]
    [InlineData("SELECT 1 AS one WHERE dbo.tall(@a) = 1;", "ALTER FUNCTION dbo.tall(@h nvarchar(20)) RETURNS int AS BEGIN RETURN 1; END;", "ALTER FUNCTION")]
    [InlineData("SELECT dbo.tall(@a) AS one;", "EXEC sp_rename 'dbo.tall', 'spare';", "sp_rename")]
    [InlineData("SELECT t.n FROM dbo.taller(@a) AS t;", "ALTER FUNCTION dbo.taller(@h nvarchar(20)) RETURNS TABLE AS RETURN SELECT 1 AS n;", "ALTER FUNCTION")]
    [InlineData("SELECT t.n FROM taller(@a) AS t;", "DROP FUNCTION dbo.taller;", "DROP FUNCTION")]
    [InlineData("EXEC dbo.graft @a;", "ALTER PROCEDURE dbo.graft @h nvarchar(20) AS SELECT 1 AS n;", "ALTER PROCEDURE")]
    [InlineData("EXEC dbo.graft @h = @a;", "DROP PROCEDURE dbo.graft;", "DROP PROCEDURE")]
    [InlineData("EXEC dbo.graft @h = @a;", "EXEC sp_rename 'dbo.graft', 'spare';", "sp_rename")]
    [InlineData("EXEC graft @a;", "EXEC sp_rename 'dbo.graft', 'spare';", "sp_rename")]
    [InlineData("EXEC dbo.graft @a;", "ALTER SCHEMA spare TRANSFER dbo.graft;", "ALTER SCHEMA … TRANSFER")]
    public void A_query_s_parameter_takes_no_type_from_a_changed_object_it_is_passed_to(string query, string change, string statement)
    {
        Assert.Equal(["@a int"], InferQuery.Infer(Callees, query).Parameters());

        // Each in a folder of its own script, since a script that creates an object and then alters it is read as it leaves it.
        using var dir = new TempDirectory();
        dir.File("db/a.sql", Callees);
        dir.File("db/b.sql", change);
        dir.File("sql/q.sql", query);
        var document = InferQuery.Module(dir.Path, Path.Combine(dir.Path, "db"), "sql");

        Assert.Equal(["@a unknown"], document.Parameters());
        var unknown = Assert.Single(document.Unknowns, u => u.Path == "parameters.@a");
        Assert.Equal(IrUnknownReason.UndecidedParameter, unknown.Reason);
        Assert.Contains($"{statement} at ", unknown.Detail, StringComparison.Ordinal);
        Assert.Contains("Declare it in the file: -- @param @a <type>.", unknown.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SELECT 1 AS one FROM dbo.plant AS p WHERE p.height = @a AND dbo.tall(@a) = 1;", "@a decimal(5,1)")]
    [InlineData("-- @param @a nvarchar(20)\nSELECT 1 AS one WHERE dbo.tall(@a) = 1;", "@a nvarchar(20)")]
    public void A_query_s_parameter_still_takes_its_type_from_a_declaration_or_another_use(string query, string said)
    {
        using var dir = new TempDirectory();
        dir.File("db/a.sql", Callees);
        dir.File("db/b.sql", "DROP FUNCTION dbo.tall;");
        dir.File("sql/q.sql", query);

        Assert.Equal([said], InferQuery.Module(dir.Path, Path.Combine(dir.Path, "db"), "sql").Parameters());
    }

    /// <summary>Nothing declares the new name, so only the statement that gives it can be the reason.</summary>
    [Theory]
    [InlineData("SELECT dbo.high(@a) AS one;", "tall")]
    [InlineData("SELECT t.n FROM dbo.high(@a) AS t;", "taller")]
    [InlineData("EXEC dbo.high @a;", "graft")]
    public void A_query_s_parameter_passed_to_a_name_a_rename_gives_is_put_down_to_the_rename(string query, string renamed)
    {
        var document = InferQuery.Infer($"{Callees}EXEC sp_rename 'dbo.{renamed}', 'high';\nGO\n", query);

        Assert.Equal(["@a unknown"], document.Parameters());
        Assert.Contains("sp_rename at ", Assert.Single(document.Unknowns, u => u.Path == "parameters.@a").Detail, StringComparison.Ordinal);
    }

    /// <summary>Another database's function isn't the project's of the same schema and name, nor is a table a function.</summary>
    [Theory]
    [InlineData("SELECT t.n FROM other.dbo.taller(@a) AS t;")]
    [InlineData("SELECT t.n FROM loft.taller(@a) AS t;")]
    public void A_query_s_parameter_takes_no_type_from_a_function_that_is_not_in_the_project(string query)
    {
        const string Loft = "CREATE SCHEMA loft;\nGO\nCREATE TABLE loft.taller (n int NOT NULL);\nGO\n";

        Assert.Equal(["@a unknown"], InferQuery.Infer(Callees + Loft, query).Parameters());
    }

    /// <summary>Which of two functions a name without a schema means is the caller's, so neither gives the parameter its type.</summary>
    [Fact]
    public void A_query_s_parameter_takes_no_type_from_a_function_the_caller_s_schema_decides()
    {
        const string Two = "CREATE SCHEMA loft;\nGO\nCREATE FUNCTION loft.taller(@h nvarchar(20)) RETURNS TABLE AS RETURN SELECT 1 AS n;\nGO\n";

        Assert.Equal(["@a unknown"], InferQuery.Infer(Callees + Two, "SELECT t.n FROM taller(@a) AS t;").Parameters());
    }
}
