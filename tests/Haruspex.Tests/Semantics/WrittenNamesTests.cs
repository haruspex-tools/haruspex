using Haruspex.SqlServer.Semantics;

namespace Haruspex.Tests.Semantics;

/// <summary>What a name means, and what is said where that isn't sure or can't be followed. The gravest fault is a name that is there and isn't told of.</summary>
public class WrittenNamesTests
{
    [Theory]

    // ---- What a write changes ----
    [InlineData("INSERT INTO apiary.hive (id) VALUES (1)", "writes (Insert) apiary.hive")]
    [InlineData("INSERT INTO apiary.hive SELECT s.id, s.n FROM dbo.swarm AS s", "writes (Insert) apiary.hive * | reads dbo.swarm")]
    [InlineData("INSERT INTO apiary.hive EXEC apiary.tidy", "writes (Insert) apiary.hive * | executes apiary.tidy")]
    [InlineData("UPDATE h SET n = 1 FROM apiary.hive AS h", "writes (Update) apiary.hive | reads apiary.hive")]
    [InlineData("UPDATE dbo.h SET n = 1", "writes (Update) dbo.h")]
    [InlineData("DELETE FROM h WHERE n = 1", "writes (Delete) dbo.h")]
    [InlineData("WITH q AS (SELECT s.n FROM apiary.hive AS s) UPDATE q SET n = 1", "reads apiary.hive | writes (Update) apiary.hive")]
    [InlineData("UPDATE d SET n = 1 FROM (SELECT s.n FROM apiary.hive AS s) AS d", "writes (Update) apiary.hive | reads apiary.hive")]
    [InlineData("WITH q AS (SELECT s.n FROM apiary.hive AS s JOIN dbo.swarm AS w ON w.id = s.id) UPDATE q SET n = 1", "reads apiary.hive | reads dbo.swarm | writes (Update) apiary.hive? | writes (Update) dbo.swarm?")]
    [InlineData("WITH q AS (SELECT s.n FROM apiary.near(1) AS s) UPDATE q SET n = 1", "executes apiary.near | writes (Update) apiary.near")]
    [InlineData("UPDATE f SET n = 1 FROM apiary.near(1) AS f", "writes (Update) apiary.near | executes apiary.near")]
    [InlineData("MERGE apiary.hive AS t USING dbo.swarm AS s ON t.id = s.id WHEN MATCHED THEN DELETE WHEN NOT MATCHED THEN INSERT (id) VALUES (s.id);", "writes (Insert, Delete) apiary.hive | reads dbo.swarm")]
    [InlineData("MERGE apiary.hive AS t USING dbo.swarm AS s ON t.id = s.id WHEN NOT MATCHED THEN INSERT VALUES (s.id, s.n);", "writes (Insert) apiary.hive * | reads dbo.swarm")]
    [InlineData("DELETE FROM apiary.hive OUTPUT deleted.id INTO dbo.swarm (id)", "writes (Delete) apiary.hive | writes (Insert) dbo.swarm")]
    [InlineData("DELETE FROM apiary.hive OUTPUT deleted.*", "writes (Delete) apiary.hive *")]
    [InlineData("INSERT INTO dbo.swarm (id) SELECT q.id FROM (DELETE FROM apiary.hive OUTPUT deleted.id) AS q", "writes (Insert) dbo.swarm | writes (Delete) apiary.hive")]
    [InlineData("UPDATE q SET n = 1 FROM OPENQUERY(far, 'SELECT n FROM t') AS q", "! NameNotHandled UpdateSpecification.Target | ! RunsElsewhere OPENQUERY")]
    [InlineData("UPDATE apiary.hive SET n = 1 WHERE CURRENT OF c", "writes (Update) apiary.hive | references c: caller's Cursor Unsaid")]
    [InlineData("INSERT @t (id) SELECT h.id FROM apiary.hive AS h", "reads apiary.hive")]
    [InlineData("DECLARE @t TABLE (id int, n int); UPDATE d SET n = 9 FROM (SELECT t.n FROM @t AS t JOIN apiary.hive AS h ON h.id = t.id) AS d", "writes (Update) apiary.hive? | reads apiary.hive")]
    [InlineData("WITH q AS (SELECT o.n FROM OPENQUERY(far, 'SELECT id, n FROM t') AS o JOIN apiary.hive AS h ON h.id = o.id) UPDATE q SET n = 9", "reads apiary.hive | writes (Update) apiary.hive? | ! RunsElsewhere OPENQUERY")]
    [InlineData("UPDATE d SET n = 9 FROM (SELECT h.n FROM apiary.hive AS h JOIN STRING_SPLIT('1,2', ',') AS s ON s.value = h.id) AS d", "writes (Update) apiary.hive | reads apiary.hive")]
    [InlineData("UPDATE d SET n = 1 FROM (SELECT h.n FROM apiary.hive AS h CROSS APPLY h.doc.nodes('/n') AS s (x)) AS d", "writes (Update) apiary.hive | reads apiary.hive")]
    [InlineData("UPDATE apiary.hive SET n = doc.value('(/n)[1]', 'int')", "writes (Update) apiary.hive")]
    [InlineData("UPDATE apiary.hive SET doc.modify('delete /n')", "writes (Update) apiary.hive")]
    [InlineData("UPDATE h SET doc.modify('delete /n') FROM apiary.hive AS h", "writes (Update) apiary.hive | reads apiary.hive")]

