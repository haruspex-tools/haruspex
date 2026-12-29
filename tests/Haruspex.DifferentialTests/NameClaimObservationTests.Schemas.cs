namespace Haruspex.DifferentialTests;

/// <summary>What a <c>CREATE SCHEMA</c> makes, and by which name (<c>SchemaElements</c>).</summary>
public partial class NameClaimObservationTests
{
    private const string Heedless = "Latin1_General_100_CI_AS";

    /// <summary>In each a reading that puts the statement's own table or view in <c>dbo</c>, or passes it over, claims an <c>int</c> or a value that is never NULL.</summary>
    private static readonly Dictionary<string, Case> InSchemas = new(StringComparer.Ordinal)
    {
        ["a table that a schema's statement makes, read from that schema"] = new(
            Heedless, null, "a",
            "CREATE TABLE dbo.t (v int NOT NULL);", "CREATE SCHEMA x CREATE TABLE t (v varchar(5) NOT NULL);", "INSERT x.t VALUES ('a');", "CREATE PROCEDURE x.q AS SELECT v FROM t;", "CREATE PROCEDURE dbo.p AS EXEC x.q;"),
        ["a view that a schema's statement makes, read from that schema"] = new(
            Heedless, null, "a",
            "CREATE VIEW dbo.w AS SELECT 1 AS v;", "CREATE SCHEMA x CREATE VIEW w AS SELECT 'a' AS v;", "CREATE PROCEDURE x.q AS SELECT v FROM w;", "CREATE PROCEDURE dbo.p AS EXEC x.q;"),
        ["a view of a table that the same statement makes after it"] = new(
            Heedless, null, "a",
            "CREATE TABLE dbo.t (v int NOT NULL);", "CREATE SCHEMA x CREATE VIEW w AS SELECT v FROM t CREATE TABLE t (v varchar(5) NOT NULL);", "INSERT x.t VALUES ('a');", "CREATE PROCEDURE dbo.p AS SELECT v FROM x.w;"),
        ["a table that a schema's statement makes in a string"] = new(
            Heedless, null, "a",
            "CREATE TABLE dbo.t (v int NOT NULL);", "EXEC('CREATE SCHEMA x CREATE TABLE t (v varchar(5) NOT NULL)');", "INSERT x.t VALUES ('a');", "CREATE PROCEDURE x.q AS SELECT v FROM t;", "CREATE PROCEDURE dbo.p AS EXEC x.q;"),
        ["a view that a schema's statement makes in a string"] = new(
            Heedless, null, "a",
            "CREATE VIEW dbo.w AS SELECT 1 AS v;", "EXEC('CREATE SCHEMA x CREATE VIEW w AS SELECT ''a'' AS v');", "CREATE PROCEDURE x.q AS SELECT v FROM w;", "CREATE PROCEDURE dbo.p AS EXEC x.q;"),
        ["a table that a schema's statement makes in dbo"] = new(
            Heedless, null, "a",
            "CREATE SCHEMA x CREATE TABLE dbo.t (v varchar(5) NOT NULL);", "INSERT dbo.t VALUES ('a');", "CREATE PROCEDURE x.q AS SELECT v FROM t;", "CREATE PROCEDURE dbo.p AS EXEC x.q;"),
        ["a table made by a schema's statement that names only its owner"] = new(
            Heedless, null, "a",
            "CREATE USER u WITHOUT LOGIN;", "CREATE SCHEMA AUTHORIZATION u CREATE TABLE t (v varchar(5) NOT NULL);", "INSERT dbo.t VALUES ('a');", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.t;"),
        ["a trigger that a foreign key in a schema's statement fires"] = new(
            Heedless, null, "NULL",
            "CREATE TABLE dbo.k (i int NOT NULL PRIMARY KEY);", "CREATE SCHEMA x CREATE TABLE t (i int NOT NULL REFERENCES k ON DELETE CASCADE) CREATE TABLE k (i int NOT NULL PRIMARY KEY);", "INSERT x.k VALUES (1); INSERT x.t VALUES (1);", "CREATE TRIGGER x.tr ON x.t AFTER DELETE AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; DELETE x.k WHERE i = 1; SELECT 1 AS v;"),
        ["a trigger that a foreign key in a schema's statement to a table of dbo fires"] = new(
            Heedless, null, "NULL",
            "CREATE TABLE dbo.k (i int NOT NULL PRIMARY KEY);", "CREATE SCHEMA x CREATE TABLE t (i int NOT NULL REFERENCES k ON DELETE CASCADE);", "INSERT dbo.k VALUES (1); INSERT x.t VALUES (1);", "CREATE TRIGGER x.tr ON x.t AFTER DELETE AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; DELETE dbo.k WHERE i = 1; SELECT 1 AS v;"),
        ["a trigger fired through a key to the statement's own table, made with its schema"] = new(
            Heedless, null, "NULL",
            "CREATE TABLE dbo.k (i int NOT NULL PRIMARY KEY);", "CREATE SCHEMA x CREATE TABLE t (i int NOT NULL REFERENCES k ON DELETE CASCADE) CREATE TABLE x.k (i int NOT NULL PRIMARY KEY);", "INSERT x.k VALUES (1); INSERT x.t VALUES (1);", "CREATE TRIGGER x.tr ON x.t AFTER DELETE AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; DELETE x.k WHERE i = 1; SELECT 1 AS v;"),
        ["a trigger fired through a key to the statement's own table by its name with an accent"] = new(
            Heeds, null, "NULL",
            "CREATE TABLE dbo.[e] (i int NOT NULL PRIMARY KEY);", "CREATE SCHEMA x CREATE TABLE t (i int NOT NULL REFERENCES [e] ON DELETE CASCADE) CREATE TABLE [é] (i int NOT NULL PRIMARY KEY);", "INSERT x.[é] VALUES (1); INSERT x.t VALUES (1);", "CREATE TRIGGER x.tr ON x.t AFTER DELETE AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; DELETE x.[é] WHERE i = 1; SELECT 1 AS v;"),
        ["a trigger fired through a key to the statement's own table by its name with a sharp s"] = new(
            Heedless, null, "NULL",
            "CREATE TABLE dbo.[ss] (i int NOT NULL PRIMARY KEY);", "CREATE SCHEMA x CREATE TABLE t (i int NOT NULL REFERENCES [ss] ON DELETE CASCADE) CREATE TABLE [ß] (i int NOT NULL PRIMARY KEY);", "INSERT x.[ß] VALUES (1); INSERT x.t VALUES (1);", "CREATE TRIGGER x.tr ON x.t AFTER DELETE AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; DELETE x.[ß] WHERE i = 1; SELECT 1 AS v;"),
        ["a trigger fired through a key to a table of dbo, whose name is the statement's own table's in another case"] = new(
            Heeds, null, "NULL",
            "CREATE TABLE dbo.K (i int NOT NULL PRIMARY KEY);", "CREATE SCHEMA x CREATE TABLE t (i int NOT NULL REFERENCES K ON DELETE CASCADE) CREATE TABLE k (i int NOT NULL PRIMARY KEY);", "INSERT dbo.K VALUES (1); INSERT x.t VALUES (1);", "CREATE TRIGGER x.tr ON x.t AFTER DELETE AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; DELETE dbo.K WHERE i = 1; SELECT 1 AS v;"),
        ["a table made by the statement of a schema named as neither of two"] = new(
            Heeds, null, "a",
            "CREATE SCHEMA cafe;", "CREATE TABLE cafe.t (v int NOT NULL);", "CREATE SCHEMA [Café] CREATE TABLE t (v varchar(5) NOT NULL);", "INSERT [Café].t VALUES ('a');", "CREATE PROCEDURE dbo.p AS SELECT v FROM [Cafe].t;"),
        ["a view made by the statement of a schema named as neither of two"] = new(
            Heeds, null, "a",
            "CREATE SCHEMA cafe;", "CREATE VIEW cafe.w AS SELECT 1 AS v;", "CREATE SCHEMA [Café] CREATE VIEW w AS SELECT 'a' AS v;", "CREATE PROCEDURE dbo.p AS SELECT v FROM [Cafe].w;"),
    };
}
