namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// The schema of <c>database/schema.sql</c>, as data for the generator. <c>QueryMakerTests</c> holds the two to each other: every
/// table here has the columns, types and nullability haruspex reads from the script.
/// </summary>
internal static class Schema
{
    public static Table Station { get; } = new("qm.station",
    [
        new("station_id", "int", Family.Int, false),
        new("code", "char(4)", Family.String, false),
        new("name", "nvarchar(40)", Family.String, false),
        new("region", "varchar(12)", Family.String, true),
        new("elevation_m", "smallint", Family.Int, true),
        new("opened", "date", Family.Date, false),
        new("active", "bit", Family.Bit, false),
        new("label", "nvarchar(45)", Family.String, false, Computed: true),
    ], [])
    { Keys = [new(["station_id"]), new(["code"])] };

    public static Table Instrument { get; } = new("qm.instrument",
    [
        new("instrument_id", "bigint", Family.Int, false),
        new("station_id", "int", Family.Int, true),
        new("kind", "tinyint", Family.Int, false),
        new("serial", "varchar(20)", Family.String, true),
        new("calibrated_at", "datetime2(3)", Family.DateTime2, true),
        new("tolerance", "decimal(9,4)", Family.Decimal, true),
        new("tag", "uniqueidentifier", Family.Guid, false),
        new("fingerprint", "varbinary(16)", Family.Binary, true),
        new("kind_name", "varchar(11)", Family.String, true, Computed: true),
    ], [new("station_id", "qm.station", "station_id")])
    { Keys = [new(["instrument_id"])] };

    public static Table Reading { get; } = new("qm.reading",
    [
        new("reading_id", "int", Family.Int, false, Identity: true),
        new("instrument_id", "bigint", Family.Int, false),
        new("taken_at", "datetimeoffset(2)", Family.DateTimeOffset, false),
        new("value", "float", Family.Float, true),
        new("quality", "real", Family.Float, true),
        new("cost", "money", Family.Money, true),
        new("flag", "char(1)", Family.String, false),
        new("batch", "smallint", Family.Int, true),
        new("note", "nvarchar(max)", Family.String, true),
        new("taken_day", "date", Family.Date, true, Computed: true),
    ], [new("instrument_id", "qm.instrument", "instrument_id")])
    { Keys = [new(["reading_id"]), new(["instrument_id", "taken_at"])] };

    public static Table Memo { get; } = new("qm.memo",
    [
        new("memo_id", "int", Family.Int, false),
        new("body", "varchar(max)", Family.String, true),
        new("at", "time(0)", Family.Time, true),
        new("weight", "decimal(38,10)", Family.Decimal, true),
        new("ord", "bigint", Family.Int, true),
        new("doc", "nvarchar(max)", Family.Json, true),
        new("spec", "json", Family.Json, true),
    ], []);

    /// <summary>Every table, parents before the tables that refer to them, which is the order rows are inserted in.</summary>
    public static IReadOnlyList<Table> Tables { get; } = [Station, Instrument, Reading, Memo];

    public static Table Named(string name) => Tables.Single(t => t.Name == name);

    /// <summary>The tables and their script together, as a batch takes a schema.</summary>
    public static DatabaseSchema Whole { get; } = new(File.ReadAllText(ScriptPath), Tables, Writable: true);

    /// <summary>The script that creates the schema, as the batch deploys it and a shrunk case repeats it.</summary>
    public static string Script => Whole.Script;

    public static string ScriptPath => Path.Combine(RepositoryPaths.Root, "tests", "Haruspex.DifferentialTests", "QueryMaker", "database", "schema.sql");
}
