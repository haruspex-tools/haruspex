using System.Globalization;
using System.Numerics;
using Haruspex.Ir;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// A declared JSON parameter whose declaration allows a number a <c>WITH</c> column certain to run can't hold (6n-h, HAR2108): the call
/// goes on with another number. Why: docs/decisions/0192-a-declared-number-a-read-changes-is-warned-of.md.
/// </summary>
/// <remarks>
/// <para>
/// Observed at compatibility levels 160 and 170, under each of the eight combinations of <c>ANSI_WARNINGS</c>, <c>ARITHABORT</c> and
/// <c>NUMERIC_ROUNDABORT</c> (<c>DeclaredRoundingObservationTests</c>): a decimal or numeric column rounds a digit past its scale, half
/// away from zero, with no error (<c>1.005</c> to 1.01 at <c>decimal(9,2)</c>), unless <c>NUMERIC_ROUNDABORT</c> is on, when it fails
/// (8115), or gives NULL or a value read before where both other options are off. <c>money</c> and <c>smallmoney</c> round to four
/// places whatever the options, and <c>real</c> rounds to the nearest single. So whatever the session, the read never gives the number
/// sent: the column's type can't hold it. The warning rests on no session.
/// </para>
/// <para>
/// A witness is a plain decimal of at most 15 significant digits, at least 1e-6 from 0 and below 1e21: <c>JSON.stringify</c> writes
/// exactly that text for the double it reads as (two such decimals are never the same double), with no exponent, so a caller through
/// the generated function may send it. One with an exponent is HAR2107's, as the column fails on it. A witness that rounds past the
/// column's range is HAR2107's overflow. <c>float</c> holds every double's text exactly (observed), so it changes nothing.
/// </para>
/// </remarks>
internal static partial class ParameterReads
{
    private sealed partial class Search
    {
        /// <summary>
        /// The numbers a column of <paramref name="resolved"/> at the end of <paramref name="steps"/> changes: a few plain ones, the
        /// declaration's bounds there moved inward, and the numbers it lists there, each kept only where the column can't hold it.
        /// The schema then decides which it allows.
        /// </summary>
        private IEnumerable<Candidate> Changed(ResolvedType resolved, List<Step> steps)
        {
            if (resolved.BuiltIn is not { } builtIn || ScalarType.Of(builtIn) is not { } column)
                return [];
            var numbers = Place(steps).OfType<IrScalar>().Where(t => t.Kind == IrScalarKind.Number).ToList();
            return column.Family switch
            {
                TypeFamily.Decimal when column.Precision > 0 =>
                    Rounded(column.Scale, ExactDecimal.Largest(column.Precision, column.Scale), numbers),
                // The lesser end of money's range in size, its greatest: a witness rounding past it on either side would be an overflow.
                TypeFamily.Money when column.Type.Greatest is { } greatest => Rounded(4, greatest, numbers),
                TypeFamily.Approximate when column.Type == BuiltInType.Real => Singles(numbers),
                _ => [],
            };
        }

        /// <summary>
        /// The numbers with a digit past <paramref name="scale"/> that round to at most <paramref name="largest"/> in size: one and
        /// zero with a 5 in the place after the scale (<c>1.005</c>, <c>0.005</c>), the least such number at least 1e-6 where the scale is six
        /// places or more, each declared bound (where it has a digit past the scale) and each moved inward by a 5 in the place after its own
        /// places and the scale, and each listed number; each with what the column rounds it to, half away from zero (observed).
        /// </summary>
        private static IEnumerable<Candidate> Rounded(int scale, ExactDecimal largest, List<IrScalar> numbers)
        {
            var tries = new List<ExactDecimal>();
            var half = ExactDecimal.Of(5, scale + 1);
            tries.AddRange([Add(ExactDecimal.Of(1, 0), half), Add(ExactDecimal.Of(-1, 0), half.Negate()), half, half.Negate()]);
            if (scale >= 6)
                tries.AddRange([Add(ExactDecimal.Of(1, 6), half), Add(ExactDecimal.Of(-1, 6), half.Negate())]);
            foreach (var (bound, inward) in Bounds(numbers))
            {
                var nudge = ExactDecimal.Of(5, Math.Max(scale, bound.Scale) + 1);
                tries.Add(bound);
                tries.Add(Add(bound, inward > 0 ? nudge : nudge.Negate()));
            }

            tries.AddRange(ListedNumbers(numbers));
            foreach (var number in tries.Distinct())
            {
                if (number.Scale <= scale || !WrittenExactly(number))
                    continue;
                var held = Round(number, scale);
                if (Abs(held) <= largest)
                    yield return new Candidate("a number with a digit past the scale", number.ToString(), Held: Places(held, scale));
            }
        }

