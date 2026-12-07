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
        _ => throw new ArgumentOutOfRangeException(nameof(family)),
    };

    /// <summary>Numbers: <c>SUM</c>, <c>AVG</c> and arithmetic take them.</summary>
    public static bool IsNumeric(this Family family) => family is Family.Int or Family.Decimal or Family.Float or Family.Money;

    /// <summary>
    /// Families <c>MIN</c> and <c>MAX</c> take: every one but bit, which SQL Server refuses (8117).
    /// </summary>
    public static bool IsOrderedForAggregates(this Family family) => family is not Family.Bit;
}
