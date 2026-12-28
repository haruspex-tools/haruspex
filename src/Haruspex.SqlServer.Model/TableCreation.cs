using Haruspex.Collections;

namespace Haruspex.SqlServer.Model;

/// <summary>
/// What a table's <c>CREATE TABLE</c> declares, apart from its columns, <c>CHECK</c>s and <c>DEFAULT</c>s: the keys, foreign keys and
/// names that decide whether SQL Server creates it. Only what the statement itself says: a key an <c>ALTER TABLE</c> or
/// <c>CREATE INDEX</c> adds later is in <see cref="Table.UniqueKeys"/> and not here, since the table is there without it.
/// </summary>
/// <param name="Keys">Its primary key, unique constraints and indexes, column ones first, in declaration order.</param>
/// <param name="ForeignKeys">Its foreign keys, column ones first, in declaration order.</param>
/// <param name="ConstraintNames">The names of its <c>CHECK</c>s and <c>DEFAULT</c>s, where declared: a key or foreign key has its own.</param>
public sealed record TableCreation(EquatableArray<DeclaredKey> Keys, EquatableArray<ForeignKey> ForeignKeys, EquatableArray<DeclaredName> ConstraintNames)
{
    /// <summary>
    /// The first clause of the statement haruspex doesn't read (<c>WITH (LEDGER = ON)</c>, a sparse column), named as T-SQL spells it;
    /// null when every clause is read. Whether the server accepts such a clause isn't known, so neither is whether the table is there.
    /// </summary>
    public string? NotRead { get; init; }

    /// <summary>The seed and increment of its identity column, or null when it has none; the first's, where the statement gives it two.</summary>
    public IdentityNumbers? Identity { get; init; }

    /// <summary>Its <c>PERIOD FOR SYSTEM_TIME</c>, or null when it has none.</summary>
    public SystemPeriod? Period { get; init; }

    /// <summary>Whether it says where its large values are kept (<c>TEXTIMAGE_ON</c>), which only a table with a large column may.</summary>
    public bool PlacesLargeValues { get; init; }

    /// <summary>The clauses a column has twice, in the order written.</summary>
    public EquatableArray<RepeatedClause> Repeated { get; init; } = [];
}
