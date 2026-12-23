using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Which operand types SQL Server refuses an operator, and the error it gives, for every built-in type beside every other and beside
/// the NULL literal, both ways round: 402 (incompatible types), 206 (a clash), 8117 and 8116 (a type the operator doesn't take) and
/// the others (docs/decisions/0233-an-operator-the-server-refuses-refuses-its-module.md). It answers only whether the server refuses a
/// pair. What a pair it accepts gives is another question, which the typing of each operator answers or leaves unknown.
/// </summary>
/// <remarks>
/// <para>
/// The cells are what the server answered, written here by a script, and <c>OperandPairGridTests</c> compares each with the server.
/// A type's arguments don't matter, but for <c>max</c> (observed there). Types that answer alike in every cell are one class.
/// </para>
/// <para>
/// The answers are the same at each compatibility level from 110 to 170, and a later level is taken to give 170's, as decision 0231
/// takes it. At 100 <c>+</c> and <c>-</c> differ. Below 100, which no server this was observed on has, nothing is said. Where the
/// level isn't known (decision 0201), a pair is refused only if it is at 100 and from 110.
/// </para>
/// </remarks>
public static class OperandPairs
{
    /// <summary>The classes, each a row and a column of every grid, in the grids' order.</summary>
    private enum Class
    {
        Bit,
        Integer,
        DecimalOrMoney,
        Approximate,
        Text,
        TextMax,
        NationalText,
        NationalTextMax,
        Binary,
        BinaryMax,
        DateOrDateTime2,
        Time,
        DateTime,
        UniqueIdentifier,
        LargeText,
        LargeNationalText,
        Image,
        Xml,
        Json,
        Variant,
        RowVersion,
        Vector,
        Spatial,
        HierarchyId,
        Null,
    }

    // A grid's rows are the left operand's class and its columns the right's. A cell is a dot for a pair the server accepts, or the
    // letter of its error (Error).

    // cspell:disable (the grids' cells)

    private static readonly string[] Plus =
    [
        "i...iiiiiiii.iiiiiiiidooi",
        "..........cc.ccccccv.doo.",
        "..........cc.ccccccv.doo.",
        "........cccc.ccccccvcdoo.",
        "i.......iiii.iiiiiiiidoo.",
        "i.......iiii.iiiiiiiidoo.",
        "i.......iiii.iiiiiiiidoo.",
        "i.......iiii.iiiiiiiidoo.",
        "i..ciiii..ii.iiiiiii.doo.",
        "i..ciiii..ii.iiiiiii.doo.",
        "iccciiiiiiddiddddddiidooi",
        "iccciiiiiiddiddddddiidooi",
        "..........ii.iiiiiividoo.",
        "iccciiiiiiddiddddddiidooi",
        "iccciiiiiiddiddddddiidooi",
        "iccciiiiiiddiddddddiidooi",
        "iccciiiiiiddiddddddiidooi",
        "iccciiiiiiddiddddddiidooi",
        "iccciiiiiiddiddddddiidooi",
        "ivvviiiiiiiiviiiiiiiidooi",
        "i..ciiii..iiiiiiiiii.iooi",
        "ddddddddddddddddddddidooi",
        "ooooooooooooooooooooooooo",
        "ooooooooooooooooooooooooo",
        "i.........ii.iiiiiii.ioo.",
    ];

    private static readonly string[] PlusAt100 =
    [
        "d...iiiiiidd.dddddddidooi",
        "..........cc.ccccccv.doo.",
        "..........cc.ccccccv.doo.",
        "........cccc.ccccccvcdoo.",
        "i.......iiii.iiiiiiiidoo.",
        "i.......iiii.iiiiiiiidoo.",
        "i.......iiii.iiiiiiiidoo.",
        "i.......iiii.iiiiiiiidoo.",
        "i..ciiii..ii.iiiiiii.doo.",
        "i..ciiii..ii.iiiiiii.doo.",
        "dccciiiiiidd.dddddddidooi",
        "dccciiiiiidd.dddddddidooi",
        ".............ccccccv.doo.",
        "dccciiiiiiddcdddddddidooi",
        "dccciiiiiiddcdddddddidooi",
        "dccciiiiiiddcdddddddidooi",
        "dccciiiiiiddcdddddddidooi",
        "dccciiiiiiddcdddddddidooi",
        "dccciiiiiiddcdddddddidooi",
        "dvvviiiiiiddvdddddddidooi",
        "i..ciiii..ii.iiiiiii.iooi",
        "ddddddddddddddddddddidooi",
        "ooooooooooooooooooooooooo",
        "ooooooooooooooooooooooooo",
        "i.........ii.iiiiiii.ioo.",
    ];

