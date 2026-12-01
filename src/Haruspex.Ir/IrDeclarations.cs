using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// What a document's declarations say JSON is: the columns, endpoints, parameters and CLR functions a person declared to hold JSON
/// of a schema, each with the hash of every file it read. They are the files the declared claims rest on, which a comparison reports
/// a change of. Written under one key, <c>declarations</c>, so that none is read for a part of the document of the same name (an
/// object's <c>parameters</c>, a table type's <c>columns</c>). Two are equal when they hold the same declarations in any order, as
/// the file sorts them (<see cref="IrDocumentOrder"/>).
/// </summary>
public sealed record IrDeclarations
{
    /// <summary>
    /// The columns the config file declares to hold JSON of a schema, each with the files it read (0.28), sorted by column. Empty
    /// when none is declared.
    /// </summary>
    public EquatableArray<IrColumnDeclaration> Columns { get; init; } = [];

    /// <summary>
    /// The external REST endpoints the config file declares a response for, each with the files it read (0.36), sorted by
    /// endpoint. Empty when none is declared.
    /// </summary>
    public EquatableArray<IrEndpointDeclaration> Endpoints { get; init; } = [];

    /// <summary>
    /// The procedures' and functions' parameters declared to hold JSON of a schema, each with the files it read (0.37), sorted by
    /// parameter. Empty when none is declared.
    /// </summary>
    public EquatableArray<IrParameterDeclaration> Parameters { get; init; } = [];

    /// <summary>
    /// The CLR functions' values and table functions' columns declared to return JSON of a schema, each with the files it read
    /// (0.40), sorted by function and then column. Empty when none is declared.
    /// </summary>
    public EquatableArray<IrFunctionDeclaration> Functions { get; init; } = [];

    /// <summary>Whether nothing is declared, so that a document leaves <c>declarations</c> out.</summary>
    public bool IsEmpty => Columns.Count == 0 && Endpoints.Count == 0 && Parameters.Count == 0 && Functions.Count == 0;

    /// <summary>Whether <paramref name="other"/> holds the same declarations, in any order.</summary>
    public bool Equals(IrDeclarations? other) =>
        other is not null
        && IrDocumentOrder.Columns(this).SequenceEqual(IrDocumentOrder.Columns(other))
        && IrDocumentOrder.Endpoints(this).SequenceEqual(IrDocumentOrder.Endpoints(other))
        && IrDocumentOrder.Parameters(this).SequenceEqual(IrDocumentOrder.Parameters(other))
        && IrDocumentOrder.Functions(this).SequenceEqual(IrDocumentOrder.Functions(other));

    /// <summary>A hash that ignores order, as equality does.</summary>
    public override int GetHashCode() => HashCode.Combine(Columns.Count, Endpoints.Count, Parameters.Count, Functions.Count);
}
