namespace Haruspex.Tests.Inference;

public partial class FunctionTests
{
    [Fact]
    public void A_key_or_certificate_lookup_is_out_of_range_whatever_the_project_defines()
    {
        // A_key_or_certificate_function_is_null_for_a_name_or_id_that_resolves_to_nothing_and_for_a_null_argument,
        // A_key_or_certificate_function_is_null_for_what_the_caller_cannot_see: a key or certificate may not exist, or may be hidden
        // from the caller, when the procedure runs. A nullable argument adds its own reason.
        var doc = Procedure("""
            SELECT KEY_ID('k') AS a, KEY_GUID(N'k') AS b, CERT_ID(c) AS c, ASYMKEY_ID(ns) AS d, KEY_NAME(0x01) AS e, KEY_NAME(NEWID()) AS f,
                   CERTENCODED(id) AS g, CERTENCODED(v) AS h, KEY_ID(vm) AS i
            FROM dbo.t;
            """);
        Assert.Equal("int out-of-range", Typed(doc, "a"));
        Assert.Equal("uniqueidentifier out-of-range", Typed(doc, "b"));
        Assert.Equal("int out-of-range", Typed(doc, "c"));
        Assert.Equal("int nullable-column out-of-range", Typed(doc, "d"));
        Assert.Equal("nvarchar(4000) out-of-range", Typed(doc, "e"));
        Assert.Equal("nvarchar(4000) out-of-range", Typed(doc, "f"));
        Assert.Equal("varbinary(8000) out-of-range", Typed(doc, "g"));
        Assert.Equal("varbinary(8000) nullable-column out-of-range", Typed(doc, "h"));
        Assert.Equal("int nullable-column out-of-range", Typed(doc, "i"));
        Assert.Equal("NULL for a key name that resolves to nothing the caller can see", Assert.Single(Field(doc, "a").NullableBecause).Detail);
    }

    [Fact]
    public void A_decryption_or_an_encryption_by_a_symmetric_key_is_key_unusable()
    {
        // A_symmetric_key_encryption_or_decryption_is_null_when_the_key_is_not_open_in_the_session,
        // A_decryption_is_null_for_bytes_its_key_passphrase_password_or_authenticator_does_not_fit: the caller's session decides
        // which keys are open, and the encryption is out-of-range too, for a GUID of no key or a text too long.
        var doc = Procedure("""
            SELECT ENCRYPTBYKEY(KEY_GUID('k'), s) AS a, ENCRYPTBYKEY(NEWID(), s) AS b, DECRYPTBYKEY(CONVERT(varbinary(100), s)) AS c,
                   DECRYPTBYKEY(CONVERT(varbinary(100), s), 1, s) AS d, ENCRYPTBYKEY(NEWID(), s, 1, NULL) AS e, DECRYPTBYKEY(CONVERT(varbinary(100), ns)) AS f,
                   ENCRYPTBYKEY(NEWID(), ns, 1, ns) AS g
            FROM dbo.t;
            """);
        Assert.Equal("varbinary(8000) out-of-range out-of-range key-unusable", Typed(doc, "a"));
        Assert.Equal("varbinary(8000) out-of-range key-unusable", Typed(doc, "b"));
        Assert.Equal("varbinary(8000) key-unusable", Typed(doc, "c"));
        Assert.Equal("varbinary(8000) key-unusable", Typed(doc, "d"));
        Assert.Equal("varbinary(8000) out-of-range key-unusable", Typed(doc, "e"));
        Assert.Equal("varbinary(8000) nullable-column key-unusable", Typed(doc, "f"));

        // A NULL authenticator still encrypts: its reasons are not the call's, but the text's are.
        Assert.Equal("varbinary(8000) nullable-column out-of-range key-unusable", Typed(doc, "g"));
        Assert.Equal("NULL when the symmetric key isn't open in the session", Field(doc, "b").NullableBecause.Single(r => r.Rule == Haruspex.Ir.IrNullRule.KeyUnusable).Detail);
    }

