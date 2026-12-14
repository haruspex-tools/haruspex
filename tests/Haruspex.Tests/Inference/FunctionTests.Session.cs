using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

public partial class FunctionTests
{
    [Fact]
    public void Rowcount_trancount_and_error_are_never_null_wherever_they_are_read()
    {
        // Rowcount_trancount_and_error_are_int_rowcount_big_a_bigint_and_none_is_ever_null: at the start of a body, after a
        // query, inside a CATCH and after an INSERT alike.
        var doc = Procedure("""
            DECLARE @w int;
            BEGIN TRY
                SET @w = 1 / 0;
            END TRY
            BEGIN CATCH
                INSERT INTO dbo.t (id, g, n, ti, s, c, d, f, m, da, dt, d2, status) VALUES (1, 1, 1, 1, 'a', 'a', 1, 1, 1, '2026-01-01', '2026-01-01', '2026-01-01', 'open');
                SELECT @@ROWCOUNT AS a, ROWCOUNT_BIG() AS b, @@TRANCOUNT AS c, @@ERROR AS d, @@rowcount AS e;
            END CATCH;
            """);
        Assert.Equal("int", Typed(doc, "a"));
        Assert.Equal("bigint", Typed(doc, "b"));
        Assert.Equal("int", Typed(doc, "c"));
        Assert.Equal("int", Typed(doc, "d"));
        Assert.Equal("int", Typed(doc, "e"));
    }

    [Fact]
    public void Xact_state_is_a_smallint_of_minus_1_0_or_1_never_null_wherever_it_is_read()
    {
        // Xact_state_is_a_smallint_of_minus_1_0_or_1_and_never_null_in_any_state: in a batch, a transaction and a CATCH alike.
        var doc = Procedure("""
            BEGIN TRY
                BEGIN TRANSACTION;
                COMMIT;
            END TRY
            BEGIN CATCH
                SELECT XACT_STATE() AS a, xact_state() AS b, XACT_STATE() + 1 AS c, XACT_STATE(1) AS d;
            END CATCH;
            """);
        Assert.Equal("smallint", Typed(doc, "a"));
        Assert.Equal("smallint", Typed(doc, "b"));
        Assert.Equal(("-1", "1", "XACT_STATE"), Range(doc, "a"));
        var values = Assert.IsType<IrScalar>(Field(doc, "a").Type).Facets?.Values;
        Assert.Equal(["-1", "0", "1"], values?.Items.Select(v => v.Text));
        Assert.DoesNotContain(values!.Items, v => v.IsString);

        // Neither passes through arithmetic, which is typed as any smallint's is, and it takes no argument.
        Assert.Equal("int arithmetic-overflow", Typed(doc, "c"));
        Assert.Null(Assert.IsType<IrScalar>(Field(doc, "c").Type).Facets?.Values);
        Unknown(doc, "d");
    }

    [Fact]
    public void A_global_variable_not_in_the_catalogue_is_still_unknown()
    {
        // The catalogue has a row for each one Microsoft's reference lists, so this one is invented.
        var doc = Procedure("SELECT @@NOTHING_OF_THE_KIND AS a;");
        Unknown(doc, "a");
    }