    // ---- What a query reads and calls ----
    [InlineData("SELECT * FROM apiary.hive", "reads apiary.hive *")]
    [InlineData("SELECT h.* FROM apiary.hive AS h JOIN dbo.swarm AS s ON s.id = h.id", "reads apiary.hive * | reads dbo.swarm")]
    [InlineData("SELECT apiary.hive.* FROM apiary.hive", "reads apiary.hive *")]

    // Every column is taken by a star of an outer query's source, by one in OUTPUT, and by some functions and searches.
    [InlineData("SELECT h.id FROM apiary.hive AS h JOIN dbo.swarm AS s ON s.id = h.id WHERE EXISTS (SELECT h.* EXCEPT SELECT s.*)", "reads apiary.hive * | reads dbo.swarm *")]
    [InlineData("SELECT h.id FROM apiary.hive AS h JOIN dbo.swarm AS s ON s.id = h.id WHERE EXISTS (SELECT h.*)", "reads apiary.hive * | reads dbo.swarm")]
    [InlineData("SELECT x.id FROM apiary.hive AS h CROSS APPLY (SELECT h.*) AS x", "reads apiary.hive *")]
    [InlineData("SELECT h.id FROM apiary.hive AS h WHERE EXISTS (SELECT h.* FROM dbo.swarm AS h)", "reads apiary.hive | reads dbo.swarm *")]
    [InlineData("DELETE d OUTPUT s.* FROM apiary.hive AS d JOIN dbo.swarm AS s ON s.id = d.id", "writes (Delete) apiary.hive | reads apiary.hive | reads dbo.swarm *")]
    [InlineData("DELETE d OUTPUT deleted.*, s.id FROM apiary.hive AS d JOIN dbo.swarm AS s ON s.id = d.id", "writes (Delete) apiary.hive * | reads apiary.hive | reads dbo.swarm")]
    [InlineData("MERGE apiary.hive AS t USING dbo.swarm AS s ON t.id = s.id WHEN MATCHED THEN DELETE OUTPUT s.*;", "writes (Delete) apiary.hive | reads dbo.swarm *")]
    [InlineData("DELETE d OUTPUT dbo.swarm.* FROM apiary.hive AS d JOIN dbo.swarm ON swarm.id = d.id", "writes (Delete) apiary.hive | reads apiary.hive | reads dbo.swarm *")]
    [InlineData("MERGE dbo.swarm AS t USING apiary.hive AS s ON t.id = s.id WHEN MATCHED AND EXISTS (SELECT t.* EXCEPT SELECT s.*) THEN UPDATE SET n = s.n;", "writes (Update) dbo.swarm * | reads apiary.hive *")]
    [InlineData("MERGE apiary.hive AS t USING dbo.swarm AS s ON t.id = s.id WHEN MATCHED AND t.doc.value('(/n)[1]', 'int') = 1 THEN DELETE;", "writes (Delete) apiary.hive | reads dbo.swarm")]
    [InlineData("MERGE apiary.hive USING dbo.swarm AS s ON hive.id = s.id WHEN MATCHED AND EXISTS (SELECT hive.* EXCEPT SELECT s.*) THEN DELETE;", "writes (Delete) apiary.hive * | reads dbo.swarm *")]
    [InlineData("UPDATE apiary.hive SET n = CHECKSUM(*)", "writes (Update) apiary.hive *")]
    [InlineData("DELETE FROM apiary.hive WHERE CHECKSUM(*) = 5", "writes (Delete) apiary.hive *")]
    [InlineData("DELETE FROM apiary.hive WHERE CONTAINS(*, 'x')", "writes (Delete) apiary.hive *")]
    [InlineData("UPDATE apiary.hive SET n = 1 WHERE EXISTS (SELECT hive.* EXCEPT SELECT w.* FROM dbo.swarm AS w)", "writes (Update) apiary.hive * | reads dbo.swarm *")]
    [InlineData("UPDATE apiary.hive SET n = 1 FROM dbo.swarm AS w WHERE w.id = hive.id AND EXISTS (SELECT hive.* EXCEPT SELECT w.*)", "writes (Update) apiary.hive * | reads dbo.swarm *")]
    [InlineData("UPDATE h SET n = 1 FROM apiary.hive AS h WHERE EXISTS (SELECT h.*)", "writes (Update) apiary.hive | reads apiary.hive *")]
    [InlineData("UPDATE apiary.hive SET n = 1 WHERE EXISTS (SELECT w.* FROM dbo.swarm AS w)", "writes (Update) apiary.hive | reads dbo.swarm *")]
    [InlineData("SELECT CHECKSUM(*) FROM apiary.hive", "reads apiary.hive *")]
    [InlineData("SELECT BINARY_CHECKSUM(*) FROM apiary.hive", "reads apiary.hive *")]
    [InlineData("SELECT COUNT(*), COUNT_BIG(*) FROM apiary.hive", "reads apiary.hive")]
    [InlineData("SELECT h.id FROM apiary.hive AS h WHERE CONTAINS(*, 'x')", "reads apiary.hive *")]
    [InlineData("SELECT h.id FROM apiary.hive AS h JOIN dbo.swarm AS s ON s.id = h.id WHERE FREETEXT(h.*, 'x')", "reads apiary.hive * | reads dbo.swarm")]
    [InlineData("SELECT h.id FROM apiary.hive AS h WHERE CONTAINS(h.doc, 'x')", "reads apiary.hive")]
    [InlineData("SELECT k.[KEY] FROM CONTAINSTABLE(apiary.hive, *, 'x') AS k", "reads apiary.hive *")]
    [InlineData("SELECT k.[KEY] FROM CONTAINSTABLE(apiary.hive, doc, 'x') AS k", "reads apiary.hive")]
    [InlineData("WITH swarm AS (SELECT h.id FROM apiary.hive AS h) SELECT s.id FROM swarm AS s; SELECT s.id FROM swarm AS s;", "reads apiary.hive | reads apiary.swarm")]
    [InlineData("SELECT apiary.price(h.n), h.doc.value('(/n)[1]', 'int') FROM apiary.hive AS h", "executes apiary.price | reads apiary.hive")]
    [InlineData("SELECT a.value('x', 'int')", "executes a.value: kind not held, wants a.value")]
    [InlineData("SELECT x.n.value('.', 'int') FROM apiary.hive AS h CROSS APPLY h.doc.nodes('/n') AS x (n)", "reads apiary.hive")]
    [InlineData("SELECT NEXT VALUE FOR apiary.tag", "references apiary.tag")]
    [InlineData("SELECT apiary.lost(1)", "executes apiary.lost: kind not held, wants apiary.lost")]
    [InlineData("SELECT CAST(1 AS apiary.weight), CAST(1 AS sysname), CAST(NULL AS geography)", "references apiary.weight")]
    [InlineData("SELECT apiary.shape::Parse('x'), geography::Parse('x')", "references apiary.shape: missing, wants apiary.shape of Types")]
    [InlineData("SELECT $PARTITION.pf(1)", "")]
    [InlineData("SELECT h.id FROM apiary.hive AS h OPTION (TABLE HINT (h, INDEX (ix)))", "reads apiary.hive")]
    [InlineData("SELECT \"h\".id FROM \"apiary\".\"hive\" AS \"h\"", "reads apiary.hive")]
    [InlineData("SELECT s.value FROM STRING_SPLIT('a,b', ',') AS s", "")]
    [InlineData("SELECT o.name FROM sys.objects AS o", "reads sys.objects: System")]
    [InlineData("SELECT f.name FROM sys.dm_exec_describe_first_result_set(N'x', NULL, 0) AS f", "references x: missing, wants any.x dynamic | executes sys.dm_exec_describe_first_result_set: System")]
    [InlineData("SELECT f.name FROM sys.dm_exec_describe_first_result_set(@x, NULL, 0) AS f", "executes sys.dm_exec_describe_first_result_set: System | ! FunctionTakesName dm_exec_describe_first_result_set")]
    [InlineData("SELECT OBJECT_ID('apiary.hive'), LEN('x'), NOBODY_KNOWS(1)", "references apiary.hive | ! FunctionTakesName NOBODY_KNOWS")]
    [InlineData("SELECT h.id FROM apiary.lost AS h", "reads apiary.lost: missing, wants apiary.lost")]
    [InlineData("SELECT h.id FROM apiary.nest AS h", "reads apiary.nest")]
    [InlineData("SELECT inserted.id FROM inserted", "reads inserted: missing, wants apiary.inserted, dbo.inserted")]
    [InlineData("IF EXISTS (SELECT 1 FROM apiary.hive) PRINT apiary.price(1); ELSE RETURN apiary.price(2);", "reads apiary.hive | executes apiary.price | executes apiary.price")]
    [InlineData("WHILE apiary.price(1) > 0 BREAK", "executes apiary.price")]
    [InlineData("SET @c = CURSOR FOR SELECT h.id FROM apiary.hive AS h", "reads apiary.hive")]

