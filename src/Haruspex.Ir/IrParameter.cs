using Haruspex.Collections;

namespace Haruspex.Ir;

/// <param name="Name">The parameter's name as declared, including any sigil such as <c>@</c>.</param>
/// <param name="Type">
/// The declared type, with its facts: what the parameter keeps of a value a caller sends, and so the rule a client checks a
/// value against before sending it (a longer string is cut short, a decimal of more places rounded).
/// </param>
/// <param name="HasDefault">Whether the caller may omit it.</param>
/// <param name="IsOutput">Whether it is an output parameter.</param>
public sealed record IrParameter(string Name, IrType Type, bool HasDefault, bool IsOutput)
{
    /// <summary>
    /// For a table-valued parameter whose type the document defines (0.26), the key of its definition in
    /// <see cref="IrDocument.TableTypes"/>; null for every other parameter.
    /// </summary>
    public string? TableType { get; init; }

    /// <summary>
    /// The database's description of the parameter (0.33), from an extended property the config file names; null when it has none. Documentation, not a claim, so
    /// <see cref="IrComparison"/> reports no change in it. Why: docs/decisions/0128-a-column-s-description-reaches-the-fields-that-are-that-column.md.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// For a parameter declared to hold JSON of a schema (0.37, <see cref="IrDeclarations.Parameters"/>), what a non-null value of it
    /// parses to, as declared: the JSON a caller is to send, which <see cref="Type"/>, the text it is sent as, still bounds. Null
    /// for every other parameter. Why: docs/decisions/0143-a-parameter-s-json-may-be-declared.md.
    /// </summary>
    public IrType? Content { get; init; }

    /// <summary>
    /// What a NULL argument does (0.43): untested, accepted with why, or refused with what refuses it, one value so the three can't
    /// disagree (<see cref="IrNullArgument"/>). Untested unless a walk of the body said otherwise. Inference walks no OUTPUT or
    /// table-valued parameter, and the reader refuses one that is refused; nothing here holds either.
    /// </summary>
    public IrNullArgument Null
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = new IrNullUntested();

    // The four below are read from Null, never stored, and can't be set: they stay for the code that only reads a parameter (the
    // comparison, the fit, the Zod emitter, explain and the tests), which would otherwise each switch over the cases to ask one
    // question. Code that builds or writes a parameter uses Null.

    /// <summary>For a refused parameter, each statement that ends a path the NULL takes (<see cref="IrNullRefused.By"/>); empty for every other.</summary>
    public EquatableArray<IrRefusal> RefusedBy => Null is IrNullRefused refused ? refused.By : [];

    /// <summary>For an accepted parameter, why (<see cref="IrNullAccepted.Because"/>); empty for every other.</summary>
    public EquatableArray<IrNullReason> AcceptedBecause => Null is IrNullAccepted accepted ? accepted.Because : [];

    /// <summary>
    /// Whether a NULL argument fails every call (<see cref="IrNullRefused"/>), so a caller may not send one. False claims nothing: a
    /// caller may send NULL.
    /// </summary>
    public bool RefusesNull => Null is IrNullRefused;

    /// <summary>
    /// Whether a refused parameter's declared default is a NULL it refuses (<see cref="IrNullRefused.DefaultRefused"/>). False for
    /// every other parameter, so false says nothing of what the default is: the fact is written only where it decides a claim.
    /// </summary>
    public bool DefaultRefused => Null is IrNullRefused { DefaultRefused: true };

    /// <summary>Whether a caller may leave it out: it has a default, and that default is not a NULL the procedure refuses.</summary>
    public bool MayBeLeftOut => HasDefault && !DefaultRefused;
}