    [Fact]
    public void An_encryption_of_a_max_text_is_varbinary_8000_and_out_of_range()
    {
        // An_encryption_is_null_for_a_text_whose_ciphertext_would_pass_8000_bytes_and_an_error_for_a_longer_max_text: the server
        // describes varbinary(8000) for a max text, and a text whose ciphertext would pass 8,000 bytes is NULL.
        var doc = Procedure("""
            SELECT ENCRYPTBYPASSPHRASE(N'p', vm) AS a, ENCRYPTBYPASSPHRASE(N'p', s) AS b, ENCRYPTBYPASSPHRASE(ns, 'x', 1, 'a') AS c,
                   ENCRYPTBYCERT(id, nm) AS d, ENCRYPTBYASYMKEY(id, s) AS e
            FROM dbo.t;
            """);
        Assert.Equal("varbinary(8000) nullable-column out-of-range", Typed(doc, "a"));
        Assert.Equal("varbinary(8000) out-of-range", Typed(doc, "b"));
        Assert.Equal("varbinary(8000) nullable-column out-of-range", Typed(doc, "c"));
        Assert.Equal("varbinary(8000) nullable-column out-of-range", Typed(doc, "d"));
        Assert.Equal("varbinary(8000) out-of-range", Typed(doc, "e"));
    }

    [Fact]
    public void A_decryption_by_a_passphrase_a_certificate_or_an_asymmetric_key_is_key_unusable()
    {
        // A_decryption_is_null_for_bytes_its_key_passphrase_password_or_authenticator_does_not_fit,
        // At_level_160_a_decryption_by_another_certificate_or_asymmetric_key_may_give_bytes_and_at_170_gives_null. A bare NULL password
        // is the certificate's master key, and adds no reason.
        var doc = Procedure("""
            SELECT DECRYPTBYPASSPHRASE(N'p', 0x01) AS a, DECRYPTBYCERT(id, 0x01) AS b, DECRYPTBYASYMKEY(id, 0x01, N'p') AS c,
                   DECRYPTBYKEYAUTOCERT(id, NULL, 0x01) AS d, DECRYPTBYKEYAUTOASYMKEY(id, NULL, 0x01, 1, 'a') AS e, DECRYPTBYCERT(id, 0x01, NULL) AS f
            FROM dbo.t;
            """);
        Assert.Equal("varbinary(8000) key-unusable", Typed(doc, "a"));
        foreach (var name in new[] { "b", "c", "d", "e", "f" })
            Assert.Equal("varbinary(8000) out-of-range key-unusable", Typed(doc, name));
    }

    [Fact]
    public void Signing_is_key_unusable_and_verifying_is_null_only_for_a_null_key_id()
    {
        // Signing_is_null_for_a_key_that_resolves_to_nothing_a_password_that_does_not_fit_or_a_null_text,
        // Verifying_a_signature_is_null_only_for_a_null_key_id_and_0_for_one_that_resolves_to_nothing: a key that resolves to nothing
        // gives 0, a NULL text or signature 0, so only the id's reasons are the verification's.
        var doc = Procedure("""
            SELECT SIGNBYCERT(id, s) AS a, SIGNBYASYMKEY(id, ns, N'p') AS b, VERIFYSIGNEDBYCERT(id, ns, CONVERT(varbinary(100), ns)) AS c,
                   VERIFYSIGNEDBYASYMKEY(v, s, CONVERT(varbinary(100), s)) AS d, VERIFYSIGNEDBYCERT(CERT_ID('c'), s, CONVERT(varbinary(100), s)) AS e
            FROM dbo.t;
            """);
        Assert.Equal("varbinary(8000) out-of-range key-unusable", Typed(doc, "a"));
        Assert.Equal("varbinary(8000) nullable-column out-of-range key-unusable", Typed(doc, "b"));
        Assert.Equal("int", Typed(doc, "c"));
        Assert.Equal("int nullable-column", Typed(doc, "d"));
        Assert.Equal("int out-of-range", Typed(doc, "e"));
    }

    [Fact]
    public void Is_objectsigned_and_certprivatekey_are_out_of_range()
    {
        // Is_objectsigned_is_null_for_an_object_not_signed_by_that_thumbprint_and_for_any_null_argument; CERTPRIVATEKEY's
        // A_key_or_certificate_function_is_null_for_a_name_or_id_that_resolves_to_nothing_and_for_a_null_argument.
        var doc = Procedure("""
            SELECT IS_OBJECTSIGNED('OBJECT', id, 'certificate', 0x01) AS a, IS_OBJECTSIGNED(ns, id, 'certificate', 0x01) AS b,
                   CERTPRIVATEKEY(id, N'p') AS c, CERTPRIVATEKEY(id, ns, NULL) AS d
            FROM dbo.t;
            """);
        Assert.Equal("int out-of-range", Typed(doc, "a"));
        Assert.Equal("int nullable-column out-of-range", Typed(doc, "b"));
        Assert.Equal("varbinary(8000) out-of-range key-unusable", Typed(doc, "c"));
        Assert.Equal("varbinary(8000) nullable-column out-of-range key-unusable", Typed(doc, "d"));
    }

