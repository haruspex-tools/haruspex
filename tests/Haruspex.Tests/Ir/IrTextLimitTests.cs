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
        var limit = IrTextLimit.Of(new IrUnion([Text(length), Number]));

        Assert.NotNull(limit);
        Assert.Equal(length, limit.Most);
        Assert.Equal((number, yes, no), (limit.CutsANumber, limit.Keeps(true), limit.Keeps(false)));
    }

    [Fact]
    public void A_string_of_any_length_or_no_string_sets_no_limit()
    {
        Assert.Null(IrTextLimit.Of(new IrUnion([Text(null), Number])));
        Assert.Null(IrTextLimit.Of(new IrUnion([Text(5), Text(null), Number])));
        Assert.Null(IrTextLimit.Of(new IrUnion([Number, new IrScalar(IrScalarKind.Boolean, null, null)])));
    }

    [Fact]
    public void The_longest_of_two_strings_sets_the_limit() => Assert.Equal(7, IrTextLimit.Of(new IrUnion([Text(5), Text(7)]))?.Most);
}
