namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Which types SQL Server refuses as each argument of its built-in functions, and the error it gives: 206, 257 and 260 (a type it
/// doesn't convert to the one the argument needs), 8116 and 8117 (a type the argument can't be) and a few of single functions
/// (docs/decisions/0235-an-expression-sql-server-refuses-for-its-type-refuses-its-module.md). It answers only whether an argument
/// is refused, not what a call gives.
/// </summary>
/// <remarks>
/// <para>
/// The rows are what the server answered, written here by a script, and <c>ArgumentTypeGridTests</c> compares each cell with the
/// server at every compatibility level from 100 to 170, which all answer alike. A type's length, precision and scale don't matter,
/// but for <c>max</c>. Types that answer alike everywhere are one class.
/// </para>
/// <para>
/// A cell is silent where another argument's type changes the answer, or the collation does: <c>UNISTR</c> takes a <c>varchar</c>
/// of a UTF-8 collation alone. A number of arguments no row is for is one that wasn't
/// observed, and nothing is said of it. The CLR types aren't here: haruspex gives no expression one.
/// </para>
/// </remarks>
public static class ArgumentTypes
{
    /// <summary>The classes, each a character of every pattern, in the patterns' order.</summary>
    private enum Class
    {
        Bit,
        TinyInt,
        SmallIntOrBigInt,
        Int,
        Decimal,
        Numeric,
        Money,
        Approximate,
        Char,
        VarChar,
        VarCharMax,
        NChar,
        NVarChar,
        NVarCharMax,
        Date,
        Time,
        DateTime,
        DateTime2OrOffset,
        UniqueIdentifier,
        Binary,
        VarBinary,
        VarBinaryMax,
        Xml,
        Variant,
        Json,
        Vector,
        LargeText,
        LargeNationalText,
        Image,
        RowVersion,
        Null,
    }

    // A pattern has a character for each class: a dot for one the server takes, ? for one the table is silent on, or the letter of
    // its error (Answer).

    // cspell:disable (the patterns' cells)

    private const string Name = "......................vvva..cc.";
    private const string WholeNumber = "..............ccvcc...cvcaccc..";
    private const string FloatingNumber = "..............ccvccccccvcacccc.";
    private const string Summed = "d.......ddddddddddddddddddddddd";
    private const string Word = "......................vvva..c..";
    private const string Characters = "aaaaaaaa......aaaaaaaaaaaaaaaaa";
    private const string OnlyInt = "aaa.aaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string CharactersOrNull = "aaaaaaaa......aaaaaaaaaaaaaaaa.";
    private const string Written = "......................aaaaaaa..";
    private const string CharactersOrBytes = "aaaaaaaa......aaaaa...aaaaaaaaa";
    private const string IntegerOrNull = "a...aaaaaaaaaaaaaaaaaaaaaaaaaa.";
    private const string Moment = "..................c...cvcaccc..";
    private const string CharactersBytesOrNull = "aaaaaaaa......aaaaa...aaaaaaaa.";
    private const string NoMaxOrNull = "aaaaaaaa..a..aaaaaaaaaaaaaaaaa.";
    private const string NarrowNoMaxOrNull = "aaaaaaaa..aaaaaaaaaaaaaaaaaaaa.";
    private const string IntOrNull = "aaa.aaaaaaaaaaaaaaaaaaaaaaaaaa.";
    private const string NationalOrNull = "aaaaaaaaaaa...aaaaaaaaaaaaaaaa.";
    private const string Ranked = "d.....................d.ddddd.d";
    private const string JsonTextOrNull = "aaaaaaaa......aaaaaaaaaa.aaaaa.";
    private const string IntegerOrBytes = "a...aaaaaaaaaaaaaaa...aaaaaaaaa";
    private const string IntegerCharactersOrNull = "aa..aaaa......aaaaaaaaaaaaaaaa.";
    private const string Edited = "aaaaaaaa..a??aaaaaaaaaaaaaaaaa?";
    private const string NodeId = "aaaaaaaaa.sa.saaaaaaaaaaaaaaaa.";
    private const string Integer = "a...aaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string OfWindow = ".........................d....?";
    private const string ExactNumberOrNull = "a.....aaaaaaaaaaaaaaaaaaaaaaaa.";
    private const string VectorOrNull = "aaaaaaaaaaaaaaaaaaaaaaaaa.aaaa.";
    private const string Number = "a.......aaaaaaaaaaaaaaaaaaaaaaa";
    private const string OffsetMoment = "cccccccc..........cvvvcvcacccc.";
    private const string WrittenBesideMore = "......................aaaaaaa?.";
    private const string WrittenNoMax = "..........s..s.......saaaaaaa..";
    private const string WrittenOrClash = "......................aaaaaaac.";
    private const string Joined = "......................wwwa..c..";
    private const string Compared = "......................a.aaaaa..";
    private const string BytesOrNull = "aaaaaaaaaaaaaaaaaaa...aaaaaaaa.";
    private const string Bytes = "aaaaaaaaaaaaaaaaaaa...aaaaaaaaa";
    private const string AsBytes = "........vvvvvvvvvv....vvcacc...";
    private const string Counted = "..........................ddd.d";
    private const string OnlyIntSummed = "ddd.ddddddddddddddddddddddddddd";
    private const string JsonMember = ".........................a.....";
    private const string CountedOnce = "......................d.ddddd.d";
    private const string CountedOverWindow = ".........................dddd.d";
    private const string LaggedBy = ".........................a....d";
    private const string LaggedBesideDefault = "..............??.??...?.?a???.d";
    private const string DefaultOfLag = "..............?????...???a???..";
    private const string Percentile = "..............iiiiiiiiiiiiiiii.";
    private const string SortedBetween = "........iiiiiiiiiiiiiiiiiiiiii?";
    private const string ComparedTogether = "..............??.??...a.aaaaa..";
    private const string Any = "...............................";

    private static readonly ArgumentRow[] Rows =
    [
        new(ScalarFunctions.Abs, 1, 1, FloatingNumber),
        new(ScalarFunctions.Ceiling, 1, 1, FloatingNumber),
        new(ScalarFunctions.Floor, 1, 1, FloatingNumber),
        new(ScalarFunctions.Sign, 1, 1, FloatingNumber),
        new(ScalarFunctions.Square, 1, 1, FloatingNumber),
        new(ScalarFunctions.Sqrt, 1, 1, FloatingNumber),
        new(ScalarFunctions.Exp, 1, 1, FloatingNumber),
        new(ScalarFunctions.Log, 1, 2, FloatingNumber),
        new(ScalarFunctions.Log10, 1, 1, FloatingNumber),
        new(ScalarFunctions.Sin, 1, 1, FloatingNumber),
        new(ScalarFunctions.Cos, 1, 1, FloatingNumber),
        new(ScalarFunctions.Tan, 1, 1, FloatingNumber),
        new(ScalarFunctions.Cot, 1, 1, FloatingNumber),
        new(ScalarFunctions.Asin, 1, 1, FloatingNumber),
        new(ScalarFunctions.Acos, 1, 1, FloatingNumber),
        new(ScalarFunctions.Atan, 1, 1, FloatingNumber),
        new(ScalarFunctions.Atn2, 2, 2, FloatingNumber),
        new(ScalarFunctions.Degrees, 1, 1, FloatingNumber),
        new(ScalarFunctions.Radians, 1, 1, FloatingNumber),
        new(ScalarFunctions.Round, 2, 3, FloatingNumber, "a.......aaaaaaaaaaaaaaaaaaaaaa."),
        new(ScalarFunctions.Power, 2, 2, FloatingNumber),
        new(ScalarFunctions.Rand, 1, 1, WholeNumber),
        new(ScalarFunctions.Str, 1, 3, FloatingNumber, IntegerOrNull),
        new(ScalarFunctions.IsNumeric, 1, 1, "..............aa.a....aaaaaaa.."),
        new(ScalarFunctions.IsDate, 1, 1, "..............aa.a....aaaaaaac."),
        new(ScalarFunctions.DataLength, 1, 1, Any),
        new(ScalarFunctions.DateDiff, 3, 3, Any, Moment),
        new(ScalarFunctions.DateDiffBig, 3, 3, Any, Moment),
        new(ScalarFunctions.DateAdd, 3, 3, Any, Number, Moment),
        new(ScalarFunctions.DatePart, 2, 2, Any, Moment),
        new(ScalarFunctions.DateName, 2, 2, Any, Moment),
        new(ScalarFunctions.Year, 1, 1, Moment),
        new(ScalarFunctions.Month, 1, 1, Moment),
        new(ScalarFunctions.Day, 1, 1, Moment),
        new(ScalarFunctions.EndOfMonth, 1, 2, "aaaaaaaa.......a..aaaaaaaaaaaa.", WholeNumber),
        new(ScalarFunctions.DateFromParts, 3, 3, WholeNumber),
        new(ScalarFunctions.DateTimeFromParts, 7, 7, WholeNumber),
        new(ScalarFunctions.SmallDateTimeFromParts, 5, 5, WholeNumber),
        new(ScalarFunctions.DateTime2FromParts, 8, 8, WholeNumber, WholeNumber, WholeNumber, WholeNumber, WholeNumber, WholeNumber, WholeNumber, Any),
        new(ScalarFunctions.TimeFromParts, 5, 5, WholeNumber, WholeNumber, WholeNumber, WholeNumber, Any),
        new(ScalarFunctions.DateTimeOffsetFromParts, 10, 10, WholeNumber, WholeNumber, WholeNumber, WholeNumber, WholeNumber, WholeNumber, WholeNumber, WholeNumber, WholeNumber, Any),
        new(ScalarFunctions.DateTruncate, 2, 2, Any, "aaaaaaaa..........aaaaaaaaaaaa."),
        new(ScalarFunctions.DateBucket, 3, 3, Any, Number, "aaaaaaaaaaaaaa....aaaaaaaaaaaaa"),
        new(ScalarFunctions.DateBucket, 4, 4, Any, Number, "aaaaaaaaaaaaaa.???aaaaaaaaaaaaa", "aaaaaaaaaaaaaa.aaaaaaaaaaaaaaa?"),
        new(ScalarFunctions.SwitchOffset, 2, 2, OffsetMoment, WholeNumber),
        new(ScalarFunctions.ToDateTimeOffset, 2, 2, OffsetMoment, WholeNumber),
        new(ScalarFunctions.LTrim, 1, 1, Written),
        new(ScalarFunctions.LTrim, 2, 2, WrittenBesideMore, WrittenNoMax),
        new(ScalarFunctions.RTrim, 1, 1, Written),
        new(ScalarFunctions.RTrim, 2, 2, WrittenBesideMore, WrittenNoMax),
        new(ScalarFunctions.Trim, 1, 1, CharactersBytesOrNull),
        new(ScalarFunctions.Trim, 2, 2, "aaaaaaaa..s..saaaaa..saaaaaaaa.", CharactersBytesOrNull),
        new(ScalarFunctions.Upper, 1, 1, Written),
        new(ScalarFunctions.Lower, 1, 1, Written),
        new(ScalarFunctions.Substring, 3, 3, "aaaaaaaa......aaaaa...aaaa....a", ExactNumberOrNull),
        new(ScalarFunctions.Left, 2, 2, Written, WholeNumber),
        new(ScalarFunctions.Right, 2, 2, Written, WholeNumber),
        new(ScalarFunctions.Len, 1, 1, Written),
        new(ScalarFunctions.Replace, 3, 3, Written),
        new(ScalarFunctions.StringEscape, 2, 2, CharactersOrNull, Characters),
        new(ScalarFunctions.FormatMessage, 1, 12, "a...aaaa......aaaaaaaaaaaaaaaa.", "m...m.mm......mmmmm...mmm.mmmm."),
        new(ScalarFunctions.Ascii, 1, 1, Written),
        new(ScalarFunctions.Unicode, 1, 1, WrittenOrClash),
        new(ScalarFunctions.CharOf, 1, 1, WholeNumber),
        new(ScalarFunctions.NcharOf, 1, 1, WholeNumber),
        new(ScalarFunctions.CharIndex, 2, 3, "aaaaaaaa......aaaaa???aaaaaaaa?", Word, ExactNumberOrNull),
        new(ScalarFunctions.PatIndex, 2, 2, Written, "aaaaaaaa......aaaaaaaaaaaa..aaa"),
        new(ScalarFunctions.Replicate, 2, 2, Written, WholeNumber),
        new(ScalarFunctions.Space, 1, 1, WholeNumber),
        new(ScalarFunctions.Reverse, 1, 1, Written),
        new(ScalarFunctions.Stuff, 4, 4, Written, ExactNumberOrNull, ExactNumberOrNull, Written),
        new(ScalarFunctions.QuoteName, 1, 2, Name),
        new(ScalarFunctions.Translate, 3, 3, Written, CharactersOrNull),
        new(ScalarFunctions.Soundex, 1, 1, Written),
        new(ScalarFunctions.Difference, 2, 2, "......................aaaa.aa.."),
        new(ScalarFunctions.ParseName, 2, 2, WrittenOrClash, WholeNumber),
        new(ScalarFunctions.Unistr, 1, 2, "aaaaaaaa???...aaaaaaaaaaaaaaaa.", CharactersOrNull),
        new(ScalarFunctions.Concat, 2, 12, Joined),
        new(ScalarFunctions.ConcatWithSeparator, 3, 12, Joined),
        new(ScalarFunctions.Format, 2, 3, "a.......aaaaaa....aaaaaaaaaaaaa", Characters, CharactersOrNull),
        new(ScalarFunctions.Checksum, 1, 12, "......................a.aaaaa.a"),
        new(ScalarFunctions.BinaryChecksum, 1, 1, "......................h.hhhhh.h"),
        new(ScalarFunctions.BinaryChecksum, 2, 12, Any),
        new(ScalarFunctions.Choose, 2, 12, "..............ccwcc...cwccccc..", Any),
        new(ScalarFunctions.Greatest, 1, 1, Compared),
        new(ScalarFunctions.Greatest, 2, 12, ComparedTogether),
        new(ScalarFunctions.Least, 1, 1, Compared),
        new(ScalarFunctions.Least, 2, 12, ComparedTogether),
        new(ScalarFunctions.Parse, 1, 2, Characters, CharactersOrNull),
        new(ScalarFunctions.TryParse, 1, 2, Characters, CharactersOrNull),
        new(ScalarFunctions.AtTimeZone, 2, 2, "aaaaaaaaaaaaaaaa..aaaaaaaaaaaa.", CharactersOrNull),
        new(ScalarFunctions.Convert, 1, 1, IntegerOrNull),
        new(ScalarFunctions.TryConvert, 1, 1, IntegerOrNull),
        new(ScalarFunctions.JsonValue, 2, 2, JsonTextOrNull, Characters),
        new(ScalarFunctions.JsonQuery, 1, 2, JsonTextOrNull, CharactersOrNull),
        new(ScalarFunctions.IsJson, 1, 2, JsonTextOrNull, Any),
        new(ScalarFunctions.JsonPathExists, 2, 2, JsonTextOrNull, CharactersOrNull),
        new(ScalarFunctions.JsonModify, 3, 3, JsonTextOrNull, Characters, "......a.......aaaaaaaaaa?aaaaa."),
        new(ScalarFunctions.JsonContains, 2, 4, "aaaaaaaaaaaaaaaaaaaaaaaa.aaaaa.", "......aa......aaaaaaaaaaaaaaaaa", CharactersOrNull, IntOrNull),
        new(ScalarFunctions.JsonObject, 1, 2, Any),
        new(ScalarFunctions.JsonArray, 1, 2, Any),
        new(ScalarFunctions.RegexpReplace, 2, 5, CharactersOrNull, NoMaxOrNull, CharactersOrNull, IntegerCharactersOrNull),
        new(ScalarFunctions.RegexpReplace, 6, 6, CharactersOrNull, NoMaxOrNull, CharactersOrNull, IntegerCharactersOrNull, IntegerCharactersOrNull, NarrowNoMaxOrNull),
        new(ScalarFunctions.RegexpSubstr, 2, 4, CharactersOrNull, NoMaxOrNull, IntegerCharactersOrNull),
        new(ScalarFunctions.RegexpSubstr, 5, 6, CharactersOrNull, NoMaxOrNull, IntegerCharactersOrNull, IntegerCharactersOrNull, NarrowNoMaxOrNull, IntegerCharactersOrNull),
        new(ScalarFunctions.RegexpInstr, 2, 5, CharactersOrNull, NoMaxOrNull, IntegerCharactersOrNull),
        new(ScalarFunctions.RegexpInstr, 6, 7, CharactersOrNull, NoMaxOrNull, IntegerCharactersOrNull, IntegerCharactersOrNull, IntegerCharactersOrNull, NarrowNoMaxOrNull, IntegerCharactersOrNull),
        new(ScalarFunctions.RegexpCount, 2, 4, CharactersOrNull, NoMaxOrNull, IntegerCharactersOrNull, NarrowNoMaxOrNull),
        new(ScalarFunctions.EditDistance, 2, 3, Edited, NarrowNoMaxOrNull, IntegerOrNull),
        new(ScalarFunctions.EditDistanceSimilarity, 2, 2, Edited, NarrowNoMaxOrNull),
        new(ScalarFunctions.JaroWinklerDistance, 2, 2, Edited, NarrowNoMaxOrNull),
        new(ScalarFunctions.JaroWinklerSimilarity, 2, 2, Edited, NarrowNoMaxOrNull),
        new(ScalarFunctions.VectorDistance, 3, 3, NoMaxOrNull, VectorOrNull),
        new(ScalarFunctions.VectorNorm, 2, 2, VectorOrNull, NoMaxOrNull),
        new(ScalarFunctions.VectorNormalize, 2, 2, VectorOrNull, NoMaxOrNull),
        new(ScalarFunctions.VectorProperty, 2, 2, "aaaaaaaaaaaaaaaaaaaaaaaaa.aaaaa", NoMaxOrNull),
        new(ScalarFunctions.ObjectIdFromNodeId, 1, 1, NodeId),
        new(ScalarFunctions.ObjectIdFromEdgeId, 1, 1, NodeId),
        new(ScalarFunctions.GraphIdFromNodeId, 1, 1, NodeId),
        new(ScalarFunctions.GraphIdFromEdgeId, 1, 1, NodeId),
        new(ScalarFunctions.NodeIdFromParts, 2, 2, IntegerOrNull),
        new(ScalarFunctions.EdgeIdFromParts, 2, 2, IntegerOrNull),
        new(ScalarFunctions.LeftShift, 2, 2, IntegerOrBytes, Integer),
        new(ScalarFunctions.RightShift, 2, 2, IntegerOrBytes, Integer),
        new(ScalarFunctions.BitCount, 1, 1, IntegerOrBytes),
        new(ScalarFunctions.GetBit, 2, 2, IntegerOrBytes, Integer),
        new(ScalarFunctions.SetBit, 2, 3, IntegerOrBytes, Integer, "....aaaaaaaaaaaaaaaaaaaaaaaaaaa"),
        new(ScalarFunctions.Base64Encode, 1, 2, BytesOrNull, ".aa.aaaaaaaaaaaaaaaaaaaaaaaaaa."),
        new(ScalarFunctions.Base64Decode, 1, 1, "aaaaaaaa...aaaaaaaaaaaaaaaaaaa."),
        new(ScalarFunctions.TertiaryWeights, 1, 1, "aaaaaaaa...aaaaaaaaaaaaaaaaaaaa"),
        new(ScalarFunctions.CollationProperty, 2, 2, Name, Word),
        new(ScalarFunctions.DbName, 1, 1, WholeNumber),
        new(ScalarFunctions.DbId, 1, 1, Name),
        new(ScalarFunctions.IdentCurrent, 1, 1, Name),
        new(ScalarFunctions.IdentSeed, 1, 1, Name),
        new(ScalarFunctions.IdentIncr, 1, 1, Name),
        new(ScalarFunctions.UserName, 1, 1, WholeNumber),
        new(ScalarFunctions.UserId, 1, 1, Name),
        new(ScalarFunctions.GetAnsiNull, 1, 1, Name),
        new(ScalarFunctions.SessionContext, 1, 1, "aaaaaaaaaaaa..aaaaaaaaaaaaaaaaa"),
        new(ScalarFunctions.ConnectionProperty, 1, 1, Word),
        new(ScalarFunctions.SessionProperty, 1, 1, Word),
        new(ScalarFunctions.TriggerNestLevel, 1, 1, WholeNumber),
        new(ScalarFunctions.TriggerNestLevel, 3, 3, WholeNumber, Name),
        new(ScalarFunctions.SqlVariantProperty, 2, 2, "..........c..c.......cc.cacccc.", Word),
        new(ScalarFunctions.CursorStatus, 2, 2, Name),
        new(ScalarFunctions.SuserId, 1, 1, Name),
        new(ScalarFunctions.SuserSid, 1, 1, Name),
        new(ScalarFunctions.SuserName, 1, 1, WholeNumber),
        new(ScalarFunctions.SuserSname, 1, 1, AsBytes),
        new(ScalarFunctions.TextValid, 2, 2, Name, AsBytes),
        new(ScalarFunctions.ObjectId, 1, 2, Name, Word),
        new(ScalarFunctions.ObjectName, 1, 2, WholeNumber),
        new(ScalarFunctions.ObjectSchemaName, 1, 2, WholeNumber),
        new(ScalarFunctions.SchemaId, 1, 1, Name),
        new(ScalarFunctions.SchemaName, 1, 1, WholeNumber),
        new(ScalarFunctions.TypeId, 1, 1, Name),
        new(ScalarFunctions.TypeName, 1, 1, WholeNumber),
        new(ScalarFunctions.ColName, 2, 2, WholeNumber),
        new(ScalarFunctions.ColLength, 2, 2, Name),
        new(ScalarFunctions.IndexCol, 3, 3, Name, WholeNumber),
        new(ScalarFunctions.DatabasePrincipalId, 1, 1, Name),
        new(ScalarFunctions.ObjectDefinition, 1, 1, WholeNumber),
        new(ScalarFunctions.StatsDate, 2, 2, WholeNumber),
        new(ScalarFunctions.FileId, 1, 1, Name),
        new(ScalarFunctions.FileIdExtended, 1, 1, Name),
        new(ScalarFunctions.FileName, 1, 1, WholeNumber),
        new(ScalarFunctions.FileGroupId, 1, 1, Name),
        new(ScalarFunctions.FileGroupName, 1, 1, WholeNumber),
        new(ScalarFunctions.FileProperty, 2, 2, Name, Word),
        new(ScalarFunctions.FileGroupProperty, 2, 2, Name, Word),
        new(ScalarFunctions.AppLockMode, 3, 3, Characters, Characters, CharactersOrNull),
        new(ScalarFunctions.AppLockTest, 4, 4, Characters, Characters, Characters, CharactersOrNull),
        new(ScalarFunctions.ObjectProperty, 2, 2, WholeNumber, Word),
        new(ScalarFunctions.ObjectPropertyExtended, 2, 2, WholeNumber, Word),
        new(ScalarFunctions.ColumnProperty, 3, 3, IntegerOrNull, Name, Word),
        new(ScalarFunctions.TypeProperty, 2, 2, Name, Word),
        new(ScalarFunctions.IndexProperty, 3, 3, IntegerOrNull, Name, Word),
        new(ScalarFunctions.IndexKeyProperty, 4, 4, IntegerOrNull, WholeNumber, WholeNumber, Word),
        new(ScalarFunctions.DatabasePropertyExtended, 2, 2, Name, Word),
        new(ScalarFunctions.ServerProperty, 1, 1, Word),
        new(ScalarFunctions.AssemblyProperty, 2, 2, Name, Word),
        new(ScalarFunctions.FullTextCatalogProperty, 2, 2, Name, Word),
        new(ScalarFunctions.FullTextServiceProperty, 1, 1, Word),
        new(ScalarFunctions.IsMember, 1, 1, Name),
        new(ScalarFunctions.IsRoleMember, 1, 2, Name),
        new(ScalarFunctions.IsSrvRoleMember, 1, 2, Name),
        new(ScalarFunctions.HasPermsByName, 3, 3, Name),
        new(ScalarFunctions.HasPermsByName, 5, 5, Name),
        new(ScalarFunctions.HasDbAccess, 1, 1, Name),
        new(ScalarFunctions.Permissions, 1, 2, WholeNumber, Name),
        new(ScalarFunctions.PwdEncrypt, 1, 1, Name),
        new(ScalarFunctions.PwdCompare, 2, 3, Name, Name, WholeNumber),
        new(ScalarFunctions.LoginProperty, 2, 2, Name, Word),
        new(ScalarFunctions.KeyId, 1, 1, Characters),
        new(ScalarFunctions.KeyGuid, 1, 1, Characters),
        new(ScalarFunctions.KeyName, 1, 1, "aaaaaaaaaaaaaaaaaa.a..aaaaaaaaa"),
        new(ScalarFunctions.CertId, 1, 1, Characters),
        new(ScalarFunctions.AsymmetricKeyId, 1, 1, Characters),
        new(ScalarFunctions.CertProperty, 2, 2, OnlyInt, Characters),
        new(ScalarFunctions.AsymmetricKeyProperty, 2, 2, OnlyInt, Characters),
        new(ScalarFunctions.SymmetricKeyProperty, 2, 2, OnlyInt, Characters),
        new(ScalarFunctions.CertEncoded, 1, 1, OnlyInt),
        new(ScalarFunctions.CertPrivateKey, 2, 3, OnlyInt, Name),
        new(ScalarFunctions.EncryptByKey, 2, 2, "aaaaaaaaaaaaaaaaaa.aaaaaaaaaaaa", CharactersOrBytes),
        new(ScalarFunctions.EncryptByKey, 4, 4, "aaaaaaaaaaaaaaaaaa.aaaaaaaaaaaa", CharactersOrBytes, IntOrNull, CharactersBytesOrNull),
        new(ScalarFunctions.DecryptByKey, 1, 1, CharactersOrBytes),
        new(ScalarFunctions.DecryptByKey, 3, 3, CharactersOrBytes, IntOrNull, CharactersBytesOrNull),
        new(ScalarFunctions.EncryptByPassPhrase, 2, 2, CharactersOrBytes),
        new(ScalarFunctions.EncryptByPassPhrase, 4, 4, CharactersOrBytes, CharactersOrBytes, IntOrNull, CharactersBytesOrNull),
        new(ScalarFunctions.DecryptByPassPhrase, 2, 2, CharactersOrBytes),
        new(ScalarFunctions.DecryptByPassPhrase, 4, 4, CharactersOrBytes, CharactersOrBytes, IntOrNull, CharactersBytesOrNull),
        new(ScalarFunctions.EncryptByAsymmetricKey, 2, 2, OnlyInt, CharactersOrBytes),
        new(ScalarFunctions.DecryptByAsymmetricKey, 2, 3, OnlyInt, CharactersOrBytes, NationalOrNull),
        new(ScalarFunctions.EncryptByCert, 2, 2, OnlyInt, CharactersOrBytes),
        new(ScalarFunctions.DecryptByCert, 2, 3, OnlyInt, CharactersOrBytes, NationalOrNull),
        new(ScalarFunctions.DecryptByKeyAutoCert, 3, 3, OnlyInt, NationalOrNull, CharactersOrBytes),
        new(ScalarFunctions.DecryptByKeyAutoCert, 5, 5, OnlyInt, NationalOrNull, CharactersOrBytes, IntOrNull, CharactersBytesOrNull),
        new(ScalarFunctions.DecryptByKeyAutoAsymmetricKey, 3, 3, OnlyInt, NationalOrNull, CharactersOrBytes),
        new(ScalarFunctions.DecryptByKeyAutoAsymmetricKey, 5, 5, OnlyInt, NationalOrNull, CharactersOrBytes, IntOrNull, CharactersBytesOrNull),
        new(ScalarFunctions.SignByCert, 2, 3, OnlyInt, CharactersOrBytes, NationalOrNull),
        new(ScalarFunctions.SignByAsymmetricKey, 2, 3, OnlyInt, CharactersOrBytes, NationalOrNull),
        new(ScalarFunctions.VerifySignedByCert, 3, 3, OnlyInt, CharactersOrBytes, Bytes),
        new(ScalarFunctions.VerifySignedByAsymmetricKey, 3, 3, OnlyInt, CharactersOrBytes, Bytes),
        new(ScalarFunctions.IsObjectSigned, 4, 4, Characters, OnlyInt, Characters, "aaaaaaaaaaaaaaaaaaaa..aaaaaaaaa"),
        new(ScalarFunctions.CryptGenRandom, 1, 2, OnlyInt, "aaaaaaaaaaaaaaaaaaaa..aaaaaaaa."),
        new(ScalarFunctions.HashBytes, 2, 2, Characters, CharactersOrBytes),
        new(ScalarFunctions.Compress, 1, 1, CharactersBytesOrNull),
        new(ScalarFunctions.Decompress, 1, 1, BytesOrNull),
        new(AggregateFunctions.Count, 1, 1, Counted),
        new(AggregateFunctions.CountBig, 1, 1, Counted),
        new(AggregateFunctions.Sum, 1, 1, Summed),
        new(AggregateFunctions.Avg, 1, 1, Summed),
        new(AggregateFunctions.Min, 1, 1, Ranked),
        new(AggregateFunctions.Max, 1, 1, Ranked),
        new(AggregateFunctions.Stdev, 1, 1, Summed),
        new(AggregateFunctions.StdevP, 1, 1, Summed),
        new(AggregateFunctions.Var, 1, 1, Summed),
        new(AggregateFunctions.VarP, 1, 1, Summed),
        new(AggregateFunctions.ChecksumAgg, 1, 1, OnlyIntSummed),
        new(AggregateFunctions.Product, 1, 1, Summed),
        new(AggregateFunctions.ApproxCountDistinct, 1, 1, "......................ddddddd.d"),
        new(AggregateFunctions.StringAgg, 2, 2, "..................aaaaaaaaaaaaa", Any),
        new(AggregateFunctions.JsonArrayAgg, 1, 1, JsonMember),
        new(AggregateFunctions.JsonObjectAgg, 1, 1, JsonMember),
        new(AggregateFunctions.Count, 1, 1, CountedOnce) { Distinct = true },
        new(AggregateFunctions.CountBig, 1, 1, CountedOnce) { Distinct = true },
        new(AggregateFunctions.Sum, 1, 1, Summed) { Distinct = true },
        new(AggregateFunctions.Avg, 1, 1, Summed) { Distinct = true },
        new(AggregateFunctions.Min, 1, 1, Ranked) { Distinct = true },
        new(AggregateFunctions.Max, 1, 1, Ranked) { Distinct = true },
        new(AggregateFunctions.Stdev, 1, 1, Summed) { Distinct = true },
        new(AggregateFunctions.StdevP, 1, 1, Summed) { Distinct = true },
        new(AggregateFunctions.Var, 1, 1, Summed) { Distinct = true },
        new(AggregateFunctions.VarP, 1, 1, Summed) { Distinct = true },
        new(AggregateFunctions.ChecksumAgg, 1, 1, OnlyIntSummed) { Distinct = true },
        new(AggregateFunctions.Product, 1, 1, Summed) { Distinct = true },
        new(WindowFunctions.Count, 1, 1, CountedOverWindow),
        new(WindowFunctions.CountBig, 1, 1, CountedOverWindow),
        new(WindowFunctions.Sum, 1, 1, Summed),
        new(WindowFunctions.Avg, 1, 1, Summed),
        new(WindowFunctions.Min, 1, 1, Ranked),
        new(WindowFunctions.Max, 1, 1, Ranked),
        new(WindowFunctions.Stdev, 1, 1, Summed),
        new(WindowFunctions.StdevP, 1, 1, Summed),
        new(WindowFunctions.Var, 1, 1, Summed),
        new(WindowFunctions.VarP, 1, 1, Summed),
        new(WindowFunctions.Product, 1, 1, Summed),
        new(WindowFunctions.FirstValue, 1, 1, OfWindow),
        new(WindowFunctions.LastValue, 1, 1, OfWindow),
        new(WindowFunctions.Lag, 1, 1, OfWindow),
        new(WindowFunctions.Lag, 2, 2, LaggedBy, WholeNumber),
        new(WindowFunctions.Lag, 3, 3, LaggedBesideDefault, WholeNumber, DefaultOfLag),
        new(WindowFunctions.Lead, 1, 1, OfWindow),
        new(WindowFunctions.Lead, 2, 2, LaggedBy, WholeNumber),
        new(WindowFunctions.Lead, 3, 3, LaggedBesideDefault, WholeNumber, DefaultOfLag),
        new(AggregateFunctions.ApproxPercentileCont, 2, 2, Percentile, SortedBetween) { LastIsColumn = true },
        new(AggregateFunctions.ApproxPercentileDisc, 2, 2, Percentile, "....ii..iiiiiiiiiiiiiiiiiiiiii?") { LastIsColumn = true },
        new(WindowFunctions.PercentileCont, 2, 2, "..............????????????????.", SortedBetween) { LastIsColumn = true },
        new(WindowFunctions.PercentileDisc, 2, 2, "..............dddddddddddddddd.", ".........................i....?") { LastIsColumn = true },
        new(ScalarFunctions.TextPtr, 1, 1, "aaaaaaaaaaaaaaaaaaaaaaaaaa...a?") { LastIsColumn = true },
        new(ScalarFunctions.RegexpLike, 2, 3, CharactersOrNull, NoMaxOrNull, NarrowNoMaxOrNull),
    ];

    // cspell:enable

    private static readonly ILookup<BuiltInFunction, ArgumentRow> ByFunction = Rows.ToLookup(r => r.Function);

    /// <summary>Every row.</summary>
    public static IReadOnlyList<ArgumentRow> All => Rows;

    /// <summary>The row for a call, or null where the table has none.</summary>
    /// <param name="function">The function called.</param>
    /// <param name="distinct">Whether the call has <c>DISTINCT</c>.</param>
    /// <param name="count">How many arguments it has.</param>
    public static ArgumentRow? For(BuiltInFunction function, bool distinct, int count) =>
        ByFunction[function].FirstOrDefault(r => r.Distinct == distinct && r.Least <= count && count <= r.Most);

    /// <summary>What a pattern says of a type (<see cref="ArgumentRow.Of"/>).</summary>
    internal static (bool Said, string? Error) Answer(string pattern, ScalarType? type)
    {
        if (ClassOf(type) is not { } c)
            return (false, null);
        return pattern[(int)c] switch
        {
            '.' => (true, null),
            '?' => (false, null),
            'a' => (true, "8116"),
            'c' => (true, "206"),
            'd' => (true, "8117"),
            'g' => (true, "6210"),
            'h' => (true, "8184"),
            'i' => (true, "402"),
            'm' => (true, "2748"),
            's' => (true, "536"),
            'w' => (true, "257"),

            // A type that would have to be converted: 260 for a table's column, 257 for anything else.
            'v' => (true, "257 or 260"),
            var other => throw new ArgumentOutOfRangeException(nameof(pattern), other, "No error has this letter."),
        };
    }

    private static Class? ClassOf(ScalarType? type) => type switch
    {
        null => Class.Null,
        { Family: TypeFamily.Bit } => Class.Bit,
        { Family: TypeFamily.Integer } when type.Type == BuiltInType.TinyInt => Class.TinyInt,
        { Family: TypeFamily.Integer } => type.Type == BuiltInType.Int ? Class.Int : Class.SmallIntOrBigInt,
        { Family: TypeFamily.Decimal } => type.Type == BuiltInType.Decimal ? Class.Decimal : Class.Numeric,
        { Family: TypeFamily.Money } => Class.Money,
        { Family: TypeFamily.Approximate } => Class.Approximate,
        { Family: TypeFamily.String, IsMax: true } => type.IsNational ? Class.NVarCharMax : Class.VarCharMax,
        { Family: TypeFamily.String } when type.Type.IsAnyOf(BuiltInType.Char, BuiltInType.NChar) => type.IsNational ? Class.NChar : Class.Char,
        { Family: TypeFamily.String } => type.IsNational ? Class.NVarChar : Class.VarChar,
        { Family: TypeFamily.Binary, IsMax: true } => Class.VarBinaryMax,
        { Family: TypeFamily.Binary } => type.Type == BuiltInType.Binary ? Class.Binary : Class.VarBinary,
        { Family: TypeFamily.DateAndTime } when type.Type.IsAnyOf(BuiltInType.DateTime, BuiltInType.SmallDateTime) => Class.DateTime,
        { Family: TypeFamily.DateAndTime } when type.Type == BuiltInType.Date => Class.Date,
        { Family: TypeFamily.DateAndTime } => type.Type == BuiltInType.Time ? Class.Time : Class.DateTime2OrOffset,
        { Family: TypeFamily.Uuid } => Class.UniqueIdentifier,
        { Family: TypeFamily.LargeObject } => type.Type == BuiltInType.Image ? Class.Image : type.IsNational ? Class.LargeNationalText : Class.LargeText,
        { Family: TypeFamily.Xml } => Class.Xml,
        { Family: TypeFamily.Json } => Class.Json,
        { Family: TypeFamily.Variant } => Class.Variant,
        { Family: TypeFamily.RowVersion } => Class.RowVersion,
        { Family: TypeFamily.Vector } => Class.Vector,
        _ => null,
    };
}