    // ---- What a table variable, a temporary table and a definition name ----
    [InlineData("DECLARE @t TABLE (id apiary.weight DEFAULT (NEXT VALUE FOR apiary.tag))", "references apiary.weight | references apiary.tag")]
    [InlineData("DECLARE @t apiary.ids, @x xml(apiary.notes)", "references apiary.ids | references apiary.notes")]
    [InlineData("CREATE TABLE #t (id apiary.weight, n int DEFAULT (apiary.price(1)))", "writes (Define) #t: caller's TemporaryTable made | references apiary.weight | executes apiary.price")]
    [InlineData("CREATE TABLE dbo.made (id int REFERENCES apiary.hive (id)) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.old))", "writes (Define) dbo.made: missing, wants dbo.made made | references apiary.hive | references dbo.old: missing, wants dbo.old")]
    [InlineData("ALTER TABLE dbo.swarm ADD CONSTRAINT ck CHECK (apiary.price(n) > 0)", "writes (Define) dbo.swarm | executes apiary.price")]
    [InlineData("CREATE ASYMMETRIC KEY k FROM ASSEMBLY bees", "references bees: missing, wants any.bees of Assemblies")]

    // ---- What a statement runs ----
    [InlineData("EXEC apiary.tidy", "executes apiary.tidy")]
    [InlineData("EXEC tidy", "executes apiary.tidy")]
    [InlineData("EXEC @r = apiary.price 1", "executes apiary.price")]
    [InlineData("EXEC apiary.lost", "executes apiary.lost: missing, wants apiary.lost")]
    [InlineData("EXEC lost", "executes lost: missing, wants any.lost")]
    [InlineData("EXEC apiary.tidy;2", "executes apiary.tidy? | ! ProcedureNumber apiary.tidy")]
    [InlineData("EXEC (@sql)", "! DynamicSql EXECUTE")]
    [InlineData("EXEC (N'SELECT 1') AT far", "! RunsElsewhere EXECUTE AT")]
    [InlineData("EXEC @name", "! ProcedureVariable EXECUTE")]
    [InlineData("EXEC sp_executesql N'SELECT 1'", "")]
    [InlineData("EXEC sp_executesql @sql", "! DynamicSql sp_executesql")]
    [InlineData("EXEC sp_executesql N'SELECT h.id FROM hive AS h', N'@n apiary.weight'", "reads apiary.hive dynamic | references apiary.weight dynamic")]
    [InlineData("EXEC sp_rename 'apiary.hive', 'comb'", "writes (Define) apiary.hive | writes (Define) apiary.comb: kind not held, wants apiary.comb made")]
    [InlineData("EXEC sp_rename @old, 'comb'", "! SystemProcedure sp_rename")]
    [InlineData("EXEC sp_prepexec @h OUTPUT, NULL, N'SELECT 1'", "! SystemProcedure sp_prepexec")]
    [InlineData("EXEC sys.sp_help", "executes sys.sp_help: System")]
    [InlineData("EXEC dbo.sp_tidy", "executes dbo.sp_tidy? | ! SystemProcedure sp_tidy")]
    [InlineData("EXEC apiary.sp_lost", "executes apiary.sp_lost: missing, wants apiary.sp_lost")]
    [InlineData("EXEC #p", "executes #p: caller's TemporaryProcedure")]
    [InlineData("EXEC apiary.tidy WITH RESULT SETS (AS TYPE apiary.ids)", "executes apiary.tidy | references apiary.ids")]

