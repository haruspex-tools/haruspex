# The null rule `key-unusable`

A null rule, `IrNullRule.KeyUnusable` in the IR's model. A value may be null because it encrypts, decrypts or signs with a key that may not be usable: not open in the session, or not the key, passphrase, password or authenticator its bytes need.

## What it means

It is encrypted, decrypted or signed with a key the call may not be able to use (in 0.49, provisional), and SQL Server gives NULL
then rather than an error: `ENCRYPTBYKEY` and `DECRYPTBYKEY` when the symmetric key isn't open in the session; every decryption
(`DECRYPTBYKEY`, `DECRYPTBYPASSPHRASE`, `DECRYPTBYCERT`, `DECRYPTBYASYMKEY`, `DECRYPTBYKEYAUTOCERT`, `DECRYPTBYKEYAUTOASYMKEY`) for
bytes that are another key's ciphertext or no ciphertext at all, a wrong passphrase, or an authenticator that is wrong, missing or
not asked for; and `DECRYPTBYCERT`, `DECRYPTBYASYMKEY`, `SIGNBYCERT`, `SIGNBYASYMKEY` and `CERTPRIVATEKEY` for a protected private
key whose password is missing, or for a certificate's, wrong. A wrong password to an asymmetric key is an error (15466), not NULL.
The reason's detail says which states.

Where the value is read never removes it: an `OPEN SYMMETRIC KEY` before the call doesn't make the bytes the key's, and the caller's
session decides what is open ([decision 0146](../decisions/0146-a-session-value-is-nullable-unless-it-is-never-null-in-any-state.md)).
A value is no proof the key was right either: at compatibility level 160 a certificate often decrypts another key's ciphertext to
bytes, and an asymmetric key did every time it was tried. `ISNULL` or `COALESCE` with a value never null removes it, as for any
reason. Why:
[decision 0193](../decisions/0193-a-key-a-call-may-not-be-able-to-use-is-a-null-reason-of-its-own.md).

## What it rests on

Observed against SQL Server in `A_symmetric_key_encryption_or_decryption_is_null_when_the_key_is_not_open_in_the_session` (`FunctionObservationTests`),
and for the bytes, passphrases, passwords and authenticators in
`A_decryption_is_null_for_bytes_its_key_passphrase_password_or_authenticator_does_not_fit` and
`Signing_is_null_for_a_key_that_resolves_to_nothing_a_password_that_does_not_fit_or_a_null_text`.

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
