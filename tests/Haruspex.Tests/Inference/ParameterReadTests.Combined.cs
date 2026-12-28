using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A parameter's inferred JSON in a document combined with a baseline: kept where both databases claim the same of it, whatever the place
/// and the words of the reads it is inferred from.
/// </summary>
public partial class ParameterReadTests
{
    /// <summary>Keys, a key in a key, and an array whose items may be null, each with a null reason.</summary>
    private const string Several = "SELECT code, city FROM OPENJSON(@p) WITH (code varchar(5) '$.code', city varchar(20) '$.address.city'); SELECT n FROM OPENJSON(@p, '$.items') WITH (n int '$.n');";

    private static IrDocument Combined(IrDocument baseline, IrDocument candidate) => IrCombination.Of(baseline, candidate, new IrFitOptions()).Document;

    /// <summary>The types the parameter's content reaches, by name.</summary>
    private static Dictionary<string, IrObjectType> Reached(IrDocument document) =>
        document.Types.Where(t => t.Value.Identity?.Path.StartsWith("parameters", StringComparison.Ordinal) == true).ToDictionary(t => t.Key, t => t.Value);

    /// <summary>
    /// The procedure moved down, or read in other words, claims the same. The combined content is then the candidate's, with its places.
    /// </summary>
    [Theory]
    [InlineData("\n\n" + Several)]
    [InlineData("DECLARE @unused int; " + Several)]
    [InlineData("SELECT code, city FROM OPENJSON(@p) WITH (code varchar(5) N'$.code', city varchar(20) '$.\"address\".city'); SELECT n FROM OPENJSON(@p, '$.items') WITH (n int '$.n');")]
    public void A_baseline_whose_reads_are_elsewhere_or_in_other_words_keeps_the_content(string now)
    {
        var baseline = Infer(Several);
        var candidate = Infer(now);
        Assert.NotEqual(Reached(baseline), Reached(candidate));

        foreach (var (from, to) in new[] { (baseline, candidate), (candidate, baseline) })
        {
            var combined = Combined(from, to);
            Assert.NotNull(Parameter(to).InferredContent);
            Assert.Equal(Parameter(to).InferredContent, Parameter(combined).InferredContent);
            Assert.Equal(Reached(to).OrderBy(t => t.Key, StringComparer.Ordinal), Reached(combined).OrderBy(t => t.Key, StringComparer.Ordinal));
        }
    }

    [Theory]
    [InlineData("SELECT code FROM OPENJSON(@p) WITH (code varchar(5) COLLATE Latin1_General_BIN2 '$.code');")]
    [InlineData("IF @f = 1 SELECT code FROM OPENJSON(@p) WITH (code varchar(5) '$.code');")]
    public void A_read_given_a_collation_or_put_under_an_if_keeps_the_content_without_its_reads(string now)
    {
        const string Before = "SELECT n FROM OPENJSON(@p) WITH (n int '$.n'); SELECT code FROM OPENJSON(@p) WITH (code varchar(5) '$.code');";
        var baseline = Infer(Before);
        var candidate = Infer("SELECT n FROM OPENJSON(@p) WITH (n int '$.n'); " + now);

        foreach (var (from, to) in new[] { (baseline, candidate), (candidate, baseline) })
        {
            var combined = Combined(from, to);
            Assert.NotNull(Parameter(to).InferredContent);
            Assert.Equal(Parameter(to).InferredContent, Parameter(combined).InferredContent);
            Assert.Equal(Field(to, "code") with { Reads = [] }, Field(combined, "code"));
            Assert.Equal(Field(to, "n"), Field(combined, "n"));
        }
    }

    /// <summary>
    /// A strict path of OPENJSON that is certain to run fails on a null, and one under an IF may not run. JSON_QUERY requires the key in both and
    /// returns a null, so whether the key may be null is all the two differ in.
    /// </summary>
    [Fact]
    public void A_strict_read_put_under_an_if_changes_whether_the_key_may_be_null_so_the_content_is_not_kept()
    {
        const string Required = "SELECT JSON_QUERY(@p, 'strict $.address') AS a; ";
        const string Read = "SELECT [key] FROM OPENJSON(@p, 'strict $.address');";
        var baseline = Infer(Required + Read);
        var candidate = Infer(Required + "IF @f = 1 " + Read);
        var (was, now) = (Field(baseline, "address"), Field(candidate, "address"));
        Assert.False(was.Nullable);
        Assert.True(now.Nullable);
        Assert.Equal(was, now with { NullableBecause = [] });

        Assert.Null(Parameter(Combined(baseline, candidate)).InferredContent);
        Assert.Null(Parameter(Combined(candidate, baseline)).InferredContent);
    }

    /// <summary>Whether a value may be null is compared on its own: with all else the same, one side's not being null is a difference.</summary>
    [Fact]
    public void Content_that_differs_only_in_whether_a_key_or_an_item_may_be_null_is_not_kept()
    {
        var document = Infer(Several);
        var names = Reached(document).Keys.ToHashSet();
        var changes = 0;
        foreach (var name in names)
        {
            for (var i = 0; i < document.Types[name].Fields.Count; i++)
            {
                var field = document.Types[name].Fields[i];
                foreach (var stricter in new[] { field with { NullableBecause = [] }, field with { Type = IrTypeTree.MapReasons(field.Type, _ => []) } })
                {
                    if (stricter == field)
                        continue;
                    changes++;
                    var type = document.Types[name] with { Fields = [.. document.Types[name].Fields.Select(f => f == field ? stricter : f)] };
                    var other = document with { Types = document.Types.ToDictionary(t => t.Key, t => t.Key == name ? type : t.Value) };
                    Assert.Null(Parameter(Combined(document, other)).InferredContent);
                    Assert.Null(Parameter(Combined(other, document)).InferredContent);
                }
            }
        }

        Assert.True(changes >= 5, $"{changes}");
        Assert.NotNull(Parameter(Combined(document, document)).InferredContent);
    }
}
