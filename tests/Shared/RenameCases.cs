namespace Haruspex.TestSupport;

/// <summary>The databases of <see cref="RenameCase"/>, by what each shows.</summary>
public static class RenameCases
{
    private const string Plant = "CREATE TABLE dbo.plant (id int NOT NULL, height int NOT NULL, label varchar(20) NULL);";
    private const string PlantRow = "INSERT dbo.plant VALUES (1, 5, NULL);";
    private const string Keyed = "CREATE TABLE dbo.plant (id int NOT NULL, v int NOT NULL);";
    private const string Unique = "CREATE UNIQUE INDEX ux ON dbo.plant (id);";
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
        ["two procedures, by a transfer"] = InBody("w: NULL", "unknown", "CREATE SCHEMA loft;", A, "CREATE PROCEDURE loft.a AS SELECT CAST(NULL AS varchar(9)) AS w;", Does("EXEC sp_rename 'dbo.a', 'c'; ALTER SCHEMA dbo TRANSFER loft.a")) with { Reader = "dbo.a" },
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
        ["two table types, one of them the columns of WITH RESULT SETS"] = InBody("v: 7", "unknown", "CREATE TYPE dbo.t AS TABLE (v int NOT NULL);", "CREATE TYPE dbo.u AS TABLE (v varchar(9) NULL);", Does("EXEC sp_rename 'dbo.t', 'w', 'USERDATATYPE'; EXEC sp_rename 'dbo.u', 't', 'USERDATATYPE'"), "CREATE PROCEDURE dbo.p AS EXEC (N'SELECT 7 AS v') WITH RESULT SETS (AS TYPE dbo.t);"),
        ["two table types, one of them a variable's"] = InBody("v: 7", "v unknown", "CREATE TYPE dbo.t AS TABLE (v int NOT NULL);", "CREATE TYPE dbo.u AS TABLE (v varchar(9) NULL);", Does("EXEC sp_rename 'dbo.t', 'w', 'USERDATATYPE'; EXEC sp_rename 'dbo.u', 't', 'USERDATATYPE'"), "CREATE PROCEDURE dbo.p AS DECLARE @t dbo.t; INSERT @t VALUES (7); SELECT v FROM @t;") with { Named = null },

        // A name only taken away: the call fails, and returns nothing else.
        ["a procedure renamed, and nothing given its name"] = InBody("! 2812", "one of v int", A, Does("EXEC sp_rename 'dbo.a', 'c'")) with { Reader = "dbo.a" },
    };

    private static RenameCase InBody(string returned, string said, params IReadOnlyList<string> batches) => new(returned, said, batches) { First = "EXEC dbo.q;" };

    /// <summary>Every case, by its name.</summary>
    public static IReadOnlyDictionary<string, RenameCase> All { get; } = new Dictionary<string, RenameCase>(StringComparer.Ordinal)
        .With("a body", InBodies)
        .With("a body swaps", SwappedByBodies);

    private static Dictionary<string, RenameCase> With(this Dictionary<string, RenameCase> all, string where, Dictionary<string, RenameCase> cases)
    {
        foreach (var (name, one) in cases)
            all.Add($"{where}: {name}", one);
        return all;
    }
}
