namespace Haruspex.TestSupport;

/// <summary>The databases of <see cref="RenameCase"/>, by what each shows.</summary>
public static class RenameCases
{
    private const string Plant = "CREATE TABLE dbo.plant (id int NOT NULL, height int NOT NULL, label varchar(20) NULL);";
    private const string PlantRow = "INSERT dbo.plant VALUES (1, 5, NULL);";
    private const string Keyed = "CREATE TABLE dbo.plant (id int NOT NULL, v int NOT NULL);";
    private const string Unique = "CREATE UNIQUE INDEX ux ON dbo.plant (id);";
    private const string TwoOfOneKey = "INSERT dbo.plant VALUES (1, 2), (1, 3);";
    private const string ReadsAll = "CREATE PROCEDURE dbo.p AS SELECT * FROM dbo.plant;";
    private const string ReadsOne = "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.plant WHERE id = 1;";

    /// <summary>A body that renames, which runs before the reader.</summary>
    private static string Does(string sql) => $"CREATE PROCEDURE dbo.q AS {sql};";

    /// <summary>What <c>sp_rename</c> in a body renames, whatever its arguments leave out.</summary>
    private static readonly Dictionary<string, RenameCase> InBodies = new(StringComparer.Ordinal)
    {
        ["a column, by its kind"] = InBody("id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, Does("EXEC sp_rename 'dbo.plant.height', 'size', 'COLUMN'"), ReadsAll),
        ["a column, without a kind"] = InBody("id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, Does("EXEC sp_rename 'dbo.plant.height', 'size'"), ReadsAll),
        ["a column of a table without its schema, without a kind"] = InBody("id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, Does("EXEC sp_rename 'plant.height', 'size'"), ReadsAll),
        ["a column, by a null kind"] = InBody("id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, Does("EXEC sp_rename 'dbo.plant.height', 'size', NULL"), ReadsAll),
        ["a column, by INSERT … EXEC"] = InBody("id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, Does("DECLARE @said TABLE (line int); INSERT @said EXEC sp_rename 'dbo.plant.height', 'size'"), ReadsAll),
        ["a column whose name has a space"] = InBody("size: 5", "unknown", "CREATE TABLE dbo.plant ([first height] int NOT NULL);", "INSERT dbo.plant VALUES (5);", Does("EXEC sp_rename 'dbo.plant.first height', 'size', 'COLUMN'"), ReadsAll),
        ["a column of a view"] = InBody("size: 5", "unknown", Plant, PlantRow, "CREATE VIEW dbo.sight AS SELECT height FROM dbo.plant;", Does("EXEC sp_rename 'dbo.sight.height', 'size', 'COLUMN'"), "CREATE PROCEDURE dbo.p AS SELECT * FROM dbo.sight;"),
        ["a column, by names and a kind in full-width letters"] = InBody(
            "id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, Does("EXEC \uFF53\uFF50_\uFF52\uFF45\uFF4E\uFF41\uFF4D\uFF45 @\uFF4F\uFF42\uFF4A\uFF4E\uFF41\uFF4D\uFF45 = N'dbo.plant.height', @\uFF4E\uFF45\uFF57\uFF4E\uFF41\uFF4D\uFF45 = N'size', @\uFF4F\uFF42\uFF4A\uFF54\uFF59\uFF50\uFF45 = N'\uFF23\uFF2F\uFF2C\uFF35\uFF2D\uFF2E'"), ReadsAll),
        ["a column altered, by sp_executesql in full-width letters"] = InBody(
            "id: 1 | height: NULL", "id unknown, height unknown", "CREATE TABLE dbo.plant (id int NOT NULL, height int NOT NULL);",
            Does("EXEC \uFF53\uFF50_\uFF45\uFF58\uFF45\uFF43\uFF55\uFF54\uFF45\uFF53\uFF51\uFF4C @\uFF53\uFF54\uFF4D\uFF54 = N'ALTER TABLE dbo.plant ALTER COLUMN height bigint NULL; INSERT dbo.plant VALUES (1, NULL)'"), "CREATE PROCEDURE dbo.p AS SELECT id, height FROM dbo.plant;") with
        {
            Named = "ALTER TABLE",
        },
        ["an index, without a kind"] = InBody("v: 2 | v: 3", "v int", Keyed, Unique, Does("EXEC sp_rename 'dbo.plant.ux', 'ux_new'; DROP INDEX ux_new ON dbo.plant; INSERT dbo.plant VALUES (1, 2), (1, 3)"), ReadsOne),
        ["an index, by STATISTICS"] = InBody("v: 2 | v: 3", "v int", Keyed, Unique, Does("EXEC sp_rename 'dbo.plant.ux', 'ux_new', 'STATISTICS'; DROP INDEX ux_new ON dbo.plant; INSERT dbo.plant VALUES (1, 2), (1, 3)"), ReadsOne),

        // Nothing is renamed: the procedure refuses the call, and the claim stays.
        ["a name with a stray bracket"] = InBody("id: 1 | height: 5 | label: NULL", "id int, height int, label varchar(20)?", Plant, PlantRow, Does("EXEC sp_rename 'dbo.plant.hei[ght', 'size', 'COLUMN'"), ReadsAll),
        ["a kind that isn't one"] = InBody("id: 1 | height: 5 | label: NULL", "id int, height int, label varchar(20)?", Plant, PlantRow, Does("EXEC sp_rename 'dbo.plant.height', 'size', 'FIELD'"), ReadsAll),
    };

    private const string TwoTables = "CREATE TABLE dbo.plant (v int NOT NULL); CREATE TABLE dbo.shrub (v varchar(9) NULL);";
    private const string TwoTablesRow = "INSERT dbo.shrub VALUES ('x');";
    private const string SwapTables = "EXEC sp_rename 'dbo.plant', 'spare'; EXEC sp_rename 'dbo.shrub', 'plant'";
    private const string SwapModules = "EXEC sp_rename 'dbo.a', 'c'; EXEC sp_rename 'dbo.b', 'a'";
    private const string ReadsXml = "CREATE PROCEDURE dbo.p AS BEGIN DECLARE @h int; EXEC sp_xml_preparedocument @h OUTPUT, N'<r><a v=\"x\"/></r>'; SELECT v FROM OPENXML(@h, '/r/a', 1) WITH dbo.plant; EXEC sp_xml_removedocument @h; END;";
    private const string ReadsV = "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.plant;";
    private const string A = "CREATE PROCEDURE dbo.a AS SELECT 1 AS v;";
    private const string B = "CREATE PROCEDURE dbo.b AS SELECT CAST(NULL AS varchar(9)) AS w;";

    /// <summary>What a body puts in another object's place.</summary>
    private static readonly Dictionary<string, RenameCase> SwappedByBodies = new(StringComparer.Ordinal)
    {
        ["two tables"] = InBody("v: x", "v unknown", TwoTables, TwoTablesRow, Does(SwapTables), ReadsV),
        ["two procedures, called"] = InBody("w: NULL", "unknown", A, B, Does(SwapModules), "CREATE PROCEDURE dbo.p AS EXEC dbo.a;"),
        ["two procedures"] = InBody("w: NULL", "unknown", A, B, Does(SwapModules)) with { Reader = "dbo.a" },
        ["a procedure dropped, and another given its name"] = InBody("w: NULL", "unknown", A, B, Does("DROP PROCEDURE dbo.a; EXEC sp_rename 'dbo.b', 'a'")) with { Reader = "dbo.a" },
        ["a procedure dropped, and a synonym given its name"] = InBody("w: NULL", "unknown", A, B, Does("DROP PROCEDURE dbo.a; CREATE SYNONYM dbo.a FOR dbo.b")) with { Reader = "dbo.a", Named = "DROP PROCEDURE" },
        ["two procedures, by a transfer"] = InBody("w: NULL", "unknown", "CREATE SCHEMA loft;", A, "CREATE PROCEDURE loft.a AS SELECT CAST(NULL AS varchar(9)) AS w;", Does("EXEC sp_rename 'dbo.a', 'c'; ALTER SCHEMA dbo TRANSFER loft.a")) with { Reader = "dbo.a", Named = "TRANSFER" },
        ["two tables, one with a trigger that selects"] = InBody("said: fired // n: 1", "unknown", TwoTables, "CREATE TRIGGER dbo.told ON dbo.shrub AFTER INSERT AS SELECT 'fired' AS said;", Does(SwapTables), "CREATE PROCEDURE dbo.p AS BEGIN INSERT dbo.plant VALUES ('7'); SELECT 1 AS n; END;"),
        ["two tables, one with a trigger that selects, by way of a third name"] = InBody(
            "said: fired // n: 1", "unknown", TwoTables, "CREATE TRIGGER dbo.told ON dbo.plant AFTER INSERT AS SELECT 'fired' AS said;", Does(SwapTables + "; EXEC sp_rename 'dbo.spare', 'shrub'"),
            "CREATE PROCEDURE dbo.p AS BEGIN INSERT dbo.shrub VALUES (7); SELECT 1 AS n; END;"),
        ["two tables, each of which a body may give the other's name"] = InBody(
            "said: fired // n: 1", "unknown", TwoTables, "CREATE TRIGGER dbo.told ON dbo.plant AFTER INSERT AS SELECT 'fired' AS said;", Does("EXEC sp_rename 'dbo.shrub', 'spare'; EXEC sp_rename 'dbo.plant', 'shrub'"),
            "CREATE PROCEDURE dbo.r AS EXEC sp_rename 'dbo.shrub', 'plant';", "CREATE PROCEDURE dbo.p AS BEGIN INSERT dbo.shrub VALUES (7); SELECT 1 AS n; END;"),
        ["two synonyms, one of a table with a trigger that selects"] = InBody(
            "said: fired // n: 1", "unknown", TwoTables, "CREATE TRIGGER dbo.told ON dbo.shrub AFTER INSERT AS SELECT 'fired' AS said;", "CREATE SYNONYM dbo.a FOR dbo.plant; CREATE SYNONYM dbo.b FOR dbo.shrub;", Does(SwapModules),
            "CREATE PROCEDURE dbo.p AS BEGIN INSERT dbo.a VALUES ('7'); SELECT 1 AS n; END;"),
        ["two tables, and what an INSERT puts out"] = InBody("v: 7", "v unknown", TwoTables, Does(SwapTables), "CREATE PROCEDURE dbo.p AS INSERT dbo.plant OUTPUT inserted.v VALUES ('7');"),
        ["two tables, one of them the columns of WITH RESULT SETS"] = InBody("v: 7", "unknown", TwoTables, Does(SwapTables), "CREATE PROCEDURE dbo.p AS EXEC (N'SELECT 7 AS v') WITH RESULT SETS (AS OBJECT dbo.plant);"),
        ["two tables, one of them the columns of OPENXML"] = InBody("v: x", "v unknown", TwoTables, Does(SwapTables), ReadsXml),
        ["two table types, one of them the columns of WITH RESULT SETS"] = InBody("v: 7", "unknown", "CREATE TYPE dbo.t AS TABLE (v int NOT NULL);", "CREATE TYPE dbo.u AS TABLE (v varchar(9) NULL);", Does("EXEC sp_rename 'dbo.t', 'w', 'USERDATATYPE'; EXEC sp_rename 'dbo.u', 't', 'USERDATATYPE'"), "CREATE PROCEDURE dbo.p AS EXEC (N'SELECT 7 AS v') WITH RESULT SETS (AS TYPE dbo.t);"),
        ["two table types, one of them a variable's"] = InBody("v: 7", "v unknown", "CREATE TYPE dbo.t AS TABLE (v int NOT NULL);", "CREATE TYPE dbo.u AS TABLE (v varchar(9) NULL);", Does("EXEC sp_rename 'dbo.t', 'w', 'USERDATATYPE'; EXEC sp_rename 'dbo.u', 't', 'USERDATATYPE'"), "CREATE PROCEDURE dbo.p AS DECLARE @t dbo.t; INSERT @t VALUES (7); SELECT v FROM @t;") with { Named = null },

        // A name only taken away: the call fails, and returns nothing else.
        ["a procedure renamed, and nothing given its name"] = InBody("! 2812", "one of v int", A, Does("EXEC sp_rename 'dbo.a', 'c'")) with { Reader = "dbo.a" },
    };

    private const string Checked = "CREATE TABLE dbo.plant (v int NOT NULL CONSTRAINT ck CHECK (v BETWEEN 1 AND 9));";
    private const string Beyond = "INSERT dbo.plant VALUES (99);";

    /// <summary>What a database's own script renames of a table or a view: its columns, its checks and its keys.</summary>
    private static readonly Dictionary<string, RenameCase> PartsInScripts = new(StringComparer.Ordinal)
    {
        ["a column"] = new("id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, "EXEC sp_rename 'dbo.plant.height', 'size', 'COLUMN';", ReadsAll),
        ["a column, after the procedure that reads it"] = new("id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, ReadsAll, "EXEC sp_rename 'dbo.plant.height', 'size', 'COLUMN';"),
        ["a column, without a kind"] = new("id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, "EXEC sp_rename 'dbo.plant.height', 'size';", ReadsAll),
        ["a column, under IF"] = new("id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, "IF COL_LENGTH('dbo.plant', 'size') IS NULL EXEC sp_rename 'dbo.plant.height', 'size', 'COLUMN';", ReadsAll),
        ["a column, in dynamic SQL"] = new("id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, "EXEC (N'EXEC sp_rename ''dbo.plant.height'', ''size'', ''COLUMN''');", ReadsAll),
        ["a column, to a name in brackets"] = new("id: 1 | [size]: 5 | label: NULL", "unknown", Plant, PlantRow, "EXEC sp_rename 'dbo.plant.height', '[size]', 'COLUMN';", ReadsAll),
        ["a column, and what an INSERT puts out"] = new("id: 4 | size: 5 | label: NULL", "unknown", Plant, "EXEC sp_rename 'dbo.plant.height', 'size', 'COLUMN';", "CREATE PROCEDURE dbo.p AS INSERT dbo.plant (id, size) OUTPUT inserted.* VALUES (4, 5);"),
        ["a column, by a kind in full-width letters"] = new("id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, "EXEC sp_rename N'dbo.plant.height', N'size', N'\uFF23\uFF2F\uFF2C\uFF35\uFF2D\uFF2E';", ReadsAll),
        ["a column, by a kind that is refused for its accent"] = new("id: 1 | height: 5 | label: NULL", "unknown", Plant, PlantRow, "EXEC sp_rename N'dbo.plant.height', N'size', N'COL\u00DAMN';", ReadsAll),
        ["a column, by the procedure's name in full-width letters"] = new("id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, "EXEC \uFF53\uFF50_rename N'dbo.plant.height', N'size', N'COLUMN';", ReadsAll),
        ["a column, by sp_executesql in full-width letters"] = new(
            "id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, "EXEC \uFF53\uFF50_\uFF45\uFF58\uFF45\uFF43\uFF55\uFF54\uFF45\uFF53\uFF51\uFF4C N'EXEC sp_rename ''dbo.plant.height'', ''size''';", ReadsAll),
        ["a column, by a parameter that may be either"] = new(
            "id: 1 | height: 5 | label: NULL", "unknown", Plant, PlantRow, "EXEC sp_rename @\u00E9\u00E9\u00E9name = N'dbo.plant.height', @newname = N'size';", ReadsAll),
        ["a column, by a parameter's name in full-width letters"] = new("id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, "EXEC sp_rename @\uFF4F\uFF42\uFF4A\uFF4E\uFF41\uFF4D\uFF45 = N'dbo.plant.height', @newname = N'size', @objtype = N'COLUMN';", ReadsAll),
        ["two columns, one of them of OPENXML"] = new("v: x", "v unknown", "CREATE TABLE dbo.plant (v int NOT NULL, w varchar(9) NULL);", "EXEC sp_rename 'dbo.plant.v', 'x', 'COLUMN'; EXEC sp_rename 'dbo.plant.w', 'v', 'COLUMN';", ReadsXml),
        ["two columns, one of which a trigger's SUM refuses"] = new(
            "s: 2 // n: 1", "unknown", "CREATE TABLE dbo.plant (v varchar(9) NULL, w int NOT NULL);", "EXEC sp_rename 'dbo.plant.v', 'x', 'COLUMN'; EXEC sp_rename 'dbo.plant.w', 'v', 'COLUMN';",
            "CREATE TRIGGER dbo.told ON dbo.plant AFTER INSERT AS SELECT SUM(v) AS s FROM inserted;", "CREATE PROCEDURE dbo.p AS BEGIN INSERT dbo.plant (v) VALUES (2); SELECT 1 AS n; END;")
        { Named = null },
        ["two columns, each the other's name"] = new("height: NULL", "height unknown", Plant, PlantRow, "EXEC sp_rename 'dbo.plant.height', 'x', 'COLUMN'; EXEC sp_rename 'dbo.plant.label', 'height', 'COLUMN';", "CREATE PROCEDURE dbo.p AS SELECT height FROM dbo.plant;"),
        ["two columns, one of which SUM refuses"] = new("s: 2", "s unknown", "CREATE TABLE dbo.plant (v varchar(9) NULL, w int NOT NULL);", "INSERT dbo.plant VALUES ('x', 2);", "EXEC sp_rename 'dbo.plant.v', 'x', 'COLUMN'; EXEC sp_rename 'dbo.plant.w', 'v', 'COLUMN';", "CREATE PROCEDURE dbo.p AS SELECT SUM(v) AS s FROM dbo.plant;"),
        ["two columns, each the other's name, under a view"] = new(
            "height: NULL | label: 5", "height unknown, label unknown", Plant, PlantRow, "CREATE VIEW dbo.sight AS SELECT height, label FROM dbo.plant;",
            "EXEC sp_rename 'dbo.plant.height', 'x', 'COLUMN'; EXEC sp_rename 'dbo.plant.label', 'height', 'COLUMN'; EXEC sp_rename 'dbo.plant.x', 'label', 'COLUMN';", "CREATE PROCEDURE dbo.p AS SELECT height, label FROM dbo.sight;"),
        ["a column under a view that reads every column"] = new(
            "id: 1 | height: 5 | label: NULL", "unknown", Plant, PlantRow, "CREATE VIEW dbo.sight AS SELECT * FROM dbo.plant;", "EXEC sp_rename 'dbo.plant.height', 'size', 'COLUMN';", "CREATE PROCEDURE dbo.p AS SELECT * FROM dbo.sight;"),
        ["a column of a view"] = new("size: 5", "unknown", Plant, PlantRow, "CREATE VIEW dbo.sight AS SELECT height FROM dbo.plant;", "EXEC sp_rename 'dbo.sight.height', 'size', 'COLUMN';", "CREATE PROCEDURE dbo.p AS SELECT * FROM dbo.sight;"),
        ["a check, disabled by its new name"] = new("v: 99", "v int", Checked, "EXEC sp_rename 'dbo.ck', 'ck_new';", "ALTER TABLE dbo.plant NOCHECK CONSTRAINT ck_new;", Beyond, ReadsV),
        ["a check, dropped by its new name"] = new RenameCase("v: 99", "v unknown", Checked, "EXEC sp_rename 'dbo.ck', 'ck_new', 'OBJECT';", "ALTER TABLE dbo.plant DROP CONSTRAINT ck_new;", Beyond, ReadsV) with { Named = "ALTER TABLE" },
        ["a primary key, dropped by its new name"] = new RenameCase(
            "v: 2 | v: 3", "v unknown", "CREATE TABLE dbo.plant (id int NOT NULL CONSTRAINT pk PRIMARY KEY, v int NOT NULL);", "EXEC sp_rename 'dbo.pk', 'pk_new';", "ALTER TABLE dbo.plant DROP CONSTRAINT pk_new;", TwoOfOneKey, ReadsOne) with
        { Named = "ALTER TABLE" },
        ["a unique constraint, disabled by its new name"] = new(
            "v: 2 | v: 3", "v int", "CREATE TABLE dbo.plant (id int NOT NULL CONSTRAINT uq UNIQUE, v int NOT NULL);", "EXEC sp_rename 'dbo.plant.uq', 'uq_new', 'INDEX';", "ALTER INDEX uq_new ON dbo.plant DISABLE;", TwoOfOneKey, ReadsOne),
        ["a unique index, dropped by its new name"] = new("v: 2 | v: 3", "v int", Keyed, Unique, "EXEC sp_rename 'dbo.plant.ux', 'ux_new';", "DROP INDEX ux_new ON dbo.plant;", TwoOfOneKey, ReadsOne),

        // Nothing else of the table is lost with an index, nor anything of another table.
        ["an index that isn't unique"] = new("v: 2", "one of v int", Keyed, Unique, "CREATE INDEX ix ON dbo.plant (v);", "INSERT dbo.plant VALUES (1, 2);", "EXEC sp_rename 'dbo.plant.ix', 'ix_new';", ReadsOne),
        ["a column of another table"] = new("v: 2", "one of v int", Keyed, Unique, "CREATE TABLE dbo.shrub (v int NOT NULL);", "INSERT dbo.plant VALUES (1, 2);", "EXEC sp_rename 'dbo.shrub.v', 'w', 'COLUMN';", ReadsOne),
        ["a column that a kind says is an index"] = new("v: 2", "one of v int", Keyed, Unique, "INSERT dbo.plant VALUES (1, 2);", "EXEC sp_rename 'dbo.plant.v', 'w', 'INDEX';", ReadsOne),
    };

    private const string Loft = "CREATE SCHEMA loft;";
    private const string TwoPlants = "CREATE TABLE dbo.plant (v int NOT NULL); CREATE TABLE loft.plant (v varchar(9) NULL);";
    private const string ReadsAnt = "CREATE PROCEDURE loft.p AS SELECT v FROM ant;";
    private const string AsPlant = "CREATE PROCEDURE dbo.p AS EXEC (N'SELECT 7 AS v') WITH RESULT SETS (AS OBJECT dbo.plant);";
    private const string Aside = "EXEC sp_rename 'dbo.plant', 'spare';";
    private const string New = "CREATE TABLE dbo.plant (v int NOT NULL);";
    private const string Old = "CREATE TABLE dbo.plant (v varchar(9) NULL);";
    private const string Shrub = "CREATE TABLE dbo.shrub (v varchar(9) NULL);";
    private const string NewRow = "INSERT dbo.plant VALUES (7);";
    private const string TwoTypes = "CREATE TYPE dbo.t FROM int; CREATE TYPE dbo.u FROM varchar(9);";
    private const string SwapTypes = "EXEC sp_rename 'dbo.t', 'w', 'USERDATATYPE'; EXEC sp_rename 'dbo.u', 't', 'USERDATATYPE';";

    /// <summary>What a database's own script puts in another object's place, by its name or by its schema.</summary>
    private static readonly Dictionary<string, RenameCase> WholesInScripts = new(StringComparer.Ordinal)
    {
        ["two tables"] = new("v: x", "v unknown", TwoTables, TwoTablesRow, SwapTables, ReadsV),
        ["two tables, after the procedure that reads one"] = new("v: x", "v unknown", TwoTables, TwoTablesRow, ReadsV, SwapTables),
        ["two tables, under IF"] = new("v: x", "v unknown", TwoTables, TwoTablesRow, "IF OBJECT_ID(N'dbo.spare') IS NULL BEGIN " + SwapTables + " END;", ReadsV),
        ["two tables, in dynamic SQL"] = new("v: x", "v unknown", TwoTables, TwoTablesRow, "EXEC (N'" + SwapTables.Replace("'", "''", StringComparison.Ordinal) + "');", ReadsV),
        ["two tables, read through a view"] = new("v: x", "v unknown", TwoTables, TwoTablesRow, "CREATE VIEW dbo.sight AS SELECT v FROM dbo.plant;", SwapTables, "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.sight;"),
        ["two tables, read through a synonym"] = new("v: x", "v unknown", TwoTables, TwoTablesRow, "CREATE SYNONYM dbo.other FOR dbo.plant;", SwapTables, "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.other;"),
        ["two tables, one with a trigger that selects"] = new("said: fired // n: 1", "unknown", TwoTables, "CREATE TRIGGER dbo.told ON dbo.shrub AFTER INSERT AS SELECT 'fired' AS said;", SwapTables, "CREATE PROCEDURE dbo.p AS BEGIN INSERT dbo.plant VALUES ('7'); SELECT 1 AS n; END;"),
        ["a trigger, altered by its new name"] = new(
            "said: fired // n: 1", "unknown", New, "CREATE TRIGGER dbo.told ON dbo.plant AFTER INSERT AS SET NOCOUNT ON;", "EXEC sp_rename 'dbo.told', 'told_new';", "ALTER TRIGGER dbo.told_new ON dbo.plant AFTER INSERT AS SELECT 'fired' AS said;",
            "CREATE PROCEDURE dbo.p AS BEGIN INSERT dbo.plant VALUES (7); SELECT 1 AS n; END;")
        { Named = null },
        ["two tables, and what an INSERT puts out"] = new("v: 7", "v unknown", TwoTables, SwapTables, "CREATE PROCEDURE dbo.p AS INSERT dbo.plant OUTPUT inserted.v VALUES ('7');"),
        ["two tables, one of them the columns of WITH RESULT SETS"] = new("v: 7", "unknown", TwoTables, SwapTables, "CREATE PROCEDURE dbo.p AS EXEC (N'SELECT 7 AS v') WITH RESULT SETS (AS OBJECT dbo.plant);"),
        ["a table altered, whose columns WITH RESULT SETS takes"] = new(
            "v: NULL", "unknown", New, "ALTER TABLE dbo.plant ALTER COLUMN v varchar(9) NULL;", "CREATE PROCEDURE dbo.p AS EXEC (N'SELECT NULL AS v') WITH RESULT SETS (AS OBJECT dbo.plant);")
        { Named = "ALTER TABLE" },
        ["two functions, one of which SUM refuses"] = new(
            "s: 2", "one of s unknown", "CREATE FUNCTION dbo.f() RETURNS varchar(9) AS BEGIN RETURN 'x'; END;", "CREATE FUNCTION dbo.g() RETURNS int AS BEGIN RETURN 2; END;", "EXEC sp_rename 'dbo.f', 'h'; EXEC sp_rename 'dbo.g', 'f';",
            "CREATE PROCEDURE dbo.p AS SELECT SUM(dbo.f()) AS s;"),
        ["a table altered, whose columns OPENXML takes"] = new("v: x", "v unknown", New, "ALTER TABLE dbo.plant ALTER COLUMN v varchar(9) NULL;", ReadsXml) { Named = "ALTER TABLE" },
        ["a table given a column, which a read of OPENXML names"] = new(
            "w: x", "w unknown", New, "ALTER TABLE dbo.plant ADD w varchar(9) NULL;", ReadsXml.Replace("SELECT v", "SELECT w", StringComparison.Ordinal).Replace("a v=", "a w=", StringComparison.Ordinal))
        { Named = "ALTER TABLE" },
        ["a table given another's name, a column of which a read of OPENXML names"] = new(
            "w: x", "w unknown", New, "CREATE TABLE dbo.shrub (w varchar(9) NULL);", SwapTables, ReadsXml.Replace("SELECT v", "SELECT w", StringComparison.Ordinal).Replace("a v=", "a w=", StringComparison.Ordinal)),
        ["a table given a check, whose columns OPENXML takes"] = new("v: 7", "v int?", New, "ALTER TABLE dbo.plant ADD CONSTRAINT ck CHECK (v > 8);", ReadsXml.Replace("\"x\"", "\"7\"", StringComparison.Ordinal)),
        ["two tables, one of them the columns of OPENXML"] = new("v: x", "v unknown", TwoTables, SwapTables, ReadsXml),
        ["a table given a check, whose columns WITH RESULT SETS takes"] = new(
            "v: 7", "v int?", New, "ALTER TABLE dbo.plant ADD CONSTRAINT ck CHECK (v > 0);", "CREATE PROCEDURE dbo.p AS EXEC (N'SELECT 7 AS v') WITH RESULT SETS (AS OBJECT dbo.plant);"),
        ["a table given a default, whose columns WITH RESULT SETS takes"] = new("v: 7", "v int?", New, "ALTER TABLE dbo.plant ADD CONSTRAINT df DEFAULT 1 FOR v;", AsPlant),
        ["a table given a foreign key, whose columns WITH RESULT SETS takes"] = new("v: 7", "v int?", New, "ALTER TABLE dbo.plant ADD CONSTRAINT pk PRIMARY KEY (v); ALTER TABLE dbo.plant ADD CONSTRAINT fk FOREIGN KEY (v) REFERENCES dbo.plant (v);", AsPlant),
        ["a table whose check a script turns off and on, whose columns WITH RESULT SETS takes"] = new("v: 7", "v int?", New, "ALTER TABLE dbo.plant ADD CONSTRAINT ck CHECK (v > 0); ALTER TABLE dbo.plant NOCHECK CONSTRAINT ck; ALTER TABLE dbo.plant CHECK CONSTRAINT ck;", AsPlant),
        ["a table whose triggers a script turns off and on, whose columns WITH RESULT SETS takes"] = new("v: 7", "v int?", New, "ALTER TABLE dbo.plant DISABLE TRIGGER ALL; ALTER TABLE dbo.plant ENABLE TRIGGER ALL;", AsPlant),
        ["a table given a column, whose columns WITH RESULT SETS takes"] = new("v: 7 | w: NULL", "unknown", New, "ALTER TABLE dbo.plant ADD w int NULL;", "CREATE PROCEDURE dbo.p AS EXEC (N'SELECT 7 AS v, NULL AS w') WITH RESULT SETS (AS OBJECT dbo.plant);") { Named = "ALTER TABLE" },
        ["a table changed under another name"] = new("v: NULL", "v unknown", New, Aside, "ALTER TABLE dbo.spare ALTER COLUMN v bigint NULL;", "INSERT dbo.spare VALUES (NULL);", "EXEC sp_rename 'dbo.spare', 'plant';", ReadsV),
        ["two tables, by transfers"] = new("v: x", "v unknown", Loft, TwoPlants, "INSERT loft.plant VALUES ('x');", "CREATE SCHEMA old;", "ALTER SCHEMA old TRANSFER dbo.plant; ALTER SCHEMA dbo TRANSFER loft.plant;", ReadsV) { Named = "TRANSFER" },
        ["two tables, by sp_changeobjectowner"] = new(
            "v: x", "v unknown", "CREATE USER loft WITHOUT LOGIN; CREATE USER old WITHOUT LOGIN;", "CREATE SCHEMA loft AUTHORIZATION loft;", TwoPlants, "INSERT loft.plant VALUES ('x');", "CREATE SCHEMA old AUTHORIZATION old;", "EXEC sp_changeobjectowner 'dbo.plant', 'old'; EXEC sp_changeobjectowner 'loft.plant', 'dbo';", ReadsV)
        { Named = "sp_changeobjectowner" },
        ["a table moved before dbo's of its name, by sp_changeobjectowner"] = new(
            "v: x", "v unknown", "CREATE USER loft WITHOUT LOGIN; CREATE USER old WITHOUT LOGIN;", "CREATE SCHEMA loft AUTHORIZATION loft;", "CREATE SCHEMA old AUTHORIZATION old;",
            "CREATE TABLE dbo.ant (v int NOT NULL); CREATE TABLE old.ant (v varchar(9) NULL);", "INSERT old.ant VALUES ('x');", "EXEC sp_changeobjectowner 'old.ant', 'loft';", ReadsAnt)
        { Reader = "loft.p", Named = "sp_changeobjectowner" },
        ["a table whose check is disabled in another schema"] = new(
            "v: 99", "v unknown", Loft, Checked, "ALTER SCHEMA loft TRANSFER dbo.plant;", "ALTER TABLE loft.plant NOCHECK CONSTRAINT ck;", "INSERT loft.plant VALUES (99);", "ALTER SCHEMA dbo TRANSFER loft.plant;", ReadsV)
        { Named = "TRANSFER" },
        ["a table before dbo's of its name"] = new("v: x", "v unknown", Loft, "CREATE TABLE loft.ant (v int NOT NULL); CREATE TABLE dbo.ant (v varchar(9) NULL);", "INSERT dbo.ant VALUES ('x');", "EXEC sp_rename 'loft.ant', 'old';", ReadsAnt) { Reader = "loft.p" },
        ["a table moved from before dbo's of its name"] = new(
            "v: x", "v unknown", Loft, "CREATE SCHEMA old;", "CREATE TABLE loft.ant (v int NOT NULL); CREATE TABLE dbo.ant (v varchar(9) NULL);", "INSERT dbo.ant VALUES ('x');", ReadsAnt, "ALTER SCHEMA old TRANSFER loft.ant;")
        { Reader = "loft.p", Named = "TRANSFER" },
        ["a table moved before dbo's of its name"] = new(
            "v: x", "v unknown", Loft, "CREATE SCHEMA old;", "CREATE TABLE old.ant (v varchar(9) NULL); CREATE TABLE dbo.ant (v int NOT NULL);", "INSERT old.ant VALUES ('x');", ReadsAnt, "ALTER SCHEMA loft TRANSFER old.ant;")
        { Reader = "loft.p", Named = "TRANSFER" },
        ["two procedures"] = new("w: NULL", "unknown", A, B, SwapModules) { Reader = "dbo.a" },
        ["two procedures, called"] = new("w: NULL", "unknown", A, B, SwapModules, "CREATE PROCEDURE dbo.p AS EXEC dbo.a;"),
        ["a procedure, and nothing given its name"] = new("! 2812", "unknown", A, "EXEC sp_rename 'dbo.a', 'c';") { Reader = "dbo.a" },
        ["two views"] = new("v: NULL", "v unknown", "CREATE VIEW dbo.a AS SELECT 1 AS v;", "CREATE VIEW dbo.b AS SELECT CAST(NULL AS varchar(9)) AS v;", SwapModules, "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.a;"),
        // A function that isn't known may look a row up by a scan, which gives the caller's row twice (docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md).
        ["two functions"] = new(
            "v: NULL", "v unknown", "CREATE FUNCTION dbo.a() RETURNS int AS BEGIN RETURN 1; END;", "CREATE FUNCTION dbo.b() RETURNS varchar(9) AS BEGIN RETURN NULL; END;", SwapModules, "CREATE PROCEDURE dbo.p AS SELECT dbo.a() AS v;"),
        ["two inline functions"] = new(
            "v: NULL", "v unknown", "CREATE FUNCTION dbo.a() RETURNS TABLE AS RETURN SELECT 1 AS v;", "CREATE FUNCTION dbo.b() RETURNS TABLE AS RETURN SELECT CAST(NULL AS varchar(9)) AS v;", SwapModules, "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.a();"),
        ["two synonyms"] = new("v: x", "v unknown", TwoTables, TwoTablesRow, "CREATE SYNONYM dbo.a FOR dbo.plant; CREATE SYNONYM dbo.b FOR dbo.shrub;", SwapModules, "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.a;"),
        ["two sequences"] = new("v: 5", "one of v unknown", "CREATE SEQUENCE dbo.a AS int START WITH 1; CREATE SEQUENCE dbo.b AS decimal(20,0) START WITH 5;", SwapModules, "CREATE PROCEDURE dbo.p AS SELECT NEXT VALUE FOR dbo.a AS v;") { Named = null },
        ["two types, one of them a variable's"] = new("v: 7", "one of v unknown", TwoTypes, SwapTypes, "CREATE PROCEDURE dbo.p AS DECLARE @v dbo.t = '7'; SELECT @v AS v;") { Named = null },
        ["two types, one of them a column's"] = new("v: 3", "v unknown", TwoTypes, "CREATE TABLE dbo.plant (v dbo.t NOT NULL);", "INSERT dbo.plant VALUES (3);", SwapTypes, ReadsV) { Named = null },
        ["two types, by transfers"] = new(
            "v: 7", "one of v unknown", Loft, "CREATE SCHEMA old;", "CREATE TYPE dbo.t FROM int; CREATE TYPE loft.t FROM varchar(9);", "ALTER SCHEMA old TRANSFER TYPE::dbo.t; ALTER SCHEMA dbo TRANSFER TYPE::loft.t;",
            "CREATE PROCEDURE dbo.p AS DECLARE @v dbo.t = '7'; SELECT @v AS v;")
        { Named = null },

        // An object of the name is set aside before the script creates the one that stands.
        ["a table set aside for a new one"] = new("v: 7", "v int", Aside, New, NewRow, ReadsV) { Before = Old },
        ["a table set aside under IF for a new one"] = new("v: 7", "v int", "IF OBJECT_ID(N'dbo.plant') IS NOT NULL EXEC sp_rename 'dbo.plant', 'spare';", New, NewRow, ReadsV) { Before = Old },
        ["a table moved aside for a new one"] = new("v: 7", "v int", "ALTER SCHEMA loft TRANSFER dbo.plant;", New, NewRow, ReadsV) { Before = "CREATE SCHEMA loft;\nGO\n" + Old },
        ["a view set aside for a new one"] = new("v: 7", "one of v int", "EXEC sp_rename 'dbo.a', 'c';", "CREATE VIEW dbo.a AS SELECT 7 AS v;", "CREATE PROCEDURE dbo.p AS SELECT v FROM dbo.a;") { Before = "CREATE VIEW dbo.a AS SELECT 'x' AS v;" },
        ["a function set aside for a new one"] = new(
            "v: 7", "one of v int?", "EXEC sp_rename 'dbo.a', 'c';", "CREATE FUNCTION dbo.a() RETURNS int AS BEGIN RETURN 7; END;", "CREATE PROCEDURE dbo.p AS SELECT dbo.a() AS v;")
        { Before = "CREATE FUNCTION dbo.a() RETURNS varchar(9) AS BEGIN RETURN 'x'; END;" },
        ["a procedure set aside for a new one"] = new("v: 1", "one of v int", "EXEC sp_rename 'dbo.a', 'c';", "CREATE OR ALTER PROCEDURE dbo.a AS SELECT 1 AS v;") { Reader = "dbo.a", Before = "CREATE PROCEDURE dbo.a AS SELECT 'x' AS w;" },

        // The CREATE fails, or its table is the one set aside.
        ["a table given the name before its CREATE"] = new("v: x", "v unknown", "EXEC sp_rename 'dbo.shrub', 'plant';", New, ReadsV) { Before = Shrub + " INSERT dbo.shrub VALUES ('x');" },
        ["a table set aside, and another given its name before its CREATE"] = new("v: x", "v unknown", SwapTables, New, ReadsV) { Before = Old + Shrub + " INSERT dbo.shrub VALUES ('x');" },
        ["a table set aside, and another given its name by a procedure before its CREATE"] = new(
            "v: x", "v unknown", Aside, "CREATE PROCEDURE dbo.q AS EXEC sp_rename 'dbo.shrub', 'plant';", "EXEC dbo.q;", New, ReadsV)
        { Before = Old + Shrub + " INSERT dbo.shrub VALUES ('x');" },
        ["a table set aside, created, and swapped again"] = new("v: x", "v unknown", Aside, New, "EXEC sp_rename 'dbo.plant', 'third'; EXEC sp_rename 'dbo.shrub', 'plant';", ReadsV) { Before = Old + Shrub + " INSERT dbo.shrub VALUES ('x');" },
        ["a table set aside by a body before its CREATE"] = InBody("v: x", "v unknown", Does("EXEC sp_rename 'dbo.plant', 'spare'; EXEC sp_rename 'dbo.shrub', 'plant'"), New, Shrub, "INSERT dbo.shrub VALUES ('x');", ReadsV),
    };

    private const string Old1 = "DECLARE @old sysname = 'dbo.plant', @other sysname = 'dbo.shrub';";
    private const string FreeV = "v int";

    /// <summary>What is renamed or moved by a name in a variable, which may be of any object.</summary>
    private static readonly Dictionary<string, RenameCase> InVariables = new(StringComparer.Ordinal)
    {
        ["two tables"] = new("v: x", "unknown", TwoTables, TwoTablesRow, Old1 + " EXEC sp_rename @old, 'spare'; EXEC sp_rename @other, 'plant';", ReadsV),
        ["two tables, by OBJECT"] = new("v: x", "unknown", TwoTables, TwoTablesRow, Old1 + " EXEC sp_rename @old, 'spare', 'OBJECT'; EXEC sp_rename @other, 'plant', 'OBJECT';", ReadsV),
        ["two tables, read without a schema"] = new("v: x", "unknown", TwoTables, TwoTablesRow, Old1 + " EXEC sp_rename @old, 'spare'; EXEC sp_rename @other, 'plant';", "CREATE PROCEDURE dbo.p AS SELECT v FROM plant;"),
        ["two tables, one with a trigger that selects"] = new(
            "said: fired // n: 1", "unknown", TwoTables, "CREATE TRIGGER dbo.told ON dbo.shrub AFTER INSERT AS SELECT 'fired' AS said;", Old1 + " EXEC sp_rename @old, 'spare'; EXEC sp_rename @other, 'plant';",
            "CREATE PROCEDURE dbo.p AS BEGIN INSERT dbo.plant VALUES ('7'); SELECT 1 AS n; END;"),
        ["two procedures"] = new("w: NULL", "unknown", A, B, "DECLARE @old sysname = 'dbo.a', @other sysname = 'dbo.b'; EXEC sp_rename @old, 'c'; EXEC sp_rename @other, 'a';") { Reader = "dbo.a" },
        ["two types"] = new("v: 7", "one of v unknown", TwoTypes, "DECLARE @old sysname = 'dbo.t', @other sysname = 'dbo.u'; EXEC sp_rename @old, 'w', 'USERDATATYPE'; EXEC sp_rename @other, 't', 'USERDATATYPE';", "CREATE PROCEDURE dbo.p AS DECLARE @v dbo.t = '7'; SELECT @v AS v;") { Named = null },
        ["the new name of two tables"] = new("v: x", "unknown", TwoTables, TwoTablesRow, "DECLARE @a sysname = 'spare', @b sysname = 'plant'; EXEC sp_rename 'dbo.plant', @a; EXEC sp_rename 'dbo.shrub', @b;", ReadsV),
        ["a table's new name, where another's was dropped"] = new("v: x", "unknown", TwoTables, TwoTablesRow, "DROP TABLE dbo.plant;", "DECLARE @b sysname = 'plant'; EXEC sp_rename 'dbo.shrub', @b;", ReadsV) { Named = null },
        ["the new owner of two tables"] = new(
            "v: x", "v unknown", "CREATE USER loft WITHOUT LOGIN; CREATE USER old WITHOUT LOGIN;", "CREATE SCHEMA loft AUTHORIZATION loft;", TwoPlants, "INSERT loft.plant VALUES ('x');", "CREATE SCHEMA old AUTHORIZATION old;",
            "DECLARE @a sysname = 'old', @b sysname = 'dbo'; EXEC sp_changeobjectowner 'dbo.plant', @a; EXEC sp_changeobjectowner 'loft.plant', @b;", ReadsV)
        { Named = "sp_changeobjectowner" },
        ["a table that takes its name in another schema by its new owner"] = new(
            "v: x", "v unknown", "CREATE USER loft WITHOUT LOGIN;", "CREATE SCHEMA loft AUTHORIZATION loft;", "CREATE SCHEMA other;", "CREATE TABLE dbo.ant (v varchar(9) NULL); CREATE TABLE other.bee (v int NOT NULL);", "INSERT dbo.ant VALUES ('x');",
            "DECLARE @a sysname = 'loft'; EXEC sp_changeobjectowner 'dbo.ant', @a;", ReadsAnt)
        { Reader = "loft.p", Named = "sp_changeobjectowner" },
        ["a column"] = new("id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, "DECLARE @old nvarchar(99) = 'dbo.plant.height'; EXEC sp_rename @old, 'size', 'COLUMN';", ReadsAll),
        ["a column's kind"] = new("id: 1 | size: 5 | label: NULL", "unknown", Plant, PlantRow, "DECLARE @kind varchar(9) = 'COLUMN'; EXEC sp_rename 'dbo.plant.height', 'size', @kind;", ReadsAll),
        ["a column of a view"] = new("size: 5", "unknown", Plant, PlantRow, "CREATE VIEW dbo.sight AS SELECT height FROM dbo.plant;", "DECLARE @old nvarchar(99) = 'dbo.sight.height'; EXEC sp_rename @old, 'size', 'COLUMN';", "CREATE PROCEDURE dbo.p AS SELECT * FROM dbo.sight;"),
        ["an index"] = new("v: 2 | v: 3", FreeV, Keyed, Unique, "DECLARE @old nvarchar(99) = 'dbo.plant.ux'; EXEC sp_rename @old, 'ux_new', 'INDEX';", "DROP INDEX ux_new ON dbo.plant;", TwoOfOneKey, ReadsOne),

        // The limit: a body's old name in a variable isn't followed, so this claim is wrong once a script has called the procedure.
        ["what a body renames"] = new(
            "v: x", "v int", TwoTables, TwoTablesRow, "CREATE PROCEDURE dbo.mv @a nvarchar(99), @b sysname AS EXEC sp_rename @a, @b;", "EXEC dbo.mv 'dbo.plant', 'spare'; EXEC dbo.mv 'dbo.shrub', 'plant';", ReadsV),

        // Nothing that rests on no name of the project is lost, nor anything an index's or a column's rename leaves.
        ["an object, and a procedure that reads none"] = new("n: 1", "one of n int", "DECLARE @old sysname = 'dbo.gone'; EXEC sp_rename @old, 'spare', 'INDEX';", "CREATE PROCEDURE dbo.p AS SELECT 1 AS n;"),
        ["an index, of a procedure's temporary table"] = new("v: 7", "one of v int", "DECLARE @old sysname = 'dbo.gone'; EXEC sp_rename @old, 'spare', 'COLUMN';", "CREATE PROCEDURE dbo.p AS BEGIN CREATE TABLE #t (v int NOT NULL); INSERT #t VALUES (7); SELECT v FROM #t; END;"),
        ["a body's new name, and a temporary table"] = InBody("v: 7", "one of v int", Shrub, "CREATE PROCEDURE dbo.q AS DECLARE @b sysname = 'plant'; EXEC sp_rename 'dbo.shrub', @b;", "CREATE PROCEDURE dbo.p AS BEGIN CREATE TABLE #t (v int NOT NULL); INSERT #t VALUES (7); SELECT v FROM #t; END;"),
        ["a body's new name, and a table with its schema"] = InBody("v: 7", FreeV, New + " " + Shrub, NewRow, "CREATE PROCEDURE dbo.q AS DECLARE @b sysname = 'spare'; EXEC sp_rename 'dbo.shrub', @b;", ReadsV),
        ["a body's new name, and a table of another name that a body takes away"] = InBody(
            "v: x", "v unknown", TwoTables, TwoTablesRow, "CREATE PROCEDURE dbo.q AS BEGIN DECLARE @b sysname = 'plant'; EXEC sp_rename 'dbo.plant', 'spare'; EXEC sp_rename 'dbo.shrub', @b; END;", ReadsV),
        ["a procedure's new name in a body, and nothing given its own"] = InBody("! 2812", "one of v int", A, "CREATE PROCEDURE dbo.q AS DECLARE @b sysname = 'c'; EXEC sp_rename 'dbo.a', @b;") with { Reader = "dbo.a" },
        ["a body's new name, and the system's procedure"] = InBody("v: 7", "unknown", Shrub, "CREATE PROCEDURE dbo.q AS DECLARE @b sysname = 'plant'; EXEC sp_rename 'dbo.shrub', @b;", "CREATE PROCEDURE dbo.p AS EXEC sp_executesql N'SELECT 7 AS v';") with { Named = null },
    };

    private static RenameCase InBody(string returned, string said, params IReadOnlyList<string> batches) => new(returned, said, batches) { First = "EXEC dbo.q;" };

    /// <summary>Every case, by its name.</summary>
    public static IReadOnlyDictionary<string, RenameCase> All { get; } = new Dictionary<string, RenameCase>(StringComparer.Ordinal)
        .With("a body", InBodies)
        .With("a body swaps", SwappedByBodies)
        .With("a script", PartsInScripts)
        .With("a script swaps", WholesInScripts)
        .With("a variable holds", InVariables);

    private static Dictionary<string, RenameCase> With(this Dictionary<string, RenameCase> all, string where, Dictionary<string, RenameCase> cases)
    {
        foreach (var (name, one) in cases)
            all.Add($"{where}: {name}", one);
        return all;
    }
}
