using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

// The cryptographic functions: the key and certificate ids and names, the property functions, encrypting and decrypting,
// signing and verifying, IS_OBJECTSIGNED and CRYPT_GEN_RANDOM. Each has a type the server fixes, whatever its arguments, and is
// nullable unless it is never NULL in any state (decision 0146). Their states are which keys are open in the session, what the
// database holds and the caller may see when the procedure runs (decision 0174), and whether a key, passphrase, password or
// authenticator fits the bytes it is given (decision 0193). Every key, certificate, password and passphrase here is invented, made
// by the test on the server from NEWID() and gone with its transaction or database; none is printed. docs/built-in-functions.md,
// "Cryptographic functions", gives the rules these rest on.
public partial class FunctionObservationTests
{
    /// <summary>
    /// What SQL Server gives for the cryptographic functions. They run while no other test of the run does
    /// (<see cref="RunningAlone"/>).
    /// </summary>
    [Collection<RunningAlone>]
#pragma warning disable CA1034 // xunit runs only a public class, and it belongs with the other functions' observations.
    public sealed class Cryptographic(SqlServerFixture server, SharedDatabase keys) : IClassFixture<SharedDatabase>
#pragma warning restore CA1034
    {
        private Task<CallOutcome> Run(string[] setup, string call) => ObservedCall.Run(server, setup, call);

        /// <summary>
        /// As <see cref="Run"/>, in the database that holds <see cref="Keys"/>: making them takes the server over a second, and each
        /// call is rolled back, so every one finds them as they were made.
        /// </summary>
        private async Task<CallOutcome> RunWithKeys(string call, params string[] setup)
        {
            var token = TestContext.Current.CancellationToken;
            await using var session = await keys.WriteAsync(server, Keys, token);
            foreach (var batch in setup)
            {
                await using var create = session.Command(batch);
                await create.ExecuteNonQueryAsync(token);
            }

            await using var command = session.Command(call);
            return await ObservedCall.Read(command, errorsAsMessages: false, token);
        }

        private Task<string> Describe(string select, string[]? setup = null) => FirstResultSet.Describe(server, select, setup);

        /// <summary>
        /// What the cryptographic functions below find: a master key, three certificates (one protected by a password), two asymmetric
        /// keys (one protected by a password), three symmetric keys (two by a certificate, one by an asymmetric key), a procedure signed
        /// by a certificate, a table, and a user granted nothing. The passwords are made on the server and kept in dbo.obs_secret.
        /// </summary>
        private static readonly string[] Keys =
        [
            """
            CREATE TABLE dbo.obs_secret (name sysname PRIMARY KEY, value nvarchar(100) NOT NULL);
            INSERT dbo.obs_secret VALUES (N'master', CONVERT(nvarchar(36), NEWID()) + N'Aa1!'), (N'cert_pw', CONVERT(nvarchar(36), NEWID()) + N'Bb2!'),
                (N'asymmetric_pw', CONVERT(nvarchar(36), NEWID()) + N'Cc3!'), (N'phrase', CONVERT(nvarchar(36), NEWID()));
            """,
            "DECLARE @m nvarchar(100) = (SELECT value FROM dbo.obs_secret WHERE name = N'master'); EXEC (N'CREATE MASTER KEY ENCRYPTION BY PASSWORD = N''' + @m + N''';');",
            "CREATE CERTIFICATE obs_cert WITH SUBJECT = N'obs subject';",
            "CREATE CERTIFICATE obs_cert2 WITH SUBJECT = N'obs other';",
            "DECLARE @c nvarchar(100) = (SELECT value FROM dbo.obs_secret WHERE name = N'cert_pw'); EXEC (N'CREATE CERTIFICATE obs_cert_pw ENCRYPTION BY PASSWORD = N''' + @c + N''' WITH SUBJECT = N''obs pw'';');",
            "CREATE ASYMMETRIC KEY obs_asymmetric WITH ALGORITHM = RSA_2048;",
            "DECLARE @a nvarchar(100) = (SELECT value FROM dbo.obs_secret WHERE name = N'asymmetric_pw'); EXEC (N'CREATE ASYMMETRIC KEY obs_asymmetric_pw WITH ALGORITHM = RSA_2048 ENCRYPTION BY PASSWORD = N''' + @a + N''';');",
            "CREATE SYMMETRIC KEY obs_sym WITH ALGORITHM = AES_256 ENCRYPTION BY CERTIFICATE obs_cert;",
            "CREATE SYMMETRIC KEY obs_other WITH ALGORITHM = AES_256 ENCRYPTION BY CERTIFICATE obs_cert;",
            "CREATE SYMMETRIC KEY obs_sym_asymmetric WITH ALGORITHM = AES_256 ENCRYPTION BY ASYMMETRIC KEY obs_asymmetric;",
            "CREATE TABLE dbo.obs_plain (id int NOT NULL);",
            "CREATE PROCEDURE dbo.obs_signed AS SELECT 1 AS one;",
            "ADD SIGNATURE TO dbo.obs_signed BY CERTIFICATE obs_cert;",
            "CREATE USER obs_nobody WITHOUT LOGIN;",
        ];

        [Fact]
        public async Task The_cryptographic_functions_are_typed_as_the_server_describes_them_whatever_their_arguments()
        {
            // Each result's type is fixed: an encryption of a max text is varbinary(8000), as is a decryption of max bytes; KEY_NAME is
            // nvarchar(4000); the three property functions are sql_variant.
            Assert.Equal(
                "a int, b uniqueidentifier, c nvarchar(4000), d int, e int, f sql_variant, g sql_variant, h sql_variant, i varbinary(8000), "
                + "j varbinary(8000), k varbinary(8000), l varbinary(8000), m varbinary(8000), n varbinary(8000), o varbinary(8000), p varbinary(8000), "
                + "q varbinary(8000), r varbinary(8000), s varbinary(8000), t varbinary(8000), u varbinary(8000), v varbinary(8000), w varbinary(8000), "
                + "x varbinary(8000), y varbinary(8000), z varbinary(8000), za varbinary(8000), zb varbinary(8000), zc varbinary(8000), zd varbinary(8000), "
                + "ze varbinary(8000), zf varbinary(8000), zg varbinary(8000), zh int, zi int, zj int, zk varbinary(8000), zl varbinary(8000)",
                await Describe(
                    """
                    -- Every form of every cryptographic function, with each optional argument, over variables of the types they read.
                    DECLARE @g uniqueidentifier = KEY_GUID(N'obs_sym'), @c int = CERT_ID(N'obs_cert'), @a int = ASYMKEY_ID(N'obs_asymmetric'), @b varbinary(100) = 0x01,
                        @x nvarchar(100) = CONVERT(nvarchar(36), NEWID()) + N'Ee5!';
                    SELECT KEY_ID(N'obs_sym') AS a, KEY_GUID(N'obs_sym') AS b, KEY_NAME(@b) AS c, CERT_ID(N'obs_cert') AS d, ASYMKEY_ID(N'obs_asymmetric') AS e,
                        CERTPROPERTY(@c, 'Subject') AS f, ASYMKEYPROPERTY(@a, 'sid') AS g, SYMKEYPROPERTY(KEY_ID(N'obs_sym'), 'sid') AS h, CERTENCODED(@c) AS i,
                        CERTPRIVATEKEY(@c, @x) AS j, CERTPRIVATEKEY(@c, @x, @x) AS k, ENCRYPTBYKEY(@g, 'x') AS l, ENCRYPTBYKEY(@g, 'x', 1, 'a') AS m,
                        DECRYPTBYKEY(@b) AS n, DECRYPTBYKEY(@b, 1, 'a') AS o, ENCRYPTBYPASSPHRASE(N'p', 'x') AS p, ENCRYPTBYPASSPHRASE(N'p', 'x', 1, 'a') AS q,
                        DECRYPTBYPASSPHRASE(N'p', @b) AS r, DECRYPTBYPASSPHRASE(N'p', @b, 1, 'a') AS s, ENCRYPTBYASYMKEY(@a, 'x') AS t, DECRYPTBYASYMKEY(@a, @b) AS u,
                        DECRYPTBYASYMKEY(@a, @b, N'p') AS v, ENCRYPTBYCERT(@c, 'x') AS w, DECRYPTBYCERT(@c, @b) AS x, DECRYPTBYCERT(@c, @b, N'p') AS y,
                        DECRYPTBYKEYAUTOCERT(@c, NULL, @b) AS z, DECRYPTBYKEYAUTOCERT(@c, NULL, @b, 1, 'a') AS za, DECRYPTBYKEYAUTOASYMKEY(@a, NULL, @b) AS zb,
                        DECRYPTBYKEYAUTOASYMKEY(@a, NULL, @b, 1, 'a') AS zc, SIGNBYCERT(@c, 'x') AS zd, SIGNBYCERT(@c, 'x', N'p') AS ze, SIGNBYASYMKEY(@a, 'x') AS zf,
                        SIGNBYASYMKEY(@a, 'x', N'p') AS zg, VERIFYSIGNEDBYCERT(@c, 'x', @b) AS zh, VERIFYSIGNEDBYASYMKEY(@a, 'x', @b) AS zi,
                        IS_OBJECTSIGNED('OBJECT', 1, 'certificate', @b) AS zj, CRYPT_GEN_RANDOM(4) AS zk, CRYPT_GEN_RANDOM(4, @b) AS zl;
                    """));

            Assert.Equal(
                "a varbinary(8000), b varbinary(8000), c varbinary(8000), d varbinary(8000), e varbinary(8000), f varbinary(8000), g varbinary(8000), "
                + "h varbinary(8000), i varbinary(8000), j varbinary(8000), k varbinary(8000), l int, m nvarchar(4000), n varbinary(8000)",
                await Describe("""
                    SELECT ENCRYPTBYKEY(NEWID(), CAST('x' AS varchar(max))) AS a, ENCRYPTBYKEY(NEWID(), CAST(N'x' AS nvarchar(max))) AS b,
                        ENCRYPTBYKEY(NEWID(), CAST(0x01 AS varbinary(max))) AS c, ENCRYPTBYPASSPHRASE(N'p', CAST('x' AS varchar(max))) AS d,
                        ENCRYPTBYCERT(1, CAST('x' AS varchar(max))) AS e, ENCRYPTBYASYMKEY(1, CAST('x' AS varchar(max))) AS f,
                        DECRYPTBYKEY(CAST(0x01 AS varbinary(max))) AS g, DECRYPTBYPASSPHRASE(N'p', CAST(0x01 AS varbinary(max))) AS h,
                        DECRYPTBYCERT(1, CAST(0x01 AS varbinary(max))) AS i, SIGNBYCERT(1, CAST('x' AS varchar(max))) AS j,
                        DECRYPTBYKEYAUTOCERT(1, NULL, CAST(0x01 AS varbinary(max))) AS k, VERIFYSIGNEDBYCERT(1, CAST('x' AS varchar(max)), CAST(0x01 AS varbinary(max))) AS l,
                        KEY_NAME(CAST(0x01 AS varbinary(max))) AS m, CRYPT_GEN_RANDOM(8000) AS n
                    """));

            // A property holds a value whose type depends on the property asked for: no one type is its own.
            Assert.Equal(
                "a,b,c,d: nvarchar,datetime,varbinary,varbinary",
                (await RunWithKeys("""
                    DECLARE @c int = CERT_ID(N'obs_cert'), @a int = ASYMKEY_ID(N'obs_asymmetric');
                    SELECT SQL_VARIANT_PROPERTY(CERTPROPERTY(@c, 'Subject'), 'BaseType') AS a, SQL_VARIANT_PROPERTY(CERTPROPERTY(@c, 'Expiry_Date'), 'BaseType') AS b,
                        SQL_VARIANT_PROPERTY(CERTPROPERTY(@c, 'SID'), 'BaseType') AS c, SQL_VARIANT_PROPERTY(ASYMKEYPROPERTY(@a, 'sid'), 'BaseType') AS d;
                    """)).ToString());
        }

        [Fact]
        public async Task The_cryptographic_functions_are_there_at_every_compatibility_level()
        {
            // Each form a procedure may hold, created and run at each level from 100.
            var token = TestContext.Current.CancellationToken;
            await using var scratch = await server.ScratchAsync();
            foreach (var batch in Keys)
                await scratch.ExecuteAsync(batch, token);
            var accepted = new List<string>();
            foreach (var level in server.Levels(100, 110, 120, 130, 140, 150, 160, 170))
            {
                await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
                await scratch.ExecuteAsync(
                    """
                    CREATE OR ALTER PROCEDURE dbo.obs_every_crypto AS
                    DECLARE @g uniqueidentifier = KEY_GUID(N'obs_sym'), @c int = CERT_ID(N'obs_cert'), @a int = ASYMKEY_ID(N'obs_asymmetric'), @b varbinary(100) = 0x01,
                        @x nvarchar(100) = CONVERT(nvarchar(36), NEWID()) + N'Ee5!';
                    SELECT KEY_ID(N'obs_sym') AS a, KEY_GUID(N'obs_sym') AS b, KEY_NAME(@b) AS c, CERT_ID(N'obs_cert') AS d, ASYMKEY_ID(N'obs_asymmetric') AS e,
                        CERTPROPERTY(@c, 'Subject') AS f, ASYMKEYPROPERTY(@a, 'sid') AS g, SYMKEYPROPERTY(KEY_ID(N'obs_sym'), 'sid') AS h, CERTENCODED(@c) AS i,
                        CERTPRIVATEKEY(@c, @x) AS j, CERTPRIVATEKEY(@c, @x, @x) AS k, ENCRYPTBYKEY(@g, 'x') AS l, ENCRYPTBYKEY(@g, 'x', 1, 'a') AS m,
                        DECRYPTBYKEY(@b) AS n, DECRYPTBYKEY(@b, 1, 'a') AS o, ENCRYPTBYPASSPHRASE(N'p', 'x') AS p, ENCRYPTBYPASSPHRASE(N'p', 'x', 1, 'a') AS q,
                        DECRYPTBYPASSPHRASE(N'p', @b) AS r, DECRYPTBYPASSPHRASE(N'p', @b, 1, 'a') AS s, ENCRYPTBYASYMKEY(@a, 'x') AS t, DECRYPTBYASYMKEY(@a, @b) AS u,
                        DECRYPTBYASYMKEY(@a, @b, N'p') AS v, ENCRYPTBYCERT(@c, 'x') AS w, DECRYPTBYCERT(@c, @b) AS x, DECRYPTBYCERT(@c, @b, N'p') AS y,
                        DECRYPTBYKEYAUTOCERT(@c, NULL, @b) AS z, DECRYPTBYKEYAUTOCERT(@c, NULL, @b, 1, 'a') AS za, DECRYPTBYKEYAUTOASYMKEY(@a, NULL, @b) AS zb,
                        DECRYPTBYKEYAUTOASYMKEY(@a, NULL, @b, 1, 'a') AS zc, SIGNBYCERT(@c, 'x') AS zd, SIGNBYCERT(@c, 'x', N'p') AS ze, SIGNBYASYMKEY(@a, 'x') AS zf,
                        SIGNBYASYMKEY(@a, 'x', N'p') AS zg, VERIFYSIGNEDBYCERT(@c, 'x', @b) AS zh, VERIFYSIGNEDBYASYMKEY(@a, 'x', @b) AS zi,
                        IS_OBJECTSIGNED('OBJECT', 1, 'certificate', @b) AS zj, CRYPT_GEN_RANDOM(4) AS zk, CRYPT_GEN_RANDOM(4, @b) AS zl;
                    """,
                    token);
                await scratch.ExecuteAsync("EXECUTE dbo.obs_every_crypto;", token);
                accepted.Add(level.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            Assert.Equal(string.Join(' ', server.Levels(100, 110, 120, 130, 140, 150, 160, 170)), string.Join(' ', accepted));
        }

        [Fact]
        public async Task A_symmetric_key_encryption_or_decryption_is_null_when_the_key_is_not_open_in_the_session()
        {
            // Never opened, open, closed again, and another key open: ENCRYPTBYKEY and DECRYPTBYKEY are NULL whenever the key isn't
            // open. KEY_NAME still names the key of a ciphertext whose key is closed.
            Assert.Equal(
                "a,b,c,d,e,f,g: null,v,hello,null,null,null,obs_sym",
                (await RunWithKeys("""
                    DECLARE @t varchar(10) = 'hello', @g uniqueidentifier = KEY_GUID(N'obs_sym');
                    DECLARE @closed varchar(4) = IIF(ENCRYPTBYKEY(@g, @t) IS NULL, 'null', 'v');
                    OPEN SYMMETRIC KEY obs_sym DECRYPTION BY CERTIFICATE obs_cert;
                    DECLARE @c varbinary(8000) = ENCRYPTBYKEY(@g, @t);
                    DECLARE @open varchar(4) = IIF(@c IS NULL, 'null', 'v'), @read varchar(10) = CONVERT(varchar(10), DECRYPTBYKEY(@c));
                    CLOSE SYMMETRIC KEY obs_sym;
                    OPEN SYMMETRIC KEY obs_other DECRYPTION BY CERTIFICATE obs_cert;
                    SELECT @closed AS a, @open AS b, @read AS c, IIF(ENCRYPTBYKEY(@g, @t) IS NULL, 'null', 'v') AS d, IIF(DECRYPTBYKEY(@c) IS NULL, 'null', 'v') AS e,
                        IIF(ENCRYPTBYKEY(KEY_GUID(N'obs_cert'), @t) IS NULL, 'null', 'v') AS f, KEY_NAME(@c) AS g;
                    CLOSE ALL SYMMETRIC KEYS;
                    """)).ToString());
        }

        [Fact]
        public async Task A_decryption_is_null_for_bytes_its_key_passphrase_password_or_authenticator_does_not_fit()
        {
            // With the key open: another key's ciphertext, bytes that are no ciphertext, NULL bytes, and an authenticator that is wrong,
            // missing, NULL or not asked for. A NULL authenticator or flag to the encryption still encrypts.
            Assert.Equal(
                "a,b,c,d,e,f,g,h,i,j,k,l: hello,null,null,null,hello,null,null,null,null,null,v,v",
                (await RunWithKeys("""
                    DECLARE @t varchar(10) = 'hello', @nb varbinary(10) = NULL, @na varchar(10) = NULL, @nf int = NULL;
                    OPEN SYMMETRIC KEY obs_other DECRYPTION BY CERTIFICATE obs_cert;
                    DECLARE @other varbinary(8000) = ENCRYPTBYKEY(KEY_GUID(N'obs_other'), @t);
                    CLOSE SYMMETRIC KEY obs_other;
                    OPEN SYMMETRIC KEY obs_sym DECRYPTION BY CERTIFICATE obs_cert;
                    DECLARE @c varbinary(8000) = ENCRYPTBYKEY(KEY_GUID(N'obs_sym'), @t), @ca varbinary(8000) = ENCRYPTBYKEY(KEY_GUID(N'obs_sym'), @t, 1, 'auth');
                    SELECT CONVERT(varchar(10), DECRYPTBYKEY(@c)) AS a, IIF(DECRYPTBYKEY(@other) IS NULL, 'null', 'v') AS b, IIF(DECRYPTBYKEY(0x0102030405) IS NULL, 'null', 'v') AS c,
                        IIF(DECRYPTBYKEY(@nb) IS NULL, 'null', 'v') AS d, CONVERT(varchar(10), DECRYPTBYKEY(@ca, 1, 'auth')) AS e, IIF(DECRYPTBYKEY(@ca, 1, 'wrong') IS NULL, 'null', 'v') AS f,
                        IIF(DECRYPTBYKEY(@ca) IS NULL, 'null', 'v') AS g, IIF(DECRYPTBYKEY(@ca, 1, @na) IS NULL, 'null', 'v') AS h, IIF(DECRYPTBYKEY(@c, 1, 'auth') IS NULL, 'null', 'v') AS i,
                        IIF(DECRYPTBYKEY(@ca, 0, 'auth') IS NULL, 'null', 'v') AS j, IIF(ENCRYPTBYKEY(KEY_GUID(N'obs_sym'), @t, 1, @na) IS NULL, 'null', 'v') AS k,
                        IIF(ENCRYPTBYKEY(KEY_GUID(N'obs_sym'), @t, @nf, 'a') IS NULL, 'null', 'v') AS l;
                    CLOSE ALL SYMMETRIC KEYS;
                    """)).ToString());

            // A passphrase: a wrong one, bytes that are no ciphertext, a NULL passphrase or bytes, and a wrong or missing authenticator.
            Assert.Equal(
                "a,b,c,d,e,f,g,h,i,j,k: hello,null,null,null,null,hello,null,null,null,null,v",
                (await RunWithKeys("""
                    DECLARE @p nvarchar(100) = (SELECT value FROM dbo.obs_secret WHERE name = N'phrase'), @nn nvarchar(10) = NULL, @nb varbinary(10) = NULL, @na varchar(10) = NULL;
                    DECLARE @c varbinary(8000) = ENCRYPTBYPASSPHRASE(@p, 'hello'), @ca varbinary(8000) = ENCRYPTBYPASSPHRASE(@p, 'hello', 1, 'auth');
                    SELECT CONVERT(varchar(10), DECRYPTBYPASSPHRASE(@p, @c)) AS a, IIF(DECRYPTBYPASSPHRASE(N'wrong', @c) IS NULL, 'null', 'v') AS b,
                        IIF(DECRYPTBYPASSPHRASE(@p, 0x0102) IS NULL, 'null', 'v') AS c, IIF(DECRYPTBYPASSPHRASE(@nn, @c) IS NULL, 'null', 'v') AS d,
                        IIF(DECRYPTBYPASSPHRASE(@p, @nb) IS NULL, 'null', 'v') AS e, CONVERT(varchar(10), DECRYPTBYPASSPHRASE(@p, @ca, 1, 'auth')) AS f,
                        IIF(DECRYPTBYPASSPHRASE(@p, @ca, 1, 'no') IS NULL, 'null', 'v') AS g, IIF(DECRYPTBYPASSPHRASE(@p, @ca) IS NULL, 'null', 'v') AS h,
                        IIF(ENCRYPTBYPASSPHRASE(@nn, 'x') IS NULL, 'null', 'v') AS i, IIF(ENCRYPTBYPASSPHRASE(@p, @na) IS NULL, 'null', 'v') AS j,
                        IIF(ENCRYPTBYPASSPHRASE(@p, 'x', 1, @na) IS NULL, 'null', 'v') AS k;
                    """)).ToString());

            // A certificate or an asymmetric key: another key's ciphertext, bytes that are no ciphertext, NULL bytes, and a protected private
            // key's password missing, wrong or not asked for. (A wrong password to an asymmetric key is an error, 15466.)
            // At 2022's levels, as at 160 on 2025, another key's ciphertext may give bytes (the test below), so b and k aren't compared there.
            Assert.Equal(
                "a,b,c,d,e,f,g,h,i,j,k,l,m: hello,null,null,null,hello,null,null,null,hello,null,null,hello,null",
                WithoutAnotherKeys((await RunWithKeys("""
                    DECLARE @cert int = CERT_ID(N'obs_cert'), @cert2 int = CERT_ID(N'obs_cert2'), @cert_pw int = CERT_ID(N'obs_cert_pw'), @asymmetric int = ASYMKEY_ID(N'obs_asymmetric'),
                        @asymmetric_pw int = ASYMKEY_ID(N'obs_asymmetric_pw'), @t varchar(10) = 'hello', @nb varbinary(10) = NULL, @nn nvarchar(10) = NULL;
                    DECLARE @cpw nvarchar(100) = (SELECT value FROM dbo.obs_secret WHERE name = N'cert_pw'), @apw nvarchar(100) = (SELECT value FROM dbo.obs_secret WHERE name = N'asymmetric_pw');
                    DECLARE @ec varbinary(8000) = ENCRYPTBYCERT(@cert, @t), @ec_pw varbinary(8000) = ENCRYPTBYCERT(@cert_pw, @t), @ea varbinary(8000) = ENCRYPTBYASYMKEY(@asymmetric, @t),
                        @ea_pw varbinary(8000) = ENCRYPTBYASYMKEY(@asymmetric_pw, @t);
                    SELECT CONVERT(varchar(10), DECRYPTBYCERT(@cert, @ec)) AS a, IIF(DECRYPTBYCERT(@cert2, @ec) IS NULL, 'null', 'v') AS b,
                        IIF(DECRYPTBYCERT(@cert, 0x0102) IS NULL, 'null', 'v') AS c, IIF(DECRYPTBYCERT(@cert, @nb) IS NULL, 'null', 'v') AS d,
                        CONVERT(varchar(10), DECRYPTBYCERT(@cert_pw, @ec_pw, @cpw)) AS e, IIF(DECRYPTBYCERT(@cert_pw, @ec_pw) IS NULL, 'null', 'v') AS f,
                        IIF(DECRYPTBYCERT(@cert_pw, @ec_pw, N'wrong') IS NULL, 'null', 'v') AS g, IIF(DECRYPTBYCERT(@cert, @ec, N'unneeded') IS NULL, 'null', 'v') AS h,
                        CONVERT(varchar(10), DECRYPTBYASYMKEY(@asymmetric, @ea)) AS i, IIF(DECRYPTBYASYMKEY(@asymmetric, 0x0102) IS NULL, 'null', 'v') AS j,
                        IIF(DECRYPTBYASYMKEY(@asymmetric, @ea_pw) IS NULL, 'null', 'v') AS k, CONVERT(varchar(10), DECRYPTBYASYMKEY(@asymmetric_pw, @ea_pw, @apw)) AS l,
                        IIF(DECRYPTBYASYMKEY(@asymmetric_pw, @ea_pw) IS NULL, 'null', 'v') AS m;
                    """)).ToString()));
            Assert.Equal(15466, (await RunWithKeys("SELECT DECRYPTBYASYMKEY(ASYMKEY_ID(N'obs_asymmetric_pw'), ENCRYPTBYASYMKEY(ASYMKEY_ID(N'obs_asymmetric_pw'), 'x'), N'wrong') AS v;")).Error);

            // The forms that open the key themselves: bytes that are no ciphertext, NULL bytes, a wrong authenticator, a key protected by an
            // asymmetric key given to the certificate's form, and a certificate that names nothing. A NULL password reads the certificate's
            // master key, and every one here closes what it opened. (Which id opens the key is not what decides it: the asymmetric key's
            // form has decrypted a key protected by the certificate in one session and not in another, so no claim rests on it.)
            Assert.Equal(
                "a,b,c,d,e,f,g,h,i,j: hello,hello,null,null,null,null,null,hello,null,0",
                (await RunWithKeys("""
                    DECLARE @cert int = CERT_ID(N'obs_cert'), @asymmetric int = ASYMKEY_ID(N'obs_asymmetric'), @t varchar(10) = 'hello', @nb varbinary(10) = NULL;
                    OPEN SYMMETRIC KEY obs_sym DECRYPTION BY CERTIFICATE obs_cert;
                    DECLARE @k varbinary(8000) = ENCRYPTBYKEY(KEY_GUID(N'obs_sym'), @t), @ka varbinary(8000) = ENCRYPTBYKEY(KEY_GUID(N'obs_sym'), @t, 1, 'auth');
                    CLOSE SYMMETRIC KEY obs_sym;
                    OPEN SYMMETRIC KEY obs_sym_asymmetric DECRYPTION BY ASYMMETRIC KEY obs_asymmetric;
                    DECLARE @kx varbinary(8000) = ENCRYPTBYKEY(KEY_GUID(N'obs_sym_asymmetric'), @t);
                    CLOSE ALL SYMMETRIC KEYS;
                    SELECT CONVERT(varchar(10), DECRYPTBYKEYAUTOCERT(@cert, NULL, @k)) AS a, CONVERT(varchar(10), DECRYPTBYKEYAUTOCERT(@cert, NULL, @ka, 1, 'auth')) AS b,
                        IIF(DECRYPTBYKEYAUTOCERT(@cert, NULL, @ka, 1, 'wrong') IS NULL, 'null', 'v') AS c, IIF(DECRYPTBYKEYAUTOCERT(@cert, NULL, 0x0102) IS NULL, 'null', 'v') AS d,
                        IIF(DECRYPTBYKEYAUTOCERT(@cert, NULL, @nb) IS NULL, 'null', 'v') AS e, IIF(DECRYPTBYKEYAUTOCERT(@cert, NULL, @kx) IS NULL, 'null', 'v') AS f,
                        IIF(DECRYPTBYKEYAUTOCERT(-5, NULL, @k) IS NULL, 'null', 'v') AS g, CONVERT(varchar(10), DECRYPTBYKEYAUTOASYMKEY(@asymmetric, NULL, @kx)) AS h,
                        IIF(DECRYPTBYKEYAUTOASYMKEY(@asymmetric, NULL, 0x0102) IS NULL, 'null', 'v') AS i, (SELECT COUNT(*) FROM sys.openkeys) AS j;
                    """)).ToString());
        }

        /// <summary>The result with the values of another key's ciphertext, <c>b</c> and <c>k</c>, as NULL on 2022, which may give bytes for them.</summary>
        private string WithoutAnotherKeys(string result)
        {
            if (server.Version != ServerVersion.V2022)
                return result;
            var values = result.Split(',');
            Assert.Equal(25, values.Length);
            (values[13], values[22]) = ("null", "null");
            return string.Join(',', values);
        }

        [Fact]
        public async Task At_level_160_a_decryption_by_another_certificate_or_asymmetric_key_may_give_bytes_and_at_170_gives_null()
        {
            // At 160 the server pads an RSA ciphertext so that another key's private key often decrypts it to bytes rather than NULL;
            // at 170 it pads it otherwise, 4 bytes longer, and every such decryption is NULL. So a value from a decryption is no proof the
            // key was the right one.
            var token = TestContext.Current.CancellationToken;
            await using var scratch = await server.ScratchAsync();
            foreach (var batch in Keys)
                await scratch.ExecuteAsync(batch, token);
            await scratch.ExecuteAsync("CREATE ASYMMETRIC KEY obs_asymmetric2 WITH ALGORITHM = RSA_2048;", token);
            const string Tries = """
                DECLARE @n int = 0, @bytes int = 0, @length int = 0, @asymmetric_bytes int = 0, @asymmetric_length int = 0;
                WHILE @n < 40
                BEGIN
                    DECLARE @c varbinary(8000) = ENCRYPTBYCERT(CERT_ID(N'obs_cert'), CONVERT(varchar(36), NEWID())),
                        @a varbinary(8000) = ENCRYPTBYASYMKEY(ASYMKEY_ID(N'obs_asymmetric'), CONVERT(varchar(36), NEWID()));
                    SELECT @length = DATALENGTH(@c), @asymmetric_length = DATALENGTH(@a);
                    IF DECRYPTBYCERT(CERT_ID(N'obs_cert2'), @c) IS NOT NULL SET @bytes += 1;
                    IF DECRYPTBYASYMKEY(ASYMKEY_ID(N'obs_asymmetric2'), @a) IS NOT NULL SET @asymmetric_bytes += 1;
                    SET @n += 1;
                END;
                SELECT @length AS length, IIF(@bytes > 0, 'some', 'none') AS bytes, @asymmetric_length AS asymmetric_length,
                    IIF(@asymmetric_bytes > 0, 'some', 'none') AS asymmetric_bytes;
                """;
            await scratch.ExecuteAsync("ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = 160;", token);
            Assert.Equal("length,bytes,asymmetric_length,asymmetric_bytes: 384,some,256,some", await InScratch(scratch, Tries, token));
            await scratch.ExecuteAsync("ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = 170;", token);
            Assert.Equal("length,bytes,asymmetric_length,asymmetric_bytes: 388,none,260,none", await InScratch(scratch, Tries, token));
        }

        [Fact]
        public async Task An_encryption_is_null_for_a_text_whose_ciphertext_would_pass_8000_bytes_and_an_error_for_a_longer_max_text()
        {
            // With the key open: the ciphertext's length grows with the text's, and is NULL once it would pass 8,000 bytes, before the text
            // does. By a symmetric key, 7,943 bytes give 7,988 and 7,944 give NULL; by a passphrase, 7,959 and 7,960; with an authenticator,
            // less. By a certificate and an asymmetric key, far less, and 4 bytes shorter on 2022, as at 160 on 2025: there
            // the asymmetric key takes 200 bytes too.
            await server.RequireAsync();
            var (cert, asymmetric) = server.Version == ServerVersion.V2022 ? (384, 256) : (388, 260);
            var longer = server.Version == ServerVersion.V2022 ? "256" : "null";
            Assert.Equal(
                $"n,key,key_auth,phrase,phrase_auth,cert,asymmetric: 1,52,68,36,52,{cert},{asymmetric} | 190,244,260,228,244,{cert},{asymmetric} | 200,260,276,244,260,{cert},{longer} | 7930,7988,null,7972,7988,null,null | "
                + "7943,7988,null,7972,null,null,null | 7944,null,null,7988,null,null,null | 7959,null,null,7988,null,null,null | 7960,null,null,null,null,null,null | 8000,null,null,null,null,null,null",
                (await RunWithKeys("""
                    OPEN SYMMETRIC KEY obs_sym DECRYPTION BY CERTIFICATE obs_cert;
                    DECLARE @l TABLE (n int); INSERT @l VALUES (1), (190), (200), (7930), (7943), (7944), (7959), (7960), (8000);
                    SELECT n, DATALENGTH(ENCRYPTBYKEY(KEY_GUID(N'obs_sym'), t)) AS [key], DATALENGTH(ENCRYPTBYKEY(KEY_GUID(N'obs_sym'), t, 1, 'auth')) AS key_auth,
                        DATALENGTH(ENCRYPTBYPASSPHRASE(N'p', t)) AS phrase, DATALENGTH(ENCRYPTBYPASSPHRASE(N'p', t, 1, 'auth')) AS phrase_auth,
                        DATALENGTH(ENCRYPTBYCERT(CERT_ID(N'obs_cert'), t)) AS cert, DATALENGTH(ENCRYPTBYASYMKEY(ASYMKEY_ID(N'obs_asymmetric'), t)) AS asymmetric
                    FROM @l CROSS APPLY (SELECT CONVERT(varbinary(8000), REPLICATE(CONVERT(varchar(max), 'k'), n)) AS t) AS x ORDER BY n;
                    CLOSE ALL SYMMETRIC KEYS;
                    """)).ToString().Replace(";", " | ", StringComparison.Ordinal));

            // A max text past 8,000 bytes is an error to every encryption, under the caller's options too.
            foreach (var call in new[] { "ENCRYPTBYPASSPHRASE(N'p', @big)", "ENCRYPTBYKEY(KEY_GUID(N'obs_sym'), @big)", "ENCRYPTBYCERT(CERT_ID(N'obs_cert'), @big)" })
            {
                Assert.Equal(8152, (await RunWithKeys($"DECLARE @big varchar(max) = REPLICATE(CONVERT(varchar(max), 'k'), 9000); SELECT DATALENGTH({call}) AS v;")).Error);
                Assert.Equal(8152, (await RunWithKeys($"SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; DECLARE @big varchar(max) = REPLICATE(CONVERT(varchar(max), 'k'), 9000); SELECT DATALENGTH({call}) AS v;")).Error);
            }
        }

        [Fact]
        public async Task A_key_or_certificate_function_is_null_for_a_name_or_id_that_resolves_to_nothing_and_for_a_null_argument()
        {
            Assert.Equal(
                "a,b,c,d,e,f,g,h,i,j,k,l,m,n,o,p,q,r,s,t,u: null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null",
                (await RunWithKeys("""
                    DECLARE @nn nvarchar(10) = NULL, @ni int = NULL, @nb varbinary(10) = NULL, @ng uniqueidentifier = NULL, @t varchar(10) = 'hello';
                    SELECT KEY_ID(N'obs_nothing') AS a, KEY_ID(@nn) AS b, KEY_GUID(N'obs_nothing') AS c, KEY_GUID(@nn) AS d, CERT_ID(N'obs_nothing') AS e, CERT_ID(@nn) AS f,
                        ASYMKEY_ID(N'obs_nothing') AS g, ASYMKEY_ID(@nn) AS h, KEY_NAME(0x0102) AS i, KEY_NAME(NEWID()) AS j, KEY_NAME(@nb) AS k, KEY_NAME(@ng) AS l,
                        CERTENCODED(-5) AS m, CERTENCODED(@ni) AS n, CERTPRIVATEKEY(-5, N'Aa1!' + CONVERT(nvarchar(36), NEWID())) AS o,
                        CERTPRIVATEKEY(CERT_ID(N'obs_cert'), @nn) AS p, ENCRYPTBYCERT(-5, @t) AS q, ENCRYPTBYASYMKEY(-5, @t) AS r, ENCRYPTBYCERT(@ni, @t) AS s,
                        ENCRYPTBYKEY(@ng, @t) AS t, ENCRYPTBYKEY(NEWID(), @t) AS u;
                    """)).ToString());

            // And each gives a value for what it finds, the key named by a GUID or a ciphertext whether open or not.
            Assert.Equal(
                "a,b,c,d,e,f,g,h,i: v,v,v,v,obs_sym,v,v,v,v",
                (await RunWithKeys("""
                    DECLARE @x nvarchar(100) = CONVERT(nvarchar(36), NEWID()) + N'Ee5!', @cpw nvarchar(100) = (SELECT value FROM dbo.obs_secret WHERE name = N'cert_pw');
                    SELECT IIF(KEY_ID(N'obs_sym') IS NULL, 'null', 'v') AS a, IIF(KEY_GUID(N'obs_sym') IS NULL, 'null', 'v') AS b, IIF(CERT_ID(N'obs_cert') IS NULL, 'null', 'v') AS c,
                        IIF(ASYMKEY_ID(N'obs_asymmetric') IS NULL, 'null', 'v') AS d, KEY_NAME(KEY_GUID(N'obs_sym')) AS e, IIF(CERTENCODED(CERT_ID(N'obs_cert')) IS NULL, 'null', 'v') AS f,
                        IIF(CERTPRIVATEKEY(CERT_ID(N'obs_cert'), @x) IS NULL, 'null', 'v') AS g, IIF(CERTPRIVATEKEY(CERT_ID(N'obs_cert_pw'), @x, @cpw) IS NULL, 'null', 'v') AS h,
                        IIF(CERTPRIVATEKEY(CERT_ID(N'obs_cert'), @x, NULL) IS NULL, 'null', 'v') AS i;
                    """)).ToString());

            // CERTPRIVATEKEY of a protected certificate without its password, or with a wrong one, is NULL.
            Assert.Equal(
                "a,b: null,null",
                (await RunWithKeys("""
                    DECLARE @x nvarchar(100) = CONVERT(nvarchar(36), NEWID()) + N'Ee5!';
                    SELECT IIF(CERTPRIVATEKEY(CERT_ID(N'obs_cert_pw'), @x) IS NULL, 'null', 'v') AS a, IIF(CERTPRIVATEKEY(CERT_ID(N'obs_cert_pw'), @x, N'wrong') IS NULL, 'null', 'v') AS b;
                    """)).ToString());
        }

        [Fact]
        public async Task A_key_or_certificate_function_is_null_for_what_the_caller_cannot_see()
        {
            // To a user granted nothing every key, certificate and asymmetric key is hidden: each lookup, encryption, decryption and
            // signature by one is NULL, and a verification 0. A key opened before EXECUTE AS stays open to the user.
            Assert.Equal(
                "a,b,c,d,e,f,g,h,i,j,k,l,m,n,o,p,q,r,s,t,u,v,w,x: null,null,null,null,null,null,null,null,null,null,v,v,null,null,null,null,null,null,0,0,null,null,null,null",
                (await RunWithKeys("""
                    DECLARE @cert int = CERT_ID(N'obs_cert'), @asymmetric int = ASYMKEY_ID(N'obs_asymmetric'), @kid int = KEY_ID(N'obs_sym'), @t varchar(10) = 'hello',
                        @thumb varbinary(32) = (SELECT thumbprint FROM sys.certificates WHERE name = N'obs_cert'), @oid int = OBJECT_ID(N'dbo.obs_signed'),
                        @x nvarchar(100) = CONVERT(nvarchar(36), NEWID()) + N'Ee5!';
                    OPEN SYMMETRIC KEY obs_sym DECRYPTION BY CERTIFICATE obs_cert;
                    OPEN SYMMETRIC KEY obs_sym_asymmetric DECRYPTION BY ASYMMETRIC KEY obs_asymmetric;
                    DECLARE @k varbinary(8000) = ENCRYPTBYKEY(KEY_GUID(N'obs_sym'), @t), @ka varbinary(8000) = ENCRYPTBYKEY(KEY_GUID(N'obs_sym_asymmetric'), @t), @ec varbinary(8000) = ENCRYPTBYCERT(@cert, @t), @ea varbinary(8000) = ENCRYPTBYASYMKEY(@asymmetric, @t),
                        @sc varbinary(8000) = SIGNBYCERT(@cert, @t), @sa varbinary(8000) = SIGNBYASYMKEY(@asymmetric, @t), @g uniqueidentifier = KEY_GUID(N'obs_sym');
                    EXECUTE AS USER = 'obs_nobody';
                    SELECT IIF(KEY_ID(N'obs_sym') IS NULL, 'null', 'v') AS a, IIF(KEY_GUID(N'obs_sym') IS NULL, 'null', 'v') AS b, IIF(CERT_ID(N'obs_cert') IS NULL, 'null', 'v') AS c,
                        IIF(ASYMKEY_ID(N'obs_asymmetric') IS NULL, 'null', 'v') AS d, ISNULL(KEY_NAME(@k), 'null') AS e, ISNULL(KEY_NAME(@g), 'null') AS f,
                        IIF(CERTPROPERTY(@cert, 'Subject') IS NULL, 'null', 'v') AS g, IIF(ASYMKEYPROPERTY(@asymmetric, 'sid') IS NULL, 'null', 'v') AS h,
                        IIF(SYMKEYPROPERTY(@kid, 'algorithm_desc') IS NULL, 'null', 'v') AS i, IIF(CERTENCODED(@cert) IS NULL, 'null', 'v') AS j,
                        IIF(ENCRYPTBYKEY(@g, @t) IS NULL, 'null', 'v') AS k, IIF(DECRYPTBYKEY(@k) IS NULL, 'null', 'v') AS l,
                        IIF(ENCRYPTBYCERT(@cert, @t) IS NULL, 'null', 'v') AS m, IIF(DECRYPTBYCERT(@cert, @ec) IS NULL, 'null', 'v') AS n,
                        IIF(ENCRYPTBYASYMKEY(@asymmetric, @t) IS NULL, 'null', 'v') AS o, IIF(DECRYPTBYASYMKEY(@asymmetric, @ea) IS NULL, 'null', 'v') AS p,
                        IIF(SIGNBYCERT(@cert, @t) IS NULL, 'null', 'v') AS q, IIF(SIGNBYASYMKEY(@asymmetric, @t) IS NULL, 'null', 'v') AS r,
                        ISNULL(CONVERT(varchar(4), VERIFYSIGNEDBYCERT(@cert, @t, @sc)), 'null') AS s, ISNULL(CONVERT(varchar(4), VERIFYSIGNEDBYASYMKEY(@asymmetric, @t, @sa)), 'null') AS t,
                        ISNULL(CONVERT(varchar(4), IS_OBJECTSIGNED('OBJECT', @oid, 'certificate', @thumb)), 'null') AS u,
                        IIF(DECRYPTBYKEYAUTOCERT(@cert, NULL, @k) IS NULL, 'null', 'v') AS v, IIF(CERTPRIVATEKEY(@cert, @x) IS NULL, 'null', 'v') AS w,
                        IIF(DECRYPTBYKEYAUTOASYMKEY(@asymmetric, NULL, @ka) IS NULL, 'null', 'v') AS x;
                    REVERT;
                    CLOSE ALL SYMMETRIC KEYS;
                    """)).ToString());

            // The same through a login made here and given no permission.
            var login = "obs_visitor_" + Guid.NewGuid().ToString("N")[..12];
            var password = "Aa1!" + Guid.NewGuid().ToString("N");
            Assert.Equal(
                "a,b,c,d,e,f,g: null,null,null,null,null,0,null",
                (await RunWithKeys($"""
                    DECLARE @cert int = CERT_ID(N'obs_cert'), @t varchar(10) = 'hello';
                    DECLARE @sc varbinary(8000) = SIGNBYCERT(@cert, @t), @ec varbinary(8000) = ENCRYPTBYCERT(@cert, @t);
                    EXECUTE AS LOGIN = '{login}';
                    SELECT IIF(KEY_ID(N'obs_sym') IS NULL, 'null', 'v') AS a, IIF(CERT_ID(N'obs_cert') IS NULL, 'null', 'v') AS b, IIF(ASYMKEY_ID(N'obs_asymmetric') IS NULL, 'null', 'v') AS c,
                        IIF(KEY_GUID(N'obs_sym') IS NULL, 'null', 'v') AS d, IIF(DECRYPTBYCERT(@cert, @ec) IS NULL, 'null', 'v') AS e,
                        ISNULL(CONVERT(varchar(4), VERIFYSIGNEDBYCERT(@cert, @t, @sc)), 'null') AS f, IIF(CERTENCODED(@cert) IS NULL, 'null', 'v') AS g;
                    REVERT;
                    """, $"CREATE LOGIN {login} WITH PASSWORD = N'{password}', CHECK_POLICY = OFF;", $"CREATE USER {login} FOR LOGIN {login};")).ToString());
        }

        [Fact]
        public async Task Signing_is_null_for_a_key_that_resolves_to_nothing_a_password_that_does_not_fit_or_a_null_text()
        {
            // A signature is as long whatever the text's length, 8,000 bytes too. A wrong password to an asymmetric key is an error, 15466.
            Assert.Equal(
                "a,b,c,d,e,f,g,h,i,j,k,l,m: 392,264,392,null,null,null,392,null,null,null,null,264,null",
                (await RunWithKeys("""
                    DECLARE @cert int = CERT_ID(N'obs_cert'), @cert_pw int = CERT_ID(N'obs_cert_pw'), @asymmetric int = ASYMKEY_ID(N'obs_asymmetric'), @asymmetric_pw int = ASYMKEY_ID(N'obs_asymmetric_pw'),
                        @t varchar(10) = 'hello', @ni int = NULL, @nn nvarchar(10) = NULL, @nt varchar(10) = NULL;
                    DECLARE @cpw nvarchar(100) = (SELECT value FROM dbo.obs_secret WHERE name = N'cert_pw'), @apw nvarchar(100) = (SELECT value FROM dbo.obs_secret WHERE name = N'asymmetric_pw');
                    SELECT DATALENGTH(SIGNBYCERT(@cert, @t)) AS a, DATALENGTH(SIGNBYASYMKEY(@asymmetric, @t)) AS b,
                        DATALENGTH(SIGNBYCERT(@cert, CONVERT(varbinary(8000), REPLICATE(CONVERT(varchar(max), 'k'), 8000)))) AS c, DATALENGTH(SIGNBYCERT(-5, @t)) AS d,
                        DATALENGTH(SIGNBYCERT(@cert_pw, @t)) AS e, DATALENGTH(SIGNBYCERT(@cert_pw, @t, N'wrong')) AS f, DATALENGTH(SIGNBYCERT(@cert_pw, @t, @cpw)) AS g,
                        DATALENGTH(SIGNBYCERT(@cert_pw, @t, @nn)) AS h, DATALENGTH(SIGNBYCERT(@cert, @nt)) AS i, DATALENGTH(SIGNBYCERT(@ni, @t)) AS j,
                        DATALENGTH(SIGNBYASYMKEY(-5, @t)) AS k, DATALENGTH(SIGNBYASYMKEY(@asymmetric_pw, @t, @apw)) AS l, DATALENGTH(SIGNBYASYMKEY(@asymmetric_pw, @t)) AS m;
                    """)).ToString());
            Assert.Equal(15466, (await RunWithKeys("SELECT SIGNBYASYMKEY(ASYMKEY_ID(N'obs_asymmetric_pw'), 'x', N'wrong') AS v;")).Error);
        }

        [Fact]
        public async Task Verifying_a_signature_is_null_only_for_a_null_key_id_and_0_for_one_that_resolves_to_nothing()
        {
            // 1 for the signature; 0 for a wrong text, another key's signature, bytes that are no signature, a NULL text or signature, and
            // an id that names nothing, of either kind; NULL only for a NULL id.
            Assert.Equal(
                "a,b,c,d,e,f,g,h,i,j,k,l,m,n,o,p,q: 1,0,0,0,0,0,0,0,0,0,null,1,0,0,0,0,null",
                (await RunWithKeys("""
                    DECLARE @cert int = CERT_ID(N'obs_cert'), @cert2 int = CERT_ID(N'obs_cert2'), @asymmetric int = ASYMKEY_ID(N'obs_asymmetric'), @t varchar(10) = 'hello',
                        @ni int = NULL, @nb varbinary(10) = NULL, @nt varchar(10) = NULL;
                    DECLARE @sc varbinary(8000) = SIGNBYCERT(@cert, @t), @sa varbinary(8000) = SIGNBYASYMKEY(@asymmetric, @t);
                    SELECT VERIFYSIGNEDBYCERT(@cert, @t, @sc) AS a, VERIFYSIGNEDBYCERT(@cert, 'other', @sc) AS b, VERIFYSIGNEDBYCERT(@cert2, @t, @sc) AS c,
                        VERIFYSIGNEDBYCERT(@cert, @t, 0x0102) AS d, VERIFYSIGNEDBYCERT(@cert, @nt, @sc) AS e, VERIFYSIGNEDBYCERT(@cert, @t, @nb) AS f,
                        VERIFYSIGNEDBYCERT(-5, @t, @sc) AS g, VERIFYSIGNEDBYCERT(0, @t, @sc) AS h, VERIFYSIGNEDBYCERT(2147483647, @t, @sc) AS i,
                        VERIFYSIGNEDBYCERT(@asymmetric, @t, @sa) AS j, VERIFYSIGNEDBYCERT(@ni, @t, @sc) AS k, VERIFYSIGNEDBYASYMKEY(@asymmetric, @t, @sa) AS l,
                        VERIFYSIGNEDBYASYMKEY(@asymmetric, 'x', @sa) AS m, VERIFYSIGNEDBYASYMKEY(@asymmetric, @t, 0x0102) AS n, VERIFYSIGNEDBYASYMKEY(@asymmetric, @t, @nb) AS o,
                        VERIFYSIGNEDBYASYMKEY(-5, @t, @sa) AS p, VERIFYSIGNEDBYASYMKEY(@ni, @t, @sa) AS q;
                    """)).ToString());
        }

        [Fact]
        public async Task Is_objectsigned_is_null_for_an_object_not_signed_by_that_thumbprint_and_for_any_null_argument()
        {
            // 1 for the signed procedure, whatever the case of the class and kind; NULL for another certificate's thumbprint, a table,
            // an object, class or kind that names nothing, the other kind of key, bytes that are no thumbprint, and each NULL argument.
            Assert.Equal(
                "a,b,c,d,e,f,g,h,i,j,k,l,m: 1,1,null,null,null,null,null,null,null,null,null,null,null",
                (await RunWithKeys("""
                    DECLARE @thumb varbinary(32) = (SELECT thumbprint FROM sys.certificates WHERE name = N'obs_cert'),
                        @thumb2 varbinary(32) = (SELECT thumbprint FROM sys.certificates WHERE name = N'obs_cert2'), @o int = OBJECT_ID(N'dbo.obs_signed'),
                        @nn nvarchar(10) = NULL, @ni int = NULL, @nb varbinary(10) = NULL;
                    SELECT IS_OBJECTSIGNED('OBJECT', @o, 'certificate', @thumb) AS a, IS_OBJECTSIGNED('object', @o, 'CERTIFICATE', @thumb) AS b,
                        IS_OBJECTSIGNED('OBJECT', @o, 'certificate', @thumb2) AS c, IS_OBJECTSIGNED('OBJECT', OBJECT_ID(N'dbo.obs_plain'), 'certificate', @thumb) AS d,
                        IS_OBJECTSIGNED('OBJECT', -5, 'certificate', @thumb) AS e, IS_OBJECTSIGNED('NOPE', @o, 'certificate', @thumb) AS f,
                        IS_OBJECTSIGNED('OBJECT', @o, 'nope', @thumb) AS g, IS_OBJECTSIGNED('OBJECT', @o, 'asymmetric key', @thumb) AS h,
                        IS_OBJECTSIGNED('OBJECT', @o, 'certificate', 0x0102) AS i, IS_OBJECTSIGNED(@nn, @o, 'certificate', @thumb) AS j,
                        IS_OBJECTSIGNED('OBJECT', @ni, 'certificate', @thumb) AS k, IS_OBJECTSIGNED('OBJECT', @o, @nn, @thumb) AS l,
                        IS_OBJECTSIGNED('OBJECT', @o, 'certificate', @nb) AS m;
                    """)).ToString());
        }

        [Fact]
        public async Task Crypt_gen_random_is_exactly_its_length_from_1_to_8000_and_null_outside_it_or_for_a_seed_shorter_than_it()
        {
            // Without a seed, and with a NULL, an empty, a bare NULL or a longer seed, 1 to 8,000 give exactly that many bytes; any other
            // length, NULL included, gives NULL; a seed shorter than the length gives NULL.
            Assert.Equal(
                "n,len,short,empty,longer,null_seed,bare: -1,null,null,null,null,null,null | 0,null,null,null,null,null,null | 1,1,1,1,1,1,1 | "
                + "4,4,null,4,4,4,4 | 8000,8000,null,8000,8000,8000,8000 | 8001,null,null,null,null,null,null | 2147483647,null,null,null,null,null,null",
                (await Run([], """
                    DECLARE @l TABLE (n int); INSERT @l VALUES (-1), (0), (1), (4), (8000), (8001), (2147483647);
                    DECLARE @nb varbinary(10) = NULL, @long varbinary(8000) = CONVERT(varbinary(8000), REPLICATE(CONVERT(varchar(max), 'k'), 8000));
                    SELECT n, DATALENGTH(CRYPT_GEN_RANDOM(n)) AS len, DATALENGTH(CRYPT_GEN_RANDOM(n, 0x01)) AS short, DATALENGTH(CRYPT_GEN_RANDOM(n, 0x)) AS empty,
                        DATALENGTH(CRYPT_GEN_RANDOM(n, @long)) AS longer, DATALENGTH(CRYPT_GEN_RANDOM(n, @nb)) AS null_seed, DATALENGTH(CRYPT_GEN_RANDOM(n, NULL)) AS bare
                    FROM @l ORDER BY n;
                    """)).ToString().Replace(";", " | ", StringComparison.Ordinal));
            Assert.Equal(
                "a,b,c: null,4,null",
                (await Run([], "DECLARE @ni int = NULL; SELECT DATALENGTH(CRYPT_GEN_RANDOM(@ni)) AS a, DATALENGTH(CRYPT_GEN_RANDOM(4, 0x01020304)) AS b, DATALENGTH(CRYPT_GEN_RANDOM(4, 0x010203)) AS c;")).ToString());
        }

        [Fact]
        public async Task The_cryptographic_functions_refuse_a_bare_null_and_an_argument_of_a_type_they_do_not_read()
        {
            // The server refuses each as it compiles the batch, which runs none of it, so one session serves them all.
            var token = TestContext.Current.CancellationToken;
            await using var session = await keys.WriteAsync(server, Keys, token);

            // A bare NULL is refused where an id, a name, a GUID, a passphrase, a text, bytes or a length is read (8116); an integer of
            // another width than int, an integer where a string is read, and a string where bytes or a GUID are read, too.
            foreach (var call in new[]
            {
                "KEY_ID(NULL)", "KEY_GUID(NULL)", "CERT_ID(NULL)", "ASYMKEY_ID(NULL)", "KEY_NAME(NULL)", "CERTENCODED(NULL)", "CERTPRIVATEKEY(NULL, N'p')",
                "ENCRYPTBYKEY(NULL, 'x')", "ENCRYPTBYKEY(KEY_GUID(N'obs_sym'), NULL)", "DECRYPTBYKEY(NULL)", "ENCRYPTBYPASSPHRASE(NULL, 'x')",
                "ENCRYPTBYPASSPHRASE(N'p', NULL)", "DECRYPTBYPASSPHRASE(N'p', NULL)", "ENCRYPTBYCERT(NULL, 'x')", "ENCRYPTBYASYMKEY(1, NULL)", "DECRYPTBYCERT(1, NULL)",
                "DECRYPTBYKEYAUTOCERT(1, NULL, NULL)", "SIGNBYCERT(NULL, 'x')", "VERIFYSIGNEDBYCERT(NULL, 'x', 0x01)", "VERIFYSIGNEDBYASYMKEY(NULL, 'x', 0x01)", "IS_OBJECTSIGNED(NULL, 1, 'certificate', 0x01)",
                "CRYPT_GEN_RANDOM(NULL)", "CERTPROPERTY(NULL, 'Subject')",
                "CERTENCODED(CONVERT(smallint, 1))", "CERTENCODED(CONVERT(bigint, 1))", "VERIFYSIGNEDBYCERT(CONVERT(tinyint, 1), 'x', 0x01)",
                "IS_OBJECTSIGNED('OBJECT', CONVERT(bigint, 1), 'certificate', 0x01)", "CRYPT_GEN_RANDOM(CONVERT(smallint, 4))", "CRYPT_GEN_RANDOM(CONVERT(bigint, 4))",
                "CRYPT_GEN_RANDOM(4, CONVERT(binary(4), 0x01))", "KEY_ID(0x01)", "KEY_GUID(1)", "KEY_NAME('abc')", "ENCRYPTBYKEY(N'x', 'x')", "ENCRYPTBYPASSPHRASE(N'p', 12)",
                "ENCRYPTBYPASSPHRASE(12, 'x')", "VERIFYSIGNEDBYCERT(1, 'x', 'abc')", "SIGNBYCERT(1, 'x', 'p')",
            })
            {
                await using var command = session.Command($"SELECT {call} AS v;");
                Assert.True((await ObservedCall.Read(command, errorsAsMessages: false, token)).Error == 8116, call);
            }

            // Where a password, an authenticator or a seed is read, a bare NULL is taken.
            Assert.Null((await RunWithKeys("""
                SELECT DECRYPTBYKEYAUTOCERT(1, NULL, 0x01) AS a, DECRYPTBYKEYAUTOASYMKEY(1, NULL, 0x01) AS b, DECRYPTBYCERT(1, 0x01, NULL) AS c,
                    DECRYPTBYASYMKEY(1, 0x01, NULL) AS d, SIGNBYCERT(1, 'x', NULL) AS e, SIGNBYASYMKEY(1, 'x', NULL) AS f, CERTPRIVATEKEY(1, N'Aa1!aaaaaaaa', NULL) AS g,
                    DECRYPTBYKEY(0x01, 1, NULL) AS h, ENCRYPTBYKEY(NEWID(), 'x', 1, NULL) AS i, ENCRYPTBYPASSPHRASE(N'p', 'x', 1, NULL) AS j,
                    DECRYPTBYPASSPHRASE(N'p', 0x01, 1, NULL) AS k, CRYPT_GEN_RANDOM(4, NULL) AS l;
                """)).Error);
        }
    }

    /// <summary>What a batch gives in a database of a test's own, as <see cref="Run"/> gives it.</summary>
    private static async Task<string> InScratch(ScratchDatabase scratch, string batch, CancellationToken token)
    {
        await using var session = await scratch.SessionAsync(token);
#pragma warning disable CA2100 // The test's own SQL.
        await using var command = session.Command(batch);
#pragma warning restore CA2100
        return (await ObservedCall.Read(command, errorsAsMessages: false, token)).ToString();
    }
}
