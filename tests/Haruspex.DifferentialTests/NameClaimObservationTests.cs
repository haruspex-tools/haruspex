using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;
using Microsoft.Data.SqlClient;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Claims that rest on which name another one is: what a procedure returns in a database of each collation, beside what haruspex says
/// of it. Each was claimed wrongly while names were compared by a rule of their own. Observed on SQL Server 2025.
/// </summary>
public partial class NameClaimObservationTests(SqlServerFixture server)
{
    private const string Catalog = "SQL_Latin1_General_CP1_CI_AS";

    /// <summary>The batches that make the database, its rows' too, and then the procedure <c>dbo.p</c>.</summary>
    private sealed record Case(string Collation, string? Catalog, string Returned, params string[] Batches);

    private static readonly Dictionary<string, Case> Cases = new(StringComparer.Ordinal)
    {
        ["an outer column, where the catalog ignores case"] = new(
            "Latin1_General_100_CS_AS", Catalog, "NULL",
            "CREATE TABLE dbo.a (V int NOT NULL);", "CREATE TABLE dbo.b (v int NULL);", "INSERT dbo.a VALUES (1); INSERT dbo.b VALUES (NULL);",
            "CREATE PROCEDURE dbo.p AS SELECT x.r FROM dbo.a CROSS APPLY (SELECT V AS r FROM dbo.b) AS x;"),
        ["an outer column, where the catalog heeds accents"] = new(
            "Latin1_General_100_CI_AI", Catalog, "NULL",
            "CREATE TABLE dbo.a (café int NULL);", "CREATE TABLE dbo.b (cafe int NOT NULL);", "INSERT dbo.a VALUES (NULL); INSERT dbo.b VALUES (1);",
            "CREATE PROCEDURE dbo.p AS SELECT x.r FROM dbo.a CROSS APPLY (SELECT café AS r FROM dbo.b) AS x;"),

        // The server's collation tells the two apart, so the UPDATE runs and the SELECT after it too.
        ["two columns of a temporary table set together, by an accent"] = new(
            "Latin1_General_100_CI_AI", null, "2",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; CREATE TABLE #t (cafe int NULL, [café] int NULL); INSERT #t VALUES (0, 0); UPDATE #t SET cafe = 1, [café] = 2; SELECT [café] AS v FROM #t;"),

        // OPENJSON accepts two columns of one name, and gives the first.
        ["a column of OPENJSON after one of its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "xy",
            "CREATE PROCEDURE dbo.p AS SELECT r.[café] AS v FROM OPENJSON(N'{\"a\":\"xy\",\"b\":1}') WITH (cafe varchar(5) '$.a', [café] int '$.b') AS r;"),
        ["a column of OPENJSON after one of its name in another case"] = new(
            "Latin1_General_100_CS_AS", Catalog, "xy",
            "CREATE PROCEDURE dbo.p AS SELECT r.A AS v FROM OPENJSON(N'{\"a\":\"xy\",\"b\":1}') WITH (a varchar(5) '$.a', A int '$.b') AS r;"),

        ["a check disabled by its name and a space"] = new(
            "Latin1_General_100_CI_AS", null, "zz",
            Checked("t", "ck"), "ALTER TABLE dbo.t NOCHECK CONSTRAINT [ck ];", "INSERT dbo.t VALUES (1, 'zz');", ReadsK("t")),
        ["a check disabled by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "zz",
            Checked("t", "cafe"), "ALTER TABLE dbo.t NOCHECK CONSTRAINT [café];", "INSERT dbo.t VALUES (1, 'zz');", ReadsK("t")),
        ["another check validated, by case"] = new(
            "Latin1_General_100_CS_AS", null, "zz",
            "CREATE TABLE dbo.t (id int NOT NULL CONSTRAINT CK CHECK (id > 0), k varchar(5) NOT NULL CONSTRAINT ck CHECK (k IN ('a','b')));",
            "ALTER TABLE dbo.t NOCHECK CONSTRAINT ck; INSERT dbo.t VALUES (1, 'zz'); ALTER TABLE dbo.t WITH CHECK CHECK CONSTRAINT CK;", ReadsK("t")),
        ["a check disabled on its table, named with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "zz",
            Checked("cafe", "ck"), "ALTER TABLE dbo.[café] NOCHECK CONSTRAINT ck;", "INSERT dbo.cafe VALUES (1, 'zz');", ReadsK("cafe")),
        ["a check disabled on its table, named with a sharp s"] = new(
            "Latin1_General_100_CI_AS", null, "zz",
            Checked("strasse", "ck"), "ALTER TABLE dbo.[straße] NOCHECK CONSTRAINT ck;", "INSERT dbo.strasse VALUES (1, 'zz');", ReadsK("strasse")),
        ["a check disabled on its table, in a schema named with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "zz",
            "CREATE SCHEMA cafe;", "CREATE TABLE cafe.t (id int NOT NULL, k varchar(5) NOT NULL CONSTRAINT ck CHECK (k IN ('a','b')));", "ALTER TABLE [café].t NOCHECK CONSTRAINT ck;",
            "INSERT cafe.t VALUES (1, 'zz');", "CREATE PROCEDURE dbo.p AS SELECT k FROM cafe.t;"),
        ["a key disabled by its name and a space"] = new(
            "Latin1_General_100_CI_AS", null, "1, 2",
            "CREATE TABLE dbo.t (id int NOT NULL CONSTRAINT uq UNIQUE, v int NOT NULL);", "ALTER INDEX [uq ] ON dbo.t DISABLE;", "INSERT dbo.t VALUES (1, 1), (1, 2);",
            "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.t WHERE id = 1 ORDER BY v;"),
        ["a mask added by a column's name and a space"] = new(
            "Latin1_General_100_CI_AS", null, "xxxx",
            "CREATE TABLE dbo.t (id int NOT NULL, card char(8) NOT NULL);", "ALTER TABLE dbo.t ALTER COLUMN [card ] ADD MASKED WITH (FUNCTION = 'default()');", "INSERT dbo.t VALUES (1, 'abcdefgh');",
            "CREATE USER low WITHOUT LOGIN; GRANT SELECT ON dbo.t TO low;", "CREATE PROCEDURE dbo.p AS EXECUTE AS USER = 'low'; SELECT card FROM dbo.t; REVERT;"),
        ["a mask read by a function, by its table's name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "xxxx",
            "CREATE TABLE dbo.cafe (id int NOT NULL, card char(8) MASKED WITH (FUNCTION = 'default()') NOT NULL);", "INSERT dbo.cafe VALUES (1, 'abcdefgh');",
            "CREATE FUNCTION dbo.f() RETURNS char(8) AS BEGIN RETURN (SELECT TOP (1) card FROM dbo.[café]) END;",
            "CREATE USER low WITHOUT LOGIN; GRANT EXECUTE ON dbo.f TO low; GRANT SELECT ON dbo.cafe TO low;", "CREATE PROCEDURE dbo.p AS EXECUTE AS USER = 'low'; SELECT dbo.f() AS v; REVERT;"),
        ["a column altered on its table, named with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE TABLE dbo.cafe (v int NOT NULL);", "ALTER TABLE dbo.[café] ALTER COLUMN v int NULL;", "INSERT dbo.cafe VALUES (NULL);", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.cafe;"),
        ["a procedure altered by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE PROCEDURE dbo.cafe AS SELECT 1 AS v;", "ALTER PROCEDURE dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS EXEC dbo.cafe;"),
        ["a procedure created or altered by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE PROCEDURE dbo.cafe AS SELECT 1 AS v;", "CREATE OR ALTER PROCEDURE dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS EXEC dbo.cafe;"),
        ["a function altered by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE FUNCTION dbo.cafe() RETURNS TABLE AS RETURN SELECT 1 AS v;", "ALTER FUNCTION dbo.[café]() RETURNS TABLE AS RETURN SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.cafe();"),
        ["a view altered by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE VIEW dbo.cafe AS SELECT 1 AS v;", "ALTER VIEW dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.cafe;"),
        ["a procedure dropped and created again by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE PROCEDURE dbo.cafe AS SELECT 1 AS v;", "DROP PROCEDURE dbo.[café];", "CREATE PROCEDURE dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS EXEC dbo.cafe;"),
        ["a procedure dropped and created again by its name with a sharp s"] = new(
            "Latin1_General_100_CI_AS", null, "NULL",
            "CREATE PROCEDURE dbo.strasse AS SELECT 1 AS v;", "DROP PROCEDURE dbo.[straße];", "CREATE PROCEDURE dbo.[straße] AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS EXEC dbo.strasse;"),
        ["a procedure renamed, and created again by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE PROCEDURE dbo.cafe AS SELECT 1 AS v;", "EXEC sp_rename 'dbo.cafe', 'old';", "CREATE PROCEDURE dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS EXEC dbo.cafe;"),
        ["a function dropped and created again by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE FUNCTION dbo.cafe() RETURNS TABLE AS RETURN SELECT 1 AS v;", "DROP FUNCTION dbo.[café];", "CREATE FUNCTION dbo.[café]() RETURNS TABLE AS RETURN SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.cafe();"),
        ["a view dropped and created again by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE VIEW dbo.cafe AS SELECT 1 AS v;", "DROP VIEW dbo.[café];", "CREATE VIEW dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.cafe;"),
        ["a view dropped and created again in dynamic SQL by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE VIEW dbo.cafe AS SELECT 1 AS v;", "DROP VIEW dbo.[café]; EXEC ('CREATE VIEW dbo.[café] AS SELECT CAST(NULL AS int) AS v');", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.cafe;"),
        ["a view dropped in dynamic SQL without its schema, and created again by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE VIEW dbo.cafe AS SELECT 1 AS v;", "EXEC ('DROP VIEW [café]');", "CREATE VIEW dbo.[café] AS SELECT CAST(NULL AS int) AS v;", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.cafe;"),
        ["a view dropped, and created again in dynamic SQL without its schema by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE VIEW dbo.cafe AS SELECT 1 AS v;", "DROP VIEW dbo.[café]; EXEC ('CREATE VIEW [café] AS SELECT CAST(NULL AS int) AS v');", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.cafe;"),
        ["a table dropped and created again by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE TABLE dbo.cafe (v int NOT NULL);", "DROP TABLE dbo.[café];", "CREATE TABLE dbo.[café] (v int NULL);", "INSERT dbo.cafe VALUES (NULL);", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.cafe;"),
        ["a synonym dropped and created again by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE TABLE dbo.a (v int NOT NULL);", "CREATE TABLE dbo.b (v int NULL);", "INSERT dbo.b VALUES (NULL);", "CREATE SYNONYM dbo.cafe FOR dbo.a;", "DROP SYNONYM dbo.[café];", "CREATE SYNONYM dbo.[café] FOR dbo.b;", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.cafe;"),
        ["a synonym dropped, and created again under a condition by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE TABLE dbo.a (v int NOT NULL);", "CREATE TABLE dbo.b (v int NULL);", "INSERT dbo.b VALUES (NULL);", "CREATE SYNONYM dbo.cafe FOR dbo.a;", "DROP SYNONYM dbo.[café]; IF 1 = 1 CREATE SYNONYM dbo.[café] FOR dbo.b;", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.cafe;"),
        ["a type dropped and created again by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE TYPE dbo.cafe AS TABLE (v int NOT NULL);", "DROP TYPE dbo.[café];", "CREATE TYPE dbo.[café] AS TABLE (v int NULL);", "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; DECLARE @t dbo.cafe; INSERT @t VALUES (NULL); SELECT v FROM @t;"),
        ["an XML schema collection dropped and created again by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE XML SCHEMA COLLECTION dbo.cafe AS N'<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"><xs:element name=\"r\"><xs:complexType><xs:sequence><xs:element name=\"c\" type=\"xs:int\"/></xs:sequence></xs:complexType></xs:element></xs:schema>';",
            "DROP XML SCHEMA COLLECTION dbo.[café];",
            "CREATE XML SCHEMA COLLECTION dbo.[café] AS N'<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"><xs:element name=\"r\"><xs:complexType><xs:sequence><xs:element name=\"c\" type=\"xs:int\" minOccurs=\"0\"/></xs:sequence></xs:complexType></xs:element></xs:schema>';",
            "CREATE TABLE dbo.t (doc xml(DOCUMENT dbo.cafe) NOT NULL);", "INSERT dbo.t VALUES (N'<r/>');", "CREATE PROCEDURE dbo.p AS SELECT doc.value('(/r/c)[1]', 'int') AS v FROM dbo.t;"),
        ["a sequence dropped and created again by its name with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "3000000000",
            "CREATE SEQUENCE dbo.cafe AS int;", "DROP SEQUENCE dbo.[café];", "CREATE SEQUENCE dbo.[café] AS bigint START WITH 3000000000;", "CREATE PROCEDURE dbo.p AS SELECT NEXT VALUE FOR dbo.cafe AS v;"),
        ["a trigger on its table, named with an accent"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE TABLE dbo.cafe (v int NOT NULL);", "CREATE TRIGGER dbo.tr ON dbo.[café] AFTER INSERT AS SELECT CAST(NULL AS int) AS v;",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; INSERT dbo.cafe VALUES (1); SELECT 1 AS v;"),
        ["a table written by its name with an accent, whose trigger selects"] = new(
            "Latin1_General_100_CI_AI", null, "NULL",
            "CREATE TABLE dbo.cafe (v int NOT NULL);", "CREATE TRIGGER dbo.tr ON dbo.cafe AFTER INSERT AS SELECT CAST(NULL AS int) AS v;",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; INSERT dbo.[café] VALUES (1); SELECT 1 AS v;"),
        ["a window beside another by case"] = new(
            "Latin1_General_100_CS_AS", null, "NULL",
            "CREATE TABLE dbo.t (id int NOT NULL, v int NOT NULL);", "INSERT dbo.t VALUES (1, 1);",
            "CREATE PROCEDURE dbo.p AS SELECT MAX(v) OVER W AS v FROM dbo.t WINDOW w AS (ORDER BY id), W AS (ORDER BY id ROWS BETWEEN 1 PRECEDING AND 1 PRECEDING);"),
        ["a column of a PIVOT beside another by case"] = new(
            "Latin1_General_100_CS_AS", null, "NULL",
            "CREATE PROCEDURE dbo.p AS SELECT p.Q AS v FROM (SELECT 'q' AS k, 5 AS n) AS x PIVOT (MAX(n) FOR k IN (q, Q)) AS p;"),
        ["a column of an UNPIVOT beside another by case"] = new(
            "Latin1_General_100_CS_AS", null, "1",
            "CREATE PROCEDURE dbo.p AS SELECT u.V FROM (SELECT 1 AS a, 2 AS b) AS x UNPIVOT (V FOR v IN (a)) AS u;"),
        ["a variable set by another spelling, with a sharp s"] = new(
            "Latin1_General_100_CI_AS", null, "NULL",
            "CREATE PROCEDURE dbo.p AS DECLARE @strasse int = 1; SET @straße = NULL; SELECT @strasse AS v;"),
        ["a variable set by another spelling, full width"] = new(
            "Latin1_General_100_CI_AS", null, "NULL",
            "CREATE PROCEDURE dbo.p AS DECLARE @card int = 1; SET @ｃard = NULL; SELECT @card AS v;"),
        ["a variable another procedure sets, by another spelling"] = new(
            "Latin1_General_100_CI_AS", null, "NULL",
            "CREATE PROCEDURE dbo.q @x int OUTPUT AS SET @x = NULL;",
            "CREATE PROCEDURE dbo.p AS DECLARE @strasse int = 1; EXEC dbo.q @x = @straße OUTPUT; SELECT @strasse AS v;"),
        ["a table variable changed by another spelling"] = new(
            "Latin1_General_100_CI_AS", null, "NULL",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; DECLARE @strasse TABLE (v int NULL); INSERT @strasse VALUES (1); UPDATE @straße SET v = NULL; SELECT v FROM @strasse;"),
        ["a column of a table variable changed by another spelling"] = new(
            "Latin1_General_100_CI_AS", null, "NULL",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; DECLARE @t TABLE (strasse int NULL); INSERT @t VALUES (1); UPDATE @t SET [straße] = NULL; SELECT strasse AS v FROM @t;"),
        ["a temporary table changed by another spelling"] = new(
            "Latin1_General_100_CI_AS", null, "NULL",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; CREATE TABLE #strasse (v int NULL); INSERT #strasse VALUES (1); UPDATE [#straße] SET v = NULL; SELECT v FROM #strasse;"),
        ["a column of a temporary table changed by another spelling"] = new(
            "Latin1_General_100_CI_AS", null, "NULL",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; CREATE TABLE #t (strasse int NULL); INSERT #t VALUES (1); UPDATE #t SET [straße] = NULL; SELECT strasse AS v FROM #t;"),
        ["a temporary table another procedure changes, by another spelling"] = new(
            "Latin1_General_100_CI_AS", null, "NULL",
            "CREATE PROCEDURE dbo.q AS UPDATE [#straße] SET v = NULL;",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; CREATE TABLE #strasse (v int NULL); INSERT #strasse VALUES (1); EXEC dbo.q; SELECT v FROM #strasse;"),
        ["a temporary table a trigger changes, by another spelling"] = new(
            "Latin1_General_100_CI_AS", null, "NULL",
            "CREATE TABLE dbo.t (v int NOT NULL);",
            "CREATE TRIGGER dbo.tr ON dbo.t AFTER INSERT AS UPDATE [#straße] SET v = NULL;",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; CREATE TABLE #strasse (v int NULL); INSERT #strasse VALUES (1); INSERT dbo.t VALUES (1); SELECT v FROM #strasse;"),
        ["a temporary table's key disabled by another spelling"] = new(
            "Latin1_General_100_CI_AS", null, "1, 2",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; CREATE TABLE #t (id int NOT NULL, v int NOT NULL); CREATE UNIQUE INDEX strasse ON #t (id); ALTER INDEX [straße] ON #t DISABLE; INSERT #t VALUES (1, 1), (1, 2); SELECT v FROM #t WHERE id = 1 ORDER BY v;"),
        ["a temporary table's key dropped by another spelling"] = new(
            "Latin1_General_100_CI_AS", null, "1, 2",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; CREATE TABLE #t (id int NOT NULL, v int NOT NULL); CREATE UNIQUE INDEX strasse ON #t (id); DROP INDEX [straße] ON #t; INSERT #t VALUES (1, 1), (1, 2); SELECT v FROM #t WHERE id = 1 ORDER BY v;"),
        ["a temporary table's constraint dropped by another spelling"] = new(
            "Latin1_General_100_CI_AS", null, "1, 2",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; CREATE TABLE #t (id int NOT NULL CONSTRAINT strasse UNIQUE, v int NOT NULL); ALTER TABLE #t DROP CONSTRAINT [straße]; INSERT #t VALUES (1, 1), (1, 2); SELECT v FROM #t WHERE id = 1 ORDER BY v;"),
        ["a temporary table's column dropped by another spelling"] = new(
            "Latin1_General_100_CI_AS", null, "NULL",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; CREATE TABLE #t (strasse int NOT NULL, v int NULL); INSERT #t VALUES (1, NULL); ALTER TABLE #t DROP COLUMN [straße]; SELECT * FROM #t;"),
        ["a temporary table's column altered by another spelling"] = new(
            "Latin1_General_100_CI_AS", null, "NULL",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; CREATE TABLE #t (strasse int NOT NULL); ALTER TABLE #t ALTER COLUMN [straße] int NULL; INSERT #t VALUES (NULL); SELECT strasse AS v FROM #t;"),
        ["a temporary table's check disabled by another spelling"] = new(
            "Latin1_General_100_CI_AS", null, "zz",
            "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; CREATE TABLE #t (k varchar(5) NOT NULL CONSTRAINT strasse CHECK (k IN ('a','b'))); ALTER TABLE #t NOCHECK CONSTRAINT [straße]; INSERT #t VALUES ('zz'); SELECT k FROM #t;"),
    };

    private static string Checked(string table, string check) => $"CREATE TABLE dbo.{table} (id int NOT NULL, k varchar(5) NOT NULL CONSTRAINT {check} CHECK (k IN ('a','b')));";

    private static string ReadsK(string table) => $"CREATE PROCEDURE dbo.p AS SELECT k FROM dbo.{table};";

    public static TheoryData<string> Names => [.. Cases.Keys, .. Meeting.Keys, .. InSchemas.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task What_is_said_of_a_procedure_holds_of_what_it_returns(string name)
    {
        var token = TestContext.Current.CancellationToken;
        var (collation, catalog, returned, batches) = Cases.GetValueOrDefault(name) ?? Meeting.GetValueOrDefault(name) ?? InSchemas[name];
        await using var scratch = await server.ScratchAsync(collation, catalog);
        foreach (var batch in batches)
            await scratch.ExecuteAsync(batch, token);
        await using var connection = await scratch.OpenAsync(token);
        await using var command = new SqlCommand("EXEC dbo.p;", connection);
        await using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<string>();
        while (await reader.ReadAsync(token))
            rows.Add(await reader.IsDBNullAsync(0, token) ? "NULL" : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);
        Assert.Equal(returned, string.Join(", ", rows));

        // Both with the catalog's collation declared and without, which is all a folder of scripts says.
        foreach (var said in new[] { catalog ?? "DATABASE_DEFAULT", null })
        {
            var scripts = batches.Where(b => !b.StartsWith("INSERT", StringComparison.Ordinal)).Select((b, i) => ($"{i.ToString("00", CultureInfo.InvariantCulture)}.sql", b));
            var document = InferProcedure.InferUnder(collation, said, "dbo.p", [.. scripts]);
            Assert.Null(Broken(document, rows));
        }
    }

    /// <summary>The claim the rows break, or null when each holds: the count of rows, and the field's nullability, type where it is <c>int</c>, length and values.</summary>
    private static string? Broken(IrDocument document, List<string> rows)
    {
        var results = document.Objects.Single(o => o.ToString().Contains("dbo.p", StringComparison.Ordinal)).Results;
        if (results is [] && rows.Count > 0)
            return $"no result, of {rows.Count.ToString(CultureInfo.InvariantCulture)} rows";
        if (results is not [var result, ..])
            return null;
        if (result.Cardinality is IrCardinality.One or IrCardinality.AtMostOne && rows.Count > 1)
            return $"{result.Cardinality} row, of {rows.Count.ToString(CultureInfo.InvariantCulture)}";
        if (result.Cardinality is IrCardinality.One && rows.Count == 0)
            return "one row, of none";
        if (result.Type is IrUnknownType or IrArray { Items: IrUnknownType })
            return null;
        var field = Fields(document)[0];
        if (!field.Nullable && rows.Contains("NULL"))
            return "never NULL";
        if (field.Type is not IrScalar scalar)
            return null;
        var values = rows.Where(r => r != "NULL").ToList();
        if (scalar.Sql == "int" && values.Find(v => !int.TryParse(v, CultureInfo.InvariantCulture, out _)) is { } large)
            return $"an int, of {large}";
        if (scalar.Facets?.Values is { } set && values.Find(v => !set.Items.Any(i => i.Text == v)) is { } other)
            return $"a set of values without {other}";
        return scalar.Facets?.Length is { IsFixed: true, Value: var length } && values.Find(v => v.Length != length) is { } shorter ? $"{length} characters, of {shorter}" : null;
    }
}
