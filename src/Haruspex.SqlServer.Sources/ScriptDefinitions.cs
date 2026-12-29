using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// What one script's statements leave of each procedure, function, view or synonym it defines, alters or drops, played in batch order as
/// sqlcmd runs it. Within a script the order is known, so the definition that stands is the last one that runs: a stub created
/// and then altered is its <c>ALTER</c>, one dropped and created again its last <c>CREATE</c>
/// (<c>docs/decisions/0080-the-last-definition-in-a-script-stands.md</c>).
/// </summary>
/// <remarks>
/// Each statement does what the server does with it (observed: <c>ExecObservationTests.Definitions.cs</c>). A <c>CREATE</c>
/// of a name that stands already is refused (2714), so the first stands and the second is reported as a definition twice, as
/// across scripts. <c>CREATE OR ALTER</c> and <c>ALTER</c> replace the whole definition; an <c>ALTER</c> of a name that doesn't
/// exist is refused (208) and leaves none. A <c>DROP</c>, <c>DROP … IF EXISTS</c> or a drop under <c>IF OBJECT_ID(name) IS NOT
/// NULL</c> leaves none. A drop under any other condition may not run, so a <c>CREATE</c> after it may be refused or not: which
/// definition stands is in doubt, and the doubt is recorded. A statement that names an object this script hasn't defined yet is
/// about what stands before the script, which only the folder's other scripts can say; <see cref="DefinitionsInEffect"/> settles
/// that once every script is read.
/// <para>
/// <b>In a transaction</b> that isn't surely committed, a definition or a drop may be rolled back, and what stood before it stands (decision 0264). The last one that runs is
/// kept, with what the script says of the transaction, until one that surely stands replaces it. A <c>CREATE</c> doesn't replace one that may have been rolled back: it is
/// refused where that stood. One whose name differs in case leaves one object or two, a doubt that lasts for the rest of the script.
/// </para>
/// <para>
/// A name is looked up ignoring case, but where the database counts it <c>CREATE OR ALTER</c> of <c>dbo.cafe</c> makes a second object beside
/// <c>dbo.Cafe</c>, and a <c>DROP … IF EXISTS</c> of it finds none, both without an error (observed: the same class). So where the name differs in case from
/// that of what stands, the collation says whether it is that object's; where that isn't known, the definition is in doubt for the rest of the script
/// (<c>docs/decisions/0119-names-that-differ-only-in-case-are-an-error.md</c>). So for an <c>ALTER</c>: where the
/// name isn't the object's it is refused, unless another of that name stood before the script.
/// </para>
/// </remarks>
/// <typeparam name="T">A procedure, a function, a view's definition, or a synonym.</typeparam>
/// <param name="names">How the database compares names.</param>
/// <param name="diagnostics">Where a second <c>CREATE</c> in the script is reported.</param>
/// <param name="sameKind">
/// Whether a definition may replace another in place. A function's kind (scalar, inline or multi-statement) can't change by
/// <c>ALTER</c> or <c>CREATE OR ALTER</c>: the server refuses it (2010) and the earlier definition stands (observed:
/// A_function_s_kind_cannot_change_by_alter). A procedure or a view has no kind.
/// </param>
internal sealed class ScriptDefinitions<T>(NameComparison names, List<Diagnostic> diagnostics, Func<T, T, bool> sameKind)
    where T : class
{
    /// <summary>For a procedure or a view, which any definition may replace.</summary>
    public ScriptDefinitions(NameComparison names, List<Diagnostic> diagnostics)
        : this(names, diagnostics, (_, _) => true)
    {
    }

    /// <summary>Each object the script names, in the order it first names it.</summary>
    private readonly Dictionary<ObjectName, State> objects = [];

    /// <summary>A <c>CREATE</c> of <paramref name="name"/>, or the <c>CREATE OR ALTER</c> that <paramref name="orAlter"/> records.</summary>
    public void Create(ObjectName name, T definition, SourceLocation at, Redefinition? orAlter = null, DefinitionRuns? within = null)
    {
        var state = Of(name);
        var match = Match(state, name);
        if (match != NameMatch.Same && (state.MaybeUndone ?? (state.Within is { IsCommitted: false } open ? open : null)) is { } undone && (match == NameMatch.Different || (orAlter ?? state.MaybeDropped) is null))
        {
            // Rolled back, the earlier one leaves this alone, and otherwise there may be two. Whatever replaces either later may leave the other.
            Set(name, state with { Name = name, Standing = definition, At = at, Established = true, MaybeUndone = undone, MaybeDropped = null, Within = within });
        }
        else if (match == NameMatch.Different)
        {
            diagnostics.Add(SchemaDeclarations.Twice(name, at, state.Name, state.At));
        }
        else if (match == NameMatch.Unsure && (orAlter ?? state.MaybeDropped) is { } either)
        {
            // One object, which this replaces, or two. The later definition is kept, as one object's would be.
            Set(name, state with { Name = name, Standing = definition, At = at, Established = true, MaybeTwo = state.MaybeTwo ?? either with { InAnotherCaseThan = state.Name }, MaybeDropped = null, Within = within });
        }
        else if (state.Standing is null || (orAlter is not null && sameKind(state.Standing, definition)))
        {
            Set(name, state with { Name = name, Standing = definition, At = at, Established = true, Dropped = false, Doubt = null, MaybeDropped = null, Within = within });
        }
        else if (state.MaybeDropped is { } maybe)
        {
            // Dropped, the CREATE stands; not, it is refused and the earlier one does. The model keeps the earlier, with the doubt.
            Set(name, state with { Established = true, Doubt = maybe, MaybeDropped = null });
        }
        else if (!state.Established)
        {
            // Only altered so far: if the ALTER ran, the CREATE is refused; if it didn't, the CREATE stands. In a name that may be another's, it may make a second object.
            Set(name, state with { Established = true, Doubt = state.Why, MaybeTwo = state.MaybeTwo ?? (match == NameMatch.Unsure ? state.Why : null) });
        }
        else if (orAlter is null && state.Within is { IsCommitted: false })
        {
            // Rolled back, the earlier one leaves the name to this CREATE, as a script without an error has it. The model keeps the doubt.
        }
        else if (orAlter is null)
        {
            diagnostics.Add(SchemaDeclarations.Twice(name, at, state.Name, state.At));
        }

        // Otherwise a CREATE OR ALTER that would change a function's kind, which is refused: the earlier definition stands.
    }

    /// <summary>An <c>ALTER</c> of <paramref name="name"/>, which <paramref name="why"/> records.</summary>
    public void Alter(ObjectName name, T definition, SourceLocation at, Redefinition why, DefinitionRuns? within = null)
    {
        var state = Of(name);
        var match = Match(state, name);
        if (match == NameMatch.Different)
        {
            // Where the earlier one may have been rolled back, this may be the only one: no error, but a doubt, as Create leaves.
            if ((state.MaybeUndone ?? (state.Within is { IsCommitted: false } open ? open : null)) is { } undone)
                Set(name, state with { Name = name, Standing = definition, At = at, Why = state.Why ?? why, MaybeUndone = undone, MaybeDropped = null, Within = within });
            else
                diagnostics.Add(SchemaDeclarations.Twice(name, at, state.Name, state.At));
            return;
        }

        if (match == NameMatch.Unsure)
        {
            // One object, which this replaces, or two, where the second may have stood before the script.
            Set(name, state with { Name = name, Standing = definition, At = at, Why = state.Why ?? why, MaybeTwo = state.MaybeTwo ?? why with { InAnotherCaseThan = state.Name }, MaybeDropped = null, Within = within });
            return;
        }

        // After a drop it is refused, as it is when it would change a function's kind: either way, what stood stands.
        if (state.Dropped || (state.Standing is { } standing && !sameKind(standing, definition)))
            return;

        // Whatever stood, or may have, the ALTER replaces it; if nothing did, it is refused and there is none. So it stands.
        Set(name, state with { Name = name, Standing = definition, At = at, Why = state.Why ?? why, Doubt = null, MaybeDropped = null, Within = within });
    }

    /// <summary>
    /// A drop of <paramref name="name"/>, which <paramref name="why"/> records: <paramref name="certain"/> when it runs whenever the
    /// object exists, false when it is under a condition that may be false. <paramref name="finds"/>, when given, is the test an
    /// <c>OBJECT_ID</c> with a type makes of what stands, which must find it for the drop to be certain.
    /// </summary>
    public void Drop(ObjectName name, Redefinition why, bool certain, Func<T, bool>? finds = null, DefinitionRuns? within = null)
    {
        var state = Of(name);
        var match = Match(state, name);
        if (match == NameMatch.Different)
            return;

        // Rolled back, it leaves what stood, which is unknown until something surely replaces it. Of a name this script hasn't defined, it is a change of another's.
        if (within is { IsCommitted: false })
        {
            if (state.Standing is not null || certain)
                Set(name, state with { Why = state.Why ?? why, Within = within });
            return;
        }

        if (certain && finds is not null && (state.Standing is not { } standing || !finds(standing)))
            certain = false;
        if (certain && match == NameMatch.Same && state is { MaybeTwo: null, MaybeUndone: null })
        {
            Set(name, state with { Standing = null, Dropped = true, Established = true, Why = state.Why ?? why, Doubt = null, MaybeDropped = null, Within = within });
        }
        else if (state.Standing is not null)
        {
            // Of a name this script hasn't defined, a drop that may not run is not followed, as no conditional statement is.
            Set(name, state with { MaybeDropped = why });
        }
    }

    /// <summary>What the script leaves of each object it names, in the order it first names them.</summary>
    public IEnumerable<ScriptOutcome<T>> Outcomes =>
        objects.Select(o => new ScriptOutcome<T>(o.Key, o.Value.Standing, o.Value.At, o.Value.Established, o.Value.MaybeTwo ?? o.Value.Doubt ?? (o.Value.Established && o.Value.Standing is not null ? null : o.Value.Why), o.Value.MaybeUndone ?? o.Value.Within));

    private State Of(ObjectName name) => objects.GetValueOrDefault(name) ?? new State(name, null, null, false, false, null, null, null, null, null, null);

    /// <summary>Whether <paramref name="name"/> is that of what stands, which differs from it in case at most; it is where nothing stands.</summary>
    private NameMatch Match(State state, ObjectName name)
    {
        if (state.Standing is null)
            return NameMatch.Same;
        var (schema, own) = (names.Compare(state.Name.Schema, name.Schema), names.Compare(state.Name.Name, name.Name));
        return schema == NameMatch.Different || own == NameMatch.Different ? NameMatch.Different : schema == NameMatch.Same ? own : schema;
    }

    private void Set(ObjectName name, State state) => objects[name] = state;

    /// <summary>One object's state as the script has run so far.</summary>
    /// <param name="Name">The name as the definition that stands writes it.</param>
    /// <param name="Standing">The definition that stands, or null for none.</param>
    /// <param name="At">Where <paramref name="Standing"/> is.</param>
    /// <param name="Established">
    /// Whether the script itself made what stands, by a <c>CREATE</c>, a <c>CREATE OR ALTER</c> or a drop, rather than only altering
    /// what stood before it.
    /// </param>
    /// <param name="Dropped">Whether the script's last say was a drop, after which an <c>ALTER</c> is refused.</param>
    /// <param name="Why">The script's first <c>ALTER</c> or drop of it, which the folder's pass records when another script changes it too.</param>
    /// <param name="Doubt">The statement that leaves which definition stands in doubt, or null when none does.</param>
    /// <param name="MaybeDropped">A drop under a condition that may be false since the last definition, or null.</param>
    /// <param name="MaybeTwo">
    /// The first statement that leaves in doubt whether a name in another case than what stood made a second object, or null. Nothing later in the script
    /// settles it, since each statement may be about either.
    /// </param>
    /// <param name="MaybeUndone">
    /// The first transaction, perhaps rolled back, of a definition or drop that a <c>CREATE</c> in another case follows, or null. Nothing later in the script settles whether
    /// there are two objects.
    /// </param>
    /// <param name="Within">The transaction the last definition or drop is in, which may be rolled back; null for none.</param>
    private sealed record State(ObjectName Name, T? Standing, SourceLocation? At, bool Established, bool Dropped, Redefinition? Why, Redefinition? Doubt, Redefinition? MaybeDropped, Redefinition? MaybeTwo, DefinitionRuns? MaybeUndone, DefinitionRuns? Within);
}
