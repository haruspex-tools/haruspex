using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A statement that may make an object of a name appear or take one away, in a body that may run before or after any other: a name
/// it may affect is unknown wherever it is read (NameChange, SchemaNames.Resolve). Observed: NameChangeObservationTests.
/// </summary>
public class NameChangeTests
{
    /// <summary>
    /// <c>dbo.ant</c> holds a nullable <c>v</c>; <c>loft.ant</c>, a table, view, synonym or function of the schema, a <c>v</c> never
    /// null. A sequence <c>s</c> and a type <c>t</c> of each schema, of different types.
    /// </summary>
    private const string Objects = """
        CREATE SCHEMA loft;
        GO
        CREATE SCHEMA other;
        GO
        CREATE TABLE dbo.ant (v int NULL);
        CREATE TABLE loft.bee (v varchar(5) NOT NULL);
        CREATE TABLE other.ant (v varchar(5) NOT NULL);
        CREATE SEQUENCE dbo.s AS bigint;
        CREATE TYPE dbo.t FROM bigint;
        GO
        """;

    private static IrDocument Infer(string loft, string q, string reader) => InferProcedure.Infer(
        "loft.r",
        ("objects.sql", Objects + "\n\n" + loft),
        ("q.sql", $"CREATE PROCEDURE loft.q AS {q};"),
        ("r.sql", $"CREATE PROCEDURE loft.r AS {reader};"));

    /// <summary>The detail of the one unknown at <paramref name="path"/>.</summary>
    private static string Unknown(IrDocument doc, string path) => Assert.Single(doc.Unknowns, u => u.Object == "loft.r" && u.Path == path).Detail;

    private static IrObjectType Row(IrDocument doc) => doc.Types.Values.Single(t => t.Identity is { Object: "loft.r", Path: "results[0][]" });

    // ---- A name taken away -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("CREATE VIEW loft.ant AS SELECT CAST(1 AS int) AS v;", "DROP VIEW loft.ant", "SELECT v FROM ant", "DROP VIEW")]
    [InlineData("CREATE VIEW loft.ant AS SELECT CAST(1 AS int) AS v;", "DROP VIEW IF EXISTS loft.ant", "SELECT v FROM ant", "DROP VIEW")]
    [InlineData("CREATE SYNONYM loft.ant FOR loft.bee;", "DROP SYNONYM loft.ant", "SELECT v FROM ant", "DROP SYNONYM")]
    [InlineData("CREATE FUNCTION loft.ant() RETURNS TABLE AS RETURN SELECT CAST(1 AS int) AS v;", "DROP FUNCTION loft.ant", "SELECT v FROM ant()", "DROP FUNCTION")]
    [InlineData("CREATE VIEW loft.ant AS SELECT CAST(1 AS int) AS v;", "ALTER SCHEMA other TRANSFER loft.ant", "SELECT v FROM ant", "ALTER SCHEMA … TRANSFER")]
    [InlineData("CREATE VIEW loft.ant AS SELECT CAST(1 AS int) AS v;", "EXEC sp_rename 'loft.ant', 'ant_old'", "SELECT v FROM ant", "sp_rename")]
    [InlineData("CREATE VIEW loft.ant AS SELECT CAST(1 AS int) AS v;", "EXEC sys.sp_rename @newname = N'ant_old', @objname = N'[loft].[ant]'", "SELECT v FROM ant", "sp_rename")]
    [InlineData("CREATE TABLE loft.ant (v int NOT NULL);", "DROP TABLE ant", "SELECT v FROM ant", "DROP TABLE")]
    [InlineData("CREATE SEQUENCE loft.s AS tinyint;", "DROP SEQUENCE loft.s", "SELECT NEXT VALUE FOR s AS v", null)]
    [InlineData("CREATE TYPE loft.t FROM tinyint;", "DROP TYPE loft.t", "DECLARE @v t = 3; SELECT @v AS v", null)]
    [InlineData("CREATE TYPE loft.t FROM tinyint;", "ALTER SCHEMA other TRANSFER TYPE::loft.t", "DECLARE @v t = 3; SELECT @v AS v", null)]
    public void A_name_a_body_may_take_away_from_the_procedures_schema_is_unknown(string loft, string q, string reader, string? statement)
    {
        // Observed: A_name_a_body_takes_away_is_read_from_dbo_afterwards. Once it runs, the name is dbo's.
        var doc = Infer(loft, q, reader);

        var v = Row(doc).Fields.Single(f => f.Name == "v");
        Assert.IsType<IrUnknownType>(v.Type);
        if (statement is not null)
            Assert.Contains($"may mean another object: the {statement} at q.sql:1:", Unknown(doc, "results[0][].v"), StringComparison.Ordinal);
    }