    // ---- Another database or server ----
    [InlineData("SELECT t.id FROM other.apiary.hive AS t", "reads other.apiary.hive: elsewhere, or apiary.hive")]
    [InlineData("SELECT t.id FROM other..swarm AS t", "reads other..swarm: elsewhere, or apiary.swarm, dbo.swarm")]
    [InlineData("SELECT t.id FROM other.dbo.lost AS t", "reads other.dbo.lost: elsewhere, or dbo.lost")]
    [InlineData("SELECT t.id FROM far.other.apiary.hive AS t", "reads far.other.apiary.hive: elsewhere, or apiary.hive")]
    [InlineData("SELECT t.id FROM msdb.dbo.swarm AS t", "reads msdb.dbo.swarm: elsewhere")]
    [InlineData("EXEC other.apiary.tidy", "executes other.apiary.tidy: elsewhere, or apiary.tidy | ! RunsElsewhere other.apiary.tidy")]

    // ---- Permissions and maintenance ----
    [InlineData("GRANT EXECUTE ON OBJECT::apiary.tidy TO u", "references apiary.tidy")]
    [InlineData("GRANT SELECT ON SCHEMA::dbo TO u", "references dbo: whole schema, dbo.h, dbo.sp_tidy, dbo.swarm")]
    [InlineData("GRANT SELECT TO u", "")]
    [InlineData("REVOKE EXECUTE ON TYPE::apiary.ids FROM u", "references apiary.ids")]
    [InlineData("DBCC SHOW_STATISTICS ('apiary.hive', ix)", "references apiary.hive")]
    [InlineData("DBCC CHECKIDENT (@t)", "! NameNotHandled DBCC CheckIdent")]
    [InlineData("DBCC INDEXDEFRAG (0, 'apiary.hive')", "references apiary.hive")]
    [InlineData("DBCC CHECKDB", "")]
    [InlineData("DBCC CHECKCONSTRAINTS ('apiary.hive')", "references apiary.hive")]
    [InlineData("DBCC CHECKCONSTRAINTS", "")]
    [InlineData("DBCC far (FREE)", "! StatementNotHandled DBCC Free")]
    [InlineData("DROP TRIGGER guard ON DATABASE", "writes (Define) guard")]
    [InlineData("DISABLE TRIGGER ALL ON DATABASE", "writes (Define) guard")]
    [InlineData("ALTER SCHEMA dbo TRANSFER TYPE::apiary.ids", "writes (Define) apiary.ids | writes (Define) dbo.ids: missing, wants dbo.ids of Types made")]
    public void Each_name_in_a_module_is_told_of(string sql, string expected) => Assert.Equal(expected, Read(sql));

