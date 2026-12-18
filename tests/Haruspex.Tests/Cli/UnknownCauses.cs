using Haruspex.Ir;

namespace Haruspex.Tests.Cli;

/// <summary>
/// What a document's <c>unknowns</c> must hold for the fields of its results' rows (decision 0223): such a field whose claim rests
/// on an unknown has its cause listed at its path, and no place is listed twice. A route that converts an unknown into a known
/// type and records nothing shows here, in the fixtures and the corpora alike.
/// </summary>
internal static class UnknownCauses
{
    /// <summary>
    /// Each way <paramref name="document"/> breaks the rule, one line each; none when it holds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A field of unknown type has an entry at its path. A field of known type whose reasons to be null name an unknown has an
    /// entry at its path too, and every unknown its reasons name is that entry's place or is named in its detail: one entry for the
    /// place, since the count is of places, which names the others it rests on (<c>IrBuilder.Place</c>).
    /// </para>
    /// <para>
    /// It reads the fields of each named row type a procedure or query file owns, and nothing else: not parameters, not a result
    /// set whose type is unknown as a whole, and not an unknown inside a field's type (an array's items, JSON text's content, a
    /// union's variants, a tuple's items, a record's values). Those places are listed by the type conversion itself
    /// (<c>IrBuilder.Convert</c>) rather than by a conversion that keeps a known type, and <c>UnknownCountTests</c>' kinds hold them.
    /// A recursive function's node (<see cref="IrTypeOwner.Function"/>) is left out too: its unknowns are listed under each object
    /// that reads it.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> Missing(IrDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var missing = new List<string>();
        foreach (var twice in document.Unknowns.GroupBy(u => (u.Object, u.Path)).Where(g => g.Count() > 1))
            missing.Add($"{twice.Key.Object} {twice.Key.Path} is listed {twice.Count()} times");

        foreach (var type in document.Types.Values)
        {
            if (type.Identity is not { Owner: IrTypeOwner.Procedure or IrTypeOwner.Query } identity)
                continue;
            for (var i = 0; i < type.Fields.Count; i++)
            {
                var field = type.Fields[i];
                var path = identity.Path + IrPath.Key(field, i);
                var listed = document.Unknowns.Where(u => u.Object == identity.Object && u.Path == path).ToList();
                if (field.Type is IrUnknownType)
                {
                    if (listed.Count == 0)
                        missing.Add($"{identity.Object} {path} is of unknown type, and no unknown is listed there");
                    continue;
                }

                foreach (var reason in field.NullableBecause.Where(r => r.Rule == IrNullRule.Unknown))
                {
                    if (!listed.Any(u => u.At == reason.At || Names(u.Detail, reason.At)))
                        missing.Add($"{identity.Object} {path} may be null for the unknown at {reason.At}, which no unknown listed there names");
                }
            }
        }

        return missing;
    }

    /// <summary>
    /// Whether a detail names <paramref name="place"/> among the others an entry rests on: "… at a.sql:4:1, a.sql:9:5 too." A place
    /// is matched whole, after "at " or ", " and before "," or " too.", so <c>a.sql:4:1</c> is not found in <c>ba.sql:4:1</c>.
    /// </summary>
    private static bool Names(string detail, string place) =>
        Before.Any(before => After.Any(after => detail.Contains(before + place + after, StringComparison.Ordinal)));

    private static readonly string[] Before = ["at ", ", "];
    private static readonly string[] After = [",", " too."];
}
