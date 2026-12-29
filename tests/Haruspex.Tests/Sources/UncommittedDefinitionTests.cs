using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;

namespace Haruspex.Tests.Sources;

/// <summary>
/// A definition that a script makes in a transaction counts only where the script surely commits it, since one still open when the connection ends is rolled back
/// (<c>ScriptProgress.Definitions</c>; <c>docs/decisions/0264-a-definition-counts-only-where-it-is-surely-committed.md</c>). What the server has after each is observed in
/// <c>UncommittedDefinitionObservationTests</c>.
/// </summary>
public class UncommittedDefinitionTests
{
    private const string First = "CREATE PROCEDURE dbo.p AS SELECT 1 AS a;";
    private const string Second = "ALTER PROCEDURE dbo.p AS SELECT N'x' AS b;";

    private static DatabaseModel Read(string script, params string[] others)
    {
        using var dir = new TempDirectory();
        dir.File("a.sql", script);
        for (var i = 0; i < others.Length; i++)
            dir.File($"b{i}.sql", others[i]);
        var read = SqlScriptFolder.Read(dir.Path);
        Assert.DoesNotContain(read.Diagnostics, d => d.IsError);
        return read.Model;
    }

    private static Redefinition? OfP(string script, params string[] others) =>
        Read(script.Replace("+", Second, StringComparison.Ordinal), others).FindProcedure(new ObjectName("dbo", "p"))!.Redefinition;

    /// <summary>Each kind of object: what its script does, and why its definition isn't known, null where it is.</summary>
    public static TheoryData<string, string, string> Kinds => new()
    {
        { "procedure", "", "CREATE PROCEDURE dbo.x AS SELECT 1 AS a;" },
        { "procedure", "CREATE PROCEDURE dbo.x AS SELECT 1 AS a;", "ALTER PROCEDURE dbo.x AS SELECT 2 AS a;" },
        { "procedure", "CREATE PROCEDURE dbo.x AS SELECT 1 AS a;", "CREATE OR ALTER PROCEDURE dbo.x AS SELECT 2 AS a;" },
        { "procedure", "CREATE PROCEDURE dbo.x AS SELECT 1 AS a;", "DROP PROCEDURE dbo.x;\nGO\nCREATE PROCEDURE dbo.x AS SELECT 2 AS a;" },
        { "procedure", "CREATE PROCEDURE dbo.x AS SELECT 1 AS a;", "IF OBJECT_ID(N'dbo.x') IS NOT NULL DROP PROCEDURE dbo.x;\nGO\nCREATE PROCEDURE dbo.x AS SELECT 2 AS a;" },
        { "procedure", "", "ALTER PROCEDURE dbo.x AS SELECT 2 AS a;" },
        { "function", "", "CREATE FUNCTION dbo.x() RETURNS int AS BEGIN RETURN 1; END;" },
        { "function", "CREATE FUNCTION dbo.x() RETURNS int AS BEGIN RETURN 1; END;", "ALTER FUNCTION dbo.x() RETURNS date AS BEGIN RETURN GETDATE(); END;" },
        { "function", "CREATE FUNCTION dbo.x() RETURNS int AS BEGIN RETURN 1; END;", "DROP FUNCTION dbo.x;\nGO\nCREATE FUNCTION dbo.x() RETURNS date AS BEGIN RETURN GETDATE(); END;" },
        { "view", "", "CREATE VIEW dbo.x AS SELECT 1 AS a;" },
        { "view", "CREATE VIEW dbo.x AS SELECT 1 AS a;", "ALTER VIEW dbo.x AS SELECT N'x' AS a;" },
        { "view", "CREATE VIEW dbo.x AS SELECT 1 AS a;", "CREATE OR ALTER VIEW dbo.x AS SELECT N'x' AS a;" },
        { "view", "CREATE VIEW dbo.x AS SELECT 1 AS a;", "DROP VIEW dbo.x;\nGO\nCREATE VIEW dbo.x AS SELECT N'x' AS a;" },
        { "table", "", "CREATE TABLE dbo.x (a int NOT NULL);" },
        { "type", "", "CREATE TYPE dbo.x FROM int NOT NULL;" },
        { "type", "", "CREATE TYPE dbo.x AS TABLE (a int NOT NULL);" },
        { "synonym", "", "CREATE SYNONYM dbo.x FOR dbo.other;" },
        { "synonym", "CREATE SYNONYM dbo.x FOR dbo.first;", "DROP SYNONYM dbo.x; CREATE SYNONYM dbo.x FOR dbo.other;" },
        { "sequence", "", "CREATE SEQUENCE dbo.x AS int;" },
        { "collection", "", "CREATE XML SCHEMA COLLECTION dbo.x AS N'<xsd:schema xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\"><xsd:element name=\"r\" type=\"xsd:int\"/></xsd:schema>';" },
    };

