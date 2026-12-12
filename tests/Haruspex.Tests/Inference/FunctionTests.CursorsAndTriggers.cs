using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.Tests.Inference;

public partial class FunctionTests
{
    /// <summary>As <see cref="Procedure"/>, in a database whose default collation is <paramref name="collation"/>, or none known.</summary>
    private static IrDocument InCollation(string? collation, string body)
    {
        using var dir = new TempDirectory();
        dir.File("tables.sql", Tables);
        dir.File("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}");
        var project = SqlProject.Load(dir.Path, collation);
        return project.Infer(project.Select([ObjectPattern.Parse("dbo.p")]).Procedures, HaruspexConfig.None(".")).Expected();
    }

    private const string NcharCalls = """
        SELECT NCHAR(65) AS a, NCHAR(0) AS b, NCHAR(65535) AS c, NCHAR(65536) AS d, NCHAR(1114111) AS e, NCHAR(1114112) AS f,
               NCHAR(-1) AS g, NCHAR(ti) AS h, NCHAR(n) AS i, NCHAR(v) AS j, NCHAR(bi) AS k, NCHAR(s) AS l, NCHAR(d) AS m,
               NCHAR(65) COLLATE Latin1_General_100_CI_AS_SC AS o
        FROM dbo.t;
        """;

    [Fact]
    public void Nchar_is_nchar_1_under_a_collation_without_supplementary_characters_and_null_outside_0_to_65535()
    {
        // Nchar_is_nchar_1_or_nvarchar_2_under_a_supplementary_character_collation_and_null_outside_its_range: a literal in range
        // and a tinyint are never NULL; a COLLATE on the result keeps its type.
        // Nchar_converts_its_code_to_int_so_a_bigint_past_it_overflows_and_a_decimal_is_cut: a bigint may overflow, and a code
        // that isn't an integer is not modelled.
        foreach (var collation in new[] { "SQL_Latin1_General_CP1_CI_AS", "Latin1_General_100_BIN2_UTF8", "Japanese_XJIS_140_BIN2" })
        {
            var doc = InCollation(collation, NcharCalls);
            foreach (var name in new[] { "a", "b", "c", "h", "o" })
                Assert.Equal((collation, name, "nchar(1)"), (collation, name, Typed(doc, name)));
            foreach (var name in new[] { "d", "e", "f", "g", "i" })
                Assert.Equal((collation, name, "nchar(1) out-of-range"), (collation, name, Typed(doc, name)));
            Assert.Equal("nchar(1) nullable-column out-of-range", Typed(doc, "j"));
            Assert.Equal("nchar(1) nullable-column out-of-range arithmetic-overflow", Typed(doc, "k"));
            Unknown(doc, "l");
            Unknown(doc, "m");
        }
    }

    [Fact]
    public void Nchar_is_nvarchar_2_under_a_supplementary_character_collation_and_null_outside_0_to_1114111()
    {
        // Nchar_is_nchar_1_or_nvarchar_2_under_a_supplementary_character_collation_and_null_outside_its_range: _SC, _SC_UTF8 and a
        // version-140 collation that isn't binary read a code past 65535 as a surrogate pair.
        foreach (var collation in new[] { "Latin1_General_100_CI_AS_SC", "Latin1_General_100_CI_AS_SC_UTF8", "Japanese_XJIS_140_CI_AS" })
        {
            var doc = InCollation(collation, NcharCalls);
            foreach (var name in new[] { "a", "b", "c", "d", "e", "h", "o" })
                Assert.Equal((collation, name, "nvarchar(2)"), (collation, name, Typed(doc, name)));
            foreach (var name in new[] { "f", "g", "i" })
                Assert.Equal((collation, name, "nvarchar(2) out-of-range"), (collation, name, Typed(doc, name)));
            Assert.Equal("nvarchar(2) nullable-column out-of-range arithmetic-overflow", Typed(doc, "k"));
        }
    }

