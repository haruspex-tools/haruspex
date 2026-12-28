using System.Text.Json.Nodes;
using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Ir;

/// <summary>
/// The database's collation in the IR (0.49, <see cref="IrSource.Collation"/>): which documents give it, what one that leaves it out says, and what
/// comparing two reports. Why: docs/decisions/0254-a-source-gives-its-collation-where-what-a-caller-sends-is-held-in-it.md.
/// </summary>
public class IrDatabaseCollationTests
{
    private const string Collation = "Latin1_General_100_CI_AS";

    private static IrDocument Inferred(string parameter, string body = "SELECT 1 AS n;", string? collation = Collation)
    {
        using var dir = new TempDirectory();
        dir.File("types.sql", "CREATE TYPE dbo.code FROM varchar(10) NOT NULL;\nGO\nCREATE TYPE dbo.lines AS TABLE (code varchar(10) NOT NULL);");
        dir.File("p.sql", $"CREATE PROCEDURE dbo.p {parameter} AS {body}");
        return SqlProject.Load(dir.Path, collation: collation).Infer([new ObjectName("dbo", "p")]).Expected();
    }

    private static string? Written(IrDocument document) => JsonNode.Parse(IrJsonWriter.Write(document))!["source"]!["collation"]?.GetValue<string>();

    [Theory]
    [InlineData("@a varchar(10)")]
    [InlineData("@a char(3)")]
    [InlineData("@a varchar(max)")]
    [InlineData("@n int, @a VarChar(10)")]
    [InlineData("@a dbo.code")]
    [InlineData("@a varchar(10) OUTPUT")]
    public void A_document_with_a_parameter_held_in_the_database_s_collation_gives_it(string parameter)
    {
        var document = Inferred(parameter);

        Assert.True(IrDatabaseCollation.IsNeeded(document));
        Assert.Equal(Collation, Written(document));
        Assert.Equal("0.49", document.Version);
        Assert.Equal(document, IrJsonReader.Read(IrJsonWriter.Write(document)));
    }

    [Theory]
    [InlineData("SELECT c FROM OPENJSON(@p) WITH (c varchar(3) '$.code');", true)]
    [InlineData("SELECT c FROM OPENJSON(@p) WITH (c dbo.code '$.code');", true)]
    [InlineData("SELECT c FROM OPENJSON(@p) WITH (c varchar(3) '$.outer.inner.code');", true)]
    [InlineData("SELECT c FROM OPENJSON(@p, '$.rows') WITH (c varchar(3) '$.code');", true)]
    [InlineData("SELECT c FROM OPENJSON(@p) WITH (c varchar(3) COLLATE Japanese_CI_AS '$.code');", false)]
    [InlineData("SELECT c FROM OPENJSON(@p) WITH (c nvarchar(3) '$.code');", false)]
    [InlineData("SELECT JSON_VALUE(@p, '$.code') AS c;", false)]
    public void A_document_gives_it_where_a_key_is_read_as_text_held_in_it(string body, bool given)
    {
        var document = Inferred("@p nvarchar(max)", body);

        Assert.Equal(given, IrDatabaseCollation.IsNeeded(document));
        Assert.Equal(given ? Collation : null, Written(document));
    }

    [Theory]
    [InlineData("@a nvarchar(10)")]
    [InlineData("@a int")]
    [InlineData("@a varbinary(10)")]

    // Its column gives its own collation, the database's where it writes none.
    [InlineData("@a dbo.lines READONLY")]
    public void A_document_with_nothing_held_in_it_leaves_it_out_and_keeps_its_label(string parameter)
    {
        var document = Inferred(parameter);

        Assert.False(IrDatabaseCollation.IsNeeded(document));
        Assert.Null(Written(document));
        Assert.Equal("0.46", document.Version);
        Assert.Equal(Inferred(parameter, collation: null).Source, document.Source);
    }

    [Fact]
    public void A_collation_not_known_is_left_out_where_it_is_needed()
    {
        var document = Inferred("@a varchar(10)", collation: null);

        Assert.True(IrDatabaseCollation.IsNeeded(document));
        Assert.Null(Written(document));
        Assert.Equal("0.46", document.Version);
    }

    [Theory]
    [InlineData("@a varchar(10)", Collation, "@a varchar(10)", "Japanese_CI_AS", "source.collation: changed from Latin1_General_100_CI_AS to Japanese_CI_AS")]
    [InlineData("@a varchar(10)", Collation, "@a varchar(10)", null, "source.collation: changed from Latin1_General_100_CI_AS to one not known")]
    [InlineData("@a varchar(10)", null, "@a varchar(10)", Collation, "source.collation: changed from one not known to Latin1_General_100_CI_AS")]
    [InlineData("@a varchar(10)", Collation, "@a varchar(10)", "latin1_general_100_ci_as", null)]
    [InlineData("@a varchar(10)", null, "@a varchar(10)", null, null)]

    // One document has no need of it, so its absence there is no change: the parameter's type is.
    [InlineData("@a nvarchar(10)", Collation, "@a varchar(10)", Collation, null)]
    [InlineData("@a varchar(10)", Collation, "@a nvarchar(10)", Collation, null)]
    [InlineData("@a nvarchar(10)", Collation, "@a varchar(10)", "Japanese_CI_AS", null)]
    public void A_comparison_reports_it_changing_where_both_documents_need_it(string before, string? was, string after, string? now, string? change) =>
        Assert.Equal(
            change is null ? [] : [change],
            IrComparison.Compare(Inferred(before, collation: was), Inferred(after, collation: now)).Where(c => c.Kind == IrChangeKind.CollationChanged).Select(c => c.ToString().Trim(' ', ':')));

    [Fact]
    public void A_baseline_gives_its_own()
    {
        var document = Inferred("@a varchar(10)");
        IrDocument Beside(string? collation) => document with { Source = document.Source with { Baseline = new IrSource("tsql") { Collation = collation } } };

        Assert.Equal(Beside("Japanese_CI_AS"), IrJsonReader.Read(IrJsonWriter.Write(Beside("Japanese_CI_AS"))));
        Assert.Equal(
            ["source.baseline.collation: changed from Japanese_CI_AS to one not known"],
            IrComparison.Compare(Beside("Japanese_CI_AS"), Beside(null)).Select(c => c.ToString().Trim(' ', ':')));
    }

    [Theory]
    [InlineData(false, "$.source.collation")]
    [InlineData(true, "$.source.baseline.collation")]
    public void One_in_a_document_labelled_before_0_49_is_refused_where_it_is_given(bool baseline, string path)
    {
        var plain = Inferred("@a varchar(10)", collation: null);
        var given = plain.Source with { Collation = Collation };
        var json = JsonNode.Parse(IrJsonWriter.Write(plain with { Source = baseline ? plain.Source with { Baseline = given } : given }))!.AsObject(); // Never null: the writer writes an object.
        json["irVersion"] = "0.46";

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal(path, e.Path);
    }

    [Fact]
    public void An_empty_one_is_refused_and_can_t_be_made()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(Inferred("@a varchar(10)")))!.AsObject(); // Never null: the writer writes an object.
        json["source"]!["collation"] = "";

        Assert.Equal("$.source.collation", Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString())).Path);
        Assert.Throws<ArgumentException>(() => new IrSource("tsql") { Collation = "" });
    }
}