    [Theory]

    // A query looks in the module's schema and then dbo; a statement of another kind as whoever runs it does, which the source doesn't say.
    [InlineData("SELECT s.id FROM swarm AS s", "reads apiary.swarm", "reads apiary.swarm, dbo.swarm?")]
    [InlineData("INSERT INTO swarm (id) VALUES (1)", "writes (Insert) apiary.swarm", "writes (Insert) apiary.swarm, dbo.swarm?")]
    [InlineData("TRUNCATE TABLE swarm", "writes (Truncate) apiary.swarm, dbo.swarm?", "writes (Truncate) apiary.swarm, dbo.swarm?")]
    [InlineData("DROP TABLE swarm", "writes (Define) apiary.swarm, dbo.swarm?", "writes (Define) apiary.swarm, dbo.swarm?")]
    [InlineData("DECLARE @t ids", "references apiary.ids", "references apiary.ids")]
    [InlineData("SELECT x.id FROM lost AS x", "reads lost: missing, wants apiary.lost, dbo.lost", "reads lost: missing, wants any.lost")]
    public void A_name_without_a_schema_is_looked_for_by_where_it_is_written(string sql, string inModule, string inScript)
    {
        Assert.Equal(inModule, Read(sql));
        Assert.Equal(inScript, string.Join(" | ", WrittenNamesReader.Read(sql, module: null)));
    }

