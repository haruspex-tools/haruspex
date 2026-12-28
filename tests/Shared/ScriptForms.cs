namespace Haruspex.TestSupport;

/// <summary>What the statements around a table's <c>CREATE TABLE</c>, in its batch and its script, leave of it.</summary>
public static class ScriptForms
{
    private const string Table = "CREATE TABLE dbo.t (id int NOT NULL)";
    private const string Indexed = "CREATE TABLE dbo.q (x int, INDEX ux UNIQUE (x))";
    private const string OverIndex = "CREATE TABLE dbo.t (id int REFERENCES dbo.q (x))";
    private const string Function = "CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN RETURN @a END";
    private const string Calling = "CREATE TABLE dbo.t (id int DEFAULT (dbo.f(1)))";
    private const string Checked = "CREATE TABLE dbo.t (id int CONSTRAINT ck CHECK (id > 0))";
    private const string Keyed = "CREATE TABLE dbo.q (k int NOT NULL CONSTRAINT pk_q PRIMARY KEY, x int NULL)";
    private const string Over = "CREATE TABLE dbo.t (id int NOT NULL REFERENCES dbo.q (k))";

    private const string InSchema = "CREATE TABLE zz.t (id int NOT NULL)";

    /// <summary>
    /// Scripts that create a schema, and whether a table made in it by a later script is there: <c>zz.t</c>. The first list of batches is one file's, and the
    /// table's another's.
    /// </summary>
    public static IReadOnlyList<ScriptForm> Schemas { get; } =
    [
        new(true, "CREATE SCHEMA zz"),
        new(true, "EXEC ('CREATE SCHEMA zz')"),
        new(true, "IF SCHEMA_ID('zz') IS NULL EXEC ('CREATE SCHEMA zz')"),
        new(true, "PRINT 'schemas'; EXEC ('CREATE SCHEMA zz'); EXEC ('CREATE SCHEMA yy')"),
        new(false, "EXEC ('CREATE SCHEMA zz'); SELECT nope FROM sys.objects"),
        new(false, "SELECT nope FROM sys.objects; EXEC ('CREATE SCHEMA zz')"),
        new(false, "RETURN; EXEC ('CREATE SCHEMA zz')"),
        new(false, "EXEC ('CREATE SCHEMA zz') AS USER = 'nobody'"),
        new(false, "BEGIN TRANSACTION", "EXEC ('CREATE SCHEMA zz')", "ROLLBACK"),
        new(false, "SET NOEXEC ON", "CREATE SCHEMA zz"),
        new(false, "IF 1 = 1 SET NOEXEC ON", "CREATE SCHEMA zz"),
        new(false, "CREATE SCHEMA zz", "IF 1 = 1 DROP SCHEMA zz"),
        new(false, "CREATE SCHEMA zz", "EXEC ('DROP SCHEMA zz')"),
        new(true, "DROP SCHEMA IF EXISTS zz", "CREATE SCHEMA zz"),
    ];

    /// <summary>The script that makes a table in the schema.</summary>
    public static string TableInSchema => InSchema;

    private const string Reader = "CREATE PROCEDURE dbo.r AS SELECT id FROM dbo.t";

    /// <summary>
    /// Scripts whose <c>SET NOEXEC ON</c> an <c>IF</c> guards, which holds: each creates a table and a procedure over it. Where the
    /// procedure alone is left, a definition may be created without what its own script defines.
    /// </summary>
    public static IReadOnlyList<(bool IsProcedureAlone, IReadOnlyList<string> Batches)> Guarded { get; } =
    [
        (false, ["IF 1 = 1 SET NOEXEC ON;", Table, Reader]),
        (false, ["IF 1 = 1 BEGIN PRINT 'stopping'; SET NOEXEC ON; END;", Table, Reader]),
        (false, ["IF 1 = 1 SET NOEXEC ON;", Table, "IF 1 = 1 SET NOEXEC ON;", Reader]),
        (false, [Table, "IF 1 = 1 SET NOEXEC ON;", Reader]),
        (true, ["IF 1 = 1 SET NOEXEC ON;", Table, "SET NOEXEC OFF;", Reader]),
        (true, ["IF 1 = 1 SET NOEXEC ON;", Table, "IF 1 = 1 SET NOEXEC ON;", "SET NOEXEC OFF;", Reader]),
        (true, ["IF 1 = 1 SET NOEXEC ON;", Table, "IF 1 = 1 SET NOEXEC OFF;", Reader]),
        (true, ["IF 1 = 1 SET NOEXEC ON;", Table, "BEGIN SET NOEXEC OFF; END;", Reader]),
    ];

