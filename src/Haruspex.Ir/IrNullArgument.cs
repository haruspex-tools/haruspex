namespace Haruspex.Ir;

/// <summary>
/// What a NULL argument for a parameter does to a call (0.43): the body never tests it for NULL, or nothing was kept of why
/// (<see cref="IrNullUntested"/>); the body tests it, and a NULL may still not fail a call (<see cref="IrNullAccepted"/>); or a
/// NULL fails every call (<see cref="IrNullRefused"/>). One value where <see cref="IrParameter"/> held three properties side by
/// side, so a parameter can't both refuse NULL and say why it is accepted, nor have a refused default without refusing NULL: the
/// two states the IR's writer refused at write time until then (docs/decisions/0164-every-file-haruspex-writes-is-checked-against-its-schema.md,
/// docs/decisions/0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md). Why a parameter is refused:
/// docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md.
/// </summary>
public abstract record IrNullArgument
{
    /// <summary>Only this assembly derives a case, so the set is closed (docs/decisions/0031-the-model-is-closed-hierarchies-of-records.md).</summary>
    private protected IrNullArgument()
    {
    }
}
