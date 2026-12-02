namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What a NULL argument for one input parameter does to a call of its procedure (<see cref="Walker.NullArguments"/>): it is
/// refused when every path the NULL takes ends in an error before any statement with an effect outside the procedure, so a client
/// that refuses the NULL itself changes nothing the procedure would have done (<see cref="NullRefused"/>). Otherwise it is
/// accepted, with the first reason the walk met where the body tests the parameter for NULL (<see cref="NullAccepted"/>), or it
/// is untested and nothing is said (<see cref="NullUntested"/>). The IR's <c>IrNullArgument</c> has the same three cases, and the
/// IR's builder maps one to the other, so a refusal beside a reason for accepting can't be built here either
/// (docs/decisions/0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md). Why:
/// docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md.
/// </summary>
internal abstract record NullArgument
{
    private protected NullArgument()
    {
    }
}
