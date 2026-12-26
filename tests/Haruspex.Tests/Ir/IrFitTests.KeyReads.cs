using Haruspex.Collections;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Ir;

/// <summary>
/// A key of a parameter's JSON whose kind is what it was, and the type that reads it another: refused with a value the baseline kept and
/// the procedure now loses or fails on, a warning where none is known, and nothing where the type is proved to keep as much
/// (docs/decisions/0185-a-baseline-s-json-content-is-judged-by-a-witness.md). <c>BaselineFitTests.Content</c> sends the witnesses to a server.
/// </summary>
public partial class IrFitTests
{
    private static IrDocument Reading(string columns, string? select = null) =>
        Crate($"CREATE PROCEDURE crate.read_key @j nvarchar(max) AS SELECT {select ?? "*"} FROM OPENJSON(@j) WITH ({columns});");

    private static IrDocument Body(string body) => Crate($"CREATE PROCEDURE crate.read_key @j nvarchar(max) AS {body}");

    /// <summary>The findings at the key <c>v</c> of one object, not of a list of them, each as its verdict and why.</summary>
    private static List<string> AtKey(IrDocument was, IrDocument now) =>
        [.. IrFit.Of(was, now, new IrFitOptions { Content = true, BaselineInferred = true, CodePage = CollationCatalogue.CodePage })
            .Where(f => f.Change.Path == "parameters[\"@j\"]<json>.v").Select(f => $"{(f.Verdict == IrFitVerdict.Refused ? "refused" : "warned")}: {f.Why}")];

    [Theory]
    [InlineData("datetime2(7)", "datetime2(0)", "{\"v\":\"2024-01-31T10:20:30.1234567\"}")]
    [InlineData("datetime2(3)", "datetime2(0)", "{\"v\":\"2024-01-31T10:20:30.123\"}")]
    [InlineData("time(7)", "time(0)", "{\"v\":\"10:20:30.1234567\"}")]
    [InlineData("date", "datetime", "{\"v\":\"0001-01-01\"}")]
    [InlineData("varbinary(50)", "varbinary(4)", "{\"v\":\"AAAAAAA=\"}")]
    [InlineData("bigint", "float", "{\"v\":\"9007199254740993\"}")]
    [InlineData("varchar(50)", "bit", "{\"v\":-1}")]
    [InlineData("nvarchar(50)", "int", "{\"v\":0.5}")]
    [InlineData("int", "varchar(3)", "{\"v\":\"0001\"}")]
    public void A_key_read_into_a_type_that_keeps_less_is_refused_with_a_value_it_loses(string was, string now, string witness) =>
        Assert.Contains(AtKey(Reading($"v {was}"), Reading($"v {now}")), f => f.StartsWith($"refused: the application may send {witness}, which", StringComparison.Ordinal));

    [Theory]
    [InlineData("int", "bigint")]
    [InlineData("int", "nvarchar(max)")]
    [InlineData("decimal(9,2)", "decimal(18,4)")]
    [InlineData("date", "datetime2(0)")]
    [InlineData("datetime2(3)", "datetimeoffset(7)")]
    [InlineData("varchar(20)", "nvarchar(50)")]
    [InlineData("varbinary(4)", "varbinary(50)")]
    [InlineData("int", "int")]
    public void A_key_read_into_a_type_that_keeps_as_much_fits(string was, string now) =>
        Assert.Empty(AtKey(Reading($"v {was}"), Reading($"v {now}")));

    [Fact]
    public void Text_no_number_is_written_as_is_a_warning_that_names_it()
    {
        var finding = Assert.Single(AtKey(Reading("v int"), Reading("v decimal(10,0)")));

        Assert.StartsWith("warned: ", finding, StringComparison.Ordinal);
        Assert.Contains("a call that sends {\"v\":\"\"} fails now", finding, StringComparison.Ordinal);
    }

