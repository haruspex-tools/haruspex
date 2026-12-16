using System.Globalization;
using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// A query file's function sends SET ANSI_NULLS ON and SET QUOTED_IDENTIFIER ON before the file's text, so @@ROWCOUNT before the
// file's first statement is 0, not the caller's last count (observed:
// The_options_a_query_file_is_sent_with_decide_its_parse_last_only_for_the_call_and_move_no_line). Whatever is claimed of it there
// must hold for 0 (docs/decisions/0221-a-query-file-s-function-sets-ansi-nulls-and-quoted-identifier.md).
public partial class QueryFileTests
{
    [Fact]
    public void Rowcount_before_the_first_statement_is_claimed_nothing_that_0_breaks()
    {
        var doc = InferQuery.Infer(Shop, "SELECT @@ROWCOUNT AS n, ROWCOUNT_BIG() AS big;");

        foreach (var (name, sql) in new[] { ("n", "int"), ("big", "bigint") })
        {
            var scalar = Assert.IsType<IrScalar>(Field(doc, name).Type);
            Assert.Equal(sql, scalar.Sql);
            Assert.Null(scalar.Facets?.Values);
            if (scalar.Facets?.Min is { } min)
                Assert.True(decimal.Parse(min.Value, CultureInfo.InvariantCulture) <= 0, $"{name} is claimed at least {min.Value}");
        }
    }

    [Theory]
    [InlineData("IF @@ROWCOUNT > 0 SELECT c.name FROM shop.customers AS c;")]
    [InlineData("IF @@ROWCOUNT = 0 SELECT c.name FROM shop.customers AS c;")]
    public void A_set_whose_statement_tests_rowcount_before_any_other_is_one_that_may_not_run(string query)
    {
        // With the options before it, the first never runs and the second always does: neither may be claimed to run, as without
        // them @@ROWCOUNT is the caller's count, which nothing knows.
        var doc = InferQuery.Infer(Shop, query);

        Assert.True(Assert.Single(Results(doc)).MayBeMissing);
    }
}
