using System.Globalization;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// The fuzzy-matching functions of SQL Server 2025: EDIT_DISTANCE, EDIT_DISTANCE_SIMILARITY, JARO_WINKLER_DISTANCE and
// JARO_WINKLER_SIMILARITY. The rules, observed in FunctionObservationTests.FuzzyMatching.cs, are in README.md in this folder
// ("Fuzzy matching"), and why a call is typed whatever its collation in
// docs/decisions/0157-a-function-claims-what-holds-wherever-its-value-is-read.md.
internal sealed partial class Typer
{
    /// <summary>
    /// A fuzzy-matching function of two strings of one kind, fixed or varying, not max, or the NULL literal: int, or float for
    /// <c>JARO_WINKLER_DISTANCE</c>; NULL only when an argument is (observed:
    /// The_fuzzy_matching_functions_are_int_but_jaro_winkler_distance_a_float_and_null_only_for_a_null_argument). EDIT_DISTANCE's
    /// maximum distance is an integer, converted to int, so a bigint may overflow. The function table gives each its range. A SQL
    /// collation is refused (9847), which inference doesn't track: a call it refuses gives no value, so it is typed as one it
    /// accepts. Anything else the server refuses is not modelled
    /// (The_fuzzy_matching_functions_refuse_max_strings_of_two_kinds_other_types_and_a_sql_collation). What the maximum bounds is
    /// <see cref="EditDistanceMost"/>.
    /// </summary>
    private Value FuzzyMatch(FunctionCall call, ReadScope scope, ScalarType type)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        var strings = call.Parameters.Take(2).Zip(values, (p, v) => Strip(p) is NullLiteral ? null : StringOf(v) ?? ScalarType.Of(BuiltInType.Int)).ToList();
        if (strings.Any(s => s is { IsString: false } or { IsMax: true }) || strings.OfType<ScalarType>().Select(s => s.IsNational).Distinct().Count() > 1)
            return NotModelled(call, "SQL Server refuses a value that is not a string, a max string, and a varchar beside an nvarchar.");
        if (values.Count < 3)
            return Typed(type, Reasons(values), call);
        if (Strip(call.Parameters[2]) is not NullLiteral && IntegerOf(values[2]) is null)
            return NotModelled(call, "SQL Server refuses a maximum distance that is not an integer.");
        var wide = Strip(call.Parameters[2]) is not NullLiteral && !FitsInt(values[2], call.Parameters[2]);
        return Typed(type, wide ? NullReasons.Join(Reasons(values), Overflow(call)) : Reasons(values), call);
    }

    /// <summary>
    /// The most <c>EDIT_DISTANCE</c> may give: past a maximum m from 0 it gives m + 1, so a literal m, read through parentheses
    /// and one sign (-0 is 0), bounds it at m + 1. A negative maximum is ignored, a NULL one makes the call NULL, and m = int's
    /// largest value leaves one more than it outside int, so each keeps int's bound. A variable, a parameter, a column or an
    /// expression behaves as its value does when it runs, but only a literal's value is known here. Observed on SQL Server 2025
    /// RTM-CU10, the build the tests pin; earlier builds, on which the functions were in preview, may differ
    /// (Edit_distance_past_a_maximum_from_0_is_one_more_than_it_and_a_negative_one_is_ignored).
    /// </summary>
    private static long EditDistanceMost(FunctionCall call) =>
        call.Parameters.Count == 3
        && IntegerLiteralOf(call.Parameters[2]) is { } read
        && LiteralOf(call.Parameters[2]) is not null
        && long.TryParse(read.Literal.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var m)
        && (m == 0 || !read.Negative)
        && m < int.MaxValue
            ? m + 1
            : int.MaxValue;
}
