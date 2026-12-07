namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// A family of SQL types whose members convert into one another implicitly without an error the data could cause. The
/// generator builds every expression for a family and combines only expressions of one family (in a <c>CASE</c>'s branches,
/// a <c>COALESCE</c>'s arguments, a comparison's sides, a set operation's columns), so a generated procedure never fails on a
/// conversion SQL Server would refuse or that a value could break. A value moves between families only through an explicit
/// <c>CAST</c> on a route that no value can make fail (<see cref="Generator"/>).
/// </summary>
internal enum Family
{
    Int,
    Decimal,
    Float,
    Money,
    Bit,
    String,
    Date,
    DateTime2,
    DateTimeOffset,
    Time,
    Guid,
    Binary,

    /// <summary>
    /// A JSON document, as text or the json type. Never compared, grouped, ordered or made distinct, which the json type refuses
    /// (13636): only read by the JSON functions, nested by <c>FOR JSON</c> and the constructors, and returned.
    /// </summary>
    Json,
}
