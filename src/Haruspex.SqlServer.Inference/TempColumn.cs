using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>A column of a <see cref="KnownTable"/>.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Value">What it may hold: the type of every value, and why one may be null.</param>
/// <param name="Declaration">
/// The table definition that declared it (<c>CREATE TABLE</c>, <c>ALTER TABLE … ADD</c>), with its constraints, when it was
/// declared; null for a column <c>SELECT … INTO</c> made. A declared column's value comes from its declaration alone, so a
/// write never changes it: <c>NOT NULL</c> is enforced, and a write converts to the declared type. A column made by
/// <c>SELECT … INTO</c> has a type, but its nullability is SQL Server's own reading of the select, which haruspex does not
/// reproduce (observed), so each write joins with what it held.
/// </param>
/// <param name="Identity">
/// Whether it is an identity column, which an insert without a column list skips: true or false when known, null when it
/// may be (a column <c>SELECT … INTO</c> copied from one it can't see the properties of).
/// </param>
/// <param name="Json">
/// What a declared <c>nvarchar(max)</c> column holds as JSON, from every write to it; null when it is not traced,
/// and it reads as its declaration.
/// </param>
internal sealed record TempColumn(string Name, Value Value, DeclaredTable? Declaration, bool? Identity = false, JsonSlot? Json = null)
{
    /// <summary>
    /// Whether it is declared computed (<c>b AS a * 2</c>), so that an insert without a column list skips it, as it does an
    /// identity column (observed: Insert_exec_maps_the_callees_columns_to_the_targets_by_position). A column
    /// <c>SELECT … INTO</c> made is never one.
    /// </summary>
    public bool IsComputed => Declaration?.Columns.Any(c => c.IsComputed && NameComparison.Folds(c.Name, Name)) == true;

    /// <summary>Whether it is computed, or was on one of the paths that met here (<see cref="Join"/>), whose declaration is then forgotten.</summary>
    public bool MayBeComputed { get => field || IsComputed; init; }

    /// <summary>
    /// The width of a character of its string, by its collation (<c>Typer.CharacterWidths.cs</c>): a declared column's own
    /// COLLATE, and the collation of what <c>SELECT … INTO</c> made it from; unknown for a column declared without one, whose
    /// collation is tempdb's.
    /// </summary>
    public CharacterWidths Widths { get; init; } = CharacterWidths.Unknown;

    /// <summary>
    /// Whether a primary key added after the column was made covers it, so that it refuses NULL whatever a write tries: SQL Server
    /// adds one only over columns that don't allow NULL (8111), so the column never held one either (observed:
    /// A_primary_key_added_to_a_temporary_table_makes_its_column_refuse_null). A declared column's own declaration says so already.
    /// </summary>
    public bool RefusesNull { get; init; }

    /// <summary>
    /// For a declared column, what its writes stored in it: the join of every value each wrote, converted to its type
    /// (<see cref="Typer.AsStored"/>), the default or NULL of each that left it out among them; null while no write has stored a
    /// row. A table the body creates starts empty, so this is everything it holds (decision 0155). A write that isn't read
    /// stores its declaration, which every later join keeps. Unused for a column <c>SELECT … INTO</c> made, whose
    /// <see cref="Value"/> is what it holds, and for a computed column, which is computed when it is read.
    /// </summary>
    public Value? Stored { get; init; }

    /// <summary>What the column holds, its JSON aside: a declared column its declaration met with what was stored (<see cref="Value.Held"/>).</summary>
    public Value Holds => Declaration is null || IsComputed ? Value : Value.Held(Value, Stored);

    /// <summary>What a read of the column gives: its value, holding the JSON its writes put in it, and never null when it refuses NULL.</summary>
    public Value Read
    {
        get
        {
            // A value stored is read as it was stored, so nothing computes it again (Value.ComputedAgain),
            // and a column that refuses NULL refused it then (Value.ListConverted).
            var value = Json is { } slot ? slot.Read(Holds) : Holds;
            value = value.ComputedAgain is null && value.Differs is null && value.ListConverted.Count == 0 ? value : value with { ComputedAgain = null, Differs = null, ListConverted = [], Digits = value.Digits, Pieces = value.Pieces };

            // A stored column holds text, whatever expression gave it, which SQL Server never takes for JSON (observed: temporary_kept in
            // RawJsonObservationTests); a computed one is computed where it is read.
            value = MayBeComputed ? value : value.Marked(neverRaw: true, surelyJson: false);
            return RefusesNull && value.Shape is not UnknownShape ? value.WithNullableBecause([]) : value;
        }
    }

    /// <summary>
    /// The same column on either of two paths, each fact joined in its own lattice: its value (<see cref="Value.Join"/>), its
    /// JSON (<see cref="JsonSlot.Join"/>, untraced when either path doesn't trace it), what was stored (a path that stored no row
    /// adds none), and its declaration and identity, each kept when both paths agree and otherwise not known. A column declared on
    /// some paths only, or differently, is not guaranteed by either declaration, so it holds what either path's reads give, joins
    /// later writes like a column <c>SELECT … INTO</c> made, and is never read again from one path's declaration.
    /// </summary>
    /// <param name="at">Where the paths meet.</param>
    /// <param name="what">The column's name with its table's, for an unknown.</param>
    public static TempColumn Join(TempColumn c, TempColumn d, SourceLocation at, string what) => ReferenceEquals(c.Declaration, d.Declaration) ? c with
    {
        Value = Value.Join(c.Value, d.Value, at, what),
        Stored = d.Stored is null ? c.Stored : Value.JoinStored(c.Stored, d.Stored, at, what),
        Identity = c.Identity == d.Identity ? c.Identity : null,
        Json = c.Json is { } x && d.Json is { } y ? JsonSlot.Join(x, y) : null,
        RefusesNull = c.RefusesNull && d.RefusesNull,
        MayBeComputed = c.MayBeComputed || d.MayBeComputed,
        Widths = c.Widths.Meet(d.Widths),
    }
    : c with
    {
        Value = Value.Join(c.Holds, d.Holds, at, what),
        Stored = null,
        Declaration = null,
        Identity = c.Identity == d.Identity ? c.Identity : null,
        Json = c.Json is { } j && d.Json is { } k ? JsonSlot.Join(j, k) : null,
        RefusesNull = c.RefusesNull && d.RefusesNull,
        MayBeComputed = c.MayBeComputed || d.MayBeComputed,
        Widths = c.Widths.Meet(d.Widths),
    };
}
