using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// The catalogue functions: the lookups of an object, a schema, a database, a type, a column, an index, a file or a filegroup by
// name or id, OBJECT_DEFINITION, STATS_DATE, the property functions and the application locks. Each has the type the server
// fixes and is nullable unless it is never NULL in any state (decision 0146). What a name or id names when the procedure runs, and
// what the caller may see of it, are states the project doesn't fix, so a lookup is never non-null from the project's own
// contents. README.md in this folder ("Catalogue functions") gives the rules, observed in FunctionObservationTests.Catalogue.cs.
internal sealed partial class Typer
{
    /// <summary>What a lookup reads in an argument's place, and so what it is given there.</summary>
    internal enum Looked
    {
        /// <summary>A name or a property's name: a string.</summary>
        Name,

        /// <summary>An id converted to int, which a wider integer may overflow.</summary>
        Id,

        /// <summary>An id converted to smallint (a filegroup's, an index key's position), which a wider integer may overflow.</summary>
        SmallId,
    }

    /// <summary>
    /// A lookup by name or id, or a property of what one names: its type, <c>out-of-range</c>, since it is NULL for a name or id that
    /// names nothing, a property it doesn't know or that doesn't apply, and anything the caller isn't allowed to see, which
    /// depends on the server and the caller, not the project (observed:
    /// A_lookup_by_name_or_id_is_null_for_one_that_names_nothing_and_for_a_null_argument,
    /// A_lookup_is_null_for_an_object_the_caller_cannot_see). A NULL argument gives NULL, so the arguments' reasons are the call's
    /// too. An id is converted to int or smallint, so a wider one may overflow (An_id_given_to_a_lookup_is_converted_to_int_or_smallint_and_may_overflow).
    /// An argument of another kind than the one read there is not modelled: the server converts it, which inference doesn't follow.
    /// A bare NULL, where a name is read, is a NULL name, keeping its own reason (A_bare_null_where_a_lookup_or_a_check_reads_a_name_is_a_null_name):
    /// HAS_PERMS_BY_NAME(NULL, NULL, permission) asks of the server so.
    /// </summary>
    private Value Lookup(FunctionCall call, ReadScope scope, ScalarType type, params Looked[] reads) => Lookup(call, scope, type, null, reads);

    /// <summary>A lookup, as above, whose <c>out-of-range</c> says in <paramref name="when"/> which of its states give NULL.</summary>
    private Value Lookup(FunctionCall call, ReadScope scope, ScalarType type, string? when, params Looked[] reads)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        var because = Reasons(values);
        var overflows = false;
        for (var i = 0; i < values.Count; i++)
        {
            if (reads[i] is Looked.Name)
            {
                if (StringOf(values[i]) is null && Strip(call.Parameters[i]) is not NullLiteral)
                    return NotModelled(call, "a value that is not a string, where a name is read, is not modelled.");
                continue;
            }

            if (IntegerOf(values[i]) is null)
                return NotModelled(call, "a value that is not an integer, where an id is read, is not modelled.");
            overflows |= reads[i] is Looked.SmallId ? !FitsSmallInt(values[i], call.Parameters[i]) : !FitsInt(values[i], call.Parameters[i]);
        }

        because = NullReasons.Join(because, [OutOfRangeAt(call) with { Detail = when }]);
        if (overflows)
            because = NullReasons.Join(because, Overflow(call));
        return Typed(type, because, call);
    }

    /// <summary>
    /// <c>APPLOCK_MODE</c> (nvarchar(32)) and <c>APPLOCK_TEST</c> (int), of strings: never null, since an argument they can't use (NULL, a
    /// principal that isn't one or that the caller isn't a member of, a mode or an owner they don't know, a transaction's lock
    /// outside one) is an error, not NULL. The server describes <c>APPLOCK_MODE</c> as nullable, but it gave a value in every state
    /// (observed: Applock_mode_and_applock_test_are_never_null_and_an_error_for_an_argument_they_cannot_use).
    /// </summary>
    private Value AppLock(FunctionCall call, ReadScope scope, ScalarType type)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        if (values.Any(v => StringOf(v) is null))
            return NotModelled(call, "an argument that is not a string is not modelled.");
        return Typed(type, [], call);
    }

    /// <summary>
    /// Whether an id converts to smallint without an overflow: an integer no wider than smallint, or a literal in its range. A wider
    /// one past it is an error by default and NULL under the caller's options (observed:
    /// An_id_given_to_a_lookup_is_converted_to_int_or_smallint_and_may_overflow).
    /// </summary>
    private static bool FitsSmallInt(Value value, ScalarExpression expression) =>
        TypeOf(value) is { } type && Narrower(type, expression, BuiltInType.SmallInt, short.MinValue, short.MaxValue);

}
