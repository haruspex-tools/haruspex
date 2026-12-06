namespace Haruspex.Tests.Inference;

public partial class FunctionTests
{
    [Fact]
    public void A_membership_or_permission_check_is_out_of_range_whatever_the_project_defines()
    {
        // A_membership_or_permission_check_is_null_for_a_name_that_resolves_to_nothing_and_for_a_null_argument,
        // A_membership_or_permission_check_is_null_for_what_the_caller_cannot_see: a role, a login, a database or a securable may
        // not exist, or may be hidden from the caller, when the procedure runs. A nullable argument adds its own reason.
        var doc = Procedure("""
            SELECT IS_MEMBER('db_owner') AS a, IS_ROLEMEMBER('db_owner') AS b, IS_ROLEMEMBER(N'r', s) AS c, IS_SRVROLEMEMBER('sysadmin') AS d,
                   IS_SRVROLEMEMBER('sysadmin', ns) AS e, HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER STATE') AS f,
                   HAS_PERMS_BY_NAME('dbo.t', 'OBJECT', 'SELECT', 'id', 'COLUMN') AS g, HAS_DBACCESS('master') AS h, PERMISSIONS(id) AS i,
                   PERMISSIONS(OBJECT_ID('dbo.t'), 'id') AS j, USER_ID('dbo') AS k, HAS_PERMS_BY_NAME('dbo.t', 'OBJECT', 'SELECT', 'id') AS l
            FROM dbo.t;
            """);
        foreach (var name in new[] { "a", "b", "c", "d", "g", "h", "i", "l" })
            Assert.Equal("int out-of-range", Typed(doc, name));
        Assert.Equal("int nullable-column out-of-range", Typed(doc, "e"));

        // A bare NULL where a name is read is a NULL name, and keeps its own reason: the server's own permissions are asked so.
        Assert.Equal("int null-literal null-literal out-of-range", Typed(doc, "f"));
        Assert.Equal("int out-of-range out-of-range", Typed(doc, "j"));
        Assert.Equal("smallint out-of-range", Typed(doc, "k"));
        Assert.Equal("NULL for a role or principal that doesn't resolve, or a membership the caller can't see", Assert.Single(Field(doc, "c").NullableBecause).Detail);
    }

    [Fact]
    public void Permissions_of_an_id_wider_than_int_may_overflow_and_a_check_of_another_kind_of_argument_is_not_modelled()
    {
        // An_id_given_to_a_lookup_is_converted_to_int_or_smallint_and_may_overflow: PERMISSIONS reads an int id.
        var doc = Procedure("""
            SELECT PERMISSIONS(bi) AS a, PERMISSIONS(ti) AS b, IS_MEMBER(id) AS c, PERMISSIONS(s) AS d, HAS_DBACCESS(f) AS e,
                   USER_ID(id) AS g
            FROM dbo.t;
            """);
        Assert.Equal("int nullable-column out-of-range arithmetic-overflow", Typed(doc, "a"));
        Assert.Equal("int out-of-range", Typed(doc, "b"));
        Unknown(doc, "c");
        Unknown(doc, "d");
        Unknown(doc, "e");
        Unknown(doc, "g");
    }

    [Fact]
    public void The_callers_own_user_and_permissions_are_not_modelled_and_loginproperty_is_unknown_for_its_type()
    {
        // As DATABASE_PRINCIPAL_ID() (decision 0173): the session's principal waits for a Windows server with a login through a
        // group. The_security_functions_are_typed_as_the_server_describes_them_and_loginproperty_is_sql_variant.
        var doc = Procedure("SELECT USER_ID() AS a, PERMISSIONS() AS b, LOGINPROPERTY('sa', 'IsLocked') AS c FROM dbo.t;");
        Assert.Equal("unknown: unsupported-expression", Typed(doc, "a"));
        Assert.Equal("unknown: unsupported-expression", Typed(doc, "b"));
        Assert.Equal("unknown: unsupported-sql-type", Typed(doc, "c"));
    }

    [Fact]
    public void The_password_functions_are_null_only_for_a_null_password_or_hash()
    {
        // Pwdencrypt_is_varbinary_128_and_null_only_for_a_null_password, Pwdcompare_is_int_and_null_only_for_a_null_password_or_hash:
        // a NULL version is read as none, so it adds no reason.
        var doc = Procedure("""
            SELECT PWDENCRYPT(s) AS a, PWDENCRYPT(ns) AS b, PWDCOMPARE(s, PWDENCRYPT(s)) AS c, PWDCOMPARE(ns, 0x0200) AS d,
                   PWDCOMPARE(s, 0x0200, v) AS e, PWDCOMPARE(s, CAST(NULL AS varbinary(10))) AS f, PWDENCRYPT(id) AS g,
                   PWDCOMPARE(s, s) AS h, PWDCOMPARE(s, 0x0200, s) AS i
            FROM dbo.t;
            """);
        Assert.Equal("varbinary(128)", Typed(doc, "a"));
        Assert.Equal("varbinary(128) nullable-column", Typed(doc, "b"));
        Assert.Equal("int", Typed(doc, "c"));
        Assert.Equal("int nullable-column", Typed(doc, "d"));
        Assert.Equal("int", Typed(doc, "e"));
        Assert.StartsWith("int ", Typed(doc, "f"), StringComparison.Ordinal);
        Unknown(doc, "g");
        Unknown(doc, "h");
        Unknown(doc, "i");
    }
}
