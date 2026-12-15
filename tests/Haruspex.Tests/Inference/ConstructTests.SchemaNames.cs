using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// A name written without a schema in a module's definition is its schema's, then dbo's (SchemaSearch), for every kind of name;
// each rule observed in BindingObservationTests.ModuleSchema. The three tables of one name differ in their column's type, so a
// read of the wrong one shows.
public partial class ConstructTests
{
    private const string ThreeSchemas = """
        CREATE TABLE dbo.customer (name varchar(5) NOT NULL);
        GO
        CREATE TABLE sales.customer (name varchar(7) NOT NULL);
        GO
        CREATE TABLE archive.customer (name varchar(9) NOT NULL);
        GO
        CREATE TABLE archive.only_archive (name varchar(9) NOT NULL);
        GO
        CREATE TABLE dbo.no_sales (name varchar(5) NOT NULL);
        GO
        CREATE TABLE archive.no_sales (name varchar(9) NOT NULL);
        GO
        """;

    /// <summary>An alias type and a table type of one name in several schemas, of a length each.</summary>
    private const string AliasTypes = """
        CREATE TYPE dbo.code FROM varchar(5);
        GO
        CREATE TYPE sales.code FROM varchar(7);
        GO
        CREATE TYPE archive.code FROM varchar(9);
        GO
        CREATE TYPE dbo.lines AS TABLE (name varchar(5) NOT NULL);
        GO
        CREATE TYPE sales.lines AS TABLE (name varchar(7) NOT NULL);
        GO
        """;

    /// <summary>Infers the one procedure or view of <paramref name="module"/>, over <see cref="ThreeSchemas"/> and <paramref name="more"/>.</summary>
    private static IrDocument InSchemas(string module, string more = "") =>
        Infer(("tables.sql", ThreeSchemas + "\n" + more), ("p.sql", module));

    /// <summary>The length the field <paramref name="name"/> of the first result is checked against.</summary>
    private static int? Length(IrDocument doc, string name = "name") => ((IrScalar)Field(doc, name).Type).Facets?.Length?.Value;

    [Theory]
    [InlineData("CREATE PROCEDURE sales.p AS SELECT c.name FROM customer AS c;", 7)]
    [InlineData("CREATE PROCEDURE dbo.p AS SELECT c.name FROM customer AS c;", 5)]
    [InlineData("CREATE PROCEDURE sales.p AS SELECT c.name FROM no_sales AS c;", 5)]
    [InlineData("CREATE PROCEDURE archive.p AS SELECT c.name FROM no_sales AS c;", 9)]
    public void A_table_named_in_a_procedure_is_its_schemas_and_else_dbos(string procedure, int length)
    {
        var doc = InSchemas(procedure);

        Assert.Empty(doc.Unknowns);
        Assert.Equal(length, Length(doc));
    }

    /// <summary>A procedure of another schema that may have made sales.no_sales, which the project doesn't define.</summary>
    private const string Maker = "CREATE PROCEDURE archive.make AS CREATE TABLE sales.no_sales (name varchar(7) NULL);";