    [Fact]
    public void The_session_and_server_values_never_null_are_their_types_wherever_they_are_read()
    {
        // The_session_and_server_values_are_never_null_in_a_batch_a_module_a_trigger_dynamic_sql_a_transaction_or_activation: in a
        // CATCH and after an INSERT alike, in any case, and a call given an argument it takes none of is not modelled.
        var doc = Procedure("""
            BEGIN TRY
                INSERT INTO dbo.t (id, g, n, ti, s, c, d, f, m, da, dt, d2, status) VALUES (1, 1, 1, 1, 'a', 'a', 1, 1, 1, '2026-01-01', '2026-01-01', '2026-01-01', 'open');
            END TRY
            BEGIN CATCH
                SELECT @@SPID AS a, @@PROCID AS b, @@NESTLEVEL AS c, @@OPTIONS AS d, @@TEXTSIZE AS e, @@LOCK_TIMEOUT AS f,
                       @@MAX_CONNECTIONS AS g, @@MAX_PRECISION AS h, @@LANGID AS i, @@DBTS AS j, MIN_ACTIVE_ROWVERSION() AS k,
                       HOST_ID() AS l, CURRENT_REQUEST_ID() AS m, @@spid AS n, host_id() AS o, HOST_ID(1) AS p, CURRENT_REQUEST_ID(1) AS q;
            END CATCH;
            """);
        Assert.Equal("smallint", Typed(doc, "a"));
        Assert.Equal("int", Typed(doc, "b"));
        Assert.Equal("int", Typed(doc, "c"));
        Assert.Equal("int", Typed(doc, "d"));
        Assert.Equal("int", Typed(doc, "e"));
        Assert.Equal("int", Typed(doc, "f"));
        Assert.Equal("int", Typed(doc, "g"));
        Assert.Equal("tinyint", Typed(doc, "h"));
        Assert.Equal("smallint", Typed(doc, "i"));
        Assert.Equal("varbinary(8)", Typed(doc, "j"));
        Assert.Equal("varbinary(8)", Typed(doc, "k"));
        Assert.Equal("char(10)", Typed(doc, "l"));
        Assert.Equal("int", Typed(doc, "m"));
        Assert.Equal("smallint", Typed(doc, "n"));
        Assert.Equal("char(10)", Typed(doc, "o"));
        Unknown(doc, "p");
        Unknown(doc, "q");

        // None claims a range or a set of values of its own: only its type's.
        foreach (var name in new[] { "a", "b", "c", "h", "j" })
        {
            var facets = Assert.IsType<IrScalar>(Field(doc, name).Type).Facets;
            Assert.NotEqual(IrFactSourceKind.Engine, facets?.Min?.From.Kind);
            Assert.Null(facets?.Values);
        }
    }

    [Fact]
    public void What_the_client_sent_the_servers_version_the_language_and_the_transaction_are_never_null()
    {
        // App_name_and_host_name_are_nvarchar_128_and_empty_not_null_for_a_client_that_sends_neither, and
        // The_session_and_server_values_are_never_null_in_a_batch_a_module_a_trigger_dynamic_sql_a_transaction_or_activation:
        // a client that leaves a name out gives the empty string; the server describes each as nullable, but none was NULL in any
        // state, as XACT_STATE.
        var doc = Procedure("SELECT APP_NAME() AS a, HOST_NAME() AS b, @@VERSION AS c, @@LANGUAGE AS d, CURRENT_TRANSACTION_ID() AS e, app_name() AS f, APP_NAME(1) AS g;");
        Assert.Equal("nvarchar(128)", Typed(doc, "a"));
        Assert.Equal("nvarchar(128)", Typed(doc, "b"));
        Assert.Equal("nvarchar(300)", Typed(doc, "c"));
        Assert.Equal("nvarchar(128)", Typed(doc, "d"));
        Assert.Equal("bigint", Typed(doc, "e"));
        Assert.Equal("nvarchar(128)", Typed(doc, "f"));
        Unknown(doc, "g");
    }

    [Fact]
    public void The_servers_name_is_session_state_and_its_service_name_unknown()
    {
        // A_startup_procedure_gets_every_value_and_servername_is_null_on_a_server_with_no_local_name: NULL on a server whose name
        // was dropped. A named
        // instance's @@SERVICENAME needs a Windows server, which wasn't observed.
        var doc = Procedure("SELECT @@SERVERNAME AS a, @@SERVICENAME AS b;");
        Assert.Equal("nvarchar(128) session-state", Typed(doc, "a"));
        Assert.Equal("NULL on a server with no local name", Assert.Single(Field(doc, "a").NullableBecause).Detail);
        Assert.Equal("unknown: unsupported-expression", Typed(doc, "b"));
        Assert.Contains(doc.Unknowns, u => u.Detail.Contains("Windows", StringComparison.Ordinal));
    }