    private static RedefiningStatement? Why(DatabaseModel model, string kind)
    {
        var name = new ObjectName("dbo", "x");
        return kind switch
        {
            "procedure" => model.FindProcedure(name)!.Redefinition?.Statement,
            "function" => Assert.Single(model.Functions).Redefinition?.Statement,
            "view" => Assert.Single(model.Views).Redefinition?.Statement,
            "table" => model.FindTableRedefinition(name)?.Statement,
            "type" => model.Replaced(NameSet.Types, name)?.Move,
            "collection" => model.Replaced(NameSet.XmlSchemaCollections, name)?.Move,
            _ => model.Replaced(NameSet.Objects, name)?.Move,
        };
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_definition_of_any_kind_is_in_doubt_where_its_transaction_may_not_be_committed(string kind, string before, string change)
    {
        var start = before.Length == 0 ? "" : before + "\nGO\n";

        Assert.Equal(RedefiningStatement.Transaction, Why(Read($"{start}BEGIN TRAN;\nGO\n{change}"), kind));
        Assert.Equal(RedefiningStatement.Transaction, Why(Read($"{start}BEGIN TRAN;\nGO\n{change}\nGO\nROLLBACK;"), kind));
        Assert.NotEqual(RedefiningStatement.Transaction, Why(Read($"{start}BEGIN TRAN;\nGO\n{change}\nGO\nCOMMIT;"), kind));
        Assert.NotEqual(RedefiningStatement.Transaction, Why(Read($"BEGIN TRAN;\nGO\n{start}{change}\nGO\nIF @@TRANCOUNT > 0 COMMIT;"), kind));
        Assert.NotEqual(RedefiningStatement.Transaction, Why(Read($"BEGIN TRAN;\nGO\nROLLBACK;\nGO\n{start}{change}"), kind));
    }

    /// <summary>A transaction that surely commits what is in it costs nothing, whatever form it has.</summary>
    [Theory]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nCOMMIT;")]
    [InlineData("SET XACT_ABORT ON;\nGO\nBEGIN TRANSACTION;\nGO\n+\nGO\nCOMMIT TRANSACTION;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF @@ERROR <> 0 AND @@TRANCOUNT > 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("SET XACT_ABORT ON;\nGO\nBEGIN TRAN;\nGO\nIF @@ERROR <> 0 SET NOEXEC ON;\nGO\n+\nGO\nIF @@ERROR <> 0 SET NOEXEC ON;\nGO\nCOMMIT TRANSACTION;\nGO\nIF @@ERROR <> 0 SET NOEXEC ON;\nGO\nSET NOEXEC OFF;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nEXEC sp_addextendedproperty N'MS_Description', N'Reads.', N'SCHEMA', N'dbo', N'PROCEDURE', N'p';\nGO\nCOMMIT;")]
    [InlineData("BEGIN TRAN; INSERT INTO dbo.t VALUES (1); COMMIT;\nGO\n+")]
    [InlineData("SET IMPLICIT_TRANSACTIONS OFF;\nGO\n+")]
    [InlineData("+\nGO\nBEGIN TRAN; INSERT INTO dbo.t VALUES (1);")]
    [InlineData("INSERT INTO dbo.t VALUES (1);\nGO\nEXEC dbo.undo;\nGO\n+")]
    public void A_definition_that_is_surely_committed_stands(string script) =>
        Assert.Null(OfP($"{First}\nGO\n{script}", "CREATE PROCEDURE dbo.undo AS ROLLBACK;"));

    /// <summary>A trigger, or a procedure inside <c>TRY</c>, that begins a transaction is taken to commit it, outside a transaction of the script's own.</summary>
    [Theory]
    [InlineData("INSERT INTO dbo.t VALUES (1);\nGO\n+")]
    [InlineData("BEGIN TRY EXEC dbo.audit; END TRY BEGIN CATCH THROW; END CATCH;\nGO\n+")]
    public void A_transaction_that_other_code_begins_doubts_nothing_outside_one_of_the_scripts(string script) => Assert.Null(OfP(
        $"{First}\nGO\n{script}",
        "CREATE TRIGGER dbo.noted ON dbo.t AFTER INSERT AS BEGIN BEGIN TRAN; EXEC dbo.audit; COMMIT; END;",
        "CREATE TRIGGER logged ON DATABASE FOR CREATE_PROCEDURE AS BEGIN BEGIN TRAN; EXEC dbo.audit; COMMIT; END;",
        "CREATE PROCEDURE dbo.audit AS BEGIN BEGIN TRAN; SELECT 1 AS a; COMMIT; END;"));

    [Theory]
    [InlineData("BEGIN TRAN;\nGO\n+", 3)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nDECLARE @ok bit = 0; IF @ok = 1 COMMIT;", 3)]
    [InlineData("BEGIN TRAN; BEGIN TRAN;\nGO\n+\nGO\nCOMMIT;", 3)]
    [InlineData("BEGIN TRAN; COMMIT;\nGO\nBEGIN TRAN;\nGO\n+", 5)]
    [InlineData("BEGIN TRAN; ROLLBACK;\nGO\nBEGIN TRAN;\nGO\n+", 5)]
    [InlineData("BEGIN TRAN;\nGO\nBEGIN TRAN;\nGO\n+\nGO\nCOMMIT;\nGO\nROLLBACK;", 3)]
    [InlineData("BEGIN TRAN; SAVE TRAN s;\nGO\n+\nGO\nROLLBACK TRAN s; COMMIT;", 3)]
    [InlineData("SET IMPLICIT_TRANSACTIONS ON;\nGO\n+", 3)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF 1 = 1 RETURN; COMMIT;", 3)]
    [InlineData("BEGIN TRAN;\nGO 2\n+\nGO\nCOMMIT;", 3)]
    [InlineData("SELECT 1;\nEXEC ('BEGIN TRAN');\nGO\n+", 4)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nEXEC ('ROLLBACK');", 3)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nRAISERROR ('wrong', 16, 1);\nGO\nCOMMIT;", 3)]
    public void A_definition_in_a_transaction_that_may_not_be_committed_is_in_doubt(string script, int line)
    {
        var why = OfP($"{First}\nGO\n{script}");

        Assert.Equal((RedefiningStatement.Transaction, line), (why?.Statement, why?.At.Line));
    }

    /// <summary>A guard on an error that a <c>CATCH</c> kept to itself, in the <c>CATCH</c> or after it, may roll the definition back with no error.</summary>
    [Theory]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH IF @@ERROR <> 0 ROLLBACK; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH IF XACT_STATE() = -1 ROLLBACK; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH IF XACT_STATE() <> 1 ROLLBACK; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH ROLLBACK; THROW; END CATCH; END TRY BEGIN CATCH PRINT 'kept'; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH ROLLBACK; RAISERROR ('again', 16, 1); END CATCH; END TRY BEGIN CATCH PRINT 'kept'; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY BEGIN TRY BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH ROLLBACK; THROW; END CATCH; END TRY BEGIN CATCH THROW; END CATCH; END TRY BEGIN CATCH PRINT 'kept'; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 2; WHILE @i > 0 BEGIN IF XACT_STATE() = -1 ROLLBACK; IF @i = 2 BEGIN BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; END SET @i -= 1; END\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 0; again: IF XACT_STATE() = -1 ROLLBACK; IF @i = 0 BEGIN SET @i = 1; BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; GOTO again; END\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 3; a: IF XACT_STATE() = -1 ROLLBACK; b: SET @i -= 1; IF @i = 0 GOTO a; IF @i > 0 BEGIN BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; GOTO b; END\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH RETURN; END CATCH;\nGO\nIF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH DECLARE @n int; BEGIN GOTO done; END END CATCH; done: IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nWHILE 1 = 1 BEGIN BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH BREAK; END CATCH; END IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nEXEC ('BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH RETURN; END CATCH;'); IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    public void A_definition_that_a_guard_on_a_kept_error_may_take_back_is_in_doubt(string script) =>
        Assert.Equal(RedefiningStatement.Transaction, OfP($"{First}\nGO\n{script}")?.Statement);

    [Theory]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH PRINT 'kept'; RETURN; END CATCH;\nGO\nIF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH IF 1 = 0 PRINT 'none'; GOTO done; END CATCH; done: IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY BEGIN TRY SELECT 1; END TRY BEGIN CATCH ROLLBACK; THROW; END CATCH; END TRY BEGIN CATCH THROW; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nIF XACT_STATE() = -1 ROLLBACK; BEGIN TRY SELECT 1; END TRY BEGIN CATCH END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 2; WHILE @i > 0 BEGIN IF XACT_STATE() = -1 ROLLBACK; SET @i -= 1; END BEGIN TRY SELECT 1; END TRY BEGIN CATCH END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    public void A_definition_that_no_kept_error_takes_back_stands(string script) => Assert.Null(OfP($"{First}\nGO\n{script}"));

    [Theory]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nEXEC dbo.undo;\nGO\nCOMMIT;", "CREATE PROCEDURE dbo.undo AS BEGIN ROLLBACK; BEGIN TRAN; END;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nINSERT INTO dbo.t VALUES (1);\nGO\nCOMMIT;", "CREATE TRIGGER dbo.undo ON dbo.t AFTER INSERT AS BEGIN ROLLBACK; BEGIN TRAN; END;")]
    [InlineData("EXEC dbo.undo;\nGO\n+", "CREATE PROCEDURE dbo.undo AS BEGIN SET IMPLICIT_TRANSACTIONS ON; SELECT 1 FROM dbo.t; END;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF @@ERROR = 0 COMMIT;", "CREATE PROCEDURE dbo.undo AS RAISERROR ('said', 0, 1) WITH SETERROR;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nEXEC dbo.undo; IF @@ERROR = 0 COMMIT;", "CREATE PROCEDURE dbo.undo AS BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH RETURN; END CATCH;")]
    public void A_module_that_the_script_may_run_counts_as_it_does_for_a_key(string script, string module)
    {
        Assert.Equal(RedefiningStatement.Transaction, OfP($"{First}\nGO\n{script}", module)?.Statement);
        Assert.Null(OfP($"{First}\nGO\n{script}", "CREATE PROCEDURE dbo.undo AS SELECT 1 AS a;"));
    }

    /// <summary>What stands is known again once a definition that surely stands replaces it, but for a <c>CREATE</c>, which another definition may refuse.</summary>
    [Theory]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nROLLBACK;\nGO\nALTER PROCEDURE dbo.p AS SELECT 3 AS c;", true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nROLLBACK;\nGO\nCREATE OR ALTER PROCEDURE dbo.p AS SELECT 3 AS c;", true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nROLLBACK;\nGO\nDROP PROCEDURE dbo.p;\nGO\nCREATE PROCEDURE dbo.p AS SELECT 3 AS c;", true)]
    [InlineData("BEGIN TRAN;\nGO\nDROP PROCEDURE dbo.p;\nGO\nROLLBACK;\nGO\nALTER PROCEDURE dbo.p AS SELECT 3 AS c;", true)]
    [InlineData("BEGIN TRAN;\nGO\nDROP PROCEDURE dbo.p;\nGO\nROLLBACK;\nGO\nCREATE PROCEDURE dbo.p AS SELECT 3 AS c;", false)]
    [InlineData("BEGIN TRAN;\nGO\nDROP PROCEDURE dbo.p;\nGO\nROLLBACK;", false)]
    [InlineData("BEGIN TRAN;\nGO\nCREATE PROCEDURE dbo.other AS SELECT 1 AS a;", true)]
    public void A_later_definition_that_surely_stands_ends_the_doubt(string script, bool stands) => Assert.Equal(stands, OfP($"{First}\nGO\n{script}") is null);

    [Fact]
    public void A_procedure_created_again_after_its_transaction_is_rolled_back_is_in_doubt_and_no_error() =>
        Assert.Equal(RedefiningStatement.Transaction, OfP($"BEGIN TRAN;\nGO\n{First}\nGO\nROLLBACK;\nGO\nCREATE PROCEDURE dbo.p AS SELECT 3 AS c;")?.Statement);

    /// <summary>Each file has a connection of its own, whose end rolls back what it left open and nothing of another's.</summary>
    [Fact]
    public void A_transaction_left_open_doubts_nothing_of_another_file() =>
        Assert.Null(OfP(First, "BEGIN TRAN;\nGO\nCREATE PROCEDURE dbo.other AS SELECT 1 AS a;"));

    [Theory]
    [InlineData("ALTER TABLE dbo.m ALTER COLUMN a DROP MASKED;", false)]
    [InlineData("BEGIN TRAN;\nGO\nALTER TABLE dbo.m ALTER COLUMN a DROP MASKED;\nGO\nCOMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\nALTER TABLE dbo.m ALTER COLUMN a DROP MASKED;", true)]
    [InlineData("BEGIN TRAN;\nGO\nALTER TABLE dbo.m ALTER COLUMN a DROP MASKED;\nGO\nROLLBACK;", true)]
    [InlineData("BEGIN TRAN;\nGO\nALTER TABLE dbo.m ALTER COLUMN a DROP MASKED;\nGO\nEXEC dbo.undo;\nGO\nCOMMIT;", true)]
    public void A_mask_dropped_in_a_transaction_that_may_not_be_committed_stays(string script, bool isMasked)
    {
        var model = Read($"CREATE TABLE dbo.m (a varchar(20) MASKED WITH (FUNCTION = 'default()') NOT NULL);\nGO\n{script}", "CREATE PROCEDURE dbo.undo AS BEGIN ROLLBACK; BEGIN TRAN; END;");

        Assert.Equal(isMasked, model.FindTable(new ObjectName("dbo", "m"))!.Column("a")!.Mask is not null);
    }

    [Theory]
    [InlineData("BEGIN TRAN;\nGO\n+", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nCOMMIT;", true)]
    public void An_assembly_created_in_a_transaction_that_may_not_be_committed_has_no_definition(string script, bool isKnown)
    {
        var assembly = $"CREATE ASSEMBLY tools FROM {TestClrAssembly.Literal(TestClrAssembly.Bytes("tools"))};";

        Assert.Equal(isKnown, Assert.Single(Read(script.Replace("+", assembly, StringComparison.Ordinal)).Assemblies).Definition is not null);
    }

    /// <summary>What may be created without an object asks whether the object surely stands, which a transaction that a procedure leaves open takes away too.</summary>
    [Theory]
    [InlineData("CREATE TABLE dbo.x (a int NOT NULL);")]
    [InlineData("CREATE VIEW dbo.x AS SELECT 1 AS a;")]
    [InlineData("CREATE FUNCTION dbo.x() RETURNS TABLE AS RETURN SELECT 1 AS a;")]
    [InlineData("CREATE TYPE dbo.x FROM int NOT NULL;")]
    [InlineData("CREATE SEQUENCE dbo.x AS int;")]
    public void A_definition_after_a_procedure_that_may_leave_a_transaction_open_may_not_stand(string definition)
    {
        Assert.NotNull(MayNotStand("CREATE PROCEDURE dbo.undo AS BEGIN SET IMPLICIT_TRANSACTIONS ON; SELECT 1 FROM dbo.t; END;"));
        Assert.Null(MayNotStand("CREATE PROCEDURE dbo.undo AS SELECT 1 AS a;"));

        string? MayNotStand(string module)
        {
            var model = Read($"EXEC dbo.undo;\nGO\n{definition}", module);
            IEnumerable<SchemaObject> all = [.. model.Tables, .. model.Views, .. model.Functions, .. model.UserTypes, .. model.Sequences];
            return Assert.Single(all).MayNotStand;
        }
    }

    /// <summary>A mask that may have been added, and a table that may have been changed, only claim less, so they count wherever they are.</summary>
    [Fact]
    public void What_claims_less_counts_though_it_may_be_rolled_back()
    {
        var model = Read("CREATE TABLE dbo.m (a varchar(20) NOT NULL);\nGO\nBEGIN TRAN;\nGO\nALTER TABLE dbo.m ALTER COLUMN a ADD MASKED WITH (FUNCTION = 'default()');\nGO\nROLLBACK;");

        Assert.NotNull(model.FindTable(new ObjectName("dbo", "m"))!.Column("a")!.Mask);
    }

    private static Redefinition? OfPUnder(string? collation, string change, string end)
    {
        using var dir = new TempDirectory();
        dir.File("a.sql", $"{First}\nGO\nBEGIN TRANSACTION;\nGO\n{change}\nGO\n{end}");
        var read = SqlScriptFolder.Read(dir.Path, collation: collation, catalogCollation: collation is null ? null : CatalogCollations.DatabaseDefault);
        Assert.Empty(read.Diagnostics);
        return Assert.Single(read.Model.Procedures).Redefinition;
    }

    // A name in another case than the procedure's, in a transaction (decisions 0119 and 0264): the two doubts are apart, and either may be left without the other.
    [Theory]
    [InlineData("CREATE OR ALTER PROCEDURE dbo.P AS SELECT N'x' AS b;")]
    [InlineData("ALTER PROCEDURE dbo.P AS SELECT N'x' AS b;")]
    [InlineData("DROP PROCEDURE IF EXISTS dbo.P;\nGO\nCREATE PROCEDURE dbo.P AS SELECT N'x' AS b;")]
    public void A_definition_in_another_case_and_in_a_transaction_keeps_each_doubt(string change)
    {
        const string ignores = "Latin1_General_100_CI_AS";

        Assert.Null(OfPUnder(ignores, change, "COMMIT;"));
        Assert.Equal(RedefiningStatement.Transaction, OfPUnder(ignores, change, "ROLLBACK;")?.Statement);
        Assert.Equal("dbo.p", OfPUnder(null, change, "COMMIT;")?.InAnotherCaseThan?.ToString());
        Assert.NotNull(OfPUnder(null, change, "ROLLBACK;"));
    }

    [Fact]
    public void A_drop_in_a_transaction_of_a_name_in_another_case_is_no_doubt_where_case_counts()
    {
        const string drop = "DROP PROCEDURE IF EXISTS dbo.P;";

        Assert.Null(OfPUnder("Latin1_General_100_CS_AS", drop, "ROLLBACK;"));
        Assert.Equal(RedefiningStatement.Transaction, OfPUnder("Latin1_General_100_CI_AS", drop, "ROLLBACK;")?.Statement);
        Assert.Equal(RedefiningStatement.Transaction, OfPUnder(null, drop, "ROLLBACK;")?.Statement);
    }

    /// <summary>
    /// Scripts that write a name in two cases, the first in a transaction rolled back or by an <c>ALTER</c> of what stood before, and whose last statement replaces one of the two. The server
    /// runs each without an error where case counts, and keeps the other object (observed: <c>UncommittedDefinitionObservationTests</c>).
    /// </summary>
    public static TheoryData<string> InTwoCases =>
    [
        "BEGIN TRAN;\nGO\nCREATE VIEW dbo.X AS SELECT 0 AS a;\nGO\nROLLBACK;\nGO\nCREATE VIEW dbo.x AS SELECT 1 AS a;\nGO\nCREATE OR ALTER VIEW dbo.X AS SELECT 2 AS a;",
        "BEGIN TRAN;\nGO\nCREATE PROCEDURE dbo.X AS SELECT 0 AS a;\nGO\nROLLBACK;\nGO\nCREATE PROCEDURE dbo.x AS SELECT 1 AS a;\nGO\nCREATE OR ALTER PROCEDURE dbo.X AS SELECT 2 AS a;",
        "CREATE VIEW dbo.X AS SELECT 0 AS a;\nGO\nBEGIN TRAN;\nGO\nDROP VIEW dbo.X;\nGO\nROLLBACK;\nGO\nCREATE VIEW dbo.x AS SELECT 1 AS a;\nGO\nCREATE OR ALTER VIEW dbo.X AS SELECT 2 AS a;",
        "CREATE VIEW dbo.X AS SELECT 0 AS a;\nGO\nBEGIN TRAN;\nGO\nDROP VIEW IF EXISTS dbo.x;\nGO\nROLLBACK;\nGO\nCREATE VIEW dbo.x AS SELECT 1 AS a;\nGO\nCREATE OR ALTER VIEW dbo.X AS SELECT 2 AS a;",
        "BEGIN TRAN;\nGO\nCREATE VIEW dbo.X AS SELECT 0 AS a;\nGO\nROLLBACK;\nGO\nCREATE VIEW dbo.x AS SELECT 1 AS a;\nGO\nDROP VIEW IF EXISTS dbo.X;\nGO\nCREATE VIEW dbo.X AS SELECT 2 AS a;",
        "ALTER PROCEDURE dbo.X AS SELECT 0 AS a;\nGO\nCREATE PROCEDURE dbo.x AS SELECT 1 AS a;\nGO\nCREATE OR ALTER PROCEDURE dbo.X AS SELECT 2 AS a;",
    ];

    [Theory]
    [MemberData(nameof(InTwoCases))]
    public void A_statement_that_replaces_one_of_two_names_does_not_settle_the_other(string script)
    {
        using var dir = new TempDirectory();
        dir.File("a.sql", script);
        var read = SqlScriptFolder.Read(dir.Path);

        Assert.Empty(read.Diagnostics);
        Assert.NotNull(Assert.Single(read.Model.Procedures.Select(p => p.Redefinition).Concat(read.Model.Views.Select(v => v.Redefinition))));
    }

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.x AS SELECT 1 AS a;\nGO\nCREATE OR ALTER PROCEDURE dbo.x AS SELECT 2 AS a;")]
    [InlineData("CREATE PROCEDURE dbo.x AS SELECT 1 AS a;")]
    [InlineData("CREATE OR ALTER PROCEDURE dbo.x AS SELECT 1 AS a;")]
    [InlineData("ALTER PROCEDURE dbo.x AS SELECT 1 AS a;")]
    [InlineData("ALTER PROCEDURE dbo.x AS SELECT 1 AS a;\nGO\nCREATE OR ALTER PROCEDURE dbo.x AS SELECT 2 AS a;")]
    [InlineData("ALTER PROCEDURE dbo.x AS SELECT 1 AS a;\nGO\nCREATE OR ALTER PROCEDURE dbo.X AS SELECT 2 AS a;")]
    [InlineData("CREATE PROCEDURE dbo.x AS SELECT 1 AS a;\nGO\nDROP PROCEDURE IF EXISTS dbo.x;\nGO\nCREATE PROCEDURE dbo.X AS SELECT 2 AS a;")]
    [InlineData("CREATE OR ALTER PROCEDURE dbo.x AS SELECT 1 AS a;\nGO\nDROP PROCEDURE IF EXISTS dbo.x;\nGO\nCREATE PROCEDURE dbo.X AS SELECT 2 AS a;")]
    public void A_name_in_another_case_than_one_rolled_back_is_in_doubt_and_no_error_where_case_counts(string later)
    {
        using var dir = new TempDirectory();
        dir.File("a.sql", $"BEGIN TRAN;\nGO\nCREATE PROCEDURE dbo.X AS SELECT 0 AS a;\nGO\nROLLBACK;\nGO\n{later}");
        var read = SqlScriptFolder.Read(dir.Path, collation: "Latin1_General_100_CS_AS", catalogCollation: CatalogCollations.DatabaseDefault);

        Assert.Empty(read.Diagnostics);
        Assert.Equal(RedefiningStatement.Transaction, Assert.Single(read.Model.Procedures).Redefinition?.Statement);
    }
}