    [Theory]
    [InlineData("sales.p", "CREATE TABLE sales.no_sales (name varchar(7) NULL);", "CREATE TABLE")]
    [InlineData("sales.p", "SELECT c.name INTO sales.no_sales FROM sales.customer AS c;", "SELECT … INTO")]
    [InlineData("sales.p", "SELECT c.name INTO #no_sales FROM sales.customer AS c;", null)]
    [InlineData("dbo.p", "CREATE TABLE sales.no_sales (name varchar(7) NULL);", null)]
    [InlineData("archive.p", "SELECT c.name INTO sales.no_sales FROM sales.customer AS c;", null)]
    public void A_table_a_body_may_make_in_the_module_s_schema_comes_before_dbos(string procedure, string make, string? by)
    {
        // Observed: A_table_a_body_makes_in_the_procedures_schema_is_read_in_place_of_dbos. Any body may have run before. A procedure
        // looks in no schema but its own and dbo.
        var doc = InferProcedure.Infer(
            procedure,
            ("tables.sql", ThreeSchemas),
            ("make.sql", $"CREATE PROCEDURE archive.make AS {make}"),
            ("p.sql", $"CREATE PROCEDURE {procedure} AS SELECT n.name FROM no_sales AS n;"));

        if (by is null)
        {
            Assert.Empty(doc.Unknowns);
        }
        else
        {
            Assert.Contains($"no_sales may mean another object: the {by} at make.sql:1:", Unknown(doc, "results[0][].name").Detail, StringComparison.Ordinal);
            Assert.Contains("may make sales.no_sales", Unknown(doc, "results[0][].name").Detail, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_write_to_a_table_a_body_may_make_in_the_module_s_schema_may_be_to_either()
    {
        var doc = InferProcedure.Infer(
            "sales.p",
            ("tables.sql", ThreeSchemas),
            ("make.sql", Maker),
            ("p.sql", "CREATE PROCEDURE sales.p AS INSERT INTO no_sales (name) OUTPUT inserted.name VALUES ('a');"));

        Assert.Contains(doc.Unknowns, u => u.Path == "results[0][].name");
    }

    [Fact]
    public void A_table_a_body_may_make_in_any_schema_may_be_what_a_query_file_reads()
    {
        // It is the caller's where their default schema is the one it is made in.
        var doc = InferQuery.Infer("CREATE TABLE dbo.hen (id int NOT NULL);\nGO\nCREATE PROCEDURE dbo.make AS CREATE TABLE stage.hen (id int NULL);", "SELECT h.id FROM hen AS h;");

        Assert.Contains("hen may mean another object: the CREATE TABLE at", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
        Assert.Contains("may make stage.hen", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_table_only_another_schema_has_is_unresolved_in_a_procedure()
    {
        // The procedure fails for every caller (208), so nothing is claimed, and the reason names where it was looked for.
        var doc = InSchemas("CREATE PROCEDURE sales.p AS SELECT c.name FROM only_archive AS c;");

        Assert.Equal(IrUnknownReason.UnresolvedTable, Unknown(doc, "results[0][].name").Reason);
    }

    [Theory]
    [InlineData("CREATE VIEW sales.v AS SELECT c.name FROM customer AS c;")]
    [InlineData("CREATE FUNCTION sales.v() RETURNS TABLE AS RETURN SELECT c.name FROM customer AS c;")]
    [InlineData("CREATE FUNCTION sales.v() RETURNS @r TABLE (name varchar(7) NOT NULL) AS BEGIN INSERT INTO @r SELECT c.name FROM customer AS c; RETURN; END;")]
    public void A_table_named_in_a_view_or_function_is_its_schemas_wherever_it_is_read(string module)
    {
        // Read from a dbo procedure, whose own rule would give dbo.customer's varchar(5).
        var read = module.Contains("FUNCTION", StringComparison.Ordinal) ? "sales.v()" : "sales.v";
        var doc = InferProcedure.Infer("dbo.p", ("tables.sql", ThreeSchemas), ("v.sql", module), ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT x.name FROM {read} AS x;"));

        Assert.Empty(doc.Unknowns);
        Assert.Equal(7, Length(doc));
    }

    [Theory]
    [InlineData("CREATE VIEW sales.customer_view AS SELECT c.name FROM sales.customer AS c;", "customer_view")]
    [InlineData("CREATE SYNONYM sales.customer_synonym FOR sales.customer;", "customer_synonym")]
    [InlineData("CREATE FUNCTION sales.customer_function() RETURNS TABLE AS RETURN SELECT c.name FROM sales.customer AS c;", "customer_function()")]
    public void A_view_synonym_or_function_named_in_a_procedure_is_its_schemas(string rival, string reference)
    {
        // dbo has one of each name too, reading dbo.customer, which the procedure in sales passes over.
        var dbo = rival.Replace("sales.", "dbo.", StringComparison.Ordinal);
        var doc = InSchemas($"CREATE PROCEDURE sales.p AS SELECT x.name FROM {reference} AS x;", $"{rival}\nGO\n{dbo}\nGO\n");

        Assert.Empty(doc.Unknowns);
        Assert.Equal(7, Length(doc));
    }

    [Fact]
    public void A_synonyms_target_without_a_schema_is_the_synonyms_schemas()
    {
        // Observed: A_synonyms_target_is_looked_for_in_the_synonyms_schema_then_dbo. Read from a dbo procedure, by full name.
        var doc = InSchemas("CREATE PROCEDURE dbo.p AS SELECT x.name FROM sales.near AS x;", "CREATE SYNONYM sales.near FOR customer;\nGO\n");

        Assert.Empty(doc.Unknowns);
        Assert.Equal(7, Length(doc));
    }

    [Fact]
    public void A_write_target_in_a_procedure_is_its_schemas()
    {
        // OUTPUT inserted.* gives the columns of the table written: sales.customer's varchar(7).
        var doc = InSchemas("CREATE PROCEDURE sales.p AS INSERT INTO customer (name) OUTPUT inserted.name VALUES ('a');");

        Assert.Empty(doc.Unknowns);
        Assert.Equal(7, Length(doc));
    }

    [Theory]
    [InlineData("CREATE PROCEDURE sales.p AS BEGIN DECLARE @v code = 'a'; SELECT @v AS name; END;")]
    [InlineData("CREATE PROCEDURE sales.p @v code AS SELECT @v AS name;")]
    [InlineData("CREATE PROCEDURE sales.p AS BEGIN DECLARE @t TABLE (name code NOT NULL); SELECT t.name FROM @t AS t; END;")]
    [InlineData("CREATE PROCEDURE sales.p @t lines READONLY AS SELECT t.name FROM @t AS t;")]
    public void An_alias_or_table_type_named_in_a_procedure_is_its_schemas(string procedure)
    {
        // Observed: An_alias_type_in_a_module_is_looked_for_in_the_modules_schema and the table type beside it.
        var doc = InSchemas(procedure, AliasTypes);

        Assert.DoesNotContain(doc.Unknowns, u => u.Path.Contains("name", StringComparison.Ordinal));
        Assert.Equal(7, Length(doc));
    }

    [Theory]
    [InlineData("CREATE FUNCTION sales.f() RETURNS code AS BEGIN RETURN 'abcdefghij'; END;", "sales.f() AS name")]
    [InlineData("CREATE FUNCTION sales.f() RETURNS @r TABLE (name code NOT NULL) AS BEGIN RETURN; END;", "r.name FROM sales.f() AS r")]
    [InlineData("CREATE FUNCTION sales.f(@v code) RETURNS TABLE AS RETURN SELECT @v AS name;", "r.name FROM sales.f('a') AS r")]
    [InlineData("CREATE VIEW sales.f AS SELECT j.name FROM OPENJSON(N'[{\"name\":\"a\"}]') WITH (name code) AS j;", "r.name FROM sales.f AS r")]
    // Observed: An_alias_type_in_a_module_is_looked_for_in_the_modules_schema, for a function's return type, its return table's
    // column and its parameter, and OPENJSON's WITH; each read from a dbo procedure, whose own rule would give dbo's varchar(5).
    public void An_alias_type_named_in_a_functions_or_views_definition_is_its_schemas(string module, string read)
    {
        var doc = InferProcedure.Infer(
            "dbo.p",
            ("tables.sql", ThreeSchemas + "\n" + AliasTypes),
            ("f.sql", module),
            ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT {read};"));

        Assert.Equal(7, Length(doc));
    }

    /// <summary>A table-valued function dbo.items and dbo.other_items, of a column each, which a synonym may stand for.</summary>
    private const string Items = """
        CREATE FUNCTION dbo.items() RETURNS TABLE AS RETURN SELECT CAST(1 AS int) AS a;
        GO
        CREATE FUNCTION dbo.other_items() RETURNS TABLE AS RETURN SELECT CAST('x' AS varchar(5)) AS b;
        GO
        """;

    [Fact]
    public void A_function_call_without_a_schema_reads_through_a_synonym_of_the_modules_schema()
    {
        // Observed: A_call_in_from_without_a_schema_reads_whatever_object_takes_the_name. sales.items comes before dbo.items.
        var doc = InferProcedure.Infer(
            "sales.p",
            ("f.sql", Items + "\nCREATE SYNONYM sales.items FOR dbo.other_items;\nGO\n"),
            ("p.sql", "CREATE PROCEDURE sales.p AS SELECT i.* FROM items() AS i;"));

        Assert.Empty(doc.Unknowns);
        Assert.Equal(5, Length(doc, "b"));
    }

    [Theory]
    [InlineData("CREATE TABLE sales.items (a int NOT NULL);", "the table sales.items")]
    [InlineData("CREATE SYNONYM sales.items FOR dbo.t;", "the table dbo.t")]
    [InlineData("CREATE PROCEDURE sales.items AS SELECT 1 AS a;", "the procedure sales.items")]
    public void A_function_call_without_a_schema_is_unknown_where_an_object_that_is_no_function_takes_the_name(string rival, string named)
    {
        // A table, or a synonym for one, is refused when the procedure is created (215); a procedure, when it runs (208).
        var doc = InferProcedure.Infer(
            "sales.p",
            ("f.sql", Items + "\nCREATE TABLE dbo.t (a int NOT NULL);\nGO\n" + rival + "\nGO\n"),
            ("p.sql", "CREATE PROCEDURE sales.p AS SELECT i.* FROM items() AS i;"));

        Assert.Contains(doc.Unknowns, u => u.Reason == IrUnknownReason.UnresolvedTable && u.Detail.Contains(named, StringComparison.Ordinal) && u.Detail.Contains("not a function", StringComparison.Ordinal));
    }

    [Fact]
    public void A_table_named_in_a_query_file_still_depends_on_the_callers_default_schema()
    {
        // A query file runs as its caller, whose default schema the project can't know: dbo, sales and archive all have customer.
        var doc = InferQuery.Infer(ThreeSchemas, "SELECT c.name FROM customer AS c;");

        Assert.Contains(doc.Unknowns, u => u.Reason == IrUnknownReason.UnresolvedTable && u.Detail.Contains("caller's default schema", StringComparison.Ordinal));
    }
}
