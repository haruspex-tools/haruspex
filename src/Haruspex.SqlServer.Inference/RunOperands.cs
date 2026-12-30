using Haruspex.Collections;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The operands of a column of a set operation in parentheses, for where the operation it is inside is the same. The server combines both in one step,
/// so <c>(3 UNION ALL 70000)</c> counts 5 digits there, but an int's 10 anywhere else, and a bigint beside money counts its own 19 there though the
/// column is money (observed: <c>An_intersect_and_an_except_count_the_digits_of_their_first_query_and_a_union_its_types</c>).
/// </summary>
/// <param name="Kind">The operation.</param>
/// <param name="Fewest">What the step combines, each int counting the fewest digits it may.</param>
/// <param name="Most">The same, each counting the most.</param>
internal sealed record RunOperands(SetKind Kind, EquatableArray<Operand> Fewest, EquatableArray<Operand> Most);