    [Fact]
    public void A_name_without_a_schema_says_where_it_was_looked_for()
    {
        Assert.Equal(["apiary"], Searched("SELECT s.id FROM swarm AS s", "apiary"));
        Assert.Equal(["apiary", "dbo"], Searched("SELECT h.id FROM h", "apiary"));
        Assert.Equal([null], Searched("SELECT h.id FROM h", null));
        Assert.Null(Searched("SELECT h.id FROM dbo.h AS h", "apiary"));

        static IReadOnlyList<string?>? Searched(string sql, string? module) =>
            Assert.Single(WrittenNamesReader.Found(sql, module).Names).Meaning.Searched is { } searched ? [.. searched] : null;
    }

    [Theory]
    [InlineData("SELECT i.id FROM inserted AS i", "reads inserted: ChangedRows")]
    [InlineData("SELECT * FROM deleted", "reads deleted: ChangedRows *")]
    [InlineData("SELECT i.id FROM dbo.inserted AS i", "reads dbo.inserted: missing, wants dbo.inserted")]
    public void The_changed_rows_are_a_trigger_s_own(string sql, string expected) =>
        Assert.Equal(expected, string.Join(" | ", WrittenNamesReader.Read(sql, inTrigger: true)));

    /// <summary>
    /// A body's own temporary table or cursor hides its caller's only while it is surely there, so the last use of each is the caller's wherever anything may have
    /// taken it away.
    /// </summary>
    [Theory]
    [InlineData("SELECT t.id FROM #t AS t", false)]
    [InlineData("CREATE TABLE #t (id int); SELECT t.id FROM #t AS t", true)]
    [InlineData("SELECT 1 AS id INTO #t; SELECT t.id FROM #t AS t", true)]
    [InlineData("CREATE TABLE #t (id int); INSERT INTO #t VALUES (1); SET @x = 1; IF @x = 1 PRINT 'x'; SELECT t.id FROM #t AS t", true)]
    [InlineData("CREATE TABLE #t (id int); DROP TABLE #t; SELECT t.id FROM #t AS t", false)]

    // A server that ignores accents drops the one that was made.
    [InlineData("CREATE TABLE #t\u00e9 (id int); DROP TABLE #te; SELECT t.id FROM #t\u00e9 AS t", false)]
    [InlineData("CREATE TABLE #t\u00e9 (id int); DROP TABLE #u; SELECT t.id FROM #t\u00e9 AS t", true)]
    [InlineData("CREATE TABLE #t (id int); EXEC apiary.tidy; SELECT t.id FROM #t AS t", false)]
    [InlineData("CREATE TABLE #t (id int); EXEC (@sql); SELECT t.id FROM #t AS t", false)]
    [InlineData("CREATE TABLE #t (id int); INSERT INTO #t EXEC apiary.tidy; SELECT t.id FROM #t AS t", false)]
    [InlineData("CREATE TABLE #t (id int); UPDATE apiary.hive SET n = 1; SELECT t.id FROM #t AS t", false)]
    [InlineData("CREATE TABLE #t (id int); ROLLBACK; SELECT t.id FROM #t AS t", false)]
    [InlineData("CREATE TABLE #t (id int); CREATE TABLE dbo.made (id int); SELECT t.id FROM #t AS t", false)]
    [InlineData("CREATE TABLE #t (id int); UPDATE STATISTICS apiary.hive; SELECT t.id FROM #t AS t", false)]
    [InlineData("CREATE TABLE #t (id int); UPDATE STATISTICS #t; SELECT t.id FROM #t AS t", true)]
    [InlineData("SET NOEXEC ON; CREATE TABLE #t (id int); SET NOEXEC OFF; SELECT t.id FROM #t AS t", false)]
    [InlineData("SET FMTONLY ON; CREATE TABLE #t (id int); SET FMTONLY OFF; SELECT t.id FROM #t AS t", false)]
    [InlineData("SET NOCOUNT ON; CREATE TABLE #t (id int); SELECT t.id FROM #t AS t", true)]