    [Fact]
    public void Nchar_is_unknown_where_the_databases_collation_is_not_known()
    {
        // Decision 0198: nchar(1) and nvarchar(2) are two types, and claiming either where the other may be is a wrong claim about
        // the SQL type. The reason names the config file's collation, which says it.
        var doc = InCollation(null, "SELECT NCHAR(65) AS a FROM dbo.t;");
        Assert.Equal("unknown: unsupported-expression", Typed(doc, "a"));
        Assert.Contains("\"collation\"", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Nchar_and_len_read_supplementary_characters_under_the_same_collations()
    {
        // One test decides both: NCHAR's type and whether LEN counts a surrogate pair as one character, which CheckReader reads a
        // CHECK's minimum length by. So they can't drift: over every collation the catalogue holds, NCHAR is nvarchar(2) exactly
        // where the test holds, and the test holds exactly for _SC and 140 without _BIN or _BIN2.
        foreach (var name in CollationCatalogue.Names)
        {
            var parts = name.Split('_');
            var expected = parts.Contains("SC", StringComparer.OrdinalIgnoreCase)
                || (parts.Contains("140", StringComparer.Ordinal) && !parts.Contains("BIN", StringComparer.OrdinalIgnoreCase) && !parts.Contains("BIN2", StringComparer.OrdinalIgnoreCase));
            Assert.Equal((name, expected), (name, CollationCatalogue.ReadsSupplementaryCharacters(name)));
            Assert.Equal((name, expected ? BuiltInType.NVarChar : BuiltInType.NChar), (name, Typer.NcharType(name)?.Type));
        }

        Assert.Null(Typer.NcharType(null));
        Assert.Null(Typer.NcharType("Latin1_General_100_CI_AS_SC_NOT_ONE"));

        // And CheckReader reads LEN by it: a CHECK of a minimum length is in code points under _SC, in code units under 140's _BIN2.
        foreach (var (collation, unit) in new[] { ("Latin1_General_100_CI_AS_SC", "code points"), ("Japanese_XJIS_140_BIN2", "code units") })
        {
            using var dir = new TempDirectory();
            dir.File("tables.sql", "CREATE TABLE dbo.named (id int NOT NULL PRIMARY KEY, label nvarchar(10) NOT NULL CONSTRAINT ck_label CHECK (LEN(label) >= 2));");
            dir.File("p.sql", "CREATE PROCEDURE dbo.p AS SELECT label FROM dbo.named;");
            var project = SqlProject.Load(dir.Path, collation);
            var doc = project.Infer(project.Select([ObjectPattern.Parse("dbo.p")]).Procedures, HaruspexConfig.None(".")).Expected();
            var minimum = Assert.IsType<IrScalar>(Field(doc, "label").Type).Facets?.MinLength;
            Assert.NotNull(minimum);
            Assert.Equal((collation, unit), (collation, minimum.Unit == IrLengthUnit.CodePoints ? "code points" : "code units"));
        }
    }

    [Fact]
    public void Fetch_status_cursor_rows_cursor_status_and_datefirst_are_never_null()
    {
        // Fetch_status_and_cursor_rows_are_int_and_never_null_before_any_cursor_and_through_a_cursors_life,
        // Cursor_status_is_a_smallint_from_minus_3_to_1_never_null_and_refuses_a_null_argument (a NULL argument is an error, so a
        // nullable one adds no reason), Datefirst_is_a_tinyint_from_1_to_7_never_null_and_set_datefirst_refuses_others.
        var doc = Procedure("""
            SELECT @@FETCH_STATUS AS a, @@CURSOR_ROWS AS b, CURSOR_STATUS('global', 'c') AS c, CURSOR_STATUS(s, ns) AS d, @@DATEFIRST AS e,
                   CURSOR_STATUS(id, 'c') AS f
            FROM dbo.t;
            """);
        Assert.Equal("int", Typed(doc, "a"));
        Assert.Equal("int", Typed(doc, "b"));
        Assert.Equal("smallint", Typed(doc, "c"));
        Assert.Equal(("-3", "1", "CURSOR_STATUS"), Range(doc, "c"));
        Assert.Equal("smallint", Typed(doc, "d"));
        Assert.Equal("tinyint", Typed(doc, "e"));
        Assert.Equal(("1", "7", "@@DATEFIRST"), Range(doc, "e"));
        Unknown(doc, "f");
    }

    [Fact]
    public void Columns_updated_and_eventdata_are_session_state_outside_a_trigger()
    {
        // Columns_updated_is_varbinary_4000_and_null_outside_a_dml_trigger_even_in_a_procedure_one_runs,
        // Eventdata_is_untyped_xml_and_null_outside_a_ddl_trigger_even_in_a_procedure_one_runs: a procedure a trigger runs is
        // still outside it.
        var doc = Procedure("SELECT COLUMNS_UPDATED() AS a, EVENTDATA() AS b FROM dbo.t;");
        Assert.Equal("varbinary(4000) session-state", Typed(doc, "a"));
        Assert.Equal("NULL outside a DML trigger, even in a procedure or dynamic SQL one runs", Assert.Single(Field(doc, "a").NullableBecause).Detail);
        Assert.Equal("xml session-state", Typed(doc, "b"));
        Assert.Equal("NULL outside a DDL trigger, even in a procedure one runs", Assert.Single(Field(doc, "b").NullableBecause).Detail);
    }

    [Fact]
    public void Trigger_nestlevel_is_null_only_for_a_null_argument_and_two_arguments_are_not_modelled()
    {
        // Trigger_nestlevel_is_int_and_null_only_for_a_null_argument_in_and_out_of_a_trigger.
        var doc = Procedure("""
            SELECT TRIGGER_NESTLEVEL() AS a, TRIGGER_NESTLEVEL(id, 'AFTER', 'DML') AS b, TRIGGER_NESTLEVEL(v, 'AFTER', 'DML') AS c,
                   TRIGGER_NESTLEVEL(id, ns, 'DML') AS d, TRIGGER_NESTLEVEL(id) AS e, TRIGGER_NESTLEVEL(id, 'AFTER') AS f,
                   TRIGGER_NESTLEVEL(s, 'AFTER', 'DML') AS g, TRIGGER_NESTLEVEL(bi) AS h
            FROM dbo.t;
            """);
        Assert.Equal("int", Typed(doc, "a"));
        Assert.Equal("int", Typed(doc, "b"));
        Assert.Equal("int nullable-column", Typed(doc, "c"));
        Assert.Equal("int nullable-column", Typed(doc, "d"));
        Assert.Equal("int", Typed(doc, "e"));
        Unknown(doc, "f");
        Unknown(doc, "g");
        Unknown(doc, "h");
    }

    [Fact]
    public void Ident_seed_and_ident_incr_are_out_of_range_whatever_the_project_defines()
    {
        // Ident_seed_and_ident_incr_are_numeric_38_0_and_null_for_a_table_without_an_identity_a_missing_one_or_one_the_caller_cannot_see,
        // as IDENT_CURRENT (decision 0174). SQL_VARIANT_PROPERTY is unknown for its type
        // (Session_context_connectionproperty_and_sessionproperty_are_sql_variant), and UPDATE(column) as a value not modelled.
        var doc = Procedure("""
            SELECT IDENT_SEED('dbo.t') AS a, IDENT_INCR('dbo.t') AS b, IDENT_SEED(ns) AS c, IDENT_INCR(id) AS d,
                   SQL_VARIANT_PROPERTY(CAST(id AS sql_variant), 'BaseType') AS e
            FROM dbo.t;
            """);
        Assert.Equal("numeric(38,0) out-of-range", Typed(doc, "a"));
        Assert.Equal("numeric(38,0) out-of-range", Typed(doc, "b"));
        Assert.Equal("numeric(38,0) nullable-column out-of-range", Typed(doc, "c"));
        Unknown(doc, "d");
        Assert.Equal("unknown: unsupported-sql-type", Typed(doc, "e"));
    }
}