        /// <summary>
        /// The numbers a <c>real</c> can't hold: 0.1 and 16777217 (2^24 + 1, the least whole number a single can't hold) and their
        /// negatives, each declared bound and each moved inward by 0.1, and each listed number. A double a single can't hold is no
        /// single, so whatever the server rounds it to isn't the number the caller sent.
        /// </summary>
        private static IEnumerable<Candidate> Singles(List<IrScalar> numbers)
        {
            var tenth = ExactDecimal.Of(1, 1);
            var tries = new List<ExactDecimal> { tenth, tenth.Negate(), ExactDecimal.Of(16777217, 0), ExactDecimal.Of(-16777217, 0) };
            foreach (var (bound, inward) in Bounds(numbers))
                tries.AddRange([bound, Add(bound, inward > 0 ? tenth : tenth.Negate())]);
            tries.AddRange(ListedNumbers(numbers));
            foreach (var number in tries.Distinct())
            {
                if (!WrittenExactly(number))
                    continue;
                var value = double.Parse(number.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture);
                if (Math.Abs(value) <= float.MaxValue && (double)(float)value != value)
                    yield return new Candidate("a number a real can't hold", number.ToString());
            }
        }

        /// <summary>
        /// The rest of a <see cref="Category.Change"/> warning's message: what the read makes of the number, and the remedies. Where
        /// <paramref name="unbounded"/>, no scale holds every number declared, so the first remedy asks for bounds before it.
        /// </summary>
        private static string Changing(Node node, string? type, string path, Candidate witness, bool unbounded)
        {
            var bound = unbounded ? ", giving it \"minimum\" and \"maximum\" there first, as no scale holds every number" : "";
            var column = node.Converts.FirstOrDefault(c => c.Type.BuiltIn.ToString() == type)?.Type.BuiltIn is { } builtIn ? ScalarType.Of(builtIn) : null;
            const string step = "also ends this warning, as a contract with the procedure's callers, but the generated function doesn't check \"multipleOf\" yet, so a caller that breaks it is still rounded";
            return column?.Family switch
            {
                TypeFamily.Decimal => $"which rounds {witness.Json} there to {witness.Held} without an error (with NUMERIC_ROUNDABORT on it fails instead, or reads NULL or a value read before where ANSI_WARNINGS and ARITHABORT are off), and the declaration allows such numbers there. Read {path} at a scale that holds every number declared there{bound}"
                    + (column.Scale == 0 ? ", or declare it \"integer\", which the generated function checks." : ".")
                    + $" Declaring \"multipleOf\": {Step(column.Scale)} {step}.",
                TypeFamily.Money => $"which rounds {witness.Json} there to {witness.Held} without an error, whatever the session's options, and the declaration allows such numbers there. Read {path} as a decimal of a scale that holds every number declared there{bound}. Declaring \"multipleOf\": {Step(4)} {step}.",
                _ => $"which rounds {witness.Json} there to the nearest number a real holds, without an error, and the declaration allows such numbers there. Read {path} as float, which holds every number a caller sends, or declare it \"integer\" with \"minimum\" and \"maximum\" within -16777216 and 16777216, which the generated function checks.",
            };
        }

        /// <summary>
        /// Whether the declaration allows numbers without end at the end of <paramref name="steps"/>: a number there with no list of
        /// values and a side with no bound.
        /// </summary>
        private bool Unbounded(List<Step> steps) =>
            Place(steps).OfType<IrScalar>().Any(t => t.Kind == IrScalarKind.Number && t.Facets?.Values is null && (t.Facets?.Min is null || t.Facets.Max is null));

