using Haruspex.SqlServer.Inference.Lattice;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The digits an int column of a set operation in parentheses counts beside a decimal where the operation it is inside is the same. The server combines
/// both in one step, so <c>(3 UNION ALL 70000)</c> counts 5 there, but an int's 10 anywhere else (observed:
/// <c>An_intersect_and_an_except_count_the_digits_of_their_first_query_and_a_union_its_types</c>).
/// </summary>
/// <param name="Kind">The operation.</param>
/// <param name="Digits">What the column counts.</param>
internal sealed record RunDigits(SetKind Kind, IntDigits Digits);
