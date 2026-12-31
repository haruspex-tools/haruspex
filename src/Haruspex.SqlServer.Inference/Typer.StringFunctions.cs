using System.Collections.Frozen;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// The string functions that read characters or codes, or build a string from a count: ASCII to DIFFERENCE, and ISJSON. Each is typed for
// string arguments (and integer counts, codes and positions) only; the server converts other values to strings first, at
// lengths of its own, which is not modelled. docs/built-in-functions.md ("Strings") gives the rules, observed in
// FunctionObservationTests.Strings.cs.
internal sealed partial class Typer
{
    /// <summary>
    /// Why a function given an argument it can't use (a code, a position, a count or a length outside what it reads) is NULL:
    /// <c>out-of-range</c>, at the call.
    /// </summary>
    private IrNullReason OutOfRangeAt(TSqlFragment call) => new(IrNullRule.OutOfRange, At(call).ToString());

    /// <summary>A value's integer type, when it is an integer.</summary>
    private static ScalarType? IntegerOf(Value value) =>
        TypeOf(value) is { IsInteger: true } type ? type : null;

    /// <summary>
    /// Whether a start, a length or a count converts to int without an overflow: an integer no wider than int, or a literal in
    /// its range. A wider one past it is an error by default and NULL under the caller's options (observed:
    /// A_start_or_length_past_int_overflows_in_charindex_substring_left_and_right_and_one_not_a_number_is_refused).
    /// </summary>
    private static bool FitsInt(Value value, ScalarExpression expression) =>
        TypeOf(value) is { } type && Narrower(type, expression, BuiltInType.Int, int.MinValue, int.MaxValue);

    /// <summary>
    /// <c>ASCII(s)</c> and <c>UNICODE(s)</c>: int, the code of s's first character, NULL when s is empty (observed:
    /// Ascii_and_unicode_are_int_and_null_for_an_empty_string), unless s is a literal that isn't. ASCII's is a byte, 0 to 255
    /// (its entry in the function table says so, <see cref="Within"/>). UNICODE's bound depends on whether the collation reads
    /// supplementary characters, which isn't modelled, so it claims none but int's.
    /// </summary>
    private Value FirstCode(FunctionCall call, ReadScope scope)
    {
        var value = AnyLength(call.Parameters[0], scope);
        if (value.Shape is UnknownShape)
            return value;
        if (StringOf(value) is null)
            return NotModelled(call, "a code of a value that is not a string is not modelled.");
        var empty = LiteralOf(call.Parameters[0]) is not ({ } literal and StringLiteral, _) || literal.Value.Length == 0;
        return Typed(ScalarType.Of(BuiltInType.Int), empty ? NullReasons.Join(value.NullableBecause, [OutOfRangeAt(call)]) : value.NullableBecause, call);
    }

    /// <summary>
    /// <c>CHAR(n)</c>: char(1), NULL when n is outside 0 to 255 (observed:
    /// Char_is_char_1_and_null_outside_0_to_255_and_overflows_past_int), which a tinyint and a literal in range can't be. A bigint
    /// is converted to int first, which may overflow.
    /// </summary>
    private Value CharOf(FunctionCall call, ReadScope scope)
    {
        var value = Expression(call.Parameters[0], scope);
        if (value.Shape is UnknownShape)
            return value;
        if (IntegerOf(value) is not { } type)
            return NotModelled(call, "CHAR of a value that is not an integer is not modelled.");
        var because = value.NullableBecause;
        if (NumberOf(call.Parameters[0]) is not (>= 0 and <= 255) && type.Type != BuiltInType.TinyInt)
            because = NullReasons.Join(because, [OutOfRangeAt(call)]);
        if (type.Type == BuiltInType.BigInt && NumberOf(call.Parameters[0]) is null)
            because = NullReasons.Join(because, Overflow(call));
        return TypedPadded(ScalarType.CharacterString(national: false, varying: false, 1), because, call);
    }

