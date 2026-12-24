namespace Haruspex.DifferentialTests.QueryMaker;

internal static class Families
{
    public static IReadOnlyList<Family> All { get; } = Enum.GetValues<Family>();

    /// <summary>The type a <c>CAST(NULL AS …)</c> of the family takes, which the shrinker puts in place of an expression.</summary>
    public static string NullType(this Family family) => family switch
    {
        Family.Int => "int",
        Family.Decimal => "decimal(19, 4)",
        Family.Float => "float",
        Family.Money => "money",
        Family.Bit => "bit",
        Family.String => "nvarchar(40)",
        Family.Date => "date",
        Family.DateTime2 => "datetime2(3)",
        Family.DateTimeOffset => "datetimeoffset(2)",
        Family.Time => "time(0)",
        Family.Guid => "uniqueidentifier",
        Family.Binary => "varbinary(16)",
        Family.Json => "nvarchar(max)",
        _ => throw new ArgumentOutOfRangeException(nameof(family)),
    };

    /// <summary>
    /// The families whose values the server converts to compare with this one's, without an error any value could cause; money is
    /// left out, whose range a bigint may pass (8115).
    /// </summary>
    public static IReadOnlyList<Family> ComparedWith(this Family family) => family switch
    {
        Family.Int => [Family.Bit, Family.Float],
        Family.Decimal => [Family.Float, Family.Bit],
        Family.Float => [Family.Int, Family.Decimal, Family.Bit],
        Family.Bit => [Family.Int, Family.Float],
        Family.Date => [Family.DateTime2, Family.DateTimeOffset],
        Family.DateTime2 => [Family.Date, Family.DateTimeOffset],
        Family.DateTimeOffset => [Family.Date, Family.DateTime2],
        _ => [],
    };

    /// <summary>Numbers: <c>SUM</c>, <c>AVG</c> and arithmetic take them.</summary>
    public static bool IsNumeric(this Family family) => family is Family.Int or Family.Decimal or Family.Float or Family.Money;

    /// <summary>
    /// Families <c>MIN</c> and <c>MAX</c> take: every one but bit, which SQL Server refuses (8117), and JSON, which it can't compare.
    /// </summary>
    public static bool IsOrderedForAggregates(this Family family) => family is not (Family.Bit or Family.Json);

    /// <summary>
    /// Families a value given to <c>JSON_MODIFY</c> may have; it refuses money, dates, times, GUIDs, binary and the json type
    /// (8116), so JSON is given to it as text (<see cref="Generator"/>).
    /// </summary>
    public static bool IsJsonModifyValue(this Family family) => family is Family.Int or Family.Decimal or Family.Float or Family.Bit or Family.String or Family.Json;
}
