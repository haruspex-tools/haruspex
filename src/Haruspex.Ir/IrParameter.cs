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
    /// For an input parameter a NULL argument fails every call of (0.43), each statement that ends a path the NULL takes, in the
    /// order of the body; empty for every other parameter. A client may then refuse NULL itself, which changes nothing the
    /// procedure would have done. Why: docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md.
    /// </summary>
    public EquatableArray<IrRefusal> RefusedBy { get; init; } = [];

    /// <summary>
    /// For an input parameter the body tests for NULL that a NULL argument may still not fail a call of (0.43), why: one reason of
    /// the rule <see cref="IrNullRule.NullAccepted"/>. Empty for a refused parameter, and for one the body never tests for NULL. It
    /// explains, and claims nothing an empty list doesn't: either way a caller may send NULL.
    /// </summary>
    /// <remarks>Each reason must be of that rule, which the schema requires: any other throws.</remarks>
    public EquatableArray<IrNullReason> AcceptedBecause
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = IrReasonRules.Only(value, "IrParameter.AcceptedBecause", IrNullRule.NullAccepted);
        }
    } = [];

    /// <summary>
    /// Whether a NULL argument fails every call (<see cref="RefusedBy"/>), so a caller may not send one. False claims nothing: a
    /// caller may send NULL.
    /// </summary>
    public bool RefusesNull => RefusedBy.Count > 0;

    /// <summary>
    /// For a refused parameter (<see cref="RefusesNull"/>) whose declared default is the literal NULL (0.45), true: a call that
    /// leaves it out sends NULL and fails as one that sends it, so its default is refused too. False for every other parameter, so
    /// false says nothing of what the default is: the fact is written only where it decides a claim.
    /// Why: docs/decisions/0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md.
    /// </summary>
    public bool DefaultRefused { get; init; }

    /// <summary>Whether a caller may leave it out: it has a default, and that default is not a NULL the procedure refuses.</summary>
    public bool MayBeLeftOut => HasDefault && !DefaultRefused;
}