    [Fact]
    public void Crypt_gen_random_of_a_literal_length_from_1_to_8000_without_a_seed_is_never_null_and_that_long()
    {
        // Crypt_gen_random_is_exactly_its_length_from_1_to_8000_and_null_outside_it_or_for_a_seed_shorter_than_it: a seed of any
        // kind, a length outside 1 to 8,000, or one that isn't a literal, is out-of-range.
        var doc = Procedure("""
            SELECT CRYPT_GEN_RANDOM(16) AS a, CRYPT_GEN_RANDOM(8000) AS b, CRYPT_GEN_RANDOM(id) AS c, CRYPT_GEN_RANDOM(0) AS d,
                   CRYPT_GEN_RANDOM(8001) AS e, CRYPT_GEN_RANDOM(16, NULL) AS f, CRYPT_GEN_RANDOM(16, 0x) AS g, CRYPT_GEN_RANDOM(v) AS h,
                   CRYPT_GEN_RANDOM(-4) AS i
            FROM dbo.t;
            """);
        Assert.Equal("varbinary(8000)", Typed(doc, "a"));
        Assert.Equal((16, true), Assert.IsType<Haruspex.Ir.IrScalar>(Field(doc, "a").Type).Facets?.Length is { } length ? (length.Value, length.IsFixed) : default);
        Assert.Equal("varbinary(8000)", Typed(doc, "b"));
        foreach (var name in new[] { "c", "d", "e", "f", "g", "i" })
            Assert.Equal("varbinary(8000) out-of-range", Typed(doc, name));
        Assert.Equal("varbinary(8000) nullable-column out-of-range", Typed(doc, "h"));
        Assert.False(Assert.IsType<Haruspex.Ir.IrScalar>(Field(doc, "c").Type).Facets?.Length?.IsFixed);
    }

    [Fact]
    public void The_key_property_functions_are_unknown_for_their_type_and_what_the_server_refuses_is_not_modelled()
    {
        // The_cryptographic_functions_are_typed_as_the_server_describes_them_whatever_their_arguments: sql_variant.
        // The_cryptographic_functions_refuse_a_bare_null_and_an_argument_of_a_type_they_do_not_read.
        var doc = Procedure("""
            SELECT CERTPROPERTY(id, 'Subject') AS a, ASYMKEYPROPERTY(id, 'sid') AS b, SYMKEYPROPERTY(id, 'sid') AS c,
                   ENCRYPTBYKEY(NEWID(), s, NULL, 'a') AS p
            FROM dbo.t;
            """);
        foreach (var name in new[] { "a", "b", "c" })
            Assert.Equal("unknown: unsupported-sql-type", Typed(doc, name));

        Assert.Equal("unknown: unsupported-expression", Typed(doc, "p"));
        Refused("KEY_ID(NULL)", "NULL", 8116);
        Refused("CERTENCODED(ti)", "tinyint", 8116);
        Refused("CERTENCODED(bi)", "bigint", 8116);
        Refused("KEY_NAME(s)", "varchar(10)", 8116);
        Refused("KEY_GUID(id)", "int", 8116);
        Refused("ENCRYPTBYKEY(s, s)", "varchar(10) as argument 1", 8116);
        Refused("CRYPT_GEN_RANDOM(ti)", "tinyint", 8116);
        Refused("CRYPT_GEN_RANDOM(4, 'ab')", "varchar as argument 2", 8116);
        Refused("VERIFYSIGNEDBYCERT(id, s, s)", "varchar(10) as argument 3", 8116);
        Refused("SIGNBYCERT(id, s, 'p')", "varchar as argument 3", 8116);
        Refused("ENCRYPTBYPASSPHRASE(N'p', id)", "int as argument 2", 8116);
        Refused("DECRYPTBYKEY(NULL)", "NULL", 8116);
        Refused("ENCRYPTBYCERT(id, f)", "float as argument 2", 8116);
    }
}
