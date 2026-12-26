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

    private static RenameCase InBody(string returned, string said, params IReadOnlyList<string> batches) => new(returned, said, batches) { First = "EXEC dbo.q;" };

    /// <summary>Every case, by its name.</summary>
    public static IReadOnlyDictionary<string, RenameCase> All { get; } = new Dictionary<string, RenameCase>(StringComparer.Ordinal)
        .With("a body", InBodies);

    private static Dictionary<string, RenameCase> With(this Dictionary<string, RenameCase> all, string where, Dictionary<string, RenameCase> cases)
    {
        foreach (var (name, one) in cases)
            all.Add($"{where}: {name}", one);
        return all;
    }
}
