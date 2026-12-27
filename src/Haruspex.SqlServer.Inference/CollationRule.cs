namespace Haruspex.SqlServer.Inference;

/// <summary>What a built-in function does with the collations of its arguments, each as SQL Server was seen to do it (<see cref="OperandCollations.RuleOf"/>).</summary>
internal enum CollationRule
{
    /// <summary>It gives a string as firm as a literal, whatever it is given.</summary>
    GivesDefault,

    /// <summary>It gives its first argument's.</summary>
    KeepsFirst,

    /// <summary>It compares its strings: columns of two collations are refused (468).</summary>
    Compares,

    /// <summary>It combines its strings, and refuses columns of two collations if none is national (457).</summary>
    Combines,

    /// <summary>It combines its strings, and refuses columns of two collations if the first is neither national nor of a <c>max</c> type, whatever the second is (457).</summary>
    CombinesFirst,

    /// <summary>It combines its strings, and gives one without a collation where columns of two meet.</summary>
    Loses,
}