    /// <summary>
    /// <c>NCHAR(n)</c>: the type <see cref="NcharType"/> gives for the database's default collation, NULL when n is below 0 or past
    /// the last code the collation reads (observed:
    /// Nchar_is_nchar_1_or_nvarchar_2_under_a_supplementary_character_collation_and_null_outside_its_range), which a tinyint and a
    /// literal in range can't be. As CHAR's, a bigint is converted to int first, which may overflow, and an argument of another
    /// type is not modelled (observed: Nchar_converts_its_code_to_int_so_a_bigint_past_it_overflows_and_a_decimal_is_cut). A
    /// database whose collation isn't known gives no type: decision 0198.
    /// </summary>
    private Value NcharOf(FunctionCall call, ReadScope scope)
    {
        var value = Expression(call.Parameters[0], scope);
        if (value.Shape is UnknownShape)
            return value;
        if (IntegerOf(value) is not { } type)
            return NotModelled(call, "NCHAR of a value that is not an integer is not modelled.");
        if (NcharType(model.DefaultCollation) is not { } result)
            return NotModelled(call, "NCHAR is nchar(1) or nvarchar(2) by the database's default collation, which the source doesn't record; the config file's \"collation\" says which.");
        var last = result.Type == BuiltInType.NVarChar ? 0x10FFFF : 0xFFFF;
        var because = value.NullableBecause;
        if (NumberOf(call.Parameters[0]) is not { } code || code < 0 || code > last)
        {
            if (type.Type != BuiltInType.TinyInt)
                because = NullReasons.Join(because, [OutOfRangeAt(call)]);
        }

        if (type.Type == BuiltInType.BigInt && NumberOf(call.Parameters[0]) is null)
            because = NullReasons.Join(because, Overflow(call));
        return Typed(result, because, call);
    }

    /// <summary>
    /// What <c>NCHAR</c> gives under a database's default collation: <c>nvarchar(2)</c> under one that reads supplementary
    /// characters (<see cref="CollationCatalogue.ReadsSupplementaryCharacters"/>), a surrogate pair for a code past 65535;
    /// <c>nchar(1)</c> under any other; null when the collation isn't known, never one guessed. A <c>COLLATE</c> on the result
    /// changes neither (observed: Nchar_is_nchar_1_or_nvarchar_2_under_a_supplementary_character_collation_and_null_outside_its_range).
    /// </summary>
    internal static ScalarType? NcharType(string? collation) =>
        collation is null || !CollationCatalogue.IsKnown(collation)
            ? null
            : CollationCatalogue.ReadsSupplementaryCharacters(collation)
                ? ScalarType.CharacterString(national: true, varying: true, 2)
                : ScalarType.CharacterString(national: true, varying: false, 1);

    /// <summary>
    /// <c>CHARINDEX(find, s [, start])</c> and <c>PATINDEX(pattern, s)</c>: int, bigint when s is max; NULL when an argument
    /// is (observed: Charindex_and_patindex_are_int_or_bigint_over_max_and_null_only_for_a_null_argument), and when a start
    /// wider than int overflows it (<see cref="FitsInt"/>).
    /// </summary>
    private Value Position(FunctionCall call, ReadScope scope)
    {
        var values = call.Parameters.Select(p => AnyLength(p, scope)).ToList();
        if (values.Find(v => v.Shape is UnknownShape) is { } unknown)
            return unknown;
        if (StringOf(values[0]) is null || StringOf(values[1]) is not { } searched || (values.Count == 3 && IntegerOf(values[2]) is null))
            return NotModelled(call, "a position in a value that is not a string is not modelled.");
        var because = values.Count == 3 && !FitsInt(values[2], call.Parameters[2]) ? NullReasons.Join(Reasons(values), Overflow(call)) : Reasons(values);
        return Typed(ScalarType.Of(searched.IsMax ? BuiltInType.BigInt : BuiltInType.Int), because, call);
    }

