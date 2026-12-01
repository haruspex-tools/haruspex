using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// A document's declarations compare as the file sorts them: the same declarations in any order are equal, with equal hashes, and
/// equality keeps its laws.
/// </summary>
public class IrDeclarationsTests
{
    private static readonly IrDeclarations Every = IrSamples.Documented.Declarations;

    private static IrDeclarations Reversed(IrDeclarations declarations) => new()
    {
        Columns = [.. declarations.Columns.Reverse()],
        Endpoints = [.. declarations.Endpoints.Reverse()],
        Parameters = [.. declarations.Parameters.Reverse()],
        Functions = [.. declarations.Functions.Reverse()],
    };

    [Fact]
    public void Its_equality_keeps_the_laws_and_ignores_order()
    {
        var reversed = Reversed(Every);
        var again = Reversed(reversed);
        var fewer = Every with { Endpoints = [] };

        Assert.True(Every.Functions.Count > 1 || Every.Endpoints.Count > 1, "the sample holds a list of more than one, so that order can differ");
        Assert.Equal(Every, Every);
        Assert.Equal(Every, reversed);
        Assert.Equal(reversed, Every);
        Assert.Equal(reversed, again);
        Assert.Equal(Every, again);
        Assert.Equal(Every.GetHashCode(), reversed.GetHashCode());
        Assert.NotEqual(Every, fewer);
        Assert.NotEqual(fewer, Every);
        Assert.False(Every.Equals(null));
    }

    [Fact]
    public void Nothing_declared_is_empty_and_anything_declared_is_not()
    {
        Assert.True(new IrDeclarations().IsEmpty);
        Assert.False(Every.IsEmpty);
        Assert.False(new IrDeclarations { Functions = Every.Functions }.IsEmpty);
    }
}
