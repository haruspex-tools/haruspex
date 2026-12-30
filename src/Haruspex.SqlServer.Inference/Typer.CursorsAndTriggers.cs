using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// The cursor and trigger functions that take arguments, and IDENT_SEED and IDENT_INCR. Each has the type the server fixes and is
// nullable unless it is never NULL in any state (decision 0146). docs/built-in-functions.md ("Cursors and triggers") gives the
// rules, observed in FunctionObservationTests.CursorsAndTriggers.cs.
internal sealed partial class Typer
{
    /// <summary>
    /// <c>CURSOR_STATUS(source, name)</c> of two strings: a smallint from -3 to 1, never null. -3 for a name that names no cursor,
    /// and a NULL source or name, or a source that isn't one, is an error (16902), so its arguments add no reason (observed:
    /// Cursor_status_is_a_smallint_from_minus_3_to_1_never_null_and_refuses_a_null_argument).
    /// </summary>
    private Value CursorStatus(FunctionCall call, ReadScope scope)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        if (values.Any(v => StringOf(v) is null))
            return NotModelled(call, "CURSOR_STATUS of a value that is not a string is not modelled.");
        return Within(Typed(ScalarType.Of(BuiltInType.SmallInt), [], call), -3, 1, "CURSOR_STATUS");
    }

    /// <summary>
    /// <c>TRIGGER_NESTLEVEL()</c>: an int, never null, 0 outside a trigger. With a trigger's id, alone or with its type and its
    /// category, an int NULL only when an argument is. Two arguments are refused (225), so they are not modelled (observed:
    /// Trigger_nestlevel_is_int_and_null_only_for_a_null_argument_in_and_out_of_a_trigger).
    /// </summary>
    private Value TriggerNestLevel(FunctionCall call, ReadScope scope)
    {
        if (call.Parameters.Count == 2)
            return NotModelled(call, "TRIGGER_NESTLEVEL with two arguments is refused (225).");
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        // A bigint id, which the server may convert to int, isn't observed.
        if (values.Count > 0 && (IntegerOf(values[0]) is not { } id || id.Type == BuiltInType.BigInt || values.Skip(1).Any(v => StringOf(v) is null)))
            return NotModelled(call, "TRIGGER_NESTLEVEL of an id that is not an integer of int or narrower, or a type or category that is not a string, is not modelled.");
        return Typed(ScalarType.Of(BuiltInType.Int), Reasons(values), call);
    }

    /// <summary>
    /// <c>IDENT_SEED(name)</c> and <c>IDENT_INCR(name)</c> of a string: numeric(38,0), always <c>out-of-range</c>, as
    /// <see cref="IdentCurrent"/> is, since each is NULL for a name that names no table, a table without an identity, and a table
    /// the caller isn't allowed to see (observed:
    /// Ident_seed_and_ident_incr_are_numeric_38_0_and_null_for_a_table_without_an_identity_a_missing_one_or_one_the_caller_cannot_see).
    /// </summary>
    private Value IdentityProperty(FunctionCall call, ReadScope scope, string function)
    {
        var value = Expression(call.Parameters[0], scope);
        if (value.Shape is UnknownShape)
            return value;
        if (StringOf(value) is null)
            return NotModelled(call, $"{function} of a value that is not a string is not modelled.");
        return Typed(Identity, NullReasons.Join(value.NullableBecause, [OutOfRangeAt(call)]), call);
    }
}
