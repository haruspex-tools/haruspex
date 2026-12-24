namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>What the server did with a module's <c>CREATE</c>, beside what haruspex said of it.</summary>
public enum Creation
{
    /// <summary>Created, with no warning: its output is checked, and it may be unknown.</summary>
    Created,

    /// <summary>Created, though haruspex warned that it can't be: a wrong claim.</summary>
    CreatedThoughWarned,

    /// <summary>Refused, for an error the warning names.</summary>
    RefusedAsWarned,

    /// <summary>Refused, for an error other than the one the warning names: a wrong claim.</summary>
    RefusedForAnotherError,

    /// <summary>Refused, though haruspex types its results and warns of nothing.</summary>
    RefusedThoughTyped,

    /// <summary>Refused, with no warning, and something in it unknown: nothing was claimed.</summary>
    RefusedAndUnknown,
}
