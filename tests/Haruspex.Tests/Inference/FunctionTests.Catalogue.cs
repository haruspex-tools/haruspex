namespace Haruspex.Tests.Inference;

public partial class FunctionTests
{
    [Fact]
    public void A_lookup_is_out_of_range_even_of_an_object_the_project_defines()
    {
        // A_lookup_by_name_or_id_is_null_for_one_that_names_nothing_and_for_a_null_argument, A_lookup_is_null_for_an_object_the_caller_cannot_see:
        // dbo.t is the project's, but may be dropped, renamed or hidden from the caller when the procedure runs. A lookup of a
        // lookup keeps the inner one's reason too.
        var doc = Procedure("""
            SELECT OBJECT_ID('dbo.t') AS a, OBJECT_ID(N'dbo.t', 'U') AS b, OBJECT_ID(ns) AS c, OBJECT_NAME(OBJECT_ID('dbo.t')) AS d,
                   OBJECT_SCHEMA_NAME(id, ti) AS e, SCHEMA_ID('dbo') AS f, SCHEMA_NAME(id) AS g, DB_ID(s) AS h, TYPE_ID('int') AS i,
                   TYPE_NAME(ti) AS j, COL_NAME(id, 1) AS k, COL_LENGTH('dbo.t', 'id') AS l, INDEX_COL('dbo.t', 1, 1) AS m,
                   DATABASE_PRINCIPAL_ID('dbo') AS n, OBJECT_DEFINITION(id) AS o, FILE_ID('x') AS p, FILE_IDEX('x') AS q, FILE_NAME(1) AS r,
                   FILEGROUP_ID('PRIMARY') AS s, FILEGROUP_NAME(1) AS t
            FROM dbo.t;
            """);
        Assert.Equal("int out-of-range", Typed(doc, "a"));
        Assert.Equal("int out-of-range", Typed(doc, "b"));
        Assert.Equal("int nullable-column out-of-range", Typed(doc, "c"));
        Assert.Equal("nvarchar(128) out-of-range out-of-range", Typed(doc, "d"));
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "e"));
        Assert.Equal("int out-of-range", Typed(doc, "f"));
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "g"));
        Assert.Equal("smallint out-of-range", Typed(doc, "h"));
        Assert.Equal("int out-of-range", Typed(doc, "i"));
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "j"));
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "k"));
        Assert.Equal("smallint out-of-range", Typed(doc, "l"));
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "m"));
        Assert.Equal("int out-of-range", Typed(doc, "n"));
        Assert.Equal("nvarchar(max) out-of-range", Typed(doc, "o"));
        Assert.Equal("smallint out-of-range", Typed(doc, "p"));
        Assert.Equal("int out-of-range", Typed(doc, "q"));
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "r"));
        Assert.Equal("smallint out-of-range", Typed(doc, "s"));
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "t"));
    }

    [Fact]
    public void An_id_wider_than_a_lookup_reads_may_overflow_and_an_argument_of_another_kind_is_not_modelled()
    {
        // An_id_given_to_a_lookup_is_converted_to_int_or_smallint_and_may_overflow: a bigint past int, and an int past smallint
        // where a filegroup's id or an index key's position is read.
        var doc = Procedure("""
            SELECT OBJECT_NAME(bi) AS a, OBJECT_NAME(id, bi) AS b, FILEGROUP_NAME(id) AS c, FILEGROUP_NAME(ti) AS d,
                   INDEXKEY_PROPERTY(id, 1, id, 'ColumnId') AS e, INDEXKEY_PROPERTY(id, 1, 1, 'ColumnId') AS f,
                   OBJECT_NAME(CAST(2147483648 AS bigint)) AS h, FILEGROUP_NAME(32767) AS i,
                   OBJECT_ID(id) AS j, OBJECT_NAME(s) AS k, COL_LENGTH('dbo.t', id) AS l, OBJECTPROPERTY(id, 1) AS m, OBJECT_NAME(f) AS n
            FROM dbo.t;
            """);
        Assert.Equal("nvarchar(128) nullable-column out-of-range arithmetic-overflow", Typed(doc, "a"));
        Assert.Equal("nvarchar(128) nullable-column out-of-range arithmetic-overflow", Typed(doc, "b"));
        Assert.Equal("nvarchar(128) out-of-range arithmetic-overflow", Typed(doc, "c"));
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "d"));
        Assert.Equal("int out-of-range arithmetic-overflow", Typed(doc, "e"));
        Assert.Equal("int out-of-range", Typed(doc, "f"));
        Assert.Equal("nvarchar(128) out-of-range arithmetic-overflow", Typed(doc, "h"));
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "i"));
        Unknown(doc, "j");
        Unknown(doc, "k");
        Unknown(doc, "l");
        Unknown(doc, "m");
        Unknown(doc, "n");
    }

    [Fact]
    public void The_property_functions_of_int_are_out_of_range_and_those_of_sql_variant_unknown_for_their_type()
    {
        // The_property_functions_of_int_are_null_for_a_property_they_do_not_know_or_that_does_not_apply;
        // The_catalogue_functions_are_typed_as_the_server_describes_them_and_four_property_functions_are_sql_variant.
        var doc = Procedure("""
            SELECT OBJECTPROPERTY(id, 'IsTable') AS a, COLUMNPROPERTY(id, 'id', 'AllowsNull') AS b, TYPEPROPERTY('int', 'Precision') AS c,
                   INDEXPROPERTY(id, 'ix', 'IsUnique') AS d, FILEPROPERTY('x', 'IsLogFile') AS e, FILEGROUPPROPERTY('PRIMARY', 'IsDefault') AS f,
                   FULLTEXTCATALOGPROPERTY('x', 'ItemCount') AS g, FULLTEXTSERVICEPROPERTY('IsFullTextInstalled') AS h,
                   OBJECTPROPERTYEX(id, 'IsTable') AS i, DATABASEPROPERTYEX('master', 'Status') AS j, SERVERPROPERTY('Edition') AS k,
                   ASSEMBLYPROPERTY('x', 'CLRName') AS l, OBJECTPROPERTY(id, ns) AS m
            FROM dbo.t;
            """);
        foreach (var name in new[] { "a", "b", "c", "d", "e", "f" })
            Assert.Equal("int out-of-range", Typed(doc, name));

        // The full-text ones have not been observed on a server with full-text search.
        Assert.Equal("unknown: unsupported-expression", Typed(doc, "g"));
        Assert.Equal("unknown: unsupported-expression", Typed(doc, "h"));
        foreach (var name in new[] { "i", "j", "k", "l" })
            Assert.Equal("unknown: unsupported-sql-type", Typed(doc, name));
        Assert.Equal("int nullable-column out-of-range", Typed(doc, "m"));
    }

    [Fact]
    public void Db_id_is_never_null_without_a_name_and_schema_id_and_schema_name_depend_on_the_callers_default_schema()
    {
        // Schema_id_and_schema_name_without_an_argument_are_null_for_a_user_whose_default_schema_does_not_exist.
        var doc = Procedure("SELECT DB_ID() AS a, SCHEMA_ID() AS b, SCHEMA_NAME() AS c, DB_ID('master') AS d FROM dbo.t;");
        Assert.Equal("smallint", Typed(doc, "a"));
        Assert.Equal("int session-state", Typed(doc, "b"));
        Assert.Equal("nvarchar(128) session-state", Typed(doc, "c"));
        Assert.Equal("smallint out-of-range", Typed(doc, "d"));
    }

    [Fact]
    public void Stats_date_is_not_modelled_and_object_definition_says_when_it_is_null()
    {
        // Stats_date_is_datetime_and_null_for_statistics_never_updated: a state of the database no null reason names.
        // Object_definition_is_nvarchar_max_and_null_for_a_table_an_encrypted_module_or_one_the_caller_cannot_see.
        var doc = Procedure("SELECT STATS_DATE(id, 1) AS a, OBJECT_DEFINITION(id) AS b FROM dbo.t;");
        Assert.Equal("unknown: unsupported-expression", Typed(doc, "a"));
        var reason = Assert.Single(Field(doc, "b").NullableBecause);
        Assert.Equal("NULL for a table, an encrypted module, and a module the caller can't see", reason.Detail);
    }

    [Fact]
    public void The_application_locks_are_never_null_whatever_their_arguments()
    {
        // Applock_mode_and_applock_test_are_never_null_and_an_error_for_an_argument_they_cannot_use: a NULL argument is an error.
        var doc = Procedure("""
            SELECT APPLOCK_MODE('public', s, 'Session') AS a, APPLOCK_TEST('public', ns, 'Shared', 'Session') AS b,
                   APPLOCK_MODE('public', id, 'Session') AS c
            FROM dbo.t;
            """);
        Assert.Equal("nvarchar(32)", Typed(doc, "a"));
        Assert.Equal("int", Typed(doc, "b"));
        Unknown(doc, "c");
    }

    [Fact]
    public void The_callers_principal_is_not_modelled_and_the_original_database_never_null()
    {
        // Original_db_name_is_the_database_a_login_named_or_its_default_and_never_null, and the session functions' never-null and startup
        // observations: an empty string for a client that names no database and in a startup procedure, never NULL.
        var doc = Procedure("SELECT DATABASE_PRINCIPAL_ID() AS a, ORIGINAL_DB_NAME() AS b FROM dbo.t;");
        Assert.Equal("unknown: unsupported-expression", Typed(doc, "a"));
        Assert.Equal("nvarchar(128)", Typed(doc, "b"));
    }
}