    [Fact]
    public void A_read_that_becomes_certain_and_fails_on_what_another_kept_is_refused()
    {
        const string Text = "SELECT v FROM OPENJSON(@j) WITH (v varchar(50) '$.v');";
        const string Whole = " SELECT v FROM OPENJSON(@j) WITH (v bit '$.v');";

        // A bit takes the kinds of value the text does, so that only the reads say what changed.
        var was = Body($"{Text} IF @@SPID > 60{Whole}");

        Assert.Empty(AtKey(was, was));
        Assert.StartsWith("refused: the application may send {\"v\":\"x\"}", Assert.Single(AtKey(was, Body(Text + Whole))), StringComparison.Ordinal);
        Assert.Empty(AtKey(Body(Text + Whole), was));
    }

    [Fact]
    public void A_read_dropped_is_refused_where_no_other_keeps_what_it_kept()
    {
        const string Short = "SELECT v FROM OPENJSON(@j) WITH (v varchar(3) '$.v');";
        const string Long = " SELECT v FROM OPENJSON(@j) WITH (v varchar(50) '$.v');";

        Assert.Contains(AtKey(Body(Short + Long), Body(Short)), f => f.StartsWith("refused: ", StringComparison.Ordinal));
        Assert.Empty(AtKey(Body(Short + Long), Body(Long)));

        // The bit takes the kinds of value the text does, so that only the reads say that the text is gone.
        const string Bit = " IF @@SPID > 60 SELECT v FROM OPENJSON(@j) WITH (v bit '$.v');";
        Assert.StartsWith("refused: the application may send {\"v\":-1}", Assert.Single(AtKey(Body(Long + Bit), Body(Bit))), StringComparison.Ordinal);
    }

    [Fact]
    public void A_shorter_read_added_beside_one_that_keeps_the_value_is_a_warning()
    {
        const string Long = "SELECT v FROM OPENJSON(@j) WITH (v varchar(50) '$.v');";

        var finding = Assert.Single(AtKey(Body(Long), Body(Long + " SELECT v FROM OPENJSON(@j) WITH (v varchar(3) '$.v');")));

        Assert.StartsWith("warned: ", finding, StringComparison.Ordinal);
        Assert.Contains("one read of it may change or fail on {\"v\":32768}, which another still keeps", finding, StringComparison.Ordinal);
    }

    [Fact]
    public void A_list_given_on_one_side_alone_is_undecided_and_on_neither_says_nothing()
    {
        var given = Reading("v int");
        var left = given with { Types = given.Types.ToEquatableMap(t => t.Key, t => t.Value with { Fields = [.. t.Value.Fields.Select(f => f with { Reads = [] })] }) };

        Assert.Contains("doesn't say which type read the key in the baseline", Assert.Single(AtKey(left, given)), StringComparison.Ordinal);
        Assert.Contains("doesn't say which type reads the key now", Assert.Single(AtKey(given, left)), StringComparison.Ordinal);
        Assert.Empty(AtKey(left, left));
    }

