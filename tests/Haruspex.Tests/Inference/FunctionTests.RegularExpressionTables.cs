using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference;

namespace Haruspex.Tests.Inference;

public partial class FunctionTests
{
    [Fact]
    public void Regexp_matches_gives_its_fixed_columns_never_null()
    {
        // Regexp_matches_and_regexp_split_to_table_have_fixed_columns_never_null_and_no_rows_for_a_null_argument: a NULL argument
        // gives no rows, so every column is never null, of a nullable column too.
        var doc = Procedure("SELECT m.* FROM dbo.t AS t CROSS APPLY REGEXP_MATCHES(t.ns, N'[0-9]+', 'i') AS m;");
        Assert.Equal(["match_id", "start_position", "end_position", "match_value", "substring_matches"], Fields(doc).Select(f => f.Name));
        Assert.Equal("bigint", Typed(doc, "match_id"));
        Assert.Equal(("1", "9223372036854775807", "REGEXP_MATCHES"), Range(doc, "match_id"));
        Assert.Equal("int", Typed(doc, "start_position"));
        Assert.Equal(("-2147483648", "2147483647", "int"), Range(doc, "start_position"));
        Assert.Equal("int", Typed(doc, "end_position"));
        Assert.Equal("nvarchar(20)", Typed(doc, "match_value"));

        // substring_matches is json: text holding JSON in a row, of a pattern with no group one item, the match.
        Assert.IsType<IrJsonText>(Field(doc, "substring_matches").Type);
        Assert.Empty(Field(doc, "substring_matches").NullableBecause);
    }

    [Theory]
    [InlineData("N'[0-9]+'", "v")]
    [InlineData("N'(?P<letter>[a-z])(?:[0-9])'", "v")]
    [InlineData("N'([a-z])([0-9])'", "vv")]
    [InlineData("N'(a)|(b)'", "nn")]
    [InlineData("N'([a-z])([0-9])?'", "vn")]
    [InlineData("t.ns", "n+")]
    public void Substring_matches_has_an_item_for_each_group_null_only_where_the_group_may_take_no_part(string pattern, string items)
    {
        // Substring_matches_is_an_array_of_value_start_and_length_for_each_group_or_for_the_match_without_one and
        // Substring_matches_gives_null_only_for_a_group_that_may_take_no_part: with no group the one item is the match; a group that
        // always takes part is never null. Items of one kind are an array of that many, of two kinds a tuple; a pattern not read
        // gives at least one item, each of which may be null. Each item is written v (never null) or n (may be null), n+ for an array
        // of at least one.
        var doc = Procedure($"SELECT m.substring_matches FROM dbo.t AS t CROSS APPLY REGEXP_MATCHES(t.s, {pattern}) AS m;");
        var content = Assert.IsType<IrJsonText>(Field(doc, "substring_matches").Type).Content;
        var described = content switch
        {
            IrArray { MaxItems: null } array => Kind(array.Items) + "+",
            IrArray array => string.Concat(Enumerable.Repeat(Kind(array.Items), array.MaxItems.Value)),
            IrTuple tuple => string.Concat(tuple.Items.Select(i => Kind(i.Type))),
            var other => throw new InvalidOperationException($"{other}"),
        };

        Assert.Equal(items, described);
        if (content is IrArray { MinItems: var least, MaxItems: var most })
            Assert.Equal(most ?? 1, least);

        string Kind(IrType item)
        {
            var fields = doc.Types[Assert.IsType<IrRef>(item).Name].Fields;
            Assert.Equal(["value", "start", "length"], fields.Select(f => f.Name));
            Assert.Equal([IrScalarKind.String, IrScalarKind.Number, IrScalarKind.Number], fields.Select(f => Assert.IsType<IrScalar>(f.Type).Kind));
            Assert.All(fields, f => Assert.Equal(IrPresence.Always, f.Presence));
            var nullable = fields.Select(f => f.NullableBecause.Select(r => r.Rule).ToArray()).Distinct(new RulesComparer()).Single();
            return nullable.Length == 0 ? "v" : Assert.Single(nullable) == IrNullRule.OutOfRange ? "n" : "?";
        }
    }

    private sealed class RulesComparer : IEqualityComparer<IrNullRule[]>
    {
        public bool Equals(IrNullRule[]? x, IrNullRule[]? y) => x is not null && y is not null && x.SequenceEqual(y);

        public int GetHashCode(IrNullRule[] obj) => obj.Length;
    }

