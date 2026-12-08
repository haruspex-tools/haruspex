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
    /// <see cref="EditDistanceMost"/>, and what the strings' lengths bound is <see cref="EditDistanceLongest"/>.
    /// </summary>
    private Value FuzzyMatch(FunctionCall call, ReadScope scope, ScalarType type) => FuzzyMatch(call, scope, type, out _);

    /// <summary><c>EDIT_DISTANCE</c>: as <see cref="FuzzyMatch(FunctionCall, ReadScope, ScalarType)"/>, from 0 to the smaller of <see cref="EditDistanceMost"/> and <see cref="EditDistanceLongest"/>.</summary>
    private Value EditDistance(FunctionCall call, ReadScope scope)
    {
        var value = FuzzyMatch(call, scope, ScalarType.Of(BuiltInType.Int), out var values);
        var longest = values is null ? int.MaxValue : EditDistanceLongest(call, values);
        return Within(value, 0, Math.Min(EditDistanceMost(call), longest), "EDIT_DISTANCE");
    }

    private Value FuzzyMatch(FunctionCall call, ReadScope scope, ScalarType type, out IReadOnlyList<Value>? read)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        read = unknown is null ? values : null;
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

    /// <summary>
    /// The most <c>EDIT_DISTANCE</c> may give for its strings' lengths: the longer declared length of the two, since a string of
    /// n characters is at most n edits from any other no longer, and a declared length of n holds at most n characters,
    /// whatever the collation: n bytes of varchar or char, UTF-8 or double-byte, or n UTF-16 code units of nvarchar or nchar,
    /// a surrogate pair being one character or two. Trailing spaces of a fixed-length string aren't counted, which only makes
    /// the distance less (Edit_distance_is_never_more_than_the_longer_declared_length_of_its_strings).
    /// <para>
    /// A length is read only where it is declared: a column, a variable or parameter, a string literal, or a <c>CAST</c>,
    /// <c>CONVERT</c> or their <c>TRY_</c> forms to a type of a stated length, each through parentheses. A <c>COLLATE</c> on
    /// any of them is part of the same node, so it is no matter; one on parentheses keeps them, which then aren't read. Of
    /// anything else only the longest string the call accepts is known: 8000, or 4000 when both strings are national. A NULL
    /// literal makes the call NULL, so it bounds nothing.
    /// </para>
    /// </summary>
    private static long EditDistanceLongest(FunctionCall call, IReadOnlyList<Value> values)
    {
        var lengths = new List<int>();
        var national = true;
        for (var i = 0; i < 2 && i < values.Count; i++)
        {
            var argument = Strip(call.Parameters[i]);
            if (argument is NullLiteral)
                continue;
            var type = StringOf(values[i]);
            national &= type is { IsNational: true };
            if (type is { IsMax: false, Length: > 0 } && Declared(argument))
                lengths.Add(type.Length);
            else
                lengths.Add(-1);
        }
        if (lengths.Count == 0 || lengths.Contains(-1))
            return national && lengths.Count > 0 ? 4000 : 8000;
        return lengths.Max();

        static bool Declared(ScalarExpression argument) => argument switch
        {
            ColumnReferenceExpression or VariableReference or StringLiteral => true,
            CastCall cast => Sized(cast.DataType),
            ConvertCall convert => Sized(convert.DataType),
            TryCastCall cast => Sized(cast.DataType),
            TryConvertCall convert => Sized(convert.DataType),
            _ => false,
        };

        static bool Sized(DataTypeReference type) => type is SqlDataTypeReference { Parameters.Count: > 0 };
    }
}
