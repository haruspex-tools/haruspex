namespace Haruspex.TestSupport;

/// <summary>
/// Where a module names a type SQL Server refuses to create, and what the server then does with the module (observed at 100, 160 and 170). One list for the
/// test of what haruspex says and for the one that asks a server.
/// </summary>
public static class RefusedTypeUses
{
    /// <summary>What the project defines before the module: a sound table, two types that the server refuses and a table it refuses.</summary>
    public static IReadOnlyList<string> Before { get; } =
    [
        "CREATE TABLE dbo.t (a int)",
        "CREATE TYPE dbo.bad FROM varchar(9000)",
        "CREATE TYPE dbo.rows_of AS TABLE (a int, a int)",
        "CREATE TABLE dbo.twice (a int PRIMARY KEY, b int PRIMARY KEY)",
        "CREATE VIEW dbo.once AS SELECT DISTINCT a FROM dbo.t",
    ];

    /// <summary>Each module.</summary>
    public static IReadOnlyList<RefusedTypeUse> All { get; } =
    [
        // Declared, which the server looks for first, whatever else is wrong or missing.
        new(2715, "CREATE PROCEDURE dbo.p @x dbo.bad AS SELECT 1 AS a"),
        new(2715, "CREATE PROCEDURE dbo.p @x dbo.rows_of READONLY AS SELECT 1 AS a"),
        new(2715, "CREATE PROCEDURE dbo.p @x dbo.bad AS SELECT g.a FROM dbo.gone AS g"),
        new(2715, "CREATE PROCEDURE dbo.p @x dbo.bad AS SELECT d.a FROM (SELECT 1 AS a, 2 AS a) AS d"),
        new(2715, "CREATE PROCEDURE dbo.p AS SELECT d.a FROM (SELECT 1 AS a, 2 AS a) AS d; DECLARE @x dbo.bad"),
        new(2715, "CREATE PROCEDURE dbo.p AS DECLARE @x dbo.bad; SELECT 1 AS a"),
        new(2715, "CREATE PROCEDURE dbo.p AS DECLARE @x dbo.rows_of; SELECT 1 AS a"),
        new(2715, "CREATE PROCEDURE dbo.p AS SELECT 1 AS a; RETURN; DECLARE @x dbo.bad"),
        new(2715, "CREATE PROCEDURE dbo.p AS IF 1 = 0 BEGIN DECLARE @x dbo.bad END; SELECT 1 AS a"),
        new(2715, "CREATE PROCEDURE dbo.p AS DECLARE @y int = (SELECT g.a FROM dbo.gone AS g), @x dbo.bad; SELECT 1 AS a"),
        new(2715, "CREATE PROCEDURE dbo.p AS DECLARE @r TABLE (a dbo.bad); SELECT 1 AS a"),
        new(2715, "CREATE FUNCTION dbo.p() RETURNS dbo.bad AS BEGIN RETURN 1 END", "SELECT dbo.p() AS a"),
        new(2715, "CREATE FUNCTION dbo.p() RETURNS @r TABLE (a dbo.bad) AS BEGIN RETURN END", "SELECT q.a FROM dbo.p() AS q"),
        new(2715, "CREATE FUNCTION dbo.p(@x dbo.bad) RETURNS TABLE AS RETURN SELECT 1 AS a", "SELECT q.a FROM dbo.p('a') AS q"),
        new(2715, "CREATE FUNCTION dbo.p(@x dbo.bad) RETURNS TABLE AS RETURN SELECT g.a FROM dbo.gone AS g", "SELECT q.a FROM dbo.p('a') AS q"),

        // In a CAST or CONVERT.
        new(243, "CREATE PROCEDURE dbo.p AS SELECT CAST(1 AS dbo.bad) AS a"),
        new(243, "CREATE PROCEDURE dbo.p AS SELECT CONVERT(dbo.bad, t.a) AS a FROM dbo.t AS t"),
        new(243, "CREATE PROCEDURE dbo.p AS SELECT TRY_CAST(1 AS dbo.bad) AS a"),
        new(243, "CREATE PROCEDURE dbo.p AS SELECT TRY_CONVERT(dbo.bad, 1) AS a"),
        new(243, "CREATE PROCEDURE dbo.p AS SELECT 1 AS a WHERE 1 = 0 AND CAST(1 AS dbo.bad) = 'a'"),
        new(243, "CREATE FUNCTION dbo.p() RETURNS TABLE AS RETURN SELECT CAST(1 AS dbo.bad) AS a", "SELECT q.a FROM dbo.p() AS q"),
        new(243, "CREATE VIEW dbo.p AS SELECT CAST(1 AS dbo.bad) AS a", "SELECT q.a FROM dbo.p AS q"),

        new(243, "CREATE PROCEDURE dbo.p AS UPDATE dbo.t SET a = CAST(1 AS dbo.bad)"),
        new(243, "CREATE PROCEDURE dbo.p AS UPDATE dbo.t SET a = 1 OUTPUT CAST(1 AS dbo.bad) AS a"),
        new(243, "CREATE PROCEDURE dbo.p AS UPDATE dbo.once SET a = 1 WHERE a = CAST(1 AS dbo.bad)"),
        new(243, "CREATE PROCEDURE dbo.p AS UPDATE dbo.once SET a = CAST(1 AS dbo.bad); SELECT CAST(1 AS dbo.bad) AS a"),
        new(243, "CREATE PROCEDURE dbo.p AS INSERT dbo.once (a) VALUES (CAST(1 AS dbo.bad))"),
        new(243, "CREATE PROCEDURE dbo.p AS DELETE TOP (CAST(1 AS dbo.bad)) dbo.once"),
        new(243, "CREATE PROCEDURE dbo.p AS MERGE dbo.once AS w USING dbo.t AS s ON s.a = 1 WHEN MATCHED THEN UPDATE SET a = CAST(1 AS dbo.bad);"),

        // Refused too, but another name may be missing, which could have made the module wait.
        new(243, "CREATE PROCEDURE dbo.p AS SELECT g.a FROM dbo.gone AS g; SELECT CAST(1 AS dbo.bad) AS b") { IsSaid = false },
        new(208, "CREATE VIEW dbo.p AS SELECT CAST(1 AS dbo.bad) AS a FROM dbo.gone", "SELECT q.a FROM dbo.p AS q") { IsSaid = false },

        // Created: the server doesn't read what is written through a view that takes no write, and each call fails for the view (4403).
        new(null, "CREATE PROCEDURE dbo.p AS UPDATE dbo.once SET a = CAST(1 AS dbo.bad); SELECT 1 AS a") { IsSaid = false },
        new(null, "CREATE PROCEDURE dbo.p AS DECLARE @i int; UPDATE dbo.once SET @i = CONVERT(dbo.bad, 1); SELECT 1 AS a") { IsSaid = false },
        new(null, "CREATE PROCEDURE dbo.p AS UPDATE dbo.once SET a = (SELECT MAX(CAST(t.a AS dbo.bad)) FROM dbo.t AS t); SELECT 1 AS a") { IsSaid = false },
        new(null, "CREATE PROCEDURE dbo.p AS WITH q AS (SELECT DISTINCT a FROM dbo.t) UPDATE q SET a = CAST(1 AS dbo.bad); SELECT 1 AS a") { IsSaid = false },
        new(null, "CREATE PROCEDURE dbo.p AS UPDATE dbo.once SET a = 1 OUTPUT CAST(1 AS dbo.bad) AS a") { IsSaid = false },
        new(null, "CREATE PROCEDURE dbo.p AS DELETE dbo.once OUTPUT CAST(1 AS dbo.bad) AS a") { IsSaid = false },
        new(null, "CREATE PROCEDURE dbo.p AS INSERT dbo.once (a) OUTPUT CAST(1 AS dbo.bad) AS a VALUES (1)") { IsSaid = false },
        new(null, "CREATE PROCEDURE dbo.p AS MERGE dbo.once AS w USING dbo.t AS s ON s.a = 1 WHEN MATCHED THEN UPDATE SET a = 1 OUTPUT CAST(1 AS dbo.bad) AS a;") { IsSaid = false },
        new(null, "CREATE PROCEDURE dbo.p AS DECLARE @r TABLE (a int); DELETE dbo.once OUTPUT CAST(1 AS dbo.bad) INTO @r (a); SELECT 1 AS a") { IsSaid = false },

        // Created: the server looks for the type when the statement runs.
        new(null, "CREATE PROCEDURE dbo.p AS SELECT CAST(g.a AS dbo.bad) AS a FROM dbo.gone AS g") { IsSaid = false },
        new(null, "CREATE PROCEDURE dbo.p AS SELECT CAST(w.a AS dbo.bad) AS a FROM dbo.twice AS w") { IsSaid = false },
        new(null, "CREATE PROCEDURE dbo.p AS CREATE TABLE #q (a int); SELECT CAST(q.a AS dbo.bad) AS a FROM #q AS q") { IsSaid = false },
        new(null, "CREATE PROCEDURE dbo.p AS CREATE TABLE #q (a dbo.bad); SELECT 1 AS a") { IsSaid = false },
        new(null, "CREATE PROCEDURE dbo.p AS CREATE TABLE #q (a int DEFAULT CAST(1 AS dbo.bad)); SELECT 1 AS a") { IsSaid = false },
        new(null, "CREATE PROCEDURE dbo.p AS CREATE TABLE dbo.made (a dbo.bad); SELECT 1 AS a") { IsSaid = false },
        new(null, "CREATE PROCEDURE dbo.p AS CREATE TABLE dbo.made (a int DEFAULT CAST(1 AS dbo.bad)); SELECT 1 AS a") { IsSaid = false },
        new(null, "CREATE PROCEDURE dbo.p AS EXEC dbo.other WITH RESULT SETS ((a dbo.bad))") { IsSaid = false },
    ];
}