    [Fact]
    public void For_json_nests_substring_matches_as_its_array()
    {
        // Substring_matches_nests_as_json_in_for_json_and_through_a_json_variable_but_not_through_a_string.
        var doc = Procedure("SELECT m.match_id, m.substring_matches AS s, JSON_QUERY(m.substring_matches) AS q FROM REGEXP_MATCHES(N'a1', N'([a-z])') AS m FOR JSON PATH;");

        foreach (var name in new[] { "s", "q" })
            Assert.Equal((1, 1), (Assert.IsType<IrArray>(Field(doc, name).Type).MinItems, Assert.IsType<IrArray>(Field(doc, name).Type).MaxItems));
    }

    [Theory]
    [InlineData("abc", "")]
    [InlineData("(a)(b)", "++")]
    [InlineData("(a)|(b)", "--")]
    [InlineData("((a)|b)c", "+-")]
    [InlineData("((a)c)?b", "--")]
    [InlineData("(a)+(b){1,2}(c){0,1}(d)*(e)??(f){x", "++----")]
    [InlineData("(?:(a)|x)(b)", "-+")]
    public void A_literal_pattern_s_groups_are_read_as_always_taking_part_only_outside_alternatives_and_optional_parts(string pattern, string always) =>
        Assert.Equal(always, string.Concat(RegexpGroups.Read(pattern)!.Select(a => a ? "+" : "-"))); // Substring_matches_gives_null_only_for_a_group_that_may_take_no_part.

    [Theory]
    [InlineData("abc", 0)]
    [InlineData("(a)(b)", 2)]
    [InlineData("(?P<x>a)(?:b)(?i)(?i-s:c)", 1)]
    [InlineData(@"\((b)\)", 1)]
    [InlineData("[(](b)", 1)]
    [InlineData("[]()](b)", 1)]
    [InlineData(@"[^]()]\((b)", 1)]
    [InlineData("[[:alpha:]](b)", 1)]
    [InlineData("((a)(b))|(c)", 4)]
    [InlineData(@"a\(b", 0)]
    public void A_literal_pattern_s_groups_are_counted_as_the_server_counts_them(string pattern, int groups) =>
        Assert.Equal(groups, RegexpGroups.Count(pattern)); // Substring_matches_has_an_item_for_each_group_of_a_literal_pattern_counted_as_the_server_counts_them.

    [Theory]
    [InlineData("(?<x>a)")]
    [InlineData("(?=a)")]
    [InlineData(@"\Q(a)\E")]
    [InlineData("(a")]
    [InlineData("a)")]
    [InlineData("[a")]
    [InlineData("[[a]]")]
    public void A_pattern_whose_groups_are_not_surely_counted_is_counted_as_not_known(string pattern) =>
        Assert.Null(RegexpGroups.Count(pattern));

    [Theory]
    [InlineData("t.s, ','", "varchar(10)")]
    [InlineData("t.ns, N','", "nvarchar(20)")]
    [InlineData("t.vm, ','", "varchar(max)")]
    [InlineData("t.nm, N',', 'c'", "nvarchar(max)")]
    [InlineData("t.s, N','", "varchar(10)")]
    [InlineData("N'a,b', N','", "nvarchar(3)")]
    public void Regexp_split_to_table_gives_value_of_its_strings_type_and_an_ordinal_from_1(string arguments, string type)
    {
        // Regexp_matches_and_regexp_split_to_table_have_fixed_columns_never_null_and_no_rows_for_a_null_argument: value is the
        // string's own type, whatever the pattern's.
        var doc = Procedure($"SELECT v.* FROM dbo.t AS t CROSS APPLY REGEXP_SPLIT_TO_TABLE({arguments}) AS v;");
        Assert.Equal(["value", "ordinal"], Fields(doc).Select(f => f.Name));
        Assert.Equal(type, Typed(doc, "value"));
        Assert.Equal("bigint", Typed(doc, "ordinal"));
        Assert.Equal(("1", "9223372036854775807", "REGEXP_SPLIT_TO_TABLE"), Range(doc, "ordinal"));
    }

    [Fact]
    public void Over_a_fixed_length_string_the_matched_text_is_unknown_and_the_other_columns_typed()
    {
        // The server describes char(5), a length the values don't have.
        var doc = Procedure("SELECT m.match_id, m.match_value, v.value, v.ordinal FROM dbo.t AS t CROSS APPLY REGEXP_MATCHES(t.c, 'a') AS m CROSS APPLY REGEXP_SPLIT_TO_TABLE(t.nc, N',') AS v;");
        Unknown(doc, "match_value");
        Unknown(doc, "value");
        Assert.Equal("bigint", Typed(doc, "match_id"));
        Assert.Equal("bigint", Typed(doc, "ordinal"));
    }