    private static readonly string[] Minus =
    [
        "i...iiiiiiii.iiiiiiiidooi",
        "..........cc.ccccccv.doo.",
        "..........cc.ccccccv.doo.",
        "........cccc.ccccccvcdoo.",
        "i...iiiiiiii.iiiiiiiidooi",
        "i...iiiiiiii.iiiiiiiidooi",
        "i...iiiiiiii.iiiiiiiidooi",
        "i...iiiiiiii.iiiiiiiidooi",
        "i..ciiiiiiii.iiiiiiiidooi",
        "i..ciiiiiiii.iiiiiiiidooi",
        "iccciiiiiiddiddddddiddooi",
        "iccciiiiiiddiddddddiddooi",
        "..........ii.iiiiiividoo.",
        "iccciiiiiiddiddddddiddooi",
        "iccciiiiiiddiddddddiddooi",
        "iccciiiiiiddiddddddiddooi",
        "iccciiiiiiddiddddddiddooi",
        "iccciiiiiiddiddddddiddooi",
        "iccciiiiiiddiddddddiddooi",
        "ivvviiiiiiiiviiiiiiiidooi",
        "i..ciiiiiiddiddddddiddooi",
        "ddddddddddddddddddddddooi",
        "ooooooooooooooooooooooooo",
        "ooooooooooooooooooooooooo",
        "i...iiiiiiii.iiiiiiiiioo.",
    ];

    private static readonly string[] MinusAt100 =
    [
        "d...dddddddd.dddddddddooi",
        "..........cc.ccccccv.doo.",
        "..........cc.ccccccv.doo.",
        "........cccc.ccccccvcdoo.",
        "d...dddddddd.dddddddddooi",
        "d...dddddddd.dddddddddooi",
        "d...dddddddd.dddddddddooi",
        "d...dddddddd.dddddddddooi",
        "d..cdddddddd.dddddddddooi",
        "d..cdddddddd.dddddddddooi",
        "dcccdddddddd.dddddddddooi",
        "dcccdddddddd.dddddddddooi",
        ".............ccccccv.doo.",
        "dcccddddddddcdddddddddooi",
        "dcccddddddddcdddddddddooi",
        "dcccddddddddcdddddddddooi",
        "dcccddddddddcdddddddddooi",
        "dcccddddddddcdddddddddooi",
        "dcccddddddddcdddddddddooi",
        "dvvvddddddddvdddddddddooi",
        "d..cdddddddd.dddddddddooi",
        "ddddddddddddddddddddddooi",
        "ooooooooooooooooooooooooo",
        "ooooooooooooooooooooooooo",
        "i...iiiiiiii.iiiiiiiiioo.",
    ];

    private static readonly string[] Product =
    [
        "d...ddddddddddddddddddooi",
        "..........ccvccccccv.doo.",
        "..........ccvccccccv.doo.",
        "........ccccvccccccvcdoo.",
        "d...ddddddddddddddddddooi",
        "d...ddddddddddddddddddooi",
        "d...ddddddddddddddddddooi",
        "d...ddddddddddddddddddooi",
        "d..cddddddddddddddddddooi",
        "d..cddddddddddddddddddooi",
        "dcccddddddddddddddddddooi",
        "dcccddddddddddddddddddooi",
        "dvvvddddddddddddddddddooi",
        "dcccddddddddddddddddddooi",
        "dcccddddddddddddddddddooi",
        "dcccddddddddddddddddddooi",
        "dcccddddddddddddddddddooi",
        "dcccddddddddddddddddddooi",
        "dcccddddddddddddddddddooi",
        "dvvvddddddddddddddddddooi",
        "d..cddddddddddddddddddooi",
        "ddddddddddddddddddddddooi",
        "ooooooooooooooooooooooooo",
        "ooooooooooooooooooooooooo",
        "i...iiiiiiiiiiiiiiiiiioo.",
    ];

