# A key a call may not be able to use is a null reason of its own

**Date:** 10 Dec 2026

**Decision.** The cryptographic functions are typed, and a value encrypted, decrypted or signed with a key the call may not be
able to use is nullable for a reason of its own, the null rule `key-unusable` (`IrNullRule.KeyUnusable`). It "may be null because
it encrypts, decrypts or signs with a key that may not be usable: not open in the session, or not the key, passphrase, password or
authenticator its bytes need".

- **The rule joins IR 0.49**, which no release has carried, as `callee`, `mayBeRequired`, `itemsMayBeNonNull` and `whole`
  ([decision 0190](0190-a-declared-integer-is-checked-whole-before-it-is-sent.md)) did: a document that holds a reason of it is
  labelled 0.49, and one that holds none keeps its label. The reader refuses one in a document labelled before 0.49, by the path
  of its `rule`, and the schema refuses it there too. It has no way out. The maintainer settles 0.49 at the merge.
- **Who takes it.** `ENCRYPTBYKEY` and `DECRYPTBYKEY`, for a symmetric key not open in the session; every decryption
  (`DECRYPTBYKEY`, `DECRYPTBYPASSPHRASE`, `DECRYPTBYCERT`, `DECRYPTBYASYMKEY`, `DECRYPTBYKEYAUTOCERT`, `DECRYPTBYKEYAUTOASYMKEY`),
  for bytes that aren't its key's ciphertext, a wrong passphrase, or an authenticator that is wrong, missing or not asked for; and
  `DECRYPTBYCERT`, `DECRYPTBYASYMKEY`, `SIGNBYCERT`, `SIGNBYASYMKEY` and `CERTPRIVATEKEY`, for a protected private key whose
  password is missing, or for a certificate's, wrong. A wrong password to an asymmetric key is an error (15466), not NULL. The
  reason's detail says which states.
- **Always, wherever it is read.** An `OPEN SYMMETRIC KEY` before the call doesn't make the bytes the key's, and the caller's session
  decides what is open, so position never removes it
  ([decision 0146](0146-a-session-value-is-nullable-unless-it-is-never-null-in-any-state.md)).
- **The rest of the family** takes the reasons it already had. A key or certificate looked up by a name, an id or a GUID that may
  resolve to nothing the caller can see is `out-of-range`, as any catalogue lookup is
  ([decision 0174](0174-a-catalogue-lookup-is-nullable-whatever-the-project-defines.md)): `KEY_ID`, `KEY_GUID`, `KEY_NAME`,
  `CERT_ID`, `ASYMKEY_ID`, `CERTENCODED`, `IS_OBJECTSIGNED`, and the key forms above beside `key-unusable`. An encryption of a
  text whose ciphertext would pass 8,000 bytes is `out-of-range` too. `VERIFYSIGNEDBYCERT` and `VERIFYSIGNEDBYASYMKEY` are NULL
  only for a NULL key id, and 0 for one that resolves to nothing, so they take the id's reasons alone. `CRYPT_GEN_RANDOM` of a
  literal length from 1 to 8,000 without a seed is never null and exactly that long; any other is `out-of-range`. The three
  property functions stay unknown, `unsupported-sql-type`, as `LOGINPROPERTY` does. An argument of a type not observed, or a bare
  NULL where the server refuses one (8116), is not modelled.

**Known server behaviour: a value is no proof the key was right.** At compatibility level 160, `DECRYPTBYCERT` and
`DECRYPTBYASYMKEY` often give bytes, not NULL, for another key's ciphertext: of 60 encryptions by one certificate decrypted by
another, 42 gave bytes at 160, and of 60 by one asymmetric key decrypted by another, all 60 did. At 170 none of either did, and
the ciphertexts are 4 bytes longer (388 and 260 bytes, not 384 and 256)
(`At_level_160_a_decryption_by_another_certificate_or_asymmetric_key_may_give_bytes_and_at_170_gives_null`, which asserts only
that some give bytes at 160 and none at 170). The rule claims
only that the value may be NULL, which stays true; a caller can't read a non-NULL value as a check of the key.

**What it rests on.** Observed against SQL Server 2025 at levels 160 and 170, in `FunctionObservationTests.Cryptographic.cs`, with a
master key, certificates, asymmetric keys and symmetric keys each test makes and drops, and every password and passphrase made on
the server from `NEWID()`: the types (`The_cryptographic_functions_are_typed_as_the_server_describes_them_whatever_their_arguments`),
the closed key (`A_symmetric_key_encryption_or_decryption_is_null_when_the_key_is_not_open_in_the_session`), the bytes, passphrases,
passwords and authenticators that don't fit (`A_decryption_is_null_for_bytes_its_key_passphrase_password_or_authenticator_does_not_fit`,
`Signing_is_null_for_a_key_that_resolves_to_nothing_a_password_that_does_not_fit_or_a_null_text`), and the IR's round trip and
refusal in `IrKeyUnusableTests`.

**Context.** A decryption needs a null reason for a key it can't use. A closed key is session state, but a wrong passphrase or bytes that
aren't ciphertext aren't, and `DECRYPTBYPASSPHRASE` reads no session state at all. The rule, its name
and text, and its place in 0.49 rather than a version of its own were decided on 10 Dec 2026.

**Alternatives.**
- *`session-state` for the closed key and `out-of-range` for the rest.* Sound, since every case stays nullable, but both texts
  mislead the reader of a decryption, and it widens `session-state` to cases that read no session.
- *IR 0.50.* No release has carried 0.49, so the rule joins it rather than starting a version of its own.
- *Never null after an `OPEN SYMMETRIC KEY` in the procedure.* The open key doesn't make the bytes its ciphertext, and position
  never narrows (0146).
- *`ENCRYPTBYPASSPHRASE` of a short text as never null.* Every text observed under about 7,900 bytes gave bytes, but the claim would
  rest on this server's exact padding, which the level already changes for the asymmetric forms. Left out.

**Reason.** A generated type says a decryption may be NULL, and its comment says why in the words of the cause, so a reader looks
at the key, not the session's other settings.

**Cost.** A new code in 0.49: a reader of an older version refuses a document that holds it, as it refuses any 0.49 document. Its
`docs/reasons` page, its schema entry and its test keep it honest.

**In the code:** `Typer.Cryptographic.cs` and its rows in `Typer.FunctionTable.cs`; `IrNullRule.KeyUnusable`, `IrReasons`,
`IrDocument.NewNullRules`, `IrJsonReader.AsLabelled` and `IrJsonSchema`'s `noNewNullRule` in the IR.
