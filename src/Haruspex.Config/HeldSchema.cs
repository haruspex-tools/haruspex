namespace Haruspex.Config;

/// <summary>A schema in a file that has an address, as <see cref="SchemaAddresses"/> finds it.</summary>
/// <param name="Schema">The schema.</param>
/// <param name="Written">The address as it writes it, without its fragment; null for a file's root that writes none.</param>
/// <param name="Path">Its place from the file's root, as problems write one.</param>
/// <param name="Draft">The draft it is read by.</param>
internal sealed record HeldSchema(JsonValue Schema, string? Written, string Path, SchemaDraft Draft)
{
    /// <summary>Whether its draft ignores the address where it is written (<see cref="SchemaAddresses.Ignored(JsonValue)"/>).</summary>
    public bool Ignored { get; init; }

    /// <summary>Whether its address, and each one around it, is a valid URI, so that what is resolved against it is sure.</summary>
    public bool Clean { get; init; }

    /// <summary>
    /// Whether it is surely a schema with that address: it is in a place that holds one, in a dialect haruspex reads, and the address is a URI without a
    /// fragment that means the same wherever the project is.
    /// </summary>
    public bool Sure { get; init; }
}
