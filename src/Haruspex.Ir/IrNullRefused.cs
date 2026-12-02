using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// A NULL argument fails every call, so a caller may not send one; a client may then refuse NULL itself, which changes nothing the
/// procedure would have done. Inference refuses only an input parameter that isn't table-valued, and the reader refuses a refused
/// OUTPUT or table-valued one; the type itself can be built on any parameter.
/// </summary>
public sealed record IrNullRefused : IrNullArgument
{
    /// <param name="by">Each statement that ends a path the NULL takes, in the order of the body: at least one.</param>
    /// <param name="defaultRefused">Whether the declared default is the literal NULL (0.45), so a call that leaves the parameter out fails too.</param>
    public IrNullRefused(EquatableArray<IrRefusal> by, bool defaultRefused)
    {
        By = by;
        DefaultRefused = defaultRefused;
    }

    /// <summary>Each statement that ends a path the NULL takes, in the order of the body: at least one, and an empty list throws.</summary>
    public EquatableArray<IrRefusal> By
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value.Count > 0 ? value : throw new ArgumentException("IrNullRefused.By can't be empty: a refused parameter names what refuses it.", nameof(value));
        }
    }

    /// <summary>
    /// Whether the declared default is the literal NULL (0.45): a call that leaves the parameter out sends NULL and fails as one
    /// that sends it, so the default is refused too. Said only of a refused parameter, where it decides whether the parameter may
    /// be left out, and only of one with a default, which the IR's schema holds when the file is written, since a <c>with</c> on
    /// the parameter sets its default and its NULL argument one at a time (decision 0165, choice 4). Why:
    /// docs/decisions/0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md.
    /// </summary>
    public bool DefaultRefused { get; init; }
}