    // ---- A name made -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("CREATE SYNONYM loft.ant FOR loft.bee", "SELECT v FROM ant", "CREATE SYNONYM")]
    [InlineData("CREATE SYNONYM ant FOR loft.bee", "SELECT v FROM ant", "CREATE SYNONYM")]
    [InlineData("ALTER SCHEMA loft TRANSFER other.ant", "SELECT v FROM ant", "ALTER SCHEMA … TRANSFER")]
    [InlineData("EXEC sp_rename 'loft.bee', 'ant'", "SELECT v FROM ant", "sp_rename")]
    [InlineData("CREATE TABLE ant (v varchar(5) NOT NULL)", "SELECT v FROM ant", "CREATE TABLE")]
    [InlineData("SELECT CAST('x' AS varchar(5)) AS v INTO ant", "SELECT v FROM ant", "SELECT … INTO")]
    [InlineData("CREATE SEQUENCE loft.s AS tinyint", "SELECT NEXT VALUE FOR s AS v", null)]
    [InlineData("CREATE TYPE loft.t FROM tinyint", "DECLARE @v t = 3; SELECT @v AS v", null)]
    [InlineData("EXEC sp_rename 'loft.tt', 't', 'USERDATATYPE'", "DECLARE @v t = 3; SELECT @v AS v", null)]
    public void A_name_a_body_may_make_in_the_procedures_schema_is_unknown(string q, string reader, string? statement)
    {
        // Observed: A_name_a_body_makes_is_read_in_place_of_dbos. Until it runs, the name is dbo's; after, the one made.
        var doc = Infer("CREATE TYPE loft.tt FROM tinyint;", q, reader);

        Assert.IsType<IrUnknownType>(Row(doc).Fields.Single(f => f.Name == "v").Type);
        if (statement is not null)
            Assert.Contains($"the {statement} at q.sql:1:", Unknown(doc, "results[0][].v"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_body_s_synonym_is_not_taken_as_defined_for_a_name_without_a_schema()
    {
        // Before the body runs, ant is dbo.ant (observed: A_name_a_body_makes_is_read_in_place_of_dbos), so the synonym the model
        // keeps for a read with its schema doesn't decide what ant is.
        var doc = Infer("", "CREATE SYNONYM loft.ant FOR loft.bee", "SELECT v FROM ant; SELECT v FROM loft.ant");

        Assert.IsType<IrUnknownType>(Row(doc).Fields.Single(f => f.Name == "v").Type);
        var second = (IrArray)doc.Objects.Single(o => o.Id == "loft.r").Results![1].Type;
        Assert.Equal("varchar(5)", ((IrScalar)doc.Types[((IrRef)second.Items).Name].Fields.Single().Type).Sql);
    }

    // ---- Where it is read --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("CREATE VIEW loft.reader AS SELECT v FROM ant;", "SELECT v FROM loft.reader")]
    [InlineData("CREATE SYNONYM loft.reader FOR ant;", "SELECT v FROM loft.reader")]
    [InlineData("CREATE FUNCTION loft.reader() RETURNS TABLE AS RETURN SELECT v FROM ant;", "SELECT v FROM loft.reader()")]
    [InlineData("", "CREATE TABLE #x (a int); INSERT INTO #x EXEC loft.q; SELECT v FROM ant")]
    public void A_name_is_unknown_through_a_view_a_synonym_a_function_and_after_insert_exec(string readers, string reader)
    {
        // Their names are bound again when they run (observed: A_name_a_body_takes_away_is_read_from_dbo_afterwards), and under
        // INSERT … EXEC the callee's statements stop only its result sets.
        var doc = Infer("CREATE VIEW loft.ant AS SELECT CAST(1 AS int) AS v;\nGO\n" + readers, "DROP VIEW loft.ant", reader);

        Assert.IsType<IrUnknownType>(Row(doc).Fields.Single(f => f.Name == "v").Type);
    }

    [Fact]
    public void A_query_file_s_name_is_unknown_when_a_body_may_change_it_in_any_schema()
    {
        // Where the caller decides, a change in any schema may be the one read.
        var doc = InferQuery.Infer(
            Objects + "\nCREATE PROCEDURE other.q AS EXEC sp_rename 'other.ant', 'ant_old';\nGO\n",
            "SELECT a.v FROM dbo.ant AS d CROSS JOIN ant AS a;");

        Assert.Contains(doc.Unknowns, u => u.Detail.Contains("ant may mean another object: the sp_rename", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("BEGIN TRY DROP VIEW loft.ant; END TRY BEGIN CATCH END CATCH")]
    [InlineData("WHILE 1 = 0 DROP VIEW loft.ant")]
    [InlineData("IF @@ROWCOUNT > 0 DROP VIEW loft.ant")]
    [InlineData("SELECT 1 AS one; DROP VIEW loft.ant")]
    public void A_statement_in_try_a_loop_or_a_branch_counts(string q)
    {
        var doc = Infer("CREATE VIEW loft.ant AS SELECT CAST(1 AS int) AS v;", q, "SELECT v FROM ant");

        Assert.IsType<IrUnknownType>(Row(doc).Fields.Single(f => f.Name == "v").Type);
    }

    // ---- A procedure's name ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("EXEC sp_rename 'other.x', 'go1'")]
    [InlineData("DROP PROCEDURE other.go1")]
    [InlineData("ALTER SCHEMA other TRANSFER dbo.go1")]
    public void A_procedure_named_without_a_schema_a_body_may_change_is_unknown(string q)
    {
        // An EXEC follows the caller's default schema (observed: A_procedure_a_body_renames_into_the_callers_schema_is_the_one_run).
        var doc = InferProcedure.Infer(
            "loft.r",
            ("objects.sql", "CREATE SCHEMA loft;\nGO\nCREATE SCHEMA other;\nGO\nCREATE PROCEDURE dbo.go1 AS SELECT CAST(1 AS int) AS v;\nGO\nCREATE PROCEDURE other.x AS SELECT 1 AS v;\nGO\nCREATE PROCEDURE dbo.x AS SELECT 1 AS v;\nGO\n"),
            ("q.sql", $"CREATE PROCEDURE loft.q AS {q};"),
            ("r.sql", "CREATE PROCEDURE loft.r AS EXEC go1;"));

        var unknown = Assert.Single(doc.Unknowns, u => u.Object == "loft.r");
        Assert.Equal(IrUnknownReason.AmbiguousProcedure, unknown.Reason);
        Assert.Contains("go1 may mean another object", unknown.Detail, StringComparison.Ordinal);
    }

    // ---- What a move or a rename brings --------------------------------------------------------------------------------------

    [Theory]
    // A body's target without a schema is the caller's, so the object moved or renamed, and the triggers that come with it, may be
    // of any schema (observed: A_name_a_body_makes_or_drops_without_a_schema_is_the_callers).
    [InlineData("ALTER SCHEMA other TRANSFER hen", "hen")]
    [InlineData("EXEC sp_rename 'hen', 'hen2'", "hen2")]
    public void A_write_to_what_a_body_moves_or_renames_without_a_schema_fires_the_triggers_of_every_table_of_the_name(string q, string written)
    {
        var doc = InferProcedure.Infer(
            "other.w",
            ("objects.sql", "CREATE SCHEMA loft;\nGO\nCREATE SCHEMA other;\nGO\nCREATE TABLE dbo.hen (i int NULL);\nCREATE TABLE loft.hen (i int NULL);\nGO\nCREATE TRIGGER loft.hen_said ON loft.hen AFTER INSERT AS SELECT N'said' AS what;\nGO\n"),
            ("q.sql", $"CREATE PROCEDURE other.q AS {q};"),
            ("w.sql", $"CREATE PROCEDURE other.w AS BEGIN INSERT {written} (i) VALUES (1); SELECT 1 AS done; END;"));

        var unknown = Assert.Single(doc.Unknowns, u => u.Object == "other.w" && u.Reason == IrUnknownReason.TriggerResults);
        Assert.Contains("loft.hen_said", unknown.Detail, StringComparison.Ordinal);
    }

    // ---- A name with its schema --------------------------------------------------------------------------------------------

    [Fact]
    public void A_name_with_its_schema_is_unknown_only_where_it_may_be_taken_away_and_made_again()
    {
        var both = Infer("CREATE SEQUENCE loft.s AS tinyint;", "DROP SEQUENCE loft.s; CREATE SEQUENCE loft.s AS bigint", "SELECT NEXT VALUE FOR loft.s AS v");
        var dropped = Infer("CREATE SEQUENCE loft.s AS tinyint;", "DROP SEQUENCE loft.s", "SELECT NEXT VALUE FOR loft.s AS v");

        Assert.IsType<IrUnknownType>(Row(both).Fields.Single().Type);
        Assert.Equal("tinyint", ((IrScalar)Row(dropped).Fields.Single().Type).Sql);
    }

    /// <summary>What a script does to a type with <c>sp_droptype</c>, before a table is made of it (observed: Sp_droptype_drops_dbos_type_of_the_whole_name_that_nothing_uses).</summary>
    [Theory]
    [InlineData("EXEC sp_droptype 'code';\nGO\nEXEC sp_addtype 'code', 'int';", null)]
    [InlineData("EXEC sys.sp_droptype @typename = N'CODE';\nGO\nEXEC sp_addtype 'code', 'int';", null)]
    [InlineData("EXEC sp_droptype code;\nGO\nEXEC (N'CREATE TYPE dbo.code FROM int');", null)]
    [InlineData("EXEC (N'EXEC sp_droptype ''code''');\nGO\nEXEC sp_addtype 'code', 'int';", null)]
    [InlineData("EXEC sp_executesql N'EXEC sp_droptype ''code''';\nGO\nEXEC sp_addtype 'code', 'int';", null)]
    [InlineData("DECLARE @t sysname = 'code'; EXEC sp_droptype @t;\nGO\nEXEC sp_addtype 'code', 'int';", null)]
    // Nothing makes the name again, so a table of the type is refused, or the type is there still, since something uses it.
    [InlineData("EXEC sp_droptype 'code';", "varchar(10)")]
    // It takes the name whole, and finds no type of another name.
    [InlineData("EXEC sp_droptype 'dbo.code';\nGO\nEXEC sp_addtype 'code', 'int';", "varchar(10)")]
    [InlineData("EXEC sp_droptype '[code]';\nGO\nEXEC sp_addtype 'code', 'int';", "varchar(10)")]
    [InlineData("EXEC sp_droptype 'other';\nGO\nEXEC sp_addtype 'code', 'int';", "varchar(10)")]
    [InlineData("EXEC sp_droptype NULL;\nGO\nEXEC sp_addtype 'code', 'int';", "varchar(10)")]
    public void A_type_sp_droptype_drops_is_unknown_only_where_another_may_be_made_of_the_name(string script, string? type)
    {
        var doc = InferProcedure.Infer(
            "loft.r",
            ("objects.sql", $"CREATE SCHEMA loft;\nGO\nCREATE TYPE dbo.code FROM varchar(10);\nGO\n{script}\nGO\nCREATE TABLE dbo.crates (c dbo.code NOT NULL);\nGO"),
            ("r.sql", "CREATE PROCEDURE loft.r AS SELECT c.c AS v FROM dbo.crates AS c;"));

        var v = Row(doc).Fields.Single().Type;
        if (type is null)
            Assert.IsType<IrUnknownType>(v);
        else
            Assert.Equal(type, Assert.IsType<IrScalar>(v).Sql);
    }

    // ---- What changes nothing ----------------------------------------------------------------------------------------------

    [Theory]
    // Another schema, which the module's search doesn't look in once its own has the name.
    [InlineData("DROP VIEW other.ant")]
    // dbo's, past the module's own.
    [InlineData("DROP TABLE dbo.ant")]
    // A temporary table, and a type of another name.
    [InlineData("DROP TABLE #ant")]
    [InlineData("DROP TYPE loft.ant")]
    public void A_change_beyond_the_search_keeps_the_name(string q)
    {
        var doc = Infer("CREATE VIEW loft.ant AS SELECT CAST(1 AS int) AS v;", q, "SELECT v FROM ant");

        Assert.Equal("int", ((IrScalar)Row(doc).Fields.Single().Type).Sql);
    }

    [Fact]
    public void A_database_script_s_own_drop_before_its_create_changes_no_name()
    {
        // The install idiom: the script runs in its order, once, and leaves the view it creates.
        var doc = InferProcedure.Infer(
            "loft.r",
            ("objects.sql", Objects + "\nIF OBJECT_ID(N'loft.ant', N'V') IS NOT NULL DROP VIEW loft.ant;\nGO\nCREATE VIEW loft.ant AS SELECT CAST(1 AS int) AS v;\nGO\n"),
            ("r.sql", "CREATE PROCEDURE loft.r AS SELECT v FROM ant;"));

        Assert.Equal("int", ((IrScalar)Row(doc).Fields.Single().Type).Sql);
    }

    // ---- What sp_rename does to a table ------------------------------------------------------------------------------------

    [Fact]
    public void A_column_a_body_may_rename_makes_its_table_unknown()
    {
        // Observed: Columns_a_body_renames_swap_what_a_name_reads.
        var doc = Infer("CREATE TABLE loft.ant (v int NOT NULL, w varchar(5) NULL);", "EXEC sp_rename 'loft.ant.w', 'v', 'COLUMN'", "SELECT v FROM loft.ant");

        Assert.Contains("loft.ant is changed by sp_rename at q.sql:1:", Unknown(doc, "results[0][].v"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("EXEC sp_rename 'loft.ck_ant_v', 'ck_new'")]
    [InlineData("EXEC sp_rename 'ck_ant_v', 'ck_new'")]
    public void A_check_a_body_may_rename_is_not_trusted(string q)
    {
        // A NOCHECK may then name it by its new name, which the table doesn't declare.
        var doc = Infer("CREATE TABLE loft.ant (v int NOT NULL CONSTRAINT ck_ant_v CHECK (v BETWEEN 1 AND 9));", q, "SELECT v FROM loft.ant");

        Assert.NotEqual(IrFactSourceKind.Check, ((IrScalar)Row(doc).Fields.Single().Type).Facets?.Max?.From.Kind);
    }

    // ---- Literal dynamic SQL ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("EXEC (N'DROP VIEW loft.ant')", "DROP VIEW")]
    [InlineData("EXEC sp_executesql N'CREATE SYNONYM ant FOR loft.bee'", "CREATE SYNONYM")]
    [InlineData("EXEC (N'EXEC sp_rename ''loft.ant'', ''ant_old''')", "sp_rename")]
    public void A_name_literal_dynamic_sql_of_a_body_may_change_is_unknown(string q, string statement)
    {
        // Its names are the caller's, so the synonym without a schema may be in any schema.
        var doc = Infer("CREATE VIEW loft.ant AS SELECT CAST(1 AS int) AS v;", q, "SELECT v FROM ant");

        Assert.Contains($"the {statement} at q.sql:1:", Unknown(doc, "results[0][].v"), StringComparison.Ordinal);
    }

    [Fact]
    public void What_literal_dynamic_sql_changes_is_located_in_the_file()
    {
        var doc = InferProcedure.Infer(
            "loft.r",
            ("objects.sql", Objects + "\nCREATE VIEW loft.ant AS SELECT CAST(1 AS int) AS v;\nGO\n"),
            ("q.sql", "CREATE PROCEDURE loft.q AS\nBEGIN\n    EXEC (N'\n        SELECT 1 AS one;\n        DROP VIEW loft.ant;');\nEND;"),
            ("r.sql", "CREATE PROCEDURE loft.r AS SELECT v FROM ant;"));

        Assert.Contains("the DROP VIEW at q.sql:5:9", Unknown(doc, "results[0][].v"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_database_script_s_stub_made_by_dynamic_sql_and_then_altered_keeps_its_definition()
    {
        // The install idiom: the script's own batches run in order, so the ALTER after the stub is the procedure that stands.
        var doc = InferProcedure.Infer(
            "loft.r",
            ("objects.sql", Objects),
            ("r.sql", "IF OBJECT_ID(N'loft.r') IS NULL EXEC (N'CREATE PROCEDURE loft.r AS RETURN');\nGO\nALTER PROCEDURE loft.r AS SELECT v FROM loft.bee;"));

        Assert.Empty(doc.Unknowns);
    }

    // ---- The walk of a NULL's paths ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("DROP VIEW loft.ant;")]
    [InlineData("ALTER SCHEMA other TRANSFER loft.ant;")]
    [InlineData("EXEC sp_rename 'loft.ant', 'ant_old';")]
    [InlineData("CREATE SYNONYM loft.bird FOR loft.bee;")]
    public void A_null_s_path_through_a_statement_that_changes_a_name_is_accepted(string statement)
    {
        // What it does lasts past the call, so the NULL that reaches it is accepted, as at any statement that changes the database.
        var doc = InferProcedure.Infer(
            "loft.p",
            ("objects.sql", Objects + "\nCREATE VIEW loft.ant AS SELECT CAST(1 AS int) AS v;\nGO\n"),
            ("p.sql", $"CREATE PROCEDURE loft.p @x int AS\n{statement}\nIF @x IS NULL THROW 50001, N'x', 1;"));

        var x = Assert.Single(doc.Objects.Single(o => o.Id == "loft.p").Parameters);
        Assert.False(x.RefusesNull);
        Assert.NotEmpty(x.AcceptedBecause);
    }
}