    /// <summary>
    /// <c>REPLICATE(s, n)</c>: s's type varying, as long as s times a literal n (from 1) up to 8000 bytes, or 8000 bytes when n
    /// is never folded (<see cref="MayBeFolded"/>); max staying max. NULL when n is negative (observed:
    /// Replicate_and_space_are_as_long_as_a_literal_count_allows_up_to_8000_bytes_and_null_for_a_negative_one). The literal 0 is
    /// described oddly (varchar(2), whatever s) and is not modelled.
    /// </summary>
    private Value Replicate(FunctionCall call, ReadScope scope)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        if (StringOf(values[0]) is not { } type || IntegerOf(values[1]) is null)
            return NotModelled(call, "REPLICATE of a value that is not a string, or by a count that is not an integer, is not modelled.");
        var most = type.Type.IsNational ? BuiltInType.MostBytes / 2 : BuiltInType.MostBytes;
        var count = NumberOf(call.Parameters[1]);
        if (count is <= 0)
            return NotModelled(call, "REPLICATE by a count of 0 or less is not modelled.");
        if (!type.IsMax && MayBeFolded(call, call.Parameters[1]) is { } folded)
            return folded;
        var length = type.IsMax ? -1 : count is { } n ? (int)Math.Min(type.Length * n, most) : most;
        var because = count is null ? NullReasons.Join(Reasons(values), [OutOfRangeAt(call)]) : Reasons(values);
        return Typed(ScalarType.CharacterString(type.IsNational, varying: true, length), because, call);
    }

    /// <summary>
    /// <c>SPACE(n)</c>: varchar of a literal n (at least 1) up to 8000, or 8000 when n is never folded (<see cref="MayBeFolded"/>); NULL when n is negative
    /// (observed in the same test as <c>REPLICATE</c>). A bigint is not modelled.
    /// </summary>
    private Value Space(FunctionCall call, ReadScope scope)
    {
        var value = Expression(call.Parameters[0], scope);
        if (value.Shape is UnknownShape)
            return value;
        if (IntegerOf(value) is not { } type || type.Type == BuiltInType.BigInt)
            return NotModelled(call, "SPACE of a value that is not an int is not modelled.");
        var count = NumberOf(call.Parameters[0]);
        if (count is < 0)
            return NotModelled(call, "SPACE of a negative count is not modelled.");
        if (MayBeFolded(call, call.Parameters[0]) is { } folded)
            return folded;
        var length = count is { } n ? (int)Math.Clamp(n, 1, BuiltInType.MostBytes) : BuiltInType.MostBytes;
        var because = count is null ? NullReasons.Join(value.NullableBecause, [OutOfRangeAt(call)]) : value.NullableBecause;
        return Typed(ScalarType.CharacterString(national: false, varying: true, length), because, call);
    }

    /// <summary>
    /// <c>STUFF(s, start, length, r)</c>: varying, nvarchar when s or r is, max when either is; otherwise as long as both less
    /// what a literal length deletes from a literal start, counted in characters of the strings' collation
    /// (<see cref="ByCharacters"/>), or 8000 bytes where neither may be folded (<see cref="MayBeFolded"/>). A national one that
    /// deletes a billion characters is unknown (<see cref="FirstCountDoubledPastInt"/>). NULL when s, start or length is, and for
    /// a start of 0 or past s's end, a negative length or an empty s, none of which the types rule out; a NULL r only deletes
    /// (observed:
    /// Stuff_is_as_long_as_its_strings_less_a_literal_length_and_null_for_a_start_or_length_it_cannot_use).
    /// </summary>
    private Value Stuff(FunctionCall call, ReadScope scope)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        var replacement = IsNullLiteral(call.Parameters[3]) ? null : StringOf(values[3]);
        if (StringOf(values[0]) is not { } text || IntegerOf(values[1]) is null || IntegerOf(values[2]) is null
            || (replacement is null && !IsNullLiteral(call.Parameters[3])))
        {
            return NotModelled(call, "STUFF of a value that is not a string, or at a position that is not an integer, is not modelled.");
        }

        var national = text.IsNational || replacement is { IsNational: true };
        var most = national ? BuiltInType.MostBytes / 2 : BuiltInType.MostBytes;
        var because = NullReasons.Join(Reasons(values.Take(3)), [OutOfRangeAt(call)]);
        int length;
        if (text.IsMax || replacement is { IsMax: true })
        {
            length = -1;
        }
        else if (NumberOf(call.Parameters[1]) is { } start && NumberOf(call.Parameters[2]) is { } count)
        {
            // What is deleted is at most what is left from the start: STUFF('abc', 2, 5, 'xyz') is as long as 'a' and 'xyz'
            // (observed by the sweep's grid). A start outside the string, or a negative count, gives NULL, of a type not observed,
            // and the length a NULL replacement leaves isn't observed either.
            if (replacement is null)
                return NotModelled(call, "STUFF with a NULL replacement is not modelled.");
            if (count < 0)
                return NotModelled(call, "STUFF with a negative length is not modelled.");
            if (start < 1 || start > text.Length)
                return NotModelled(call, "STUFF at a position outside its string is not modelled.");
            if (national && count >= FirstCountDoubledPastInt)
                return NotModelled(call, $"SQL Server gives a national STUFF that deletes {FirstCountDoubledPastInt} characters or more a length that isn't modelled; to delete the rest of the string, a count as long as the string is enough.");
            // Of characters w wide, at most w * start - 1 bytes or units are before the end of the one at the start, and what
            // is left is never less than the string without count of them (observed:
            // A_string_cut_by_characters_is_as_long_as_its_collation_s_widest_allow).
            var widths = WidthsOf(call.Parameters[0], scope).Meet(WidthsOf(call.Parameters[3], scope));
            decimal Of(int width) => Math.Min(text.Length, Math.Max(text.Length - count, (start * width) - 1)) + replacement.Length;
            if (widths.Possible(national).Any(w => Of(w) < 1 || Of(w) > most))
                return NotModelled(call, "this length of STUFF's result is not modelled.");
            return ByCharacters(call, call.Parameters[0], widths, national, w => (int)Of(w), because, scope);
        }
        else if (MayBeFolded(call, call.Parameters[1], call.Parameters[2]) is { } folded)
        {
            return folded;
        }
        else
        {
            length = most;
        }

        return Typed(ScalarType.CharacterString(national, varying: true, length), because, call);
    }

    /// <summary>
    /// The first count that is no <c>int</c> once doubled, as the bytes of that many UTF-16 units are. From it on, a national
    /// <c>STUFF</c>'s length follows no rule known here, and is shorter or longer than the string (observed:
    /// Stuff_of_a_national_string_has_another_length_where_its_count_doubled_is_no_int).
    /// </summary>
    private const int FirstCountDoubledPastInt = 1 << 30;

    /// <summary>The quote characters <c>QUOTENAME</c> reads, observed in the test <see cref="QuoteName"/> cites.</summary>
    private const string Quotes = "[]\"'()<>{}`";

    /// <summary>
    /// <c>QUOTENAME(s [, quote])</c>: nvarchar(258), NULL when s is longer than 128 characters, holds U+0000, or the quote isn't one
    /// it reads (observed: Quotename_is_nvarchar_258_and_null_past_128_characters_or_for_a_quote_it_cannot_use,
    /// Quotename_is_null_for_text_that_holds_u_0000_and_never_for_a_name_or_a_number_as_text), unless s is declared, or
    /// written, 128 characters or shorter, is text that can't hold U+0000 (<see cref="NeverHoldsNul"/>), and the quote is none or a
    /// literal whose first character is one it reads.
    /// </summary>
    private Value QuoteName(FunctionCall call, ReadScope scope)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        if (values.Any(v => StringOf(v) is null) || StringOf(values[0]) is not { } text)
            return NotModelled(call, "QUOTENAME of a value that is not a string is not modelled.");

        // A declared length counts characters at most, in bytes or not, so one of 128 or fewer can't hold a longer value.
        var shortText = (!text.IsMax && text.Length <= 128)
            || (LiteralOf(call.Parameters[0]) is ({ } literal and StringLiteral, _) && literal.Value.Length <= 128);
        var readQuote = values.Count == 1
            || (LiteralOf(call.Parameters[1]) is ({ } quote and StringLiteral, _) && quote.Value.Length > 0 && Quotes.Contains(quote.Value[0], StringComparison.Ordinal));
        return Typed(new ScalarType(BuiltInType.NVarChar, 258), shortText && readQuote && NeverHoldsNul(call.Parameters[0], values[0], scope) ? Reasons(values) : NullReasons.Join(Reasons(values), [OutOfRangeAt(call)]), call);
    }

    /// <summary>
    /// Whether text surely holds no U+0000, which a string's type never says: a literal written without it; a value of a set known
    /// exactly, or but for trailing spaces, whose items have none (a CHECK under any collation but a binary one gives another kind of
    /// set, since <c>'ab'</c> and <c>'ab'</c> with U+0000 are equal there); a number, a date, a time or a <c>uniqueidentifier</c>
    /// converted; or a name the server keeps, which is an identifier, and it refuses one that holds U+0000 (1055). All observed:
    /// Quotename_is_null_for_text_that_holds_u_0000_and_never_for_a_name_or_a_number_as_text.
    /// </summary>
    private bool NeverHoldsNul(ScalarExpression text, Value value, ReadScope scope)
    {
        static bool Without(string s) => !s.Contains('\0', StringComparison.Ordinal);
        if (LiteralOf(text) is ({ } literal and StringLiteral, _))
            return Without(literal.Value);
        if (value.Shape is ScalarShape { Type.Facets.Values: { Match: IrExactMatch or IrPaddedMatch } set })
            return set.Items.All(i => Without(i.Text));
        var converted = Strip(text) switch
        {
            CastCall cast => cast.Parameter,
            TryCastCall cast => cast.Parameter,
            ConvertCall convert => convert.Parameter,
            TryConvertCall convert => convert.Parameter,
            _ => null,
        };
        if (converted is not null)
        {
            return TypeOf(Expression(converted, scope)) is
            {
                Family: TypeFamily.Bit or TypeFamily.Integer or TypeFamily.Decimal or TypeFamily.Money or TypeFamily.Approximate or TypeFamily.DateAndTime or TypeFamily.Uuid,
            };
        }

        return TypingOf(Strip(text))?.Function is { } function && Identifiers.Contains(function);
    }

    /// <summary>The functions typed here that give the name of a database, or of something in one: an identifier.</summary>
    private static readonly FrozenSet<BuiltInFunction> Identifiers =
        new[]
        {
            ScalarFunctions.DbName, ScalarFunctions.SchemaName, ScalarFunctions.UserName, ScalarFunctions.ObjectName, ScalarFunctions.ObjectSchemaName,
            ScalarFunctions.ColName, ScalarFunctions.TypeName, ScalarFunctions.IndexCol,
        }.ToFrozenSet();

    /// <summary>
    /// <c>STR(x [, length [, decimals]])</c> of a number: varchar(10), or of a literal length (at least 1), or 8000 when the
    /// length is never folded (<see cref="MayBeFolded"/>). NULL when the length isn't one from 1 to 8000 or the decimals aren't a literal; a number too long
    /// for the length gives stars, not NULL (observed:
    /// Str_is_varchar_of_its_literal_length_10_by_default_and_null_for_a_length_it_cannot_use).
    /// </summary>
    private Value Str(FunctionCall call, ReadScope scope)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        if (TypeOf(values[0]) is not { IsNumber: true } || values.Skip(1).Any(v => IntegerOf(v) is null))
            return NotModelled(call, "STR of a value that is not a number, or with a length that is not an integer, is not modelled.");
        var given = call.Parameters.Count > 1 ? NumberOf(call.Parameters[1]) : 10;
        if (given is < 0 or > 8000)
            return NotModelled(call, "STR of a length outside 0 to 8000 is not modelled.");
        if (call.Parameters.Count > 1 && MayBeFolded(call, call.Parameters[1]) is { } folded)
            return folded;
        var length = given is { } n ? (int)Math.Max(n, 1) : BuiltInType.MostBytes;
        var exact = given is > 0 && (call.Parameters.Count < 3 || NumberOf(call.Parameters[2]) is >= 0);
        return Typed(ScalarType.CharacterString(national: false, varying: true, length), exact ? Reasons(values) : NullReasons.Join(Reasons(values), [OutOfRangeAt(call)]), call);
    }

    /// <summary>
    /// <c>TRANSLATE(s, from, to)</c>: varchar(8000), nvarchar(4000) when any argument is national, max only when s is; NULL when
    /// an argument is; strings of different lengths are an error (observed:
    /// Translate_is_8000_bytes_unless_its_string_is_max_and_soundex_and_difference_are_fixed).
    /// </summary>
    private Value Translate(FunctionCall call, ReadScope scope)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        var types = values.Select(StringOf).OfType<ScalarType>().ToList();
        if (types.Count < values.Count)
            return NotModelled(call, "TRANSLATE of a value that is not a string is not modelled.");
        var national = types.Any(t => t.IsNational);
        return Typed(ScalarType.CharacterString(national, varying: true, types[0].IsMax ? -1 : national ? BuiltInType.MostBytes / 2 : BuiltInType.MostBytes), Reasons(values), call);
    }

    /// <summary>
    /// <c>SOUNDEX(s)</c>, varchar(5), and <c>DIFFERENCE(a, b)</c>, int, of strings: NULL only when an argument is (observed in
    /// the same test as <c>TRANSLATE</c>).
    /// </summary>
    private Value Phonetic(FunctionCall call, ScalarType type, ReadScope scope)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        if (values.Any(v => StringOf(v) is null))
            return NotModelled(call, "SOUNDEX or DIFFERENCE of a value that is not a string is not modelled.");
        return Typed(type, Reasons(values), call);
    }

    /// <summary>
    /// <c>ISJSON(s [, kind])</c> of a string or JSON: int, 0 or 1, NULL when s is (observed:
    /// Isjson_is_an_int_null_for_null_and_newid_a_uniqueidentifier_never_null, Isdate_and_isjson_give_0_or_1_and_isjson_null_for_null).
    /// The kind is a keyword, not a value.
    /// </summary>
    private Value IsJson(FunctionCall call, ReadScope scope)
    {
        var value = Expression(call.Parameters[0], scope);
        if (!value.IsLiveJson && value.Shape is UnknownShape)
            return value;
        if (!value.IsLiveJson && StringOf(value) is null)
            return NotModelled(call, "ISJSON of a value that is not a string is not modelled.");
        return Typed(ScalarType.Of(BuiltInType.Int), value.NullableBecause, call);
    }

    /// <summary>
    /// <c>UNISTR(s [, escape])</c> of strings: s's type made varying, of its length, max staying max, whatever the escape
    /// character; an escape writes one character, or two for one past U+FFFF, so the text is never longer. NULL when an argument
    /// is; an escape it can't read is an error (observed:
    /// Unistr_keeps_its_strings_type_and_length_varying_and_is_null_only_for_a_null_argument). A literal escape character that is
    /// not one character from U+0020 to U+007E the server refuses when the procedure is created. A varchar needs a UTF-8
    /// collation, which is not checked: the server refuses any other when the procedure is created
    /// (docs/decisions/0157-a-function-claims-what-holds-wherever-its-value-is-read.md).
    /// </summary>
    private Value Unistr(FunctionCall call, ReadScope scope)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        if (StringOf(values[0]) is not { } text || (values.Count == 2 && StringOf(values[1]) is null))
            return NotModelled(call, "UNISTR of a value that is not a string is not modelled, and SQL Server refuses one.");
        if (values.Count == 2 && LiteralOf(call.Parameters[1]) is ({ } escape and StringLiteral, _) && escape.Value is not [>= ' ' and <= '~'])
            return NotModelled(call, "SQL Server refuses an escape character that is not one character from U+0020 to U+007E.");
        return Typed(ScalarType.CharacterString(text.IsNational, varying: true, text.IsMax ? -1 : text.Length), Reasons(values), call);
    }
}