    // A cursor reads the table that was there when it was declared, or fails.
    [InlineData("CREATE TABLE #t (id int); DECLARE c CURSOR LOCAL FOR SELECT t.id FROM #t AS t", true)]
    [InlineData("CREATE TABLE #t (id int); SET @c = CURSOR FOR SELECT t.id FROM #t AS t", true)]
    [InlineData("CREATE TABLE #t (id int); EXEC apiary.tidy; DECLARE c CURSOR LOCAL FOR SELECT t.id FROM #t AS t", false)]
    [InlineData("DECLARE c CURSOR LOCAL FOR SELECT t.id FROM #t AS t", false)]
    [InlineData("IF @x = 1 CREATE TABLE #t (id int); SELECT t.id FROM #t AS t", false)]
    [InlineData("IF @x = 1 CREATE TABLE #t (id int); ELSE SELECT 1 AS id INTO #t; SELECT t.id FROM #t AS t", true)]
    [InlineData("WHILE @x = 1 BEGIN CREATE TABLE #t (id int); BREAK; END; SELECT t.id FROM #t AS t", false)]
    [InlineData("CREATE TABLE #t (id int); WHILE @x = 1 BEGIN SELECT t.id FROM #t AS t; EXEC apiary.tidy; END", false)]
    [InlineData("BEGIN TRY CREATE TABLE #t (id int); END TRY BEGIN CATCH SELECT 1 AS n; END CATCH; SELECT t.id FROM #t AS t", false)]
    [InlineData("GOTO past; CREATE TABLE #t (id int); past: SELECT t.id FROM #t AS t", false)]
    [InlineData("OPEN c", false)]
    [InlineData("DECLARE c CURSOR LOCAL FOR SELECT 1 AS n; OPEN c", true)]
    [InlineData("DECLARE c CURSOR LOCAL FOR SELECT 1 AS n; EXEC apiary.tidy; OPEN c", true)]
    [InlineData("DECLARE c CURSOR LOCAL FOR SELECT 1 AS n; OPEN GLOBAL c", false)]
    [InlineData("DECLARE c CURSOR GLOBAL FOR SELECT 1 AS n; OPEN GLOBAL c", true)]
    [InlineData("DECLARE c CURSOR GLOBAL FOR SELECT 1 AS n; EXEC apiary.tidy; OPEN c", false)]
    [InlineData("DECLARE c CURSOR FOR SELECT 1 AS n; DEALLOCATE c; OPEN c", false)]
    public void A_temporary_table_or_a_cursor_is_the_body_s_own_only_while_it_surely_is_there(string sql, bool isOwn) =>
        Assert.Equal(isOwn, WrittenNamesReader.Found(sql).Names.Last(n => !n.Makes && n.Meaning.Kind is MeaningKind.TemporaryTable or MeaningKind.Cursor).Meaning.IsOwn);

    /// <summary>A name that a statement gives to another object may be that object, and what a statement moves away leaves its name to be wanted.</summary>
    [Theory]
    [InlineData("CREATE PROCEDURE dbo.move AS BEGIN DROP TABLE dbo.hive; EXEC sp_rename 'dbo.old', 'hive'; END;", "SELECT h.id FROM dbo.hive AS h", "reads dbo.hive, dbo.old? or dbo.hive")]
    [InlineData("CREATE PROCEDURE dbo.move AS BEGIN DROP TABLE dbo.hive; ALTER SCHEMA dbo TRANSFER apiary.hive; END;", "SELECT h.id FROM dbo.hive AS h", "reads apiary.hive, dbo.hive? or dbo.hive")]

    // The table or the synonym, which the model holds both of.
    [InlineData("CREATE PROCEDURE dbo.move AS BEGIN DROP TABLE dbo.hive; CREATE SYNONYM dbo.hive FOR dbo.old; END;", "SELECT h.id FROM dbo.hive AS h", "reads dbo.hive, dbo.hive, dbo.old? or dbo.hive")]

    // The name is taken, so the rename fails and the object is the one there.
    [InlineData("CREATE PROCEDURE dbo.move AS EXEC sp_rename 'dbo.old', 'hive';", "SELECT h.id FROM dbo.hive AS h", "reads dbo.hive")]
    public void A_name_a_statement_changes_may_be_each_object_that_takes_it(string changing, string sql, string expected)
    {
        var model = WrittenNamesReader.Model($"CREATE TABLE dbo.hive (id int NOT NULL);\nGO\nCREATE TABLE apiary.hive (id int NOT NULL);\nGO\nCREATE TABLE dbo.old (id int NOT NULL);\nGO\n{changing}");

        Assert.Equal(expected, string.Join(" | ", WrittenNamesReader.Read(sql, "dbo", model: model)));
    }

