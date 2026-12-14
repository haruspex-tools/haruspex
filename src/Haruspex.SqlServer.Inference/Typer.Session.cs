using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// The values a call reads from its session or its database that take arguments or a name (IDENT_CURRENT, USER_NAME of an id,
// GETANSINULL and NEXT VALUE FOR), XACT_STATE, whose values the engine fixes, and the calls of sql_variant. Each has the type the server fixes and is nullable unless it is never NULL in any state (decision 0146).
// README.md in this folder ("Session values") gives the rules, observed in FunctionObservationTests.Session.cs.
internal sealed partial class Typer
{
    /// <summary>
    /// <c>XACT_STATE()</c>: a smallint, never null, and -1 (a transaction that can only be rolled back), 0 (none) or 1 (one that
    /// can commit), the engine's range and its closed set. The server describes it as nullable, but gives a value in every state
    /// (observed: Xact_state_is_a_smallint_of_minus_1_0_or_1_and_never_null_in_any_state).
    /// </summary>
    private Value TransactionState(ScalarExpression call)
    {
        const string Function = "XACT_STATE";
        var value = Within(Typed(ScalarType.Of(BuiltInType.SmallInt), [], call), -1, 1, Function);
        if (value.Shape is not ScalarShape scalar)
            return value;
        var set = new IrValueSet([new IrValue("-1", IsString: false), new IrValue("0", IsString: false), new IrValue("1", IsString: false)], IrValueMatch.Exact, [new IrFactSource(IrFactSourceKind.Engine, Function)]);
        return value with { Shape = scalar with { Type = scalar.Type with { Facets = WithValues(scalar.Type.Facets, set) } } };
    }

    /// <summary>
    /// <c>IDENT_CURRENT(name)</c> of a string: numeric(38,0), always <c>out-of-range</c>, since it is NULL for a name that names no
    /// table, a table without an identity, and a table the caller isn't allowed to see, which depends on the caller, not the
    /// project (observed: Ident_current_is_numeric_38_0_and_null_for_a_table_without_an_identity_a_missing_one_or_one_the_caller_cannot_see).
    /// </summary>
    private Value IdentCurrent(FunctionCall call, ReadScope scope)
    {
        var value = Expression(call.Parameters[0], scope);
        if (value.Shape is UnknownShape)
            return value;
        if (StringOf(value) is null)
            return NotModelled(call, "IDENT_CURRENT of a value that is not a string is not modelled.");
        return Typed(Identity, NullReasons.Join(value.NullableBecause, [OutOfRangeAt(call)]), call);
    }

    /// <summary>
    /// <c>USER_NAME(id)</c> of an integer: nvarchar(128), <c>out-of-range</c>, NULL for an id that names no user of the database.
    /// The id is converted to int, so a wider one may overflow (observed:
    /// User_name_of_an_id_is_nvarchar_128_and_null_for_an_id_that_names_no_user).
    /// </summary>
    private Value UserName(FunctionCall call, ReadScope scope)
    {
        var value = Expression(call.Parameters[0], scope);
        if (value.Shape is UnknownShape)
            return value;
        if (IntegerOf(value) is null)
            return NotModelled(call, "USER_NAME of a value that is not an integer is not modelled.");
        var because = NullReasons.Join(value.NullableBecause, [OutOfRangeAt(call)]);
        if (!FitsInt(value, call.Parameters[0]))
            because = NullReasons.Join(because, Overflow(call));
        return Typed(Sysname, because, call);
    }

    /// <summary>
    /// <c>NEXT VALUE FOR sequence</c>: the sequence's type, an alias type's base type, never null, since a sequence that has
    /// given its last value fails (11728) rather than giving NULL, under any options (observed:
    /// Next_value_for_is_its_sequences_type_never_null_and_an_error_once_a_sequence_without_cycle_is_spent). A sequence the
    /// model doesn't hold, or one whose type it can't resolve, is not modelled; so is <c>OVER</c>.
    /// </summary>
    private Value NextValueFor(NextValueForExpression next)
    {
        if (next.OverClause is not null)
            return NotModelled(next, "NEXT VALUE FOR with OVER is not modelled.");
        if (binder.ResolveSequence(next.SequenceName) is not { } sequence)
            return NotModelled(next, $"{Text(next.SequenceName)} is not a sequence of the project, or which one it is depends on the caller.");
        if (SchemaRules.ResolveType(model, sequence.Type)?.Scalar is not { } type)
            return NotModelled(next, $"the type of {sequence.Name} is not known.");
        return Typed(type, [], next);
    }

