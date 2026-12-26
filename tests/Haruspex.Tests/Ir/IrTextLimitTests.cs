using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>What the string beside a number and a boolean says of them, where a procedure reads the place as text (<see cref="IrTextLimit"/>).</summary>
public class IrTextLimitTests
{
    private static readonly IrScalar Number = new(IrScalarKind.Number, null, null);

    private static IrScalar Text(int? length) => new(IrScalarKind.String, null, "varchar",
        length is { } n ? new IrFacets(Length: new IrLength(n, false, IrLengthUnit.Utf16, IrByteEncoding.Unknown, new IrFactSource(IrFactSourceKind.Type, "varchar"))) : null);

    [Theory]
    [InlineData(3, true, false, false)]
    [InlineData(4, true, true, false)]
    [InlineData(5, true, true, true)]
    [InlineData(24, true, true, true)]
    [InlineData(25, false, true, true)]
    public void A_text_read_of_n_characters_limits_a_number_and_a_boolean_beside_it(int length, bool number, bool yes, bool no)
    {
        var limit = IrTextLimit.Of(new IrUnion([Text(length), Number]), []);

        Assert.NotNull(limit);
        Assert.Equal(length, limit.Most);
        Assert.Equal((number, yes, no), (limit.CutsANumber, limit.Keeps(true), limit.Keeps(false)));
    }

    [Fact]
    public void A_string_of_any_length_or_no_string_sets_no_limit()
    {
        Assert.Null(IrTextLimit.Of(new IrUnion([Text(null), Number]), []));
        Assert.Null(IrTextLimit.Of(new IrUnion([Text(5), Text(null), Number]), []));
        Assert.Null(IrTextLimit.Of(new IrUnion([Number, new IrScalar(IrScalarKind.Boolean, null, null)]), []));
    }

    [Fact]
    public void The_longest_of_two_strings_sets_the_limit() => Assert.Equal(7, IrTextLimit.Of(new IrUnion([Text(5), Text(7)]), [])?.Most);

    private static readonly IrScalar Int = new(IrScalarKind.Number, IrFormat.Int32, "int");

    private static IrTextLimit? Read(params IrScalar?[] types) =>
        IrTextLimit.Of(new IrUnion([Text(null), Number]), [.. types.Select(t => new IrKeyRead(t is null ? IrKeyReadBy.Object : IrKeyReadBy.WithColumn, t))]);

    [Fact]
    public void The_list_of_reads_sets_the_limit_where_there_is_one_and_the_string_says_nothing()
    {
        var limit = Read(Text(3), Text(4), Int, Int);

        Assert.NotNull(limit);
        Assert.Equal(4, limit.Most);
        Assert.Equal([Int], limit.Numbers);
        Assert.Equal((true, true, false), (limit.CutsANumber, limit.Keeps(true), limit.Keeps(false)));

        // The string beside the number is what a list not given leaves, and is left aside where one is.
        Assert.Equal(3, IrTextLimit.Of(new IrUnion([Text(9), Number]), [new IrKeyRead(IrKeyReadBy.WithColumn, Text(3))])?.Most);
    }

    [Fact]
    public void A_whole_number_type_whose_every_number_fits_the_text_isn_t_listed()
    {
        Assert.Equal([Int], Read(Text(10), Int)?.Numbers);
        Assert.Empty(Read(Text(11), Int)?.Numbers ?? [Int]);
        Assert.Empty(Read(Text(3), new IrScalar(IrScalarKind.Number, IrFormat.Uint8, "tinyint"))?.Numbers ?? [Int]);
    }

    [Theory]
    [InlineData(IrScalarKind.Number, IrFormat.Float, false, false)]
    [InlineData(IrScalarKind.Number, null, false, false)]
    [InlineData(IrScalarKind.Boolean, null, false, true)]
    [InlineData(IrScalarKind.Date, null, false, false)]
    [InlineData(IrScalarKind.Time, null, false, false)]
    [InlineData(IrScalarKind.Datetime, IrFormat.Local, false, false)]
    [InlineData(IrScalarKind.Bytes, null, false, true)]
    [InlineData(IrScalarKind.Xml, null, false, true)]
    [InlineData(IrScalarKind.Uuid, null, true, false)]
    [InlineData(IrScalarKind.Number, IrFormat.Decimal, true, false)]
    public void Another_read_keeps_what_its_type_may(IrScalarKind kind, IrFormat? format, bool number, bool boolean)
    {
        var limit = Read(Text(3), new IrScalar(kind, format, null));

        Assert.NotNull(limit);
        Assert.Equal((number, boolean, boolean), (limit.CutsANumber, limit.Keeps(true), limit.Keeps(false)));
    }

    [Fact]
    public void A_read_that_may_keep_anything_or_no_text_read_sets_no_limit()
    {
        Assert.Null(Read(Text(3), null));
        Assert.Null(Read(Text(3), Text(null)));
        Assert.Null(Read(Int, new IrScalar(IrScalarKind.Number, IrFormat.Int64, "bigint")));
    }
}