    [Theory]
    [InlineData("Latin1_General_CI_AS", "Latin1_General_BIN2", 20, null)]
    [InlineData("Latin1_General_CI_AS", "latin1_general_ci_as", 20, null)]
    [InlineData("Latin1_General_CI_AS", "Japanese_CI_AS", 20, "refused: a character outside it is changed")]
    [InlineData("Latin1_General_CI_AS", "Latin1_General_100_CI_AS_SC_UTF8", 20, "refused: a character past ASCII may be cut")]
    [InlineData("Latin1_General_CI_AS", "Latin1_General_100_CI_AS_SC_UTF8", 0, null)]
    [InlineData("Latin1_General_CI_AS", null, 20, "ignored: it isn't known")]
    [InlineData(null, "Latin1_General_CI_AS", 0, "ignored: it isn't known")]
    [InlineData(null, null, 20, null)]
    public void A_database_s_changed_collation_is_judged_once_by_what_its_code_page_holds(string? was, string? now, int length, string? verdict)
    {
        var type = length == 0 ? "varchar(max)" : $"varchar({length})";
        foreach (var procedure in new[] { $"@v {type} AS SELECT @v AS v;", $"@j nvarchar(max) AS SELECT v FROM OPENJSON(@j) WITH (v {type} '$.v');" })
        {
            var document = Crate($"CREATE PROCEDURE crate.read_key {procedure}");
            IrDocument In(string? collation) => document with { Source = document.Source with { Collation = collation } };

            var findings = IrFit.Of(In(was), In(now), new IrFitOptions { Content = true, BaselineInferred = true, CodePage = CollationCatalogue.CodePage });

            Assert.Equal(was is null && now is null, IrFit.IsCollationUnknown(In(was), In(now)));
            if (verdict is null)
            {
                Assert.Empty(findings);
                continue;
            }

            var finding = Assert.Single(findings);
            Assert.Equal(("", "source.collation"), (finding.Change.Object, finding.Change.Path));
            Assert.StartsWith(verdict.Split(':')[0], finding.ToString(), StringComparison.Ordinal);
            Assert.Contains("1 procedure (crate.read_key): ", finding.Why, StringComparison.Ordinal);
            Assert.Contains(verdict.Split(": ")[1], finding.Why, StringComparison.Ordinal);
        }
    }

    /// <summary>Text in a <c>varchar</c> parameter has lost what the database's code page lacks, and not what another column's does.</summary>
    [Theory]
    [InlineData("varchar(max)", "Latin1_General_BIN2", true)]
    [InlineData("varchar(max)", "Japanese_CI_AS", false)]
    [InlineData("nvarchar(max)", "Latin1_General_BIN2", false)]
    public void Unicode_text_now_read_into_a_code_page_fits_only_where_the_parameter_holds_the_same_one(string parameter, string collation, bool fits)
    {
        IrDocument In(string column)
        {
            var read = Crate($"CREATE PROCEDURE crate.read_key @j {parameter} AS SELECT v FROM OPENJSON(@j) WITH (v {column} '$.v');");
            return read with { Source = read.Source with { Collation = "Latin1_General_CI_AS" } };
        }

        Assert.Equal(fits, IrFit.Of(In("nvarchar(max)"), In($"varchar(max) COLLATE {collation}"), new IrFitOptions { Content = true, BaselineInferred = true, CodePage = CollationCatalogue.CodePage }).Count == 0);
    }

    /// <summary>A strict <c>JSON_VALUE</c> fails on text past 4,000 characters, so no call that sent some is shown to have worked.</summary>
    [Fact]
    public void Text_a_strict_json_value_failed_on_shows_no_loss()
    {
        const string Strict = "SELECT JSON_VALUE(@j, 'strict $.v') AS v;";

        // The int keeps the key's type as it was, so that only its reads say what changed.
        const string Number = " IF @@SPID > 60 SELECT v FROM OPENJSON(@j) WITH (v int '$.v');";
        static string Column(string length) => $" SELECT v FROM OPENJSON(@j) WITH (v nvarchar({length}) '$.v');";

        var findings = AtKey(Body(Strict + Number + Column("max")), Body(Strict + Number + Column("4000")));

        Assert.StartsWith("warned: ", Assert.Single(findings), StringComparison.Ordinal);
    }

    [Fact]
    public void A_column_s_own_collation_of_another_code_page_is_a_warning()
    {
        static IrDocument In(string collation) => Reading($"v varchar(20) COLLATE {collation} '$.v'");

        Assert.StartsWith("warned: ", Assert.Single(AtKey(In("Latin1_General_CI_AS"), In("Japanese_CI_AS"))), StringComparison.Ordinal);
        Assert.Empty(AtKey(In("Latin1_General_CI_AS"), In("Latin1_General_BIN2")));
    }
}
