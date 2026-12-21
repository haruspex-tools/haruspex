namespace Haruspex.SqlServer.Semantics;

/// <summary>The operators of two operands, grouped as SQL Server refuses the same pairs of types with the same errors (<see cref="OperandPairs"/>).</summary>
public enum PairOperator
{
    /// <summary><c>+</c>.</summary>
    Plus,

    /// <summary>Binary <c>-</c>.</summary>
    Minus,

    /// <summary><c>*</c> and <c>/</c>.</summary>
    Product,

    /// <summary><c>%</c>.</summary>
    Modulo,

    /// <summary><c>&amp;</c>, <c>|</c> and <c>^</c>.</summary>
    Bitwise,

    /// <summary><c>&lt;&lt;</c> and <c>&gt;&gt;</c>.</summary>
    Shift,

    /// <summary><c>||</c>.</summary>
    Bars,

    /// <summary><c>=</c> and <c>&lt;&gt;</c>, and what compares with them: <c>IN</c>, a simple <c>CASE</c>, <c>NULLIF</c>.</summary>
    Equality,

    /// <summary><c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c> and <c>&gt;=</c>, and <c>BETWEEN</c>, which compares with two of them.</summary>
    Order,

    /// <summary><c>LIKE</c>, its subject and its pattern.</summary>
    Like,
}
