using Haruspex.Ir;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The unknowns converted to a type they don't decide, by where each is, for the whole document: those assigned to a variable
/// of a declared type (<c>Walker.Assign</c>), and those written to a column whose type is fixed already, one <c>SELECT … INTO</c>
/// made or a recursive CTE's (<see cref="Value.JoinConverted"/>), or stored in a declared column, which then holds its declaration
/// (<see cref="Typer.AsStored"/>). The variable or column keeps its type, so the unknown reaches a result only as a reason it may
/// be null (<see cref="IrNullRule.Unknown"/>), which names the unknown's place and nothing more. The IR lists such an unknown at
/// each place it reaches, with its reason and why (decision 0223), and this is where <see cref="IrBuilder"/> finds them.
/// </summary>
/// <remarks>
/// One for the document, not one for each body: a procedure's result may hold a variable of a procedure it calls, so the unknown
/// a callee's variable was assigned reaches the caller's results. A place is a source location, which names one place in one file
/// whichever body reads it.
/// </remarks>
internal sealed class AssignedUnknowns
{
    private static readonly Comparer<(IrUnknownReason Reason, string Detail)> Order =
        Comparer<(IrUnknownReason Reason, string Detail)>.Create((a, b) => a.Reason != b.Reason ? a.Reason.CompareTo(b.Reason) : string.CompareOrdinal(a.Detail, b.Detail));

    private readonly Dictionary<string, SortedSet<(IrUnknownReason Reason, string Detail)>> byPlace = new(StringComparer.Ordinal);

    /// <summary>What the reading of a table-valued function in progress says, which takes what is recorded, for each call to be given with its own places; null outside one.</summary>
    public ReadingRecords? Reading { get; set; }

    /// <summary>Records one unknown at a place.</summary>
    public void Record((string Place, IrUnknownReason Reason, string Detail) unknown)
    {
        if (Reading is { } reading)
        {
            reading.Add(unknown);
            return;
        }

        if (!byPlace.TryGetValue(unknown.Place, out var found))
            byPlace[unknown.Place] = found = new(Order);
        found.Add((unknown.Reason, unknown.Detail));
    }

    /// <summary>Records every unknown in <paramref name="shape"/>, the value assigned, by its place.</summary>
    public void Record(Shape shape)
    {
        switch (shape)
        {
            case UnknownShape unknown:
                Record((unknown.At.ToString(), unknown.Reason, unknown.Detail));
                break;
            case OpaqueShape opaque:
                Record(opaque.Why);
                break;
            // Defensive: no case is known that needs it. An unknown in the content reaches a result inside the JSON's shape, as an
            // unknown type IrBuilder lists already, and JSON_VALUE and OPENJSON WITH are nullable by their own rules, never for it.
            // Recording it costs nothing, and a null reason that names it, if one ever reaches a known type, is still counted.
            case JsonTextShape { Content: { } content }:
                Record(content);
                break;
            case ArrayShape array:
                Record(array.Items);
                break;
            case TupleShape tuple:
                foreach (var element in tuple.Items)
                    Record(element.Type);
                break;
            case RecordShape record:
                Record(record.Values);
                break;
            case UnionShape union:
                foreach (var variant in union.Variants)
                    Record(variant);
                break;
            case ObjectShape obj:
                foreach (var field in obj.Fields)
                    Record(field.Type);
                break;

            // None holds an unknown of its own: a recursive function's node lists its own (IrBuilder.Node), and a table type's row is all known.
            case AnyJsonShape or JsonTextShape or NeverShape or RecursiveShape or ScalarShape or TableRowShape:
                break;
        }
    }

    /// <summary>The unknowns assigned at <paramref name="place"/>, in a fixed order; none when no assignment recorded one there.</summary>
    public IEnumerable<(IrUnknownReason Reason, string Detail)> At(string place) =>
        byPlace.TryGetValue(place, out var found) ? found : [];
}
