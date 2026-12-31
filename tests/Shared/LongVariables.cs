namespace Haruspex.TestSupport;

/// <summary>
/// Modules that declare a variable of a type no variable has, <c>text</c>, <c>ntext</c> or <c>image</c>, or something else of one, and the first error SQL Server gives each (observed at 100, 160
/// and 170). One list for the test of what haruspex says and for the one that asks a server.
/// </summary>
public static class LongVariables
{
    /// <summary>What the modules name.</summary>
    public const string Schema = """
        CREATE TABLE dbo.k (id int NOT NULL PRIMARY KEY, v int NULL);
        GO
        CREATE TYPE dbo.long_text FROM text;
        GO
        CREATE TYPE dbo.whole FROM int;
        GO
        CREATE TYPE dbo.of_text AS TABLE (a text);
        """;

    /// <summary>A type they name too, which the server refuses to create, so that it isn't there.</summary>
    public const string Refused = "CREATE TYPE dbo.broken FROM sysname;";

    /// <summary>Procedures' bodies, each with its error; null where the server creates the procedure.</summary>
    public static IReadOnlyList<(string Body, int? Error)> Bodies { get; } =
    [
        ("DECLARE @d text; SELECT 1 AS x", 2739),
        ("DECLARE @d ntext; SELECT 1 AS x", 2739),
        ("DECLARE @d image; SELECT 1 AS x", 2739),
        ("DECLARE @d TEXT", 2739),
        ("DECLARE @d [text]", 2739),
        ("DECLARE @d sys.text", 2739),
        ("DECLARE @d NATIONAL TEXT", 2739),
        ("DECLARE @a int, @d text = 'a'", 2739),
        ("DECLARE @d dbo.long_text", 2739),
        ("DECLARE @d long_text", 2739),
        ("IF 1 = 0 BEGIN DECLARE @d text END", 2739),
        ("RETURN; DECLARE @d text", 2739),
        ("DECLARE @d text; SELECT a FROM dbo.gone", 2739),
        ("INSERT dbo.k (v, v) VALUES (1, 1); DECLARE @d text", 2739),
        ("SELECT 1 + CAST('2020-01-01' AS date) AS x; DECLARE @d text", 2739),
        ("DECLARE @d text; UPDATE dbo.k SET v += @d", 2739),
        ("SELECT CAST(1 AS dbo.gone) AS x; DECLARE @d text", 2739),
        ("DECLARE @t TABLE (a dbo.gone); DECLARE @d text", 2739),
        ("DECLARE @t TABLE (a dbo.broken); DECLARE @d text", 2739),
        ("DECLARE @d text, @e dbo.broken", 2739),
        ("DECLARE @e dbo.broken, @d text", 2715),
        ("DECLARE @d text; SELECT @nope AS x", 137),
        ("DECLARE @d text; SELECT -'a' AS x", 403),
        ("DECLARE @t TABLE (a text); SELECT a FROM @t", null),
        ("DECLARE @t dbo.of_text; SELECT a FROM @t", null),
        ("CREATE TABLE #t (a text); SELECT a FROM #t", null),
        ("SELECT CAST('a' AS text) AS x", null),
        ("DECLARE @d varchar(max), @e whole; SELECT @d AS x", null),
    ];

    /// <summary>Whole modules, named <c>dbo.p</c>.</summary>
    public static IReadOnlyList<(string Module, int? Error)> Modules { get; } =
    [
        ("CREATE PROCEDURE dbo.p @a text, @b ntext, @c image, @d dbo.long_text AS SELECT @a AS x", null),
        ("CREATE FUNCTION dbo.p(@a text) RETURNS @r TABLE (b text) AS BEGIN RETURN END", null),
        ("CREATE FUNCTION dbo.p(@a int) RETURNS int AS BEGIN DECLARE @d text; RETURN 1 END", 2739),
        ("CREATE FUNCTION dbo.p(@a int) RETURNS @r TABLE (b dbo.broken) AS BEGIN DECLARE @d text; RETURN END", 2739),
        ("CREATE FUNCTION dbo.p(@a int) RETURNS dbo.broken AS BEGIN DECLARE @d text; RETURN 1 END", 2715),
        ("CREATE PROCEDURE dbo.p @a dbo.broken AS DECLARE @d text", 2715),
        ("CREATE TRIGGER dbo.p ON dbo.k AFTER UPDATE AS DECLARE @d text", 2739),
    ];
}