    private static readonly string[] Modulo =
    [
        "i..iiiiiiiiiiiiiiiiiidooi",
        "...i......iiiiiiiiii.doo.",
        "...iiiiiiiiiiiiiiiiiidoo.",
        "iiidiiiiiiddddddddddidooi",
        "i.iiiiiiiiiiiiiiiiiiidooi",
        "i.iiiiiiiiiiiiiiiiiiidooi",
        "i.iiiiiiiiiiiiiiiiiiidooi",
        "i.iiiiiiiiiiiiiiiiiiidooi",
        "i.iiiiiiiiiiiiiiiiiiidooi",
        "i.iiiiiiiiiiiiiiiiiiidooi",
        "iiidiiiiiiddddddddddidooi",
        "iiidiiiiiiddddddddddidooi",
        "iiidiiiiiiddddddddddidooi",
        "iiidiiiiiiddddddddddidooi",
        "iiidiiiiiiddddddddddidooi",
        "iiidiiiiiiddddddddddidooi",
        "iiidiiiiiiddddddddddidooi",
        "iiidiiiiiiddddddddddidooi",
        "iiidiiiiiiddddddddddidooi",
        "iiidiiiiiiddddddddddidooi",
        "i.iiiiiiiiiiiiiiiiiiidooi",
        "ddddddddddddddddddddddooi",
        "ooooooooooooooooooooooooo",
        "ooooooooooooooooooooooooo",
        "i..iiiiiiiiiiiiiiiiiiioo.",
    ];

    private static readonly string[] Bitwise =
    [
        "..ii......iiiiiiiiii.doo.",
        "..ii......iiiiiiiiii.doo.",
        "iiddiiiiiiddddddddddidooi",
        "iiddiiiiiiddddddddddidooi",
        "..iiiiiiiiiiiiiiiiiiidooi",
        "..iiiiiiiiiiiiiiiiiiidooi",
        "..iiiiiiiiiiiiiiiiiiidooi",
        "..iiiiiiiiiiiiiiiiiiidooi",
        "..iiiiiiiiiiiiiiiiiiidooi",
        "..iiiiiiiiiiiiiiiiiiidooi",
        "iiddiiiiiiddddddddddidooi",
        "iiddiiiiiiddddddddddidooi",
        "iiddiiiiiiddddddddddidooi",
        "iiddiiiiiiddddddddddidooi",
        "iiddiiiiiiddddddddddidooi",
        "iiddiiiiiiddddddddddidooi",
        "iiddiiiiiiddddddddddidooi",
        "iiddiiiiiiddddddddddidooi",
        "iiddiiiiiiddddddddddidooi",
        "iiddiiiiiiddddddddddidooi",
        "..iiiiiiiiiiiiiiiiiiidooi",
        "ddddddddddddddddddddddood",
        "ooooooooooooooooooooooooo",
        "ooooooooooooooooooooooooo",
        "..iiiiiiiiiiiiiiiiiiidooi",
    ];

    private static readonly string[] Shift =
    [
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "a.aaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "a.aaaaaaaaaaaaaaaaaaaaaaa",
        "a.aaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
    ];

    private static readonly string[] Bars =
    [
        "diiiiiiiiiiiiiddddddidooi",
        "iiii....iiiiiiiiiiiiidooi",
        "iiii....iiiiiiiiiiiiidooi",
        "iiii....iiiiiiiiiiiiidooi",
        "i.......ii....iiiiiiidoo.",
        "i.......ii....iiiiiiidoo.",
        "i.......ii....iiiiiiidoo.",
        "i.......ii....iiiiiiidoo.",
        "iiiiiiii..iiiiiiiiii.doo.",
        "iiiiiiii..iiiiiiiiii.doo.",
        "iiii....iiiiiiiiiiiiidooi",
        "iiii....iiiiiiiiiiiiidooi",
        "iiii....iiiiiiiiiiiiidooi",
        "iiii....iiiiiiiiiiiiidooi",
        "diiiiiiiiiiiiiddddddidooi",
        "diiiiiiiiiiiiiddddddidooi",
        "diiiiiiiiiiiiiddddddidooi",
        "diiiiiiiiiiiiiddddddidooi",
        "diiiiiiiiiiiiiddddddidooi",
        "diiiiiiiiiiiiiddddddidooi",
        "iiiiiiii..iiiiiiiiii.doo.",
        "ddddddddddddddddddddddooi",
        "ooooooooooooooooooooooooo",
        "ooooooooooooooooooooooooo",
        "iiii......iiiiiiiiii.ioo.",
    ];

    private static readonly string[] Equality =
    [
        "..........cc.cccccc..ioc.",
        "..........cc.cccccc..ioc.",
        "..........cc.cccccc..ioc.",
        "........cccc.cccccc.cdoc.",
        "..............iiiii.vdo..",
        "..............iiiiicvdo..",
        "..............iiiii.vdo..",
        "..............iiiiicvdo..",
        "...c......ii..iiiii..do..",
        "...c......ii..iiiiic.do..",
        "cccc....ii.i.ciiiii.cdoc.",
        "cccc....iii.iciiiii.cdoc.",
        "...........i.ccccci..doc.",
        "cccc......ccc.ccccc.cdoc.",
        "cccciiiiiiiicciiiiiccdoct",
        "cccciiiiiiiicciiiiiccdoct",
        "cccciiiiiiiicciiiiic.doct",
        "cccciiiiiiiicciiixiccdocx",
        "cccciiiiiiiiiciiiijccdocj",
        ".....c.c.c....ccccc.cdoc.",
        "...cvvvv..cc.ccc.ccc.doc.",
        "iiidddddddddddddddddddocd",
        "ooooooooooooooooooooooooo",
        "cccc......ccccccccccccc..",
        "..............tttxj..do..",
    ];