    /// <summary>Every form. Each is a script of its own.</summary>
    public static IReadOnlyList<ScriptForm> All { get; } =
    [
        // Before it in its batch, a statement that fails ends the batch, and one that doesn't bind stops the whole of it.
        new(false, $"CREATE TABLE dbo.u (a int REFERENCES dbo.gone (a)); {Table};"),
        new(false, $"CREATE TABLE dbo.u (a nowhere); {Table};"),
        new(true, $"CREATE TABLE dbo.u (a int); {Table};"),
        new(true, "CREATE SEQUENCE dbo.s; CREATE TABLE dbo.t (id int DEFAULT NEXT VALUE FOR dbo.s);"),
        new(true, $"CREATE TYPE dbo.early FROM int; CREATE TYPE dbo.u AS TABLE (a int); {Table};"),
        new(false, "CREATE TYPE dbo.early FROM int; CREATE TABLE dbo.t (id dbo.early);"),
        new(false, $"CREATE TYPE dbo.early FROM int; CREATE TYPE dbo.u AS TABLE (a dbo.early); {Table};"),
        new(false, "CREATE TABLE dbo.t (id dbo.late); CREATE TYPE dbo.late FROM int;"),
        new(true, $"{Keyed}; {Over};"),
        new(false, $"{Over}; {Keyed};"),
        new(true, $"CREATE TABLE #u (a int); {Table};") { IsDoubted = true },
        new(false, $"ALTER TABLE dbo.q ADD z nowhere; {Table};"),
        new(false, $"RETURN; {Table};"),
        new(false, $"THROW 50000, 'x', 1; {Table};"),
        new(false, $"DECLARE @x nowhere; {Table};"),
        new(false, $"SELECT nope FROM sys.objects; {Table};"),
        new(true, $"SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; SET NOCOUNT ON; PRINT 'making it'; {Table};"),

        // After it, one that does not bind stops the batch before the table is made, another definition too. An index or key that fails leaves it, unless what it says by itself is wrong.
        new(false, $"{Table}; SELECT nope FROM sys.objects;"),
        new(false, $"{Table}; SELECT @y;"),
        new(false, $"{Table}; PRINT @y;"),
        new(false, $"{Table}; SELECT 5 & 1.5;"),
        new(true, $"{Table}; CREATE INDEX ix ON dbo.t (nope);"),
        new(true, $"{Table}; CREATE INDEX ix ON dbo.t (id);"),
        new(false, $"{Table}; CREATE TABLE dbo.u (a int, b AS nope);"),
        new(true, $"{Table}; CREATE TABLE dbo.u (a int);"),
        new(false, $"{Table}; CREATE TYPE dbo.u FROM varchar(9000);"),
        new(true, $"{Table}; CREATE SEQUENCE dbo.u INCREMENT BY 0;") { IsDoubted = true },
        new(true, $"{Table}; ALTER TABLE dbo.t ADD CONSTRAINT ck CHECK (nope > 1);") { IsDoubted = true },
        new(true, $"{Table}; ALTER TABLE dbo.t ADD CONSTRAINT fk FOREIGN KEY (id) REFERENCES dbo.gone (k);"),
        new(true, $"{Table}; ALTER TABLE dbo.t ADD CONSTRAINT uq UNIQUE (nope);"),
        new(true, $"{Table}; CREATE UNIQUE INDEX ix ON dbo.gone (k);"),
        new(true, Keyed, $"{Table}; CREATE INDEX ix ON dbo.q (nope);"),
        new(false, Keyed, $"{Table}; CREATE INDEX ix ON dbo.q (x, x);"),
        new(false, Keyed, $"{Table}; CREATE INDEX ix ON dbo.q (x) INCLUDE (X);"),
        new(false, Keyed, $"{Table}; CREATE CLUSTERED INDEX ix ON dbo.q (x) INCLUDE (k);"),
        new(false, Keyed, $"{Table}; CREATE INDEX ix ON dbo.q (k) WHERE nope > 1;"),
        new(true, Keyed, $"{Table}; ALTER TABLE dbo.q ADD CONSTRAINT uq UNIQUE (nope);"),
        new(false, Keyed, $"{Table}; ALTER TABLE dbo.q ADD CONSTRAINT uq UNIQUE (x, x);"),
        new(false, Keyed, $"{Table}; ALTER TABLE dbo.q ADD CONSTRAINT uq UNIQUE (x), CONSTRAINT uq UNIQUE (k);"),
        new(false, Keyed, $"{Table}; ALTER TABLE dbo.q ADD CONSTRAINT [#uq] UNIQUE (x);"),
        new(false, Keyed, $"{Table}; ALTER TABLE dbo.q ADD CONSTRAINT uq UNIQUE NONCLUSTERED HASH (x);"),
        new(false, Keyed, $"{Table}; ALTER TABLE nowhere.dbo.q ADD UNIQUE (x);"),
        new(true, Keyed, $"{Table}; ALTER TABLE dbo.q ADD CONSTRAINT fk FOREIGN KEY (nope) REFERENCES dbo.q (k);"),
        new(false, Keyed, $"{Table}; ALTER TABLE dbo.q ADD CONSTRAINT fk FOREIGN KEY (x, k) REFERENCES dbo.q (k);"),
        new(false, Keyed, $"{Table}; ALTER TABLE dbo.q ADD CONSTRAINT fk FOREIGN KEY (x, k) REFERENCES dbo.q (k, k);"),
        new(false, Keyed, $"{Table}; ALTER TABLE dbo.q ADD CONSTRAINT fk FOREIGN KEY (x) REFERENCES #gone (k);"),
        new(false, Keyed, $"{Table}; ALTER TABLE dbo.q ADD CONSTRAINT fk FOREIGN KEY (x) REFERENCES dbo.q (k) NOT ENFORCED;"),
        new(true, Keyed, $"{Table}; ALTER TABLE dbo.q ADD CONSTRAINT fk FOREIGN KEY (x) REFERENCES nowhere.dbo.q (k);") { IsDoubted = true },
        new(true, Keyed, $"{Table}; CREATE INDEX ix ON nowhere.dbo.q (x);") { IsDoubted = true },
        new(false, $"{Table}; CREATE TABLE nowhere.dbo.u (a int);"),
        new(false, $"{Table}; CREATE TABLE tempdb.dbo.u (a int, a int);"),
        new(false, $"CREATE TABLE nowhere.dbo.u (a int); {Table};"),

        // The same index or key before it ends the batch where it fails, though it leaves a table made before it.
        new(false, $"{Keyed}; CREATE INDEX ix ON dbo.q (nope); {Table};"),
        new(false, $"{Keyed}; CREATE INDEX ix ON dbo.gone (k); {Table};"),
        new(false, $"{Keyed}; ALTER TABLE dbo.q ADD CONSTRAINT fk FOREIGN KEY (x) REFERENCES dbo.gone (k); {Table};"),
        new(true, $"{Table}; CREATE INDEX ix ON dbo.t (nope); {Keyed};") { IsDoubted = true },
        new(true, $"{Keyed}; CREATE INDEX ix ON dbo.q (x); {Table};") { IsDoubted = true },
        new(true, $"{Table}; PRINT 'made';"),
        new(true, $"{Table}; INSERT INTO dbo.t (id) VALUES (1);") { IsDoubted = true },

        // Another batch's failure is its own.
        new(true, "SELECT nope FROM sys.objects;", Table),
        new(true, Table, "SELECT nope FROM sys.objects;"),

        // What the model doesn't hold may have its name, or its constraint's.
        new(false, "CREATE DEFAULT dbo.ck AS 1", Checked),
        new(false, "CREATE RULE dbo.ck AS @v > 1", Checked),
        new(false, "CREATE QUEUE dbo.ck", Checked),
        new(false, "SELECT 1 AS a INTO dbo.t", "CREATE TABLE dbo.t (b int)", "DROP TABLE dbo.t"),
        new(false, "SELECT 1 AS a INTO dbo.ck", Checked),
        new(false, "IF 1 = 1 CREATE TABLE dbo.ck (a int)", Checked),
        new(false, "EXEC ('CREATE VIEW dbo.ck AS SELECT 1 AS a')", Checked),
        new(false, Keyed, "IF 1 = 1 ALTER TABLE dbo.q ADD CONSTRAINT ck CHECK (k > 0)", Checked),
        new(true, "SELECT 1 AS a INTO #t", Table),

        // Dynamic SQL written as a literal does what it says.
        new(false, Table, "EXEC ('DROP TABLE dbo.t')"),
        new(false, Table, "EXEC sp_executesql N'DROP TABLE dbo.t'"),
        new(true, "EXEC ('DROP TABLE IF EXISTS dbo.t')", Table),
        new(false, Keyed, "EXEC ('ALTER TABLE dbo.q DROP CONSTRAINT pk_q')", Over),
        new(true, "EXEC ('SET NOEXEC ON')", Table),
        new(false, Indexed, "EXEC ('DROP INDEX ux ON dbo.q')", OverIndex),
        new(false, Indexed, "EXEC ('DROP INDEX dbo.q.ux')", OverIndex),
        new(false, Indexed, "EXEC ('CREATE INDEX ux ON dbo.q (x) WITH (DROP_EXISTING = ON)')", OverIndex),
        new(true, Indexed, OverIndex),
        new(false, Function, "EXEC ('DROP FUNCTION dbo.f')", Calling),
        new(false, Function, "EXEC ('ALTER FUNCTION dbo.f(@a int, @b int) RETURNS int AS BEGIN RETURN @a END')", Calling),
        new(true, "EXEC ('DROP FUNCTION IF EXISTS dbo.f')", Function, Calling) { IsDoubted = true },
        new(true, "SETUSER 'nobody'", Table) { IsDoubted = true },

        // The whole script may be undone or never run.
        new(false, "BEGIN TRANSACTION;", Table, "ROLLBACK;"),
        new(true, "BEGIN TRANSACTION;", Table, "COMMIT;") { IsDoubted = true },
        new(false, "SET NOEXEC ON;", Table, "SET NOEXEC OFF;"),
        new(false, "SET PARSEONLY ON;", Table, "SET PARSEONLY OFF;"),
        new(false, "IF 1 = 1 SET NOEXEC ON;", Table, "SET NOEXEC OFF;"),
        new(false, "SET IMPLICIT_TRANSACTIONS ON;", Table, "ROLLBACK;", "SET IMPLICIT_TRANSACTIONS OFF;"),

        // What it names stands after it, or is there no more.
        new(false, Over, Keyed),
        new(true, Keyed, Over),
        new(false, "CREATE TABLE dbo.t (id dbo.late)", "CREATE TYPE dbo.late FROM int"),
        new(true, "CREATE TYPE dbo.early FROM int", "CREATE TABLE dbo.t (id dbo.early)"),
        new(false, "CREATE TABLE dbo.t (id int DEFAULT NEXT VALUE FOR dbo.late)", "CREATE SEQUENCE dbo.late"),
        new(false, "CREATE TABLE dbo.t (id int CHECK (dbo.late() = 1))", "CREATE FUNCTION dbo.late() RETURNS int AS BEGIN RETURN 1; END"),
        new(true, "CREATE FUNCTION dbo.early() RETURNS int AS BEGIN RETURN 1; END", "CREATE TABLE dbo.t (id int CHECK (dbo.early() = 1))") { IsDoubted = true },
        new(false, "CREATE SEQUENCE dbo.s", "DROP SEQUENCE dbo.s", "CREATE TABLE dbo.t (id int DEFAULT NEXT VALUE FOR dbo.s)"),
        new(true, "DROP SEQUENCE IF EXISTS dbo.s", "CREATE SEQUENCE dbo.s", "CREATE TABLE dbo.t (id int DEFAULT NEXT VALUE FOR dbo.s)"),
        new(false, "CREATE TYPE dbo.a FROM int", "DROP TYPE dbo.a", "CREATE TABLE dbo.t (id dbo.a)"),
        new(false, Keyed, "DROP TABLE dbo.q", Over),
        new(false, Keyed, "ALTER TABLE dbo.q DROP CONSTRAINT pk_q", Over),
        new(false, Keyed.Replace("PRIMARY KEY", "UNIQUE", StringComparison.Ordinal), "ALTER INDEX pk_q ON dbo.q DISABLE", Over),
        new(false, Keyed, "EXEC sp_rename 'dbo.q.k', 'k2', 'COLUMN'", Over),
        new(false, Keyed, "EXEC sp_rename 'dbo.q', 'q2'", Over),
        new(false, Keyed, "EXEC sys.sp_rename @newname = 'q2', @objname = 'q'", Over),
        new(false, Keyed, "IF 1 = 1 EXEC sp_rename 'dbo.q', 'q2'", Over),
        new(false, Keyed, "DECLARE @n sysname = 'dbo.q'; EXEC sp_rename @n, 'q2'", Over),
        new(true, Keyed, "EXEC sp_rename 'dbo.q', 'q2'", Table),
        new(false, Table, "EXEC sp_rename 'dbo.t', 't2'"),
        new(false, "CREATE SCHEMA other", Table, "ALTER SCHEMA other TRANSFER dbo.t"),
        new(false, Table, "DROP TABLE dbo.t"),
    ];
}
