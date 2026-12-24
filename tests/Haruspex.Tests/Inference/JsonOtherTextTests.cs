using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A JSON path or key written without <c>N</c> is converted to the database's code page before it is read, so one that code page may
/// not hold isn't read as written, and what it finds or names is unknown, saying to write <c>N'…'</c>. Observed in the differential
/// tests' <c>JsonTracingObservationTests</c>.
/// </summary>
public class JsonOtherTextTests
{
    private const string Western = "SQL_Latin1_General_CP1_CI_AS";

    private const string Built = "DECLARE @d nvarchar(max) = (SELECT 1 AS [Ω.a], N'x' AS [O.a], 2 AS [é.a] FOR JSON PATH, WITHOUT_ARRAY_WRAPPER); ";

    private static IrDocument Under(string? collation, string body, string parameters = "") =>
        InferProcedure.InferUnder(collation, "dbo.p", ("p.sql", $"CREATE PROCEDURE dbo.p {parameters} AS\n{body}"));

    /// <summary>Why column <c>v</c> is unknown.</summary>
    private static string Why(IrDocument doc) => Assert.Single(doc.Unknowns, u => u.Reason == IrUnknownReason.JsonShapeUnknown && u.Path.EndsWith(".v", StringComparison.Ordinal)).Detail;

    [Theory]
    [InlineData(Western, "Ω", true)]
    [InlineData(null, "é", true)]
    [InlineData(null, "Ω", true)]
    [InlineData(Western, "é", false)]
    [InlineData("Greek_CI_AS", "Ω", false)]
    [InlineData("Greek_CI_AS", "é", true)]
    [InlineData(null, "O", false)]
    public void A_path_or_key_without_n_is_read_only_where_the_databases_code_page_holds_it(string? collation, string key, bool other)
    {
        var query = $"{Built}SELECT JSON_QUERY(@d, '$.\"{key}\"') AS v;";
        var constructed = $"SELECT JSON_OBJECT('{key}': 1) AS v;";
        var modified = $"SELECT JSON_MODIFY(JSON_OBJECT('b': 1), '$.\"{key}\"', 2) AS v;";

        // A literal without N outside ASCII isn't typed, so JSON_MODIFY's path is unknown even where the code page holds it.
        foreach (var body in new[] { query, constructed, modified })
        {
            if (other)
                Assert.Contains("write N'", Why(Under(collation, body)), StringComparison.Ordinal);
            else if (body != modified || key == "O")
                Assert.Empty(Under(collation, body).Unknowns);
            Assert.Empty(Under(collation, body.Replace("'$.", "N'$.", StringComparison.Ordinal).Replace($"('{key}'", $"(N'{key}'", StringComparison.Ordinal)).Unknowns);
        }
    }

    [Fact]
    public void Json_value_and_openjson_at_such_a_path_keep_only_what_holds_of_any_path()
    {
        // JSON_VALUE of a number written by FOR JSON is its text, and of 'x' a string of the literal's length: neither is claimed.
        const string value = Built + "SELECT JSON_VALUE(@d, {0}'$.\"O\".a') AS v, JSON_VALUE(@d, {0}'$.\"Ω\".a') AS w;";
        var written = Field(Under(Western, value.Replace("{0}", "N", StringComparison.Ordinal)), "v").Type;
        var other = Under(Western, value.Replace("{0}", "", StringComparison.Ordinal));

        Assert.Equal(written, Field(other, "v").Type);
        Assert.Equal(4000, Assert.IsType<IrScalar>(Field(other, "w").Type).Facets?.Length?.Value);

        const string open = Built + "SELECT o.[key] AS v FROM OPENJSON(@d, {0}'$.\"Ω\"') AS o;";
        Assert.Equal(["a"], Assert.IsType<IrScalar>(Field(Under(Western, open.Replace("{0}", "N", StringComparison.Ordinal)), "v").Type).Facets?.Values?.Items.Select(i => i.Text));
        Assert.Null(Assert.IsType<IrScalar>(Field(Under(Western, open.Replace("{0}", "", StringComparison.Ordinal)), "v").Type).Facets?.Values);
    }

    [Theory]
    [InlineData("SELECT JSON_VALUE(@p, {0}'$.\"Ω\"') AS v;")]
    [InlineData("SELECT JSON_QUERY(@p, {0}'$.\"Ω\"') AS v;")]
    [InlineData("SELECT o.a FROM OPENJSON(@p, {0}'$.\"Ω\"') WITH (a int) AS o;")]
    public void A_parameter_read_at_such_a_path_is_not_inferred(string body)
    {
        var other = Under(Western, body.Replace("{0}", "", StringComparison.Ordinal), "@p nvarchar(max)");
        var parameter = Assert.Single(other.Objects.Single(o => o.Id == "dbo.p").Parameters);

        Assert.Null(parameter.InferredContent);
        Assert.Equal(IrNotInferredBecause.PathNotRead, parameter.ContentNotInferred?.Because);
        Assert.Contains("write N'$.", parameter.ContentNotInferred?.Detail, StringComparison.Ordinal);
        Assert.NotNull(Assert.Single(Under(Western, body.Replace("{0}", "N", StringComparison.Ordinal), "@p nvarchar(max)").Objects.Single(o => o.Id == "dbo.p").Parameters).InferredContent);
    }

    [Theory]
    [InlineData("JSON_VALUE")]
    [InlineData("JSON_QUERY")]
    public void A_path_under_collate_is_read_only_where_it_is_ascii_whatever_the_databases_code_page(string function)
    {
        // Under 1252 the server reads '$."é"' COLLATE Cyrillic_General_100_CI_AS as $."e", though the database's code page holds é.
        IrParameter Read(string path) => Assert.Single(Under(Western, $"SELECT {function}(@p, {path}) AS v;", "@p nvarchar(max)").Objects.Single(o => o.Id == "dbo.p").Parameters);

        Assert.Equal(IrNotInferredBecause.PathNotRead, Read("'$.\"é\"' COLLATE Cyrillic_General_100_CI_AS").ContentNotInferred?.Because);
        Assert.NotNull(Read("'$.\"é\"'").InferredContent);
        Assert.NotNull(Read("'$.\"e\"' COLLATE Cyrillic_General_100_CI_AS").InferredContent);
    }

    [Fact]
    public void A_path_in_with_a_root_and_a_columns_name_keep_their_text()
    {
        Assert.NotNull(Assert.Single(Under(Western, "SELECT o.a FROM OPENJSON(@p) WITH (a int '$.\"Ω\"') AS o;", "@p nvarchar(max)").Objects.Single(o => o.Id == "dbo.p").Parameters).InferredContent);

        var doc = Under(Western, "SELECT 1 AS 'Ω' FOR JSON PATH, ROOT('Ā');");
        Assert.Empty(doc.Unknowns);
        Assert.Contains(doc.Types.Values, t => t.Fields.Any(f => f.Name == "Ā"));
        Assert.Contains(doc.Types.Values, t => t.Fields.Any(f => f.Name == "Ω"));
    }
}