    /// <summary>
    /// <c>GETANSINULL()</c> of the current database, a smallint never null; of a named one, NULL for a name it can't find
    /// (<c>out-of-range</c>), whatever the name, since the project doesn't say which databases the server holds. A NULL name is
    /// the current database (observed: 1), so the argument's own reasons are not the call's. An argument that is not a string
    /// is not modelled: the server takes it, as a name that finds nothing (observed: Getansinull_is_a_smallint_of_0_or_1_and_null_only_for_a_database_it_cannot_find).
    /// </summary>
    private Value GetAnsiNull(FunctionCall call, ReadScope scope)
    {
        var type = ScalarType.Of(BuiltInType.SmallInt);
        if (call.Parameters.Count == 0)
            return Typed(type, [], call);
        var value = Expression(call.Parameters[0], scope);
        if (value.Shape is UnknownShape)
            return value;
        if (StringOf(value) is null)
            return NotModelled(call, "GETANSINULL of a value that is not a string is not modelled.");
        return Typed(type, [OutOfRangeAt(call)], call);
    }

    /// <summary>
    /// A call whose result is <c>sql_variant</c> (<c>SESSION_CONTEXT</c>, <c>CONNECTIONPROPERTY</c>, <c>SESSIONPROPERTY</c>): unknown
    /// for the type's own reason, as a <c>sql_variant</c> column is, whatever its arguments (observed:
    /// Session_context_connectionproperty_and_sessionproperty_are_sql_variant).
    /// </summary>
    private Value Variant(ScalarExpression call) =>
        Value.Unknown(Unsupported(IrUnknownReason.UnsupportedSqlType, $"{Text(call)}: its result is sql_variant, which is not modelled yet.", At(call)));

    /// <summary>
    /// The reason a value of the session's state may be NULL, at the call, saying in which states (decision 0146): never removed by
    /// where it is read.
    /// </summary>
    private IrNullReason SessionStateAt(TSqlFragment call, string when) => new(IrNullRule.SessionState, At(call).ToString()) { Detail = when };

    /// <summary>
    /// A global variable that counts from the server's start (<c>@@CONNECTIONS</c>, <c>@@CPU_BUSY</c> and the like): an int, which the
    /// server describes as never null. No server observed had counted past the largest int, and Microsoft's reference says of two
    /// that they overflow, so each may be NULL by overflow, whatever the session's options, since what those do to it was not
    /// observed either (The_servers_counters_are_int_with_a_value_wherever_they_are_read_and_past_an_int_were_not_observed).
    /// </summary>
    private Value ServerCounter(ScalarExpression call) =>
        Typed(
            ScalarType.Of(BuiltInType.Int),
            [new IrNullReason(IrNullRule.ArithmeticOverflow, At(call).ToString()) { Detail = "no NULL was observed, but what the counter gives once it passes the largest int was not observed" }],
            call);

    /// <summary>
    /// <c>CURRENT_TIMEZONE()</c> and <c>CURRENT_TIMEZONE_ID()</c>: nvarchar(128), described as nullable. The server takes its zone
    /// from its host. No NULL was seen, but only a server on Linux was observed, so it may be one on Windows, and the reason says no more
    /// than that (observed: The_servers_time_zone_is_nvarchar_128_and_no_null_was_seen_on_linux).
    /// </summary>
    private Value TimeZone(ScalarExpression call) =>
        Typed(Sysname, [SessionStateAt(call, "no NULL was observed, but on Linux only: the zone comes from the server's host, and one on Windows was not observed")], call);

    /// <summary>
    /// The type <c>@@DBTS</c> and <c>MIN_ACTIVE_ROWVERSION()</c> give: varbinary(8), not the binary(8) a rowversion column holds, and a
    /// value, not a column the server stamps (observed: The_session_and_server_values_are_never_null_in_a_batch_a_module_a_trigger_dynamic_sql_a_transaction_or_activation).
    /// </summary>
    private static ScalarType RowversionValue => new(BuiltInType.VarBinary, 8);

    /// <summary>The type of an identity the server reports, whatever the column's own type: numeric(38,0).</summary>
    private static ScalarType Identity => new(BuiltInType.Numeric, Precision: 38, Scale: 0);
}