    [Fact]
    public void The_login_functions_stay_unknown_until_a_windows_server_is_observed()
    {
        // The_login_functions_are_nvarchar_int_or_varbinary_and_null_for_a_user_without_a_login_or_a_login_that_is_missing: a login
        // through a Windows group can't be observed on Linux, so none is typed, in any form (decision 0173).
        var doc = Procedure("""
            SELECT CURRENT_USER AS a, SESSION_USER AS b, SYSTEM_USER AS c, USER AS d, SUSER_ID() AS e, SUSER_SID() AS f, SUSER_NAME() AS g,
                   SUSER_SNAME() AS h, ORIGINAL_LOGIN() AS i, SUSER_SNAME(0x01) AS j, SUSER_ID(N'sa') AS k;
            """);
        foreach (var name in new[] { "a", "b", "c", "d", "e", "f", "g", "h", "i", "j", "k" })
            Assert.Equal("unknown: unsupported-expression", Typed(doc, name));
        Assert.Contains(doc.Unknowns, u => u.Detail.Contains("Windows group", StringComparison.Ordinal));
    }

    [Fact]
    public void Context_info_and_remserver_are_session_state_wherever_they_are_read()
    {
        // Context_info_is_varbinary_128_and_null_until_set_to_a_value_of_some_bytes and
        // Remserver_is_nvarchar_128_and_null_without_a_remote_caller. Where it is read removes nothing: SET CONTEXT_INFO 0x leaves
        // it NULL. (A body holding SET CONTEXT_INFO is not modelled yet, so it can't be shown here.)
        var doc = Procedure("""
            INSERT INTO dbo.t (id, g, n, ti, s, c, d, f, m, da, dt, d2, status) VALUES (1, 1, 1, 1, 'a', 'a', 1, 1, 1, '2026-01-01', '2026-01-01', '2026-01-01', 'open');
            SELECT CONTEXT_INFO() AS a, @@REMSERVER AS b, context_info() AS c, CONTEXT_INFO(1) AS d;
            """);
        Assert.Equal("varbinary(128) session-state", Typed(doc, "a"));
        Assert.Equal("nvarchar(128) session-state", Typed(doc, "b"));
        Assert.Equal("varbinary(128) session-state", Typed(doc, "c"));
        Unknown(doc, "d");
        Assert.Contains("SET CONTEXT_INFO", Assert.Single(Field(doc, "a").NullableBecause).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Getansinull_is_a_smallint_of_0_or_1_null_only_for_a_database_named()
    {
        // Getansinull_is_a_smallint_of_0_or_1_and_null_only_for_a_database_it_cannot_find: of the current database never null; of
        // a named one, NULL when it can't find it, whatever the name, the project's own database's included. A NULL name is the
        // current database (1, observed), so the argument's own reasons are not the call's.
        var doc = Procedure("SELECT GETANSINULL() AS a, GETANSINULL('master') AS b, GETANSINULL(ns) AS c, GETANSINULL(n) AS d, GETANSINULL('a', 'b') AS e FROM dbo.t;");
        Assert.Equal("smallint", Typed(doc, "a"));
        Assert.Equal(("0", "1", "GETANSINULL"), Range(doc, "a"));
        Assert.Equal("smallint out-of-range", Typed(doc, "b"));
        Assert.Equal(("0", "1", "GETANSINULL"), Range(doc, "b"));
        Assert.Equal("smallint out-of-range", Typed(doc, "c"));
        Unknown(doc, "d");
        Unknown(doc, "e");
    }

    [Fact]
    public void Session_context_connectionproperty_and_sessionproperty_are_unknown_as_sql_variant()
    {
        // Session_context_connectionproperty_and_sessionproperty_are_sql_variant: the type's own reason, not an expression's.
        var doc = Procedure("SELECT SESSION_CONTEXT(N'k') AS a, CONNECTIONPROPERTY('net_transport') AS b, SESSIONPROPERTY('ANSI_NULLS') AS c, SESSION_CONTEXT(N'k', 1) AS d;");
        Assert.Equal("unknown: unsupported-sql-type", Typed(doc, "a"));
        Assert.Equal("unknown: unsupported-sql-type", Typed(doc, "b"));
        Assert.Equal("unknown: unsupported-sql-type", Typed(doc, "c"));
        Assert.Equal("unknown: unsupported-sql-type", Typed(doc, "d"));
    }

    [Fact]
    public void Newsequentialid_in_a_procedure_is_unknown_since_the_server_refuses_it_there()
    {
        // Newsequentialid_is_refused_outside_a_columns_default: the procedure is never created (302).
        var doc = Procedure("SELECT NEWSEQUENTIALID() AS a;");
        Assert.Equal("unknown: unsupported-expression", Typed(doc, "a"));
        Assert.Contains(doc.Unknowns, u => u.Detail.Contains("302", StringComparison.Ordinal));
    }

    [Fact]
    public void Ident_current_is_numeric_38_0_and_always_out_of_range()
    {
        // Ident_current_is_numeric_38_0_and_null_for_a_table_without_an_identity_a_missing_one_or_one_the_caller_cannot_see:
        // NULL for a name the project defines too, since the caller may not be allowed to see it.
        var doc = Procedure("SELECT IDENT_CURRENT('dbo.t') AS a, IDENT_CURRENT(ns) AS b, IDENT_CURRENT(vm) AS c, IDENT_CURRENT(n) AS d, IDENT_CURRENT() AS e FROM dbo.t;");
        Assert.Equal("numeric(38,0) out-of-range", Typed(doc, "a"));
        Assert.Equal("numeric(38,0) nullable-column out-of-range", Typed(doc, "b"));
        Assert.Equal("numeric(38,0) nullable-column out-of-range", Typed(doc, "c"));
        Unknown(doc, "d");
        Unknown(doc, "e");
    }

    [Fact]
    public void User_name_of_an_id_is_nvarchar_128_out_of_range_and_overflows_from_a_bigint()
    {
        // User_name_of_an_id_is_nvarchar_128_and_null_for_an_id_that_names_no_user. USER_NAME() without an id is not modelled.
        var doc = Procedure("SELECT USER_NAME(n) AS a, USER_NAME(ti) AS b, USER_NAME(bi) AS c, USER_NAME(1) AS d, USER_NAME(s) AS e, USER_NAME() AS f FROM dbo.t;");
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "a"));
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "b"));
        Assert.Equal("nvarchar(128) nullable-column out-of-range arithmetic-overflow", Typed(doc, "c"));
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "d"));
        Unknown(doc, "e");
        Unknown(doc, "f");
    }

    private const string Sequences = """
        CREATE SCHEMA sales;
        GO
        CREATE TYPE dbo.small FROM smallint NOT NULL;
        GO
        CREATE SEQUENCE dbo.counted AS int START WITH 1;
        CREATE SEQUENCE dbo.tiny AS tinyint;
        CREATE SEQUENCE dbo.exact AS decimal(10, 0);
        CREATE SEQUENCE dbo.short AS numeric(5);
        CREATE SEQUENCE dbo.plain START WITH 1;
        CREATE SEQUENCE dbo.aliased AS dbo.small;
        CREATE SEQUENCE dbo.shared AS int;
        CREATE SEQUENCE sales.shared AS tinyint;
        CREATE SEQUENCE sales.own AS smallint;
        GO
        """;

    private static IrDocument InSchema(string procedure, string body) =>
        InferProcedure.Infer(procedure, ("tables.sql", Tables), ("sequences.sql", Sequences), ("p.sql", $"CREATE PROCEDURE {procedure} AS\n{body}"));

    [Fact]
    public void Next_value_for_is_its_sequences_type_never_null()
    {
        // Next_value_for_is_its_sequences_type_never_null_and_an_error_once_a_sequence_without_cycle_is_spent.
        var doc = InSchema("dbo.p", """
            SELECT NEXT VALUE FOR dbo.counted AS a, NEXT VALUE FOR dbo.tiny AS b, NEXT VALUE FOR dbo.exact AS c, NEXT VALUE FOR dbo.short AS d,
                   NEXT VALUE FOR dbo.plain AS e, NEXT VALUE FOR dbo.aliased AS f, NEXT VALUE FOR counted AS g;
            """);
        Assert.Equal("int", Typed(doc, "a"));
        Assert.Equal("tinyint", Typed(doc, "b"));
        Assert.Equal("decimal(10,0)", Typed(doc, "c"));
        Assert.Equal("numeric(5,0)", Typed(doc, "d"));
        Assert.Equal("bigint", Typed(doc, "e"));
        Assert.Equal("smallint", Typed(doc, "f"));
        Assert.Equal("int", Typed(doc, "g"));
    }

    [Fact]
    public void An_unqualified_sequence_is_the_procedures_schemas_then_dbos()
    {
        // An_unqualified_sequence_in_a_procedure_is_looked_for_in_the_procedures_schema_then_dbo: whoever calls.
        var doc = InSchema("sales.p", "SELECT NEXT VALUE FOR shared AS a, NEXT VALUE FOR own AS b, NEXT VALUE FOR counted AS c, NEXT VALUE FOR dbo.shared AS d;");
        Assert.Equal("tinyint", Typed(doc, "a"));
        Assert.Equal("smallint", Typed(doc, "b"));
        Assert.Equal("int", Typed(doc, "c"));
        Assert.Equal("int", Typed(doc, "d"));
    }

    [Fact]
    public void A_sequence_the_project_lacks_or_the_caller_chooses_is_unknown()
    {
        // A sequence the project doesn't define, one in another database, and NEXT VALUE FOR with OVER.
        var doc = InSchema("dbo.p", """
            SELECT NEXT VALUE FOR dbo.missing AS a, NEXT VALUE FOR sales.counted AS b, NEXT VALUE FOR other.dbo.counted AS c,
                   NEXT VALUE FOR dbo.counted OVER (ORDER BY n) AS d, n AS e
            FROM dbo.t;
            """);
        Unknown(doc, "a");
        Unknown(doc, "b");
        Unknown(doc, "c");
        Unknown(doc, "d");
        Assert.Equal("int", Typed(doc, "e"));
    }

    [Fact]
    public void Scope_identity_and_the_last_identity_are_numeric_38_0_and_session_state_even_after_an_insert()
    {
        // Scope_identity_and_the_last_identity_are_numeric_38_0_and_null_after_an_insert_into_a_table_without_one: straight after
        // an insert that gives an identity too, since where it is read narrows nothing (decision 0146).
        var doc = InSchema("dbo.p", """
            CREATE TABLE #counted (id int IDENTITY(1, 1) NOT NULL, v int NULL);
            INSERT INTO #counted (v) VALUES (1);
            SELECT SCOPE_IDENTITY() AS a, @@IDENTITY AS b, ISNULL(SCOPE_IDENTITY(), 0) AS c;
            """);
        Assert.Equal("numeric(38,0) session-state", Typed(doc, "a"));
        Assert.Equal("numeric(38,0) session-state", Typed(doc, "b"));
        Assert.Equal("numeric(38,0)", Typed(doc, "c"));
        Assert.Contains("insert", Assert.Single(Field(doc, "a").NullableBecause).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void The_error_functions_are_session_state_inside_a_catch_too()
    {
        // Error_functions_are_null_outside_a_catch_and_error_procedure_inside_one_for_an_error_outside_a_module.
        var doc = Procedure("""
            DECLARE @w int;
            BEGIN TRY
                SET @w = 1 / 0;
            END TRY
            BEGIN CATCH
                SELECT ERROR_MESSAGE() AS a, ERROR_NUMBER() AS b, ERROR_SEVERITY() AS c, ERROR_STATE() AS d, ERROR_LINE() AS e, ERROR_PROCEDURE() AS f;
            END CATCH;
            """);
        Assert.Equal("nvarchar(4000) session-state", Typed(doc, "a"));
        Assert.Equal("int session-state", Typed(doc, "b"));
        Assert.Equal("int session-state", Typed(doc, "c"));
        Assert.Equal("int session-state", Typed(doc, "d"));
        Assert.Equal("int session-state", Typed(doc, "e"));
        Assert.Equal("nvarchar(128) session-state", Typed(doc, "f"));
        Assert.Equal("NULL outside a CATCH", Assert.Single(Field(doc, "a").NullableBecause).Detail);
    }
}
