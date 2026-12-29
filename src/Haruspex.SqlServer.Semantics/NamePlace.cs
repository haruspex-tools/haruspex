using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Semantics;

/// <summary>Where a fragment is written, which decides what the names in it mean.</summary>
/// <param name="Source">The object or the statement that holds the fragment, whose span the places are given in.</param>
/// <param name="Search">Where a query's names without a schema are looked for: the module's schema (<see cref="SchemaSearch.Within(string)"/>), or the caller's.</param>
/// <param name="InDmlTrigger">
/// Whether it is a DML trigger's own text, where <c>inserted</c> and <c>deleted</c> are the changed rows. Anywhere else, a procedure the trigger calls and SQL it
/// runs from a string included, they are names as any other (observed).
/// </param>
public sealed record NamePlace(SourceSpan Source, SchemaSearch Search, bool InDmlTrigger = false);
