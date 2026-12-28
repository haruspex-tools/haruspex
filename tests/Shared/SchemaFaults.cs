namespace Haruspex.TestSupport;

/// <summary>
/// Definitions with a fault, in a schema that isn't there: SQL Server reports the fault or the schema (2760), whichever it finds first (observed at 100 and 170). One list for the test of what haruspex says
/// and for the one that asks a server.
/// </summary>
public static class SchemaFaults
{
    /// <summary>Each definition, the error of its fault, and whether the server finds that before the schema.</summary>
    public static IReadOnlyList<(string Sql, int Error, bool IsBefore)> All { get; } =
    [
        ("CREATE SEQUENCE gone.x INCREMENT BY 0", 11700, false),
        ("CREATE SEQUENCE gone.x AS real", 11702, false),
        ("CREATE TYPE gone.x FROM varchar", 2724, false),
        ("CREATE TYPE gone.x FROM varchar(9000)", 131, true),
        ("CREATE TYPE gone.x FROM nvarchar(5000)", 2717, false),
        ("CREATE TYPE gone.x FROM decimal(40)", 2750, false),
        ("CREATE TYPE gone.x FROM decimal(40,2)", 2717, true),
        ("CREATE TYPE gone.x FROM float(54)", 2750, false),
        ("CREATE TYPE gone.x FROM xml", 15226, false),
        ("CREATE TYPE gone.x FROM vector(3)", 42212, false),
        ("CREATE TYPE gone.x AS TABLE (a int, a int)", 2705, true),
        ("CREATE TYPE gone.x AS TABLE (a int, UNIQUE (zz))", 1911, true),
        ("CREATE TYPE gone.x AS TABLE (a int CHECK (CAST(a AS date) = '2020-01-01'))", 529, true),
        ("CREATE TYPE gone.x AS TABLE (a char(8000), b char(100))", 1701, false),
        ("CREATE TABLE gone.x (a int PRIMARY KEY, b int PRIMARY KEY)", 8110, true),
        ("CREATE TABLE gone.x (a int IDENTITY DEFAULT 1)", 1754, true),
        ("CREATE TABLE gone.x (a char(8000), b char(100))", 1701, false),
        ("CREATE TABLE gone.x (a char(1800) UNIQUE)", 1944, false),
        ("CREATE TABLE gone.x (a int, INDEX i (a) INCLUDE (zz))", 1911, false),
        ("CREATE TYPE gone.x AS TABLE (a int, INDEX i (a) INCLUDE (zz))", 1911, false),
        ("CREATE TABLE gone.x (k int, a int REFERENCES gone.x (k))", 1776, false),
    ];
}
