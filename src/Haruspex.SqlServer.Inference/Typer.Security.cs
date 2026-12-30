using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// The security functions: the membership and permission checks, USER_ID, PWDENCRYPT and PWDCOMPARE. A check names a role, a
// login, a user, a database or a securable, which may not exist, or may be hidden from the caller, when the procedure runs, so it
// is typed as a catalogue lookup is (Typer.Catalogue.cs, decision 0174). The two password functions read nothing but their
// arguments. docs/built-in-functions.md ("Security functions") gives the rules, observed in FunctionObservationTests.Security.cs.
internal sealed partial class Typer
{
    /// <summary>
    /// <c>PWDENCRYPT(password)</c>: varbinary(128), as the server describes it, NULL only for a NULL password (observed:
    /// Pwdencrypt_is_varbinary_128_and_null_only_for_a_null_password). An empty password has a hash, and one longer than 128
    /// characters is an error (6607), not NULL. Its salt is random, so it differs each time it is read. A password that is not a
    /// string is not modelled: the server converts it, which inference doesn't follow.
    /// </summary>
    private Value PasswordHash(FunctionCall call, ReadScope scope)
    {
        var password = Expression(call.Parameters[0], scope);
        if (password.Shape is UnknownShape)
            return password;
        if (StringOf(password) is null)
            return NotModelled(call, "a password that is not a string is not modelled.");
        return Typed(new ScalarType(BuiltInType.VarBinary, 128), password.NullableBecause, call);
    }

    /// <summary>
    /// <c>PWDCOMPARE(password, hash [, version])</c>: int, 1 or 0, NULL only for a NULL password or hash (observed:
    /// Pwdcompare_is_int_and_null_only_for_a_null_password_or_hash). A hash that is no hash, or of another password, gives 0; a
    /// NULL version is read as none, so its reasons are not the call's. A password that is not a string, a hash that is not
    /// binary, or a version that is not an integer, is not modelled.
    /// </summary>
    private Value PasswordMatches(FunctionCall call, ReadScope scope)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        if (StringOf(values[0]) is null || TypeOf(values[1]) is not { IsBinary: true } || (values.Count == 3 && IntegerOf(values[2]) is null))
            return NotModelled(call, "a password that is not a string, a hash that is not binary, or a version that is not an integer, is not modelled.");
        return Typed(ScalarType.Of(BuiltInType.Int), Reasons(values.Take(2)), call);
    }
}
