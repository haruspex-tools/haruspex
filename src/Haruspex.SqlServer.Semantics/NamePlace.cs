using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Semantics;

/// <summary>Where a fragment is written, which decides what the names in it mean.</summary>
/// <param name="Source">The object or the statement that holds the fragment, whose span the places are given in.</param>
/// <param name="Search">Where a query's names without a schema are looked for: the module's schema (<see cref="SchemaSearch.Within(string)"/>), or the caller's.</param>
/// <param name="InDmlTrigger">
/// Whether it is a DML trigger's own text, where <c>inserted</c> and <c>deleted</c> are the changed rows. Anywhere else, a procedure the trigger calls and SQL it
/// runs from a string included, they are names as any other (observed).
/// </param>
public sealed record NamePlace(SourceSpan Source, SchemaSearch Search, bool InDmlTrigger = false)
{
    /// <summary>Whether it is SQL that is run from a string.</summary>
    public bool IsDynamic { get; init; }

    /// <summary>The database it runs in, where that is another one that the source names; null for this one.</summary>
    public string? Database { get; init; }

    /// <summary>Whether what it does may not be what is written, since a deployment puts a variable's value in it or an earlier statement may change its database.</summary>
    public bool IsDoubted { get; init; }

    /// <summary>Whether it is only described and never run, as by <c>sys.dm_exec_describe_first_result_set</c>.</summary>
    public bool IsDescribed { get; init; }
}
