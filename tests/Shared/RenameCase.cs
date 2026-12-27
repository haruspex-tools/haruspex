using Haruspex.Ir;

namespace Haruspex.TestSupport;

/// <summary>
/// A database whose scripts, or a body in them, rename or move an object, with what a procedure then returns and what haruspex says of it:
/// the unit tests ask haruspex, and the differential tests ask the server too.
/// </summary>
/// <param name="Returned">What the server returns: each result set's columns with their rows (<c>v: NULL | x</c>), or an error's number (<c>! 208</c>).</param>
/// <param name="Said">What haruspex says of <see cref="Reader"/>'s results, as <see cref="Say"/> writes them.</param>
/// <param name="Batches">The batches of the one script that makes the database, its rows' <c>INSERT</c>s among them, each in a batch of its own.</param>
public sealed record RenameCase(string Returned, string Said, params IReadOnlyList<string> Batches)
{
    /// <summary>The procedure asked about.</summary>
    public string Reader { get; init; } = "dbo.p";

    /// <summary>What runs before it: a body that renames, usually.</summary>
    public string First { get; init; } = "";

    /// <summary>The statement every reason names, with its place; null where the reason is another.</summary>
    public string? Named { get; init; } = "sp_rename";

    /// <summary>What an earlier version of the project left in the database, which no script of it says.</summary>
    public string Before { get; init; } = "";

    /// <summary>The database's script as haruspex reads it, without the rows.</summary>
    public string Script => string.Join("\nGO\n", Batches.Where(b => !b.StartsWith("INSERT ", StringComparison.Ordinal))) + "\nGO\n";

    /// <summary>
    /// What a document says of its one procedure's results: <c>unknown</c>, or each result's fields as <c>name type</c>, with <c>?</c> when
    /// it may be null and a range that a <c>CHECK</c> gives, after <c>one of</c> when it has one row at most.
    /// </summary>
    /// <param name="document">What was inferred.</param>
    public static string Say(IrDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Objects[0].Results is not { } results ? "unknown" : results.Count == 0 ? "nothing" : string.Join(" // ", results.Select(Result));

        string Result(IrResult result) =>
            (result.Cardinality is IrCardinality.One or IrCardinality.AtMostOne ? "one of " : "")
            + (result.Type is IrUnknownType or IrArray { Items: IrUnknownType } ? "unknown" : string.Join(", ", IrNavigation.Fields(document, result.Type).Select(Field)));

        static string Field(IrField field) => $"{field.Name} " + (field.Type is IrScalar scalar ? $"{scalar.Sql}{(field.Nullable ? "?" : "")}{Range(scalar)}" : "unknown");

        static string Range(IrScalar scalar) =>
            scalar.Facets is { Min: { From.Kind: IrFactSourceKind.Check } min, Max: { From.Kind: IrFactSourceKind.Check } max } ? $" {min.Value}..{max.Value}" : "";
    }
}
