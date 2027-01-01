using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Semantics;

/// <summary>What an <c>EXEC</c> runs: a procedure of the project, or something whose results the project cannot show.</summary>
public abstract record CallTarget
{
    /// <summary>Only this assembly derives a case, so the set is closed (docs/decisions/0031-the-model-is-closed-hierarchies-of-records.md).</summary>
    /// <param name="at">Where the <c>EXEC</c> is.</param>
    private protected CallTarget(SourceLocation at)
    {
        At = at;
    }

    /// <summary>Where the <c>EXEC</c> is.</summary>
    public SourceLocation At { get; }

    /// <summary>
    /// Whether what runs surely is a procedure, whose return code is never NULL. An <c>EXEC</c> may run a scalar function too, whose value, which may be NULL, is then what
    /// <c>EXEC @r = …</c> assigns (docs/decisions/0306-a-return-code-is-never-null-only-where-a-procedure-surely-runs.md).
    /// </summary>
    public bool IsSurelyProcedure { get; init; }
}
