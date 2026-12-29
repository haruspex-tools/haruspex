using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

public partial class DmlTests
{
    [Fact]
    public void A_trigger_that_returns_a_result_set_makes_the_results_unknown()
    {
        // Observed: A_triggers_select_reaches_the_client_even_when_no_row_is_affected.
        var doc = Doc(
            ("trigger", "CREATE TRIGGER dbo.item_loud ON dbo.item AFTER UPDATE AS SELECT COUNT_BIG(*) AS changed FROM inserted;"),
            ("p", "CREATE PROCEDURE dbo.p AS UPDATE dbo.item SET qty = 1; SELECT 1 AS a;"));

        var unknown = ResultsUnknown(doc);
        Assert.Equal(IrUnknownReason.TriggerResults, unknown.Reason);
        Assert.Contains("dbo.item_loud", unknown.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void An_insert_that_nests_a_write_ends_what_can_be_listed()
    {
        // Observed: A_write_nested_in_an_insert_fires_its_tables_triggers. The walker reads only the outer write, so the
        // nested one's triggers would be missed.
        var doc = Doc(
            ("trigger", "CREATE TRIGGER dbo.item_gone ON dbo.item AFTER DELETE AS SELECT N'fired' AS what;"),
            ("p", "CREATE PROCEDURE dbo.p AS DECLARE @t TABLE (id int); INSERT INTO @t (id) SELECT d.id FROM (DELETE FROM dbo.item OUTPUT deleted.id) AS d; SELECT 1 AS a;"));

        var unknown = ResultsUnknown(doc);
        Assert.Equal(IrUnknownReason.UnsupportedStatement, unknown.Reason);
        Assert.Contains("nested", unknown.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sales", false)]
    [InlineData("dbo", true)]
    // Observed: A_name_in_a_trigger_is_looked_for_in_its_tables_schema. The trigger on sales.shelf writes note without a
    // schema: sales.note, whatever the caller's default schema, so only sales.note's trigger is fired (dbo.p's own rule would
    // take dbo.note).
    public void A_name_written_in_a_trigger_is_its_tables_schemas(string loud, bool known)
    {
        var doc = Doc(
            ("tables", """
                CREATE TABLE sales.shelf (id int NOT NULL);
                GO
                CREATE TABLE sales.note (text nvarchar(50) NULL);
                GO
                CREATE TABLE dbo.note (text nvarchar(50) NULL);
                GO
                """),
            ("trigger", "CREATE TRIGGER sales.shelf_noted ON sales.shelf AFTER UPDATE AS INSERT INTO note (text) VALUES (N'changed');"),
            ("loud", $"CREATE TRIGGER {loud}.note_loud ON {loud}.note AFTER INSERT AS SELECT N'noted' AS what;"),
            ("p", "CREATE PROCEDURE dbo.p AS UPDATE sales.shelf SET id = 1; SELECT 1 AS a;"));

        if (known)
            Assert.Single(Results(doc));
        else
            Assert.Equal(IrUnknownReason.TriggerResults, ResultsUnknown(doc).Reason);
    }

    [Fact]
    public void A_trigger_that_returns_nothing_adds_nothing()
    {
        var doc = Doc(
            ("trigger", """
                CREATE TRIGGER dbo.item_audit ON dbo.item AFTER INSERT, UPDATE, DELETE AS
                SET NOCOUNT ON;
                DECLARE @n int;
                SELECT @n = COUNT(*) FROM inserted;
                IF @n > 0 INSERT INTO dbo.note (text) SELECT i.label FROM inserted AS i;
                """),
            ("p", "CREATE PROCEDURE dbo.p AS UPDATE dbo.item SET qty = 1; SELECT 1 AS a;"));

        Assert.Single(Results(doc));
    }

    [Theory]
    [InlineData("AFTER INSERT", "UPDATE dbo.item SET qty = 1;", true)]
    [InlineData("AFTER UPDATE", "UPDATE dbo.item SET qty = 1;", false)]
    [InlineData("AFTER DELETE", "TRUNCATE TABLE dbo.item;", true)]
    [InlineData("AFTER DELETE", "DELETE FROM dbo.item;", false)]
    [InlineData("INSTEAD OF INSERT", "INSERT INTO dbo.item (id) VALUES (1);", false)]
    [InlineData("AFTER UPDATE", "MERGE dbo.item AS t USING dbo.note AS s ON t.id = s.id WHEN NOT MATCHED THEN INSERT (id) VALUES (s.id);", true)]
    [InlineData("AFTER INSERT", "MERGE dbo.item AS t USING dbo.note AS s ON t.id = s.id WHEN NOT MATCHED THEN INSERT (id) VALUES (s.id);", false)]
    [InlineData("AFTER DELETE", "MERGE dbo.item AS t USING dbo.note AS s ON t.id = s.id WHEN NOT MATCHED BY SOURCE THEN DELETE;", false)]
    [InlineData("AFTER UPDATE", "WITH c AS (SELECT i.id, i.label FROM dbo.item AS i) UPDATE c SET label = N'x';", false)]
    public void Only_a_trigger_for_the_statement_counts(string kind, string dml, bool typed)
    {
        // Observed: Truncate_does_not_fire_a_delete_trigger, Merge_fires_the_trigger_of_each_action_it_has,
        // Dml_through_a_view_or_a_cte_fires_the_triggers_of_the_table_underneath.
        var doc = Doc(
            ("trigger", $"CREATE TRIGGER dbo.item_loud ON dbo.item {kind} AS SELECT N'fired' AS what;"),
            ("p", $"CREATE PROCEDURE dbo.p AS {dml} SELECT 1 AS a;"));

        if (typed)
            Assert.Single(Results(doc));
        else
            Assert.Equal(IrUnknownReason.TriggerResults, ResultsUnknown(doc).Reason);
    }

    [Fact]
    public void Dml_through_a_view_reaches_its_instead_of_trigger_or_the_triggers_of_the_tables_it_reads()
    {
        // Observed: An_instead_of_trigger_on_a_view_returns_its_result_set,
        // Dml_through_a_view_or_a_cte_fires_the_triggers_of_the_table_underneath.
        const string View = "CREATE VIEW dbo.item_view AS SELECT i.id, i.label FROM dbo.item AS i;";
        var instead = Doc(
            ("view", View),
            ("trigger", "CREATE TRIGGER dbo.item_view_insert ON dbo.item_view INSTEAD OF INSERT AS SELECT N'instead' AS what;"),
            ("p", "CREATE PROCEDURE dbo.p AS INSERT INTO dbo.item_view (id) VALUES (1); SELECT 1 AS a;"));
        var underneath = Doc(
            ("view", View),
            ("trigger", "CREATE TRIGGER dbo.item_loud ON dbo.item AFTER UPDATE AS SELECT N'fired' AS what;"),
            ("p", "CREATE PROCEDURE dbo.p AS UPDATE dbo.item_view SET label = N'v'; SELECT 1 AS a;"));
        var quiet = Doc(
            ("view", View),
            ("trigger", "CREATE TRIGGER dbo.item_loud ON dbo.item AFTER UPDATE AS SELECT N'fired' AS what;"),
            ("p", "CREATE PROCEDURE dbo.p AS INSERT INTO dbo.item_view (id) VALUES (1); SELECT 1 AS a;"));

        Assert.Equal(IrUnknownReason.TriggerResults, ResultsUnknown(instead).Reason);
        Assert.Equal(IrUnknownReason.TriggerResults, ResultsUnknown(underneath).Reason);
        Assert.Single(Results(quiet));
    }

    [Fact]
    public void A_write_through_a_view_defined_more_than_once_is_not_followed_to_the_tables_underneath()
    {
        // Which of the two definitions is in effect depends on the order the scripts run, so neither is read for the tables a
        // write through it reaches; the table here has no trigger, and the write is unknown all the same.
        var doc = Doc(
            ("view", "CREATE VIEW dbo.item_view AS SELECT i.id, i.label FROM dbo.item AS i;"),
            ("view_again", "ALTER VIEW dbo.item_view AS SELECT i.id, i.label FROM dbo.item AS i WHERE i.id > 0;"),
            ("p", "CREATE PROCEDURE dbo.p AS UPDATE dbo.item_view SET label = N'v'; SELECT 1 AS a;"));

        var unknown = ResultsUnknown(doc);
        Assert.Equal(IrUnknownReason.TriggerResults, unknown.Reason);
        Assert.Contains("writes the view dbo.item_view, which is defined more than once, so the tables it writes underneath are not known", unknown.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_write_through_a_synonym_reaches_the_triggers_of_its_table()
    {
        // Observed: A_write_through_a_synonym_fires_the_triggers_of_its_table.
        var inside = Infer(
            ("synonym", "CREATE SYNONYM dbo.item_syn FOR dbo.item;"),
            ("trigger", "CREATE TRIGGER dbo.item_loud ON dbo.item AFTER INSERT AS SELECT N'fired' AS what;"),
            ("p", "CREATE PROCEDURE dbo.p AS INSERT INTO dbo.item_syn (id) VALUES (1); SELECT 2 AS two;"));
        var outside = Infer(
            ("synonym", "CREATE SYNONYM dbo.far_syn FOR other_db.dbo.far;"),
            ("p", "CREATE PROCEDURE dbo.p AS INSERT INTO dbo.far_syn (id) VALUES (1); SELECT 2 AS two;"));

        Assert.Equal(IrUnknownReason.TriggerResults, ResultsUnknown(inside.Doc).Reason);
        Assert.Empty(inside.Warnings);
        Assert.Single(Results(outside.Doc));
        var warning = Assert.Single(outside.Warnings);
        Assert.Contains("dbo.far_syn", warning.Message, StringComparison.Ordinal);
        Assert.Contains("other_db.dbo.far", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_cascading_key_reaches_the_triggers_of_the_referencing_table()
    {
        // Observed: A_cascading_delete_fires_the_triggers_of_the_referencing_table. The key may be added by ALTER TABLE.
        const string Trigger = "CREATE TRIGGER dbo.child_loud ON dbo.child AFTER DELETE AS SELECT N'child' AS what;";
        const string Procedure = "CREATE PROCEDURE dbo.p AS DELETE FROM dbo.item WHERE id = 1; SELECT 1 AS a;";
        var inline = Doc(
            ("child", "CREATE TABLE dbo.child (id int PRIMARY KEY, item_id int NOT NULL REFERENCES dbo.item (id) ON DELETE CASCADE);"),
            ("trigger", Trigger),
            ("p", Procedure));
        var altered = Doc(
            ("child", "CREATE TABLE dbo.child (id int PRIMARY KEY, item_id int NULL);\nGO\nALTER TABLE dbo.child ADD CONSTRAINT fk_child_item FOREIGN KEY (item_id) REFERENCES dbo.item (id) ON DELETE SET NULL;"),
            ("trigger", Trigger.Replace("AFTER DELETE", "AFTER UPDATE", StringComparison.Ordinal)),
            ("p", Procedure));
        var plain = Doc(
            ("child", "CREATE TABLE dbo.child (id int PRIMARY KEY, item_id int NOT NULL REFERENCES dbo.item (id));"),
            ("trigger", Trigger),
            ("p", Procedure));

        Assert.Equal(IrUnknownReason.TriggerResults, ResultsUnknown(inline).Reason);
        Assert.Equal(IrUnknownReason.TriggerResults, ResultsUnknown(altered).Reason);
        Assert.Single(Results(plain));
    }

    [Fact]
    public void A_triggers_own_dml_and_calls_are_followed()
    {
        // Observed: A_triggers_own_dml_fires_other_triggers_whose_results_reach_the_client.
        const string Chain = "CREATE TRIGGER dbo.item_chain ON dbo.item AFTER INSERT AS INSERT INTO dbo.note (text) VALUES (N'x');";
        const string Procedure = "CREATE PROCEDURE dbo.p AS INSERT INTO dbo.item (id) VALUES (1); SELECT 1 AS a;";
        var nested = Doc(("chain", Chain), ("loud", "CREATE TRIGGER dbo.note_loud ON dbo.note AFTER INSERT AS SELECT N'nested' AS what;"), ("p", Procedure));
        var called = Doc(
            ("chain", Chain),
            ("q", "CREATE PROCEDURE dbo.q AS SELECT N'called' AS what;"),
            ("loud", "CREATE TRIGGER dbo.note_calls ON dbo.note AFTER INSERT AS EXEC dbo.q;"),
            ("p", Procedure));
        var quietCall = Doc(
            ("chain", Chain),
            ("q", "CREATE PROCEDURE dbo.q AS UPDATE dbo.item SET qty = 0;"),
            ("loud", "CREATE TRIGGER dbo.note_calls ON dbo.note AFTER INSERT AS EXEC dbo.q;"),
            ("p", Procedure));
        var recursive = Doc(
            ("self", "CREATE TRIGGER dbo.item_self ON dbo.item AFTER INSERT, UPDATE AS UPDATE dbo.item SET qty = qty + 0 WHERE id IN (SELECT id FROM inserted);"),
            ("p", Procedure));

        Assert.Equal(IrUnknownReason.TriggerResults, ResultsUnknown(nested).Reason);
        Assert.Equal(IrUnknownReason.TriggerResults, ResultsUnknown(called).Reason);
        Assert.Single(Results(quietCall));
        Assert.Single(Results(recursive));
    }

    [Theory]
    [InlineData("EXEC (N'SELECT 1');")]
    [InlineData("EXEC sp_who;")]
    [InlineData("DECLARE c CURSOR LOCAL FOR SELECT id FROM inserted; OPEN c; FETCH NEXT FROM c;")]
    [InlineData("UPDATE dbo.note SET text = N'x' OUTPUT inserted.id;")]
    [InlineData("WAITFOR (RECEIVE TOP (1) message_body FROM dbo.q), TIMEOUT 10;")]
    [InlineData("DBCC CHECKIDENT ('dbo.note');")]
    public void A_trigger_statement_that_may_return_results_counts(string statement)
    {
        // Anything not known to return nothing counts as returning something.
        var doc = Doc(
            ("trigger", $"CREATE TRIGGER dbo.item_odd ON dbo.item AFTER INSERT AS {statement}"),
            ("p", "CREATE PROCEDURE dbo.p AS INSERT INTO dbo.item (id) VALUES (1); SELECT 1 AS a;"));

        Assert.Equal(IrUnknownReason.TriggerResults, ResultsUnknown(doc).Reason);
    }

    [Theory]
    [InlineData("WAITFOR DELAY '00:00:01';")]
    [InlineData("WAITFOR TIME '23:59:59';")]
    [InlineData("EXECUTE AS USER = 'clerk'; REVERT;")]
    [InlineData("IF 1 = 1 GOTO done; SET ROWCOUNT 1; done:")]
    public void A_trigger_statement_known_to_return_nothing_adds_nothing(string statement)
    {
        // Observed: Waitfor_delay_and_time_return_nothing_and_waitfor_receive_returns_a_result_set and
        // Execute_as_changes_permissions_and_masks_and_names_only_outside_a_module_and_ends_when_the_procedure_returns.
        var doc = Doc(
            ("trigger", $"CREATE TRIGGER dbo.item_quiet ON dbo.item AFTER INSERT AS {statement}"),
            ("p", "CREATE PROCEDURE dbo.p AS INSERT INTO dbo.item (id) VALUES (1); SELECT 1 AS a;"));

        Assert.Single(Results(doc));
    }

    [Fact]
    public void A_cursor_select_in_a_trigger_returns_nothing()
    {
        var doc = Doc(
            ("trigger", "CREATE TRIGGER dbo.item_cursor ON dbo.item AFTER INSERT AS DECLARE @id int; DECLARE c CURSOR LOCAL FOR SELECT id FROM inserted; OPEN c; FETCH NEXT FROM c INTO @id; CLOSE c; DEALLOCATE c;"),
            ("p", "CREATE PROCEDURE dbo.p AS INSERT INTO dbo.item (id) VALUES (1); SELECT 1 AS a;"));

        Assert.Single(Results(doc));
    }

    [Theory]
    [InlineData("CREATE TABLE dbo.made (id int); DROP TABLE dbo.made;", "CREATE_TABLE")]
    [InlineData("CREATE TABLE dbo.made (id int); DROP TABLE dbo.made;", "DROP_TABLE")]
    [InlineData("ALTER TABLE dbo.note ADD extra int;", "ALTER_TABLE")]
    [InlineData("ALTER TABLE dbo.note NOCHECK CONSTRAINT ALL;", "DDL_TABLE_EVENTS")]
    [InlineData("SELECT id INTO dbo.copied FROM inserted;", "CREATE_TABLE")]
    [InlineData("SELECT id INTO ##copied FROM inserted; CREATE INDEX ix ON dbo.note (text);", "CREATE_INDEX")]
    [InlineData("ALTER INDEX ALL ON dbo.note REBUILD;", "DDL_INDEX_EVENTS")]
    [InlineData("DROP INDEX ix ON dbo.note;", "DROP_INDEX")]
    [InlineData("EXEC dbo.index_notes;", "DDL_DATABASE_LEVEL_EVENTS")]
    public void A_triggers_own_ddl_is_followed_to_the_ddl_triggers_it_fires(string statement, string events)
    {
        // Observed: A_dml_triggers_own_ddl_fires_a_ddl_trigger_whose_results_reach_the_caller.
        IrDocument Of(string body) => Doc(
            ("trigger", $"CREATE TRIGGER dbo.item_made ON dbo.item AFTER INSERT AS {statement}"),
            ("index", "CREATE PROCEDURE dbo.index_notes AS CREATE INDEX ix ON dbo.note (text);"),
            ("ddl", $"CREATE TRIGGER seen ON DATABASE FOR {events} AS {body}"),
            ("p", "CREATE PROCEDURE dbo.p AS INSERT INTO dbo.item (id) VALUES (1); SELECT 1 AS a;"));

        var unknown = ResultsUnknown(Of("SELECT 1 AS fired;"));
        Assert.Equal(IrUnknownReason.TriggerResults, unknown.Reason);
        Assert.Contains("DDL trigger seen", unknown.Detail, StringComparison.Ordinal);
        Assert.Single(Results(Of("INSERT INTO dbo.note (text) VALUES (N'seen');")));
    }

    [Theory]
    [InlineData("CREATE TABLE #made (id int); ALTER TABLE #made ADD more int; CREATE INDEX ix ON #made (id); DROP INDEX ix ON #made; DROP TABLE #made;")]
    [InlineData("CREATE TABLE ##made (id int); DROP TABLE ##made;")]
    [InlineData("SELECT id INTO #made FROM inserted;")]
    [InlineData("TRUNCATE TABLE dbo.note;")]
    [InlineData("CREATE TABLE dbo.made (id int);")]
    public void A_triggers_own_ddl_that_fires_no_ddl_trigger_adds_nothing(string statement)
    {
        // Observed: A_statement_raises_the_ddl_event_it_is_said_to_and_one_of_a_temporary_table_raises_none. The last raises
        // CREATE_TABLE, which neither trigger is for.
        var doc = Doc(
            ("trigger", $"CREATE TRIGGER dbo.item_made ON dbo.item AFTER INSERT AS {statement}"),
            ("tables", statement.Contains("dbo.made", StringComparison.Ordinal) ? "CREATE TRIGGER seen ON DATABASE FOR ALTER_TABLE, DDL_INDEX_EVENTS AS SELECT 1 AS fired;" : "CREATE TRIGGER seen ON DATABASE FOR DDL_DATABASE_LEVEL_EVENTS AS SELECT 1 AS fired;"),
            ("p", "CREATE PROCEDURE dbo.p AS INSERT INTO dbo.item (id) VALUES (1); SELECT 1 AS a;"));

        Assert.Single(Results(doc));
    }

    [Theory]
    [InlineData("CREATE TRIGGER seen ON DATABASE WITH ENCRYPTION FOR CREATE_TABLE AS PRINT 'made';", true)]
    [InlineData("CREATE TRIGGER seen ON ALL SERVER FOR CREATE_TABLE AS PRINT 'made';", false)]
    [InlineData("CREATE TRIGGER seen ON ALL SERVER FOR DROP_TABLE AS PRINT 'made';", true)]
    [InlineData("CREATE TRIGGER seen ON DATABASE FOR CREATE_TABLE AS CREATE TABLE dbo.again (id int);", true)]
    [InlineData("CREATE TRIGGER seen ON DATABASE FOR CREATE_TABLE AS ALTER TABLE dbo.note ADD more int; \nGO\n CREATE TRIGGER loud ON DATABASE FOR ALTER_TABLE AS SELECT 1 AS fired;", false)]
    [InlineData("CREATE TRIGGER seen ON DATABASE FOR CREATE_TABLE AS INSERT INTO note (text) VALUES (N'made');\nGO\nCREATE TRIGGER dbo.note_loud ON dbo.note AFTER INSERT AS SELECT 1 AS fired;", false)]
    public void What_a_ddl_trigger_returns_is_followed_unless_it_is_on_the_server(string ddl, bool known)
    {
        // A server's trigger runs in master, so what it does is not followed. Observed of the rest:
        // A_ddl_trigger_fires_others_by_its_own_ddl_and_writes, An_unqualified_table_in_a_ddl_trigger_is_looked_for_in_dbo.
        var doc = Doc(
            ("trigger", "CREATE TRIGGER dbo.item_made ON dbo.item AFTER INSERT AS CREATE TABLE dbo.made (id int);"),
            ("ddl", ddl),
            ("p", "CREATE PROCEDURE dbo.p AS INSERT INTO dbo.item (id) VALUES (1); SELECT 1 AS a;"));

        if (known)
            Assert.Single(Results(doc));
        else
            Assert.Equal(IrUnknownReason.TriggerResults, ResultsUnknown(doc).Reason);
    }

    [Fact]
    public void A_triggers_ddl_in_another_database_is_not_followed()
    {
        // That database's own DDL triggers fire, not this one's (observed: A_table_of_another_database_fires_none_of_this_databases_ddl_triggers).
        var doc = Doc(
            ("trigger", "CREATE TRIGGER dbo.item_made ON dbo.item AFTER INSERT AS CREATE TABLE other_db.dbo.made (id int);"),
            ("p", "CREATE PROCEDURE dbo.p AS INSERT INTO dbo.item (id) VALUES (1); SELECT 1 AS a;"));

        var unknown = ResultsUnknown(doc);
        Assert.Equal(IrUnknownReason.TriggerResults, unknown.Reason);
        Assert.Contains("other_db.dbo.made", unknown.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ALTER TABLE other_db.dbo.far ADD more int;")]
    [InlineData("SELECT 1 AS id INTO other_db.dbo.made;")]
    [InlineData("DROP TABLE other_db.dbo.far;")]
    public void Ddl_in_another_database_is_not_followed_from_a_ddl_trigger_or_a_procedure_it_calls(string statement)
    {
        // Observed: A_table_of_another_database_fires_none_of_this_databases_ddl_triggers. That database's fire, and aren't known.
        const string Procedure = "CREATE PROCEDURE dbo.p AS CREATE TABLE dbo.made (id int); SELECT 1 AS a;";
        var written = Doc(("ddl", $"CREATE TRIGGER seen ON DATABASE FOR CREATE_TABLE AS {statement}"), ("p", Procedure));
        var called = Doc(
            ("far", $"CREATE PROCEDURE dbo.far AS {statement}"),
            ("ddl", "CREATE TRIGGER seen ON DATABASE FOR CREATE_TABLE AS EXEC dbo.far;"),
            ("p", Procedure));

        foreach (var doc in new[] { written, called })
        {
            var unknown = ResultsUnknown(doc);
            Assert.Equal(IrUnknownReason.TriggerResults, unknown.Reason);
            Assert.Contains("DDL triggers of another database", unknown.Detail, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.tell AS PRINT N'x';", true)]
    [InlineData("CREATE PROCEDURE dbo.tell AS SELECT 1 AS told;", false)]
    [InlineData("CREATE PROCEDURE dbo.tell AS PRINT N'x';\nGO\nCREATE PROCEDURE loft.tell AS SELECT 1 AS told;", false)]
    public void A_procedure_a_ddl_trigger_calls_without_a_schema_may_be_the_callers(string tell, bool known)
    {
        // EXEC looks in the default schema of whoever runs the statement, then in dbo, unlike a table's name in the same trigger
        // (observed: An_exec_or_dynamic_sql_in_a_procedure_follows_the_caller). So either of two may run.
        // Only dbo's are inferred: the two would share a generated name.
        var doc = InferProcedure.Inferred("dbo.*", [
            ("tables.sql", Tables),
            ("loft.sql", "CREATE SCHEMA loft;"),
            ("tell.sql", tell),
            ("ddl.sql", "CREATE TRIGGER seen ON DATABASE FOR CREATE_TABLE AS EXEC tell;"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS CREATE TABLE dbo.made (id int); SELECT 1 AS a;")]).Expected();

        if (known)
            Assert.Single(Results(doc));
        else
            Assert.Equal(IrUnknownReason.TriggerResults, ResultsUnknown(doc).Reason);
    }

    /// <summary>A project whose write to dbo.item fires a trigger, and what else the trigger needs.</summary>
    private static IrDocument Fires(string trigger, string procedure) => Doc(
        ("trigger", $"CREATE TRIGGER dbo.item_set ON dbo.item AFTER INSERT AS {trigger}"),
        ("again", "CREATE PROCEDURE dbo.again AS ROLLBACK; BEGIN TRANSACTION;"),
        ("note", "CREATE TRIGGER dbo.note_set ON dbo.note AFTER INSERT AS EXEC dbo.again;"),
        ("p", $"CREATE PROCEDURE dbo.p @id int AS {procedure}"));

    /// <summary>A column made NOT NULL before the write, so that one a rollback may have made nullable again is told by its claim.</summary>
    private const string Tightened = "CREATE TABLE #t (id int NULL); BEGIN TRANSACTION; ALTER TABLE #t ALTER COLUMN id int NOT NULL; ";

    [Theory]
    [InlineData("ROLLBACK; BEGIN TRANSACTION;", false)]
    [InlineData("IF 1 = 2 ROLLBACK TRANSACTION;", false)]
    [InlineData("EXEC dbo.again;", false)]
    [InlineData("INSERT INTO dbo.note (text) VALUES (N'x');", false)]
    [InlineData("ROLLBACK TRANSACTION before;", false)]
    [InlineData("SAVE TRANSACTION mine; ROLLBACK TRANSACTION mine;", false)]
    [InlineData("COMMIT; BEGIN TRANSACTION;", true)]
    [InlineData("BEGIN TRANSACTION; COMMIT;", true)]
    [InlineData("SAVE TRANSACTION mine;", true)]
    [InlineData("RAISERROR (N'no', 16, 1);", true)]
    [InlineData("BEGIN TRY THROW 50001, N'no', 1; END TRY BEGIN CATCH PRINT N'caught'; END CATCH;", true)]
    public void A_trigger_that_may_roll_back_leaves_a_temporary_table_unknown(string trigger, bool known)
    {
        // Observed: A_trigger_that_rolls_back_undoes_what_the_procedure_did_to_its_temporary_table, where an error
        // or a COMMIT undoes nothing. One that rolls back to a savepoint of its own keeps the change, and is not told apart.
        var after = Fires(trigger, Tightened + "INSERT INTO dbo.item (id) VALUES (1); SELECT t.id FROM #t AS t;");
        var caught = Fires(trigger, Tightened + "BEGIN TRY INSERT INTO dbo.item (id) VALUES (1); RETURN; END TRY BEGIN CATCH SELECT t.id FROM #t AS t; END CATCH;");

        foreach (var doc in new[] { after, caught })
        {
            if (known)
                Assert.DoesNotContain(doc.Unknowns, u => u.Reason == IrUnknownReason.UnsupportedStatement);
            else
                Assert.Contains(doc.Unknowns, u => u.Reason == IrUnknownReason.UnsupportedStatement && u.Detail.Contains("ROLLBACK at", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void A_trigger_that_rolls_back_is_seen_by_the_callers_catch()
    {
        var doc = Doc(
            ("trigger", "CREATE TRIGGER dbo.item_set ON dbo.item AFTER INSERT AS ROLLBACK;"),
            ("q", "CREATE PROCEDURE dbo.q AS INSERT INTO dbo.item (id) VALUES (1);"),
            ("p", $"CREATE PROCEDURE dbo.p AS {Tightened}BEGIN TRY EXEC dbo.q; RETURN; END TRY BEGIN CATCH SELECT t.id FROM #t AS t; END CATCH;"));

        Assert.Contains(doc.Unknowns, u => u.Detail.Contains("ROLLBACK at", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("COMMIT;", "BEGIN TRANSACTION; BEGIN TRANSACTION;", "COMMIT;", false)]
    [InlineData("ROLLBACK; BEGIN TRANSACTION;", "BEGIN TRANSACTION; BEGIN TRANSACTION;", "COMMIT;", false)]
    [InlineData("PRINT N'x';", "BEGIN TRANSACTION; BEGIN TRANSACTION;", "COMMIT;", true)]
    [InlineData("COMMIT; BEGIN TRANSACTION;", "BEGIN TRANSACTION;", "", true)]
    [InlineData("COMMIT;", "BEGIN TRANSACTION; BEGIN TRANSACTION;", "", true)]
    public void A_trigger_that_ends_a_transaction_leaves_one_open_and_no_more(string trigger, string before, string between, bool held)
    {
        // Observed: A_trigger_that_commits_one_of_two_transactions_leaves_the_other_and_raises_no_error. With none left, the row the
        // guard found is not held for the read.
        var doc = Fires(trigger, $"""
            SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
            {before}
            INSERT INTO dbo.item (id) VALUES (@id + 1);
            {between}
            IF NOT EXISTS (SELECT 1 FROM dbo.item AS i WITH (UPDLOCK, HOLDLOCK) WHERE i.id = @id) RETURN;
            SELECT (SELECT i.qty FROM dbo.item AS i WHERE i.id = @id) AS qty;
            WHILE @@TRANCOUNT > 0 COMMIT;
            """);

        var why = Field(doc, "qty").NullableBecause.Select(b => b.Rule);
        Assert.Equal(!held, why.Contains(IrNullRule.ReadTwice));
    }

    [Theory]
    [InlineData("PRINT N'x';", false)]
    [InlineData("CREATE TABLE dbo.made (id int);", true)]
    public void A_row_a_guard_found_may_be_gone_after_a_statement_that_fires_a_ddl_trigger(string between, bool gone)
    {
        // The trigger runs in the procedure's transaction, so the lock that holds the row doesn't keep it from this.
        var doc = Doc(
            ("ddl", "CREATE TRIGGER clear_items ON DATABASE FOR CREATE_TABLE AS DELETE FROM dbo.item;"),
            ("p", $"""
                CREATE PROCEDURE dbo.p @id int AS
                SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
                BEGIN TRANSACTION;
                IF NOT EXISTS (SELECT 1 FROM dbo.item AS i WITH (UPDLOCK, HOLDLOCK) WHERE i.id = @id) RETURN;
                {between}
                SELECT (SELECT i.qty FROM dbo.item AS i WHERE i.id = @id) AS qty;
                COMMIT;
                """));

        Assert.Equal(gone, Field(doc, "qty").Nullable);
    }

    [Theory]
    [InlineData("PRINT N'x';", "SELECT 1 AS id;", true)]
    [InlineData("ROLLBACK; BEGIN TRANSACTION;", "SELECT 1 AS id;", false)]
    [InlineData("ALTER TABLE #t ALTER COLUMN id int NULL;", "SELECT 1 AS id;", false)]
    [InlineData("PRINT N'x';", "EXEC (N'SELECT 1');", false)]
    [InlineData("ROLLBACK; BEGIN TRANSACTION;", "EXEC (N'SELECT 1');", false)]
    public void What_a_trigger_does_after_the_rows_of_an_insert_exec_is_followed(string trigger, string callee, bool known)
    {
        // Observed: A_trigger_that_rolls_back_undoes_what_the_procedure_did_to_its_temporary_table and
        // A_trigger_changes_the_temporary_table_of_the_procedure_whose_write_fires_it. The trigger fires once the callee has returned.
        var doc = Doc(
            ("trigger", $"CREATE TRIGGER dbo.item_set ON dbo.item AFTER INSERT AS {trigger}"),
            ("give", $"CREATE PROCEDURE dbo.give AS {callee}"),
            ("p", $"CREATE PROCEDURE dbo.p AS {Tightened}INSERT INTO dbo.item (id) EXEC dbo.give; SELECT t.id FROM #t AS t;"));

        Assert.Equal(known, !doc.Unknowns.Any(u => u.Object == "dbo.p" && u.Path == "results[0][].id"));
    }

    [Theory]
    [InlineData("PRINT N'x';", "EXEC dbo.give;", true)]
    [InlineData("COMMIT;", "EXEC dbo.give;", false)]
    [InlineData("PRINT N'x';", "EXEC (N'SELECT 1');", true)]
    [InlineData("COMMIT;", "EXEC (N'SELECT 1');", false)]
    public void A_trigger_an_insert_exec_fires_may_end_a_transaction(string trigger, string rows, bool held)
    {
        // Observed: A_trigger_that_commits_one_of_two_transactions_leaves_the_other_and_raises_no_error. A call whose results aren't known
        // leaves as many transactions as there were, or fails (266), so only the trigger's COMMIT leaves one too few to hold the row.
        var doc = Doc(
            ("trigger", $"CREATE TRIGGER dbo.item_set ON dbo.item AFTER INSERT AS {trigger}"),
            ("give", "CREATE PROCEDURE dbo.give AS SELECT 1 AS id;"),
            ("p", $"""
                CREATE PROCEDURE dbo.p @id int AS
                SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
                BEGIN TRANSACTION; BEGIN TRANSACTION;
                INSERT INTO dbo.item (id) {rows}
                COMMIT;
                IF NOT EXISTS (SELECT 1 FROM dbo.item AS i WITH (UPDLOCK, HOLDLOCK) WHERE i.id = @id) RETURN;
                SELECT (SELECT i.qty FROM dbo.item AS i WHERE i.id = @id) AS qty;
                WHILE @@TRANCOUNT > 0 COMMIT;
                """));

        Assert.Equal(!held, Field(doc, "qty").NullableBecause.Select(b => b.Rule).Contains(IrNullRule.ReadTwice));
    }

    [Fact]
    public void A_triggers_drop_of_a_temporary_and_a_permanent_table_fires_a_ddl_trigger()
    {
        // Observed: A_statement_raises_the_ddl_event_it_is_said_to_and_one_of_a_temporary_table_raises_none, for each alone.
        var doc = Doc(
            ("trigger", "CREATE TRIGGER dbo.item_set ON dbo.item AFTER INSERT AS CREATE TABLE #gone (id int); DROP TABLE #gone, dbo.old_note;"),
            ("ddl", "CREATE TRIGGER seen ON DATABASE FOR DROP_TABLE AS SELECT 1 AS fired;"),
            ("p", "CREATE PROCEDURE dbo.p AS INSERT INTO dbo.item (id) VALUES (1); SELECT 1 AS a;"));

        Assert.Equal(IrUnknownReason.TriggerResults, ResultsUnknown(doc).Reason);
    }

    [Fact]
    public void A_table_outside_the_project_is_written_with_one_warning()
    {
        // A trigger there could return results, unseen; SQL Server allows them by default (observed:
        // Results_from_triggers_are_allowed_by_default). So the results stand, and the gap is said once per table.
        var inferred = Infer(
            ("p", "CREATE PROCEDURE dbo.p AS INSERT INTO dbo.audit_trail (what) VALUES (N'p'); UPDATE dbo.audit_trail SET what = N'q'; SELECT 1 AS a;"),
            ("q", "CREATE PROCEDURE dbo.q AS DELETE FROM dbo.audit_trail; INSERT INTO other_db.dbo.log (what) VALUES (N'q');"));

        Assert.Single(Results(inferred.Doc));
        Assert.Empty(Results(inferred.Doc, "dbo.q"));
        Assert.Equal(2, inferred.Warnings.Count);
        Assert.All(inferred.Warnings, w => Assert.Equal(DiagnosticSeverity.Warning, w.Severity));
        Assert.Single(inferred.Warnings, w => w.Message.Contains("dbo.audit_trail", StringComparison.Ordinal));
        Assert.Single(inferred.Warnings, w => w.Message.Contains("other_db.dbo.log", StringComparison.Ordinal));
    }

    /// <summary>
    /// A write to an alias or a CTE by a name that only some collations take for it, where the source doesn't say which: the project lacks no table of the name. The table
    /// behind it is looked at all the same.
    /// </summary>
    [Theory]
    [InlineData("UPDATE [Cafe] SET what = N'p' FROM dbo.{0} AS [Café];")]
    [InlineData("UPDATE X SET what = N'p' FROM dbo.{0} AS x;")]
    [InlineData("DELETE X FROM dbo.{0} AS x;")]
    [InlineData("WITH x AS (SELECT what FROM dbo.{0}) UPDATE X SET what = N'p';")]
    [InlineData("WITH x AS (SELECT what FROM dbo.{0}), y AS (SELECT what FROM X) DELETE y;")]
    [InlineData("INSERT dbo.other (what) VALUES (N'p');", "UPDATE X SET what = N'p' FROM dbo.{0} AS x;")]
    public void A_name_that_may_be_an_alias_is_not_said_to_be_a_table_the_project_lacks(string write, string? triggered = null)
    {
        foreach (var (table, lacks) in new Dictionary<string, string[]> { ["seen"] = [], ["trail"] = ["dbo.trail"] })
        {
            var inferred = Infer(
                ("seen", "CREATE TABLE dbo.seen (what nvarchar(20) NULL);"),
                ("other", "CREATE TABLE dbo.other (what nvarchar(20) NULL);"),
                ("tr", triggered is null ? "" : $"CREATE TRIGGER dbo.tr ON dbo.other AFTER INSERT AS {triggered.Replace("{0}", table, StringComparison.Ordinal)}"),
                ("p", $"CREATE PROCEDURE dbo.p AS {write.Replace("{0}", table, StringComparison.Ordinal)} SELECT 1 AS a;"));

            Assert.Equal(lacks, inferred.Warnings.Select(w => w.Message.Split(' ')[0]));
        }
    }

    [Theory]
    [InlineData("UPDATE [Cafe] SET what = N'p' FROM dbo.seen AS x;", "dbo.Cafe")]
    [InlineData("WITH x AS (SELECT what FROM trail) UPDATE x SET what = N'p';", "dbo.trail")]
    public void A_name_that_no_collation_takes_for_an_alias_is_still_said_to_be_a_table_the_project_lacks(string write, string lacks)
    {
        var inferred = Infer(("seen", "CREATE TABLE dbo.seen (what nvarchar(20) NULL);"), ("p", $"CREATE PROCEDURE dbo.p AS {write} SELECT 1 AS a;"));

        Assert.Equal([lacks], inferred.Warnings.Select(w => w.Message.Split(' ')[0]));
    }

    /// <summary>
    /// A statement that only alters or drops a table doesn't define it, so the table may have a trigger that the project doesn't show (observed:
    /// A_write_to_a_table_that_the_project_only_alters_or_drops_fires_a_trigger_that_it_lacks).
    /// </summary>
    [Theory]
    [InlineData("ALTER TABLE dbo.trail ADD note int;")]
    [InlineData("DROP TABLE IF EXISTS dbo.trail;")]
    [InlineData("CREATE PROCEDURE dbo.other AS ALTER TABLE dbo.trail ADD note int;")]
    [InlineData("CREATE PROCEDURE dbo.other AS DROP TABLE dbo.trail;")]
    public void A_table_that_the_project_only_alters_or_drops_is_written_with_a_warning(string statement)
    {
        foreach (var (through, target) in new[] { ("", "dbo.trail"), ("CREATE VIEW dbo.through AS SELECT what FROM dbo.trail;", "dbo.through"), ("CREATE SYNONYM dbo.through FOR dbo.trail;", "dbo.through") })
        {
            var inferred = Infer(
                ("change", statement),
                ("through", through),
                ("p", $"CREATE PROCEDURE dbo.p AS INSERT INTO {target} (what) VALUES (N'p'); SELECT 1 AS a;"));

            Assert.Single(Results(inferred.Doc));
            var warning = Assert.Single(inferred.Warnings);
            Assert.StartsWith("dbo.trail is written here but is not defined in the project", warning.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The project shows the key and the trigger, so the write reaches them whether or not it shows the table that the key references (observed:
    /// A_key_to_a_table_that_the_project_lacks_reaches_the_triggers_of_its_own).
    /// </summary>
    [Theory]
    [InlineData("", "DELETE FROM dbo.trail;")]
    [InlineData("ALTER TABLE dbo.trail ADD note int;", "DELETE FROM dbo.trail;")]
    [InlineData("CREATE VIEW dbo.through AS SELECT id FROM dbo.trail;", "DELETE FROM dbo.through;")]
    [InlineData("CREATE SYNONYM dbo.through FOR dbo.trail;", "DELETE FROM dbo.through;")]
    [InlineData("ALTER TABLE dbo.trail ADD FOREIGN KEY (id) REFERENCES dbo.item (id) ON DELETE CASCADE;", "DELETE FROM dbo.item;")]
    public void A_key_to_a_table_the_project_does_not_define_reaches_the_triggers_of_its_own(string also, string write)
    {
        IrDocument Written(string statement) => Doc(
            ("child", "CREATE TABLE dbo.child (id int PRIMARY KEY, trail_id int NOT NULL REFERENCES dbo.trail (id) ON DELETE CASCADE);"),
            ("trigger", "CREATE TRIGGER dbo.child_loud ON dbo.child AFTER DELETE AS SELECT N'child' AS what;"),
            ("also", also),
            ("p", $"CREATE PROCEDURE dbo.p AS {statement} SELECT 1 AS a;"));

        Assert.Equal(IrUnknownReason.TriggerResults, ResultsUnknown(Written(write)).Reason);
        Assert.Single(Results(Written("INSERT INTO dbo.trail (id) VALUES (1);")));
    }

    /// <summary>The write is to <c>far.item</c>, which the statement needs and the project doesn't define, not to <c>dbo.item</c>.</summary>
    [Fact]
    public void A_write_without_a_schema_is_to_the_table_that_another_statement_needs()
    {
        static Inferred Written(params (string File, string Sql)[] also) =>
            Infer([("far", "CREATE SCHEMA far;"), .. also, ("p", "CREATE PROCEDURE far.p AS DELETE FROM item; SELECT 1 AS a;")]);

        Assert.Empty(Written().Warnings);

        var altered = Written(("change", "ALTER TABLE far.item ADD note int;"));
        Assert.StartsWith("far.item is written here but", Assert.Single(altered.Warnings).Message, StringComparison.Ordinal);
        Assert.Single(Results(altered.Doc, "far.p"));

        var referenced = Written(
            ("child", "CREATE TABLE dbo.child (id int PRIMARY KEY, item_id int NOT NULL REFERENCES far.item (id) ON DELETE CASCADE);"),
            ("trigger", "CREATE TRIGGER dbo.child_loud ON dbo.child AFTER DELETE AS SELECT N'child' AS what;"));
        Assert.Equal(IrUnknownReason.TriggerResults, ResultsUnknown(referenced.Doc, "far.p").Reason);

        // The project need define no table of the name at all.
        var neither = Infer(
            ("far", "CREATE SCHEMA far;"),
            ("child", "CREATE TABLE dbo.child (id int PRIMARY KEY, bin_id int NOT NULL REFERENCES far.bin (id) ON DELETE CASCADE);"),
            ("trigger", "CREATE TRIGGER dbo.child_loud ON dbo.child AFTER DELETE AS SELECT N'child' AS what;"),
            ("p", "CREATE PROCEDURE far.p AS DELETE FROM bin; SELECT 1 AS a;"));
        Assert.Equal(IrUnknownReason.TriggerResults, ResultsUnknown(neither.Doc, "far.p").Reason);
    }
}