    [Fact]
    public void Under_outer_apply_every_column_of_a_regular_expression_table_may_be_null()
    {
        // Regexp_matches_and_regexp_split_to_table_number_their_rows_from_1_within_each_call: an outer row with no rows gives NULL in each.
        var doc = Procedure("SELECT m.match_id, m.match_value, v.ordinal, v.value FROM dbo.t AS t OUTER APPLY REGEXP_MATCHES(t.s, 'q') AS m OUTER APPLY REGEXP_SPLIT_TO_TABLE(t.s, ',') AS v;");
        foreach (var name in new[] { "match_id", "match_value", "ordinal", "value" })
            Assert.Contains(IrNullRule.UnmatchedLateralRow, Field(doc, name).NullableBecause.Select(r => r.Rule));
    }

    [Theory]
    [InlineData("SELECT t.id, v.value FROM dbo.t AS t CROSS APPLY REGEXP_SPLIT_TO_TABLE(t.s, ',') AS v WHERE v.ordinal = 1;")]
    [InlineData("SELECT t.id, m.match_value FROM dbo.t AS t CROSS APPLY REGEXP_MATCHES(t.s, 'a') AS m WHERE m.match_id = 1;")]
    [InlineData("SELECT v.value FROM REGEXP_SPLIT_TO_TABLE(N'a,b', N',') AS v WHERE v.ordinal = 1;")]
    [InlineData("SELECT m.match_value FROM REGEXP_MATCHES(N'a,b', N'[a-z]') AS m WHERE m.match_id = 1;")]
    public void A_regular_expression_table_has_no_key_so_one_number_proves_no_single_row(string body)
    {
        // Regexp_matches_and_regexp_split_to_table_number_their_rows_from_1_within_each_call: each outer row's call numbers its own
        // rows from 1, so under APPLY one number picks a row from each. Within one call a number is unique, but no key is claimed
        // (docs/decisions/0157-a-function-claims-what-holds-wherever-its-value-is-read.md), so one call's number proves no single
        // row either.
        var doc = Procedure(body);
        Assert.Equal(IrCardinality.Many, Assert.Single(doc.Objects[0].Results!).Cardinality);
    }

    [Theory]
    [InlineData("REGEXP_MATCHES(t.n, 'a')", "match_id")]
    [InlineData("REGEXP_MATCHES(t.s, t.vm)", "match_id")]
    [InlineData("REGEXP_MATCHES(t.s, 'a', N'i')", "match_id")]
    [InlineData("REGEXP_MATCHES(t.s, 'a', 'x')", "match_id")]
    [InlineData("REGEXP_SPLIT_TO_TABLE(t.s, 'a', 'I')", "ordinal")]
    [InlineData("REGEXP_SPLIT_TO_TABLE(t.s, 'a', 1)", "ordinal")]
    [InlineData("REGEXP_SPLIT_TO_TABLE(t.s)", "ordinal")]
    [InlineData("REGEXP_SPLIT_TO_TABLE(t.s, ',', 'i', 1)", "ordinal")]
    public void A_regular_expression_table_the_server_refuses_is_unknown(string call, string column)
    {
        // Regexp_matches_and_regexp_split_to_table_refuse_what_the_scalar_functions_refuse.
        var doc = Procedure($"SELECT r.{column} AS a FROM dbo.t AS t CROSS APPLY {call} AS r;");
        Unknown(doc, "a");
    }

    [Theory]
    [InlineData(160, false)]
    [InlineData(170, true)]
    public void The_regular_expression_tables_are_unknown_in_a_project_whose_level_is_below_170(int level, bool typed)
    {
        // Regexp_matches_and_regexp_split_to_table_need_compatibility_level_170: below it SQL Server doesn't find either name.
        using var dir = new TempDirectory();
        dir.File("db/tables.sql", Tables);
        dir.File("db/p.sql", "CREATE PROCEDURE dbo.p AS\nSELECT v.ordinal AS a, m.match_id AS b FROM dbo.t AS t CROSS APPLY REGEXP_SPLIT_TO_TABLE(t.s, ',') AS v CROSS APPLY REGEXP_MATCHES(t.s, 'a') AS m;");
        var project = dir.File("db/db.sqlproj", $"""
            <Project Sdk="Microsoft.Build.Sql/2.3.0">
              <PropertyGroup>
                <Name>db</Name>
                <DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP>
                <CompatibilityMode>{level}</CompatibilityMode>
              </PropertyGroup>
            </Project>
            """);
        var loaded = SqlProject.LoadProject(project, []);
        Assert.Empty(loaded.Diagnostics);
        var doc = loaded.Infer(loaded.Procedures).Expected();
        if (typed)
        {
            Assert.Equal("bigint", Typed(doc, "a"));
            Assert.Equal("bigint", Typed(doc, "b"));
        }
        else
        {
            // Below 170 the server doesn't find them (208), so every call fails at the statement and returns nothing (decision 0232).
            Assert.Empty(doc.Objects[0].Results ?? throw new InvalidOperationException("The results are unknown"));
        }
    }
}
