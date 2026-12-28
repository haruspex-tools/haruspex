namespace Haruspex.DifferentialTests;

/// <summary>
/// Two names that aren't one ignoring case, but that some change of case makes one. Where case counts and accents don't, <c>Cafe</c> is <c>Café</c> and not <c>cafe</c>; where both
/// count, <c>Strasse</c> is <c>Straße</c> and not <c>strasse</c>
/// (<c>docs/decisions/0265-a-name-that-may-be-another-s-in-another-case-is-unknown.md</c>).
/// </summary>
public partial class NameClaimObservationTests
{
    private const string Heeds = "Latin1_General_100_CS_AI";

    /// <summary>In each the first object holds an <c>int</c> that is never NULL, and the second, which the name written means, doesn't.</summary>
    private static readonly Dictionary<string, Case> Meeting = new(StringComparer.Ordinal)
    {
        ["a table named as neither of two"] = new(
            Heeds, null, "a",
            "CREATE TABLE dbo.cafe (v int NOT NULL);", "CREATE TABLE dbo.[Café] (v varchar(5) NOT NULL);", "INSERT dbo.cafe VALUES (1); INSERT dbo.[Café] VALUES ('a');",
            "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.[Cafe];"),
        ["a table named as neither of two, with a sharp s"] = new(
            "Latin1_General_100_CS_AS", null, "a",
            "CREATE TABLE dbo.strasse (v int NOT NULL);", "CREATE TABLE dbo.[Straße] (v varchar(5) NOT NULL);", "INSERT dbo.strasse VALUES (1); INSERT dbo.[Straße] VALUES ('a');",
            "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.Strasse;"),
        ["a table named as neither of two, in Turkish"] = new(
            "Turkish_100_CI_AS", null, "a",
            "CREATE TABLE dbo.id (v int NOT NULL);", "CREATE TABLE dbo.[ıd] (v varchar(5) NOT NULL);", "INSERT dbo.id VALUES (1); INSERT dbo.[ıd] VALUES ('a');",
            "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.ID;"),
        ["a schema named as neither of two"] = new(
            Heeds, null, "a",
            "CREATE SCHEMA cafe;", "CREATE SCHEMA [Café];", "CREATE TABLE cafe.t (v int NOT NULL);", "CREATE TABLE [Café].t (v varchar(5) NOT NULL);", "INSERT [Café].t VALUES ('a');",
            "CREATE PROCEDURE dbo.p AS SELECT v FROM [Cafe].t;"),
        ["a column altered on a table named as neither of two"] = new(
            Heeds, null, "NULL",
            "CREATE TABLE dbo.cafe (v int NOT NULL);", "CREATE TABLE dbo.[Café] (v int NOT NULL);", "ALTER TABLE dbo.[Cafe] ALTER COLUMN v int NULL;", "INSERT dbo.[Café] VALUES (NULL);",
            "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.[Café];"),
        ["a view altered by a name that is neither of two"] = new(
            Heeds, null, "NULL",
            "CREATE VIEW dbo.cafe AS SELECT 1 AS v;", "CREATE VIEW dbo.[Café] AS SELECT 1 AS v;", "ALTER VIEW dbo.[Cafe] AS SELECT CAST(NULL AS int) AS v;",
            "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.[Café];"),
        ["a procedure called by a name that is neither of two"] = new(
            Heeds, null, "a",
            "CREATE PROCEDURE dbo.cafe AS SELECT 1 AS v;", "CREATE PROCEDURE dbo.[Café] AS SELECT 'a' AS v;", "CREATE PROCEDURE dbo.p AS EXEC dbo.[Cafe];"),
        ["a function called by a name that is neither of two"] = new(
            Heeds, null, "a",
            "CREATE FUNCTION dbo.cafe() RETURNS int AS BEGIN RETURN 1 END;", "CREATE FUNCTION dbo.[Café]() RETURNS varchar(5) AS BEGIN RETURN 'a' END;", "CREATE PROCEDURE dbo.p AS SELECT dbo.[Cafe]() AS v;"),
        ["a synonym named as neither of two"] = new(
            Heeds, null, "a",
            "CREATE TABLE dbo.a (v int NOT NULL);", "CREATE TABLE dbo.b (v varchar(5) NOT NULL);", "INSERT dbo.b VALUES ('a');", "CREATE SYNONYM dbo.cafe FOR dbo.a;", "CREATE SYNONYM dbo.[Café] FOR dbo.b;",
            "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.[Cafe];"),
        ["a sequence named as neither of two"] = new(
            Heeds, null, "3000000000",
            "CREATE SEQUENCE dbo.cafe AS int START WITH 1;", "CREATE SEQUENCE dbo.[Café] AS bigint START WITH 3000000000;", "CREATE PROCEDURE dbo.p AS SELECT NEXT VALUE FOR dbo.[Cafe] AS v;"),
        ["a type named as neither of two"] = new(
            Heeds, null, "a",
            "CREATE TYPE dbo.cafe FROM int NOT NULL;", "CREATE TYPE dbo.[Café] FROM varchar(5) NOT NULL;", "CREATE TABLE dbo.t (v dbo.[Cafe] NOT NULL);", "INSERT dbo.t VALUES ('a');",
            "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.t;"),
        ["a table type named as neither of two"] = new(
            Heeds, null, "a",
            "CREATE TYPE dbo.cafe AS TABLE (v int NOT NULL);", "CREATE TYPE dbo.[Café] AS TABLE (v varchar(5) NOT NULL);",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; DECLARE @t dbo.[Cafe]; INSERT @t VALUES ('a'); SELECT v FROM @t;"),
        ["a check of a column named as neither of two"] = new(
            Heeds, null, "zz",
            "CREATE TABLE dbo.t (cafe varchar(5) NOT NULL, [Café] varchar(5) NOT NULL, CHECK ([Cafe] IN ('a','b')));", "INSERT dbo.t VALUES ('zz', 'a');", "CREATE PROCEDURE dbo.p AS SELECT cafe AS v FROM dbo.t;"),
        ["a key of a column named as neither of two"] = new(
            Heeds, null, "1, 2",
            "CREATE TABLE dbo.t (cafe int NOT NULL, [Café] int NOT NULL, UNIQUE ([Cafe]));", "INSERT dbo.t VALUES (1, 1), (1, 2);",
            "CREATE PROCEDURE dbo.p AS SELECT [Café] AS v FROM dbo.t WHERE cafe = 1 ORDER BY [Café];"),
        ["a column of an INSERT's list named as neither of two"] = new(
            Heeds, null, "NULL",
            "CREATE TABLE dbo.t (cafe int NULL, [Café] int NULL);", "CREATE PROCEDURE dbo.p AS INSERT dbo.t ([Cafe]) OUTPUT inserted.cafe AS v VALUES (1);"),
        ["an argument named as neither of two parameters"] = new(
            Heeds, null, "NULL",
            "CREATE PROCEDURE dbo.q @cafe int = NULL, @Café int = NULL AS SELECT @cafe AS v;", "CREATE PROCEDURE dbo.p AS EXEC dbo.q @Cafe = 1;"),
        ["a trigger on a table named as neither of two"] = new(
            Heeds, null, "NULL",
            "CREATE TABLE dbo.cafe (v int NOT NULL);", "CREATE TABLE dbo.[Café] (v int NOT NULL);", "CREATE TRIGGER dbo.tr ON dbo.[Cafe] AFTER INSERT AS SELECT CAST(NULL AS int) AS v;",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; INSERT dbo.[Café] VALUES (1); SELECT 1 AS v;"),
        ["a trigger that a foreign key to a table named as neither of two fires"] = new(
            Heeds, null, "NULL",
            "CREATE TABLE dbo.cafe (v int NOT NULL PRIMARY KEY);", "CREATE TABLE dbo.[Café] (v int NOT NULL PRIMARY KEY);",
            "CREATE TABLE dbo.t (v int NOT NULL REFERENCES dbo.[Cafe] ON DELETE CASCADE);", "INSERT dbo.[Café] VALUES (1); INSERT dbo.t VALUES (1);",
            "CREATE TRIGGER dbo.tr ON dbo.t AFTER DELETE AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; DELETE dbo.[Café] WHERE v = 1; SELECT 1 AS v;"),
        ["a table named as neither of two, the second made in a string"] = new(
            Heeds, null, "a",
            "CREATE TABLE dbo.cafe (v int NOT NULL);", "EXEC('CREATE TABLE dbo.[Café] (v varchar(5) NOT NULL)');", "INSERT dbo.cafe VALUES (1); INSERT dbo.[Café] VALUES ('a');", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.[Cafe];"),
        ["a table named as neither of two, the second made by SELECT INTO"] = new(
            Heeds, null, "a",
            "CREATE TABLE dbo.cafe (v int NOT NULL);", "SELECT CAST('a' AS varchar(5)) AS v INTO dbo.[Café];", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.[Cafe];"),
        ["a table named as neither of two, the second made under a condition"] = new(
            Heeds, null, "a",
            "CREATE TABLE dbo.cafe (v int NOT NULL);", "IF OBJECT_ID('dbo.[Café]') IS NULL CREATE TABLE dbo.[Café] (v varchar(5) NOT NULL);", "INSERT dbo.[Café] VALUES ('a');", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.[Cafe];"),
        ["a view named as neither of two, the second made in a string"] = new(
            Heeds, null, "a",
            "CREATE VIEW dbo.cafe AS SELECT 1 AS v;", "EXEC('CREATE VIEW dbo.[Café] AS SELECT ''a'' AS v');", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.[Cafe];"),
        ["a type named as neither of two, the second made in a string"] = new(
            Heeds, null, "a",
            "CREATE TYPE dbo.cafe FROM int NOT NULL;", "EXEC('CREATE TYPE dbo.[Café] FROM varchar(5) NOT NULL');", "CREATE PROCEDURE dbo.p AS DECLARE @v dbo.[Cafe] = 'a'; SELECT @v AS v;"),
        ["a table beside one of a name that may meet its own, each written exactly"] = new(
            Heeds, null, "1",
            "CREATE TABLE dbo.cafe (v int NOT NULL);", "CREATE TABLE dbo.[Café] (v varchar(5) NOT NULL);", "INSERT dbo.cafe VALUES (1); INSERT dbo.[Café] VALUES ('a');",
            "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.cafe;"),
    };
}