    private static readonly string[] Order =
    [
        "..........cc.cccccc..ioc.",
        "..........cc.cccccc..ioc.",
        "..........cc.cccccc..ioc.",
        "........cccc.cccccc.cdoc.",
        "..............iiiii.vdo..",
        "..............iiiiicvdo..",
        "..............iiiii.vdo..",
        "..............iiiiicvdo..",
        "...c......ii..iiiii..do..",
        "...c......ii..iiiiic.do..",
        "cccc....ii.i.ciiiii.cdoc.",
        "cccc....iii.iciiiii.cdoc.",
        "...........i.ccccci..doc.",
        "cccc......ccc.ccccc.cdoc.",
        "cccciiiiiiiicciiiiiccdoci",
        "cccciiiiiiiicciiiiiccdoci",
        "cccciiiiiiiicciiiiic.doci",
        "cccciiiiiiiicciiixiccdocx",
        "cccciiiiiiiiiciiiijccdocj",
        ".....c.c.c....ccccc.cdoc.",
        "...cvvvv..cc.ccc.ccc.doc.",
        "iiidddddddddddddddddddocd",
        "ooooooooooooooooooooooooo",
        "cccc......ccccccccccccc..",
        "..............iiixj..do..",
    ];

    private static readonly string[] Like =
    [
        "................aaaa.aaa.",
        "................aaaa.aaa.",
        "................aaaa.aaa.",
        "................aaaa.aaa.",
        "................aaaa.aaa.",
        "................aaaa.aaa.",
        "................aaaacaaa.",
        "................aaaacaaa.",
        "................aaaa.aaa.",
        "................aaaa.aaa.",
        "................aaaa.aaa.",
        "................aaaa.aaa.",
        "................aaaa.aaa.",
        "................aaaa.aaa.",
        "aaaa....aaaaaa..aaaaaaaa.",
        "aaaa....aaaaaa..aaaaaaaa.",
        "aaaaaaaa..aaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "......cc.......caaaa.aaa.",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaa",
        "................aaaa.aaa.",
    ];

    private const string Not = "..ddddddddddddddddddddoo.";

    private const string Negated = "d...ddddddddddddddddddoo.";

    // cspell:enable

    /// <summary>
    /// The error SQL Server refuses <paramref name="left"/> <paramref name="op"/> <paramref name="right"/> with, as a message names it:
    /// its number, or two where the level isn't known and they differ. Null where the server accepts the pair, may accept it, or it
    /// isn't in the table.
    /// </summary>
    /// <param name="op">The operator.</param>
    /// <param name="left">The left operand's type; null for the NULL literal.</param>
    /// <param name="right">The right operand's type; null for the NULL literal.</param>
    /// <param name="level">The database's compatibility level, or null where it isn't known.</param>
    public static string? Refusal(PairOperator op, ScalarType? left, ScalarType? right, int? level)
    {
        if (ClassOf(left) is not { } l || ClassOf(right) is not { } r)
            return null;
        var (now, at100) = op switch
        {
            PairOperator.Plus => (Plus, PlusAt100),
            PairOperator.Minus => (Minus, MinusAt100),
            PairOperator.Product => (Product, Product),
            PairOperator.Modulo => (Modulo, Modulo),
            PairOperator.Bitwise => (Bitwise, Bitwise),
            PairOperator.Shift => (Shift, Shift),
            PairOperator.Bars => (Bars, Bars),
            PairOperator.Equality => (Equality, Equality),
            PairOperator.Order => (Order, Order),
            PairOperator.Like => (Like, Like),
            _ => throw new ArgumentOutOfRangeException(nameof(op)),
        };
        return At(level, Error(now[(int)l][(int)r]), Error(at100[(int)l][(int)r]));
    }

    /// <summary>The error SQL Server refuses <c>~</c> or unary <c>-</c> with, or null (<see cref="Refusal(PairOperator, ScalarType, ScalarType, int?)"/>). Unary <c>+</c> takes every type.</summary>
    /// <param name="op">The sign.</param>
    /// <param name="operand">The operand's type; null for the NULL literal.</param>
    /// <param name="level">The database's compatibility level, or null where it isn't known.</param>
    public static string? Refusal(UnaryExpressionType op, ScalarType? operand, int? level)
    {
        if (op == UnaryExpressionType.Positive || ClassOf(operand) is not { } c)
            return null;
        var error = Error((op == UnaryExpressionType.BitwiseNot ? Not : Negated)[(int)c]);
        return At(level, error, error);
    }

