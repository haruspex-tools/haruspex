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
}
