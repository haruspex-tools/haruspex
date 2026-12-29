namespace Haruspex.SqlServer.Inference;

/// <summary>What a procedure does that SQL Server refuses where an <c>INSERT … EXEC</c> calls it (<see cref="Walked.RefusedInserting"/>).</summary>
[Flags]
internal enum InsertingRefusals
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>It returns a <c>FOR JSON</c> query's document (13602).</summary>
    ForJson = 1,

    /// <summary>It has an <c>INSERT … EXEC</c> of its own (8164).</summary>
    Nested = 2,
}