    /// <summary>
    /// Whether SQL Server surely takes <paramref name="left"/> <paramref name="op"/> <paramref name="right"/>. False where it refuses the pair, may refuse
    /// it at a level that isn't known, or a type isn't in the table, of which <see cref="Refusal(PairOperator, ScalarType, ScalarType, int?)"/> says nothing.
    /// </summary>
    /// <param name="op">The operator.</param>
    /// <param name="left">The left operand's type; null for the NULL literal.</param>
    /// <param name="right">The right operand's type; null for the NULL literal.</param>
    /// <param name="level">The database's compatibility level, or null where it isn't known.</param>
    public static bool Accepts(PairOperator op, ScalarType? left, ScalarType? right, int? level) =>
        ClassOf(left) is not null && ClassOf(right) is not null && IsObserved(level) && Levels(level).All(l => Refusal(op, left, right, l) is null);

    /// <summary>Whether SQL Server surely takes a sign before <paramref name="operand"/> (<see cref="Accepts(PairOperator, ScalarType, ScalarType, int?)"/>).</summary>
    /// <param name="op">The sign.</param>
    /// <param name="operand">The operand's type; null for the NULL literal.</param>
    /// <param name="level">The database's compatibility level, or null where it isn't known.</param>
    public static bool Accepts(UnaryExpressionType op, ScalarType? operand, int? level) =>
        ClassOf(operand) is not null && IsObserved(level) && Levels(level).All(l => Refusal(op, operand, l) is null);

    private static bool IsObserved(int? level) => level is null or >= 100;

    /// <summary>A level whose answers are the grids', or both kinds of level where it isn't known.</summary>
    private static int[] Levels(int? level) => level is { } known ? [known] : [100, 110];

    private static string? At(int? level, string? now, string? at100) => level switch
    {
        null when now is null || at100 is null => null,
        null => now == at100 ? now : $"{now}, or {at100} at compatibility level 100",
        < 100 => null,
        < 110 => at100,
        _ => now,
    };

    private static string? Error(char cell) => cell switch
    {
        '.' => null,
        'i' => "402",
        'c' => "206",
        'd' => "8117",
        'a' => "8116",
        'o' => "403",
        'x' => "305",
        't' => "306",
        'j' => "13636",

        // A sql_variant or a datetime that would have to be converted: 260 for a table's column, 257 for anything else.
        'v' => "257 or 260",
        _ => throw new ArgumentOutOfRangeException(nameof(cell)),
    };

    private static Class? ClassOf(ScalarType? type) => type switch
    {
        null => Class.Null,
        { Family: TypeFamily.Bit } => Class.Bit,
        { Family: TypeFamily.Integer } => Class.Integer,
        { Family: TypeFamily.Decimal or TypeFamily.Money } => Class.DecimalOrMoney,
        { Family: TypeFamily.Approximate } => Class.Approximate,
        { Family: TypeFamily.String } => (type.IsNational, type.IsMax) switch
        {
            (false, false) => Class.Text,
            (false, true) => Class.TextMax,
            (true, false) => Class.NationalText,
            (true, true) => Class.NationalTextMax,
        },
        { Family: TypeFamily.Binary } => type.IsMax ? Class.BinaryMax : Class.Binary,
        { Family: TypeFamily.DateAndTime } when type.Type.IsAnyOf(BuiltInType.DateTime, BuiltInType.SmallDateTime) => Class.DateTime,
        { Family: TypeFamily.DateAndTime } => type.Type == BuiltInType.Time ? Class.Time : Class.DateOrDateTime2,
        { Family: TypeFamily.Uuid } => Class.UniqueIdentifier,
        { Family: TypeFamily.LargeObject } => type.Type == BuiltInType.Image ? Class.Image : type.IsNational ? Class.LargeNationalText : Class.LargeText,
        { Family: TypeFamily.Xml } => Class.Xml,
        { Family: TypeFamily.Json } => Class.Json,
        { Family: TypeFamily.Variant } => Class.Variant,
        { Family: TypeFamily.RowVersion } => Class.RowVersion,
        { Family: TypeFamily.Vector } => Class.Vector,
        { Family: TypeFamily.Clr } => type.Type == BuiltInType.HierarchyId ? Class.HierarchyId : Class.Spatial,
        _ => null,
    };
}