    [Fact]
    public void Text_in_a_string_is_never_told()
    {
        var found = WrittenNamesReader.Found("EXEC ('hidden'); EXEC ('hidden') AT far; SELECT OBJECT_ID('hidden'); SELECT q.n FROM OPENROWSET('hidden', 'hidden'; 'hidden'; 'hidden', 'hidden') AS q; DBCC CHECKTABLE ('hidden hidden');");

        Assert.NotEmpty(found.Unfollowed);
        Assert.DoesNotContain(found.Unfollowed, u => u.What.Contains("hidden", StringComparison.Ordinal));
        Assert.All(found.Names, n => Assert.Contains("hidden", n.Parts.Name, StringComparison.Ordinal));
    }

    [Fact]
    public void Each_name_says_where_it_is_and_which_statement_has_it()
    {
        var names = WrittenNamesReader.Found("IF 1 = 1\n  UPDATE h SET n = apiary.price(1)\n    FROM apiary.hive AS h;").Names;

        Assert.Equal(["apiary.hive 3:10 2:3", "apiary.hive 3:10 2:3", "apiary.price 2:20 2:3"], names.Select(n => $"{n.Text} {n.At.Line}:{n.At.Column} {n.Statement.Line}:{n.Statement.Column}"));
    }

    private static string Read(string sql) => string.Join(" | ", WrittenNamesReader.Read(sql));

    // ---- A name the server keeps ----

    private const string Kept = """
        CREATE TABLE dbo.sysfiles (id int NOT NULL);
        GO
        CREATE TABLE apiary.sysfiles (id int NOT NULL);
        GO
        CREATE FUNCTION dbo.fn_helpcollations () RETURNS TABLE AS RETURN SELECT 1 AS id;
        GO
        CREATE PROCEDURE dbo.sp_who AS SELECT 1 AS one;
        GO
        CREATE PROCEDURE apiary.sp_who AS SELECT 1 AS one;
        GO
        CREATE PROCEDURE dbo.xp_dirtree AS SELECT 1 AS one;
        """;

    [Theory]
    // Observed: ServerNameObservationTests. A read and a write of rows reach the server's own view; a definition
    // means the project's. A procedure or a function is one that another version may lack, so the project's stays, as a doubt.
    [InlineData("SELECT f.id FROM dbo.sysfiles AS f", "reads dbo.sysfiles: System")]
    [InlineData("SELECT f.id FROM sysfiles AS f", "reads sysfiles: System")]
    [InlineData("SELECT f.id FROM apiary.sysfiles AS f", "reads apiary.sysfiles")]
    [InlineData("SELECT f.id FROM other.dbo.sysfiles AS f", "reads other.dbo.sysfiles: elsewhere")]
    [InlineData("INSERT dbo.sysfiles (id) VALUES (1)", "writes (Insert) dbo.sysfiles: System")]
    [InlineData("TRUNCATE TABLE dbo.sysfiles", "writes (Truncate) dbo.sysfiles")]
    [InlineData("DROP TABLE dbo.sysfiles", "writes (Define) dbo.sysfiles")]
    [InlineData("SELECT f.id FROM dbo.fn_helpcollations() AS f", "executes dbo.fn_helpcollations")]
    [InlineData("SELECT f.id FROM fn_helpcollations() AS f", "executes dbo.fn_helpcollations?")]
    [InlineData("EXEC dbo.sp_who", "executes dbo.sp_who?")]
    [InlineData("EXEC sp_who", "executes apiary.sp_who, dbo.sp_who?")]
    [InlineData("EXEC apiary.sp_who", "executes apiary.sp_who")]
    [InlineData("EXEC dbo.xp_dirtree", "executes dbo.xp_dirtree")]
    [InlineData("EXEC xp_dirtree", "executes dbo.xp_dirtree? | ! SystemProcedure xp_dirtree")]
    public void A_name_the_server_keeps_is_surely_the_servers_only_for_its_views(string sql, string expected) =>
        Assert.Equal(expected, string.Join(" | ", WrittenNamesReader.Read(sql, model: WrittenNamesReader.Model(Kept))));
}