        /// <summary>What the declaration allows at the end of <paramref name="steps"/>, as <see cref="Closed"/> follows them.</summary>
        private List<IrType> Place(List<Step> steps)
        {
            List<IrType> types = [declared.Content];
            foreach (var step in steps)
            {
                types = step switch
                {
                    KeyStep { Name: var key } => [.. Objects(types, key).SelectMany(o => o.Key)],
                    _ => [.. Arrays(types).Select(a => a.Items), .. types],
                };
            }

            return [.. Flat(types)];
        }

        /// <summary>Each declared bound written as a plain decimal, with the way inward: up from a minimum, down from a maximum.</summary>
        private static IEnumerable<(ExactDecimal Bound, int Inward)> Bounds(List<IrScalar> numbers)
        {
            foreach (var facets in numbers.Select(n => n.Facets).OfType<IrFacets>())
            {
                if (facets.Min is { Value: var min } && ExactDecimal.TryParse(min, out var least))
                    yield return (least, 1);
                if (facets.Max is { Value: var max } && ExactDecimal.TryParse(max, out var greatest))
                    yield return (greatest, -1);
            }
        }

        private static IEnumerable<ExactDecimal> ListedNumbers(List<IrScalar> numbers) =>
            numbers.SelectMany(n => n.Facets?.Values?.Items ?? [])
                .Where(v => !v.IsString)
                .Select(v => ExactDecimal.TryParse(v.Text, out var number) ? number : (ExactDecimal?)null)
                .OfType<ExactDecimal>();

        /// <summary>
        /// Whether <c>JSON.stringify</c> writes <paramref name="number"/> as it is: at most 15 significant digits (so it is the
        /// shortest text of the double it reads as), at least 1e-6 from 0 and below 1e21 (so it has no exponent).
        /// </summary>
        private static bool WrittenExactly(ExactDecimal number)
        {
            if (number.Unscaled.IsZero)
                return false;
            var digits = BigInteger.Abs(number.Unscaled).ToString(CultureInfo.InvariantCulture).TrimEnd('0').Length;
            var size = Abs(number);
            return digits <= 15 && size >= ExactDecimal.Of(1, 6) && size < ExactDecimal.Of(BigInteger.Pow(10, 21), 0);
        }

        private static ExactDecimal Abs(ExactDecimal number) => number.Unscaled.Sign < 0 ? number.Negate() : number;

        private static ExactDecimal Add(ExactDecimal a, ExactDecimal b)
        {
            var scale = Math.Max(a.Scale, b.Scale);
            return ExactDecimal.Of((a.Unscaled * BigInteger.Pow(10, scale - a.Scale)) + (b.Unscaled * BigInteger.Pow(10, scale - b.Scale)), scale);
        }

        /// <summary><paramref name="number"/> rounded to <paramref name="scale"/> places, half away from zero, as the server rounds it.</summary>
        private static ExactDecimal Round(ExactDecimal number, int scale)
        {
            if (number.Scale <= scale)
                return number;
            var unit = BigInteger.Pow(10, number.Scale - scale);
            var whole = BigInteger.DivRem(number.Unscaled, unit, out var rest);
            if (BigInteger.Abs(rest) * 2 >= unit)
                whole += number.Unscaled.Sign;
            return ExactDecimal.Of(whole, scale);
        }

        /// <summary><paramref name="number"/> written with exactly <paramref name="scale"/> places, as the server writes the column's value.</summary>
        private static string Places(ExactDecimal number, int scale)
        {
            var text = number.ToString();
            if (scale == 0)
                return text;
            var point = text.IndexOf('.', StringComparison.Ordinal);
            return point < 0 ? text + "." + new string('0', scale) : text + new string('0', scale - (text.Length - point - 1));
        }

        /// <summary>The step of <paramref name="scale"/> places as a declaration writes it: <c>0.01</c>, or <c>1</c> at scale 0.</summary>
        private static string Step(int scale) => ExactDecimal.Of(1, scale).ToString();
    }
}
