namespace Haruspex.Tests.TestSupport;

public class ObservationTestSourceTests
{
    /// <summary>
    /// A class of observation tests of every form, each reading SQL of its own: <c>ONE()</c> to <c>SIX()</c>, in order. Comments and
    /// C# names between them hold functions no test calls.
    /// </summary>
    private const string Planted = """"
        public partial class PlantedObservationTests
        {
            private const string Named = "SELECT FOUR();";
            private const string Unnamed = "SELECT STRAY();";

            [Fact]
            public async Task An_expression() =>
                // Not COMMENTED() either.
                Assert.Null(await One("SELECT ONE();"));

            /// <summary>Beside <c>COMMENTED()</c>.</summary>
            [Theory]
            [InlineData("TWO('$.k[3]')")] // COMMENTED()
            /* COMMENTED() */
            [InlineData("}")]
            public async Task A_block(string call)
            {
                if (call.Length > 0)
                {
                    await Run($"SELECT {call};");
                }
            }

            [Fact, Trait("kind", "x")]
            public void Attributes_in_one_list() => Assert.Equal("""
                SELECT THREE()
            }
                """, STRAY());

            [Fact]
            public Task A_constant_of_the_class() => Run(Named);

            private static string Helper() => "SELECT STRAY();";

            [Fact] public void On_one_line() { Run("SELECT FIVE();"); } [Fact] public void Beside_it() => Run($"SELECT {Helper()}, SIX({Q("x")});");
        }
        """";

    [Fact]
    public void Each_tests_strings_are_its_own_whatever_its_form()
    {
        var tests = ObservationTestSource.In(Planted).ToList();

        Assert.Equal(["An_expression", "A_block", "Attributes_in_one_list", "A_constant_of_the_class", "On_one_line", "Beside_it"], tests.Select(t => t.Name));
        string[] functions = ["ONE(", "TWO(", "THREE(", "FOUR(", "FIVE(", "SIX(", "STRAY(", "COMMENTED("];
        Assert.Equal(
            ["ONE(", "TWO(", "THREE(", "FOUR(", "FIVE(", "SIX("],
            tests.Select(t => string.Join(" ", functions.Where(f => t.Strings.Contains(f, StringComparison.Ordinal)))));
    }

    [Fact]
    public void A_tests_code_has_its_attributes_and_csharp_names_but_no_comment()
    {
        var tests = ObservationTestSource.In(Planted).ToDictionary(t => t.Name, t => t.Code, StringComparer.Ordinal);

        Assert.DoesNotContain(tests.Values, c => c.Contains("COMMENTED", StringComparison.Ordinal));
        Assert.Contains("[InlineData(\"}\")]", tests["A_block"], StringComparison.Ordinal);
        Assert.Contains("STRAY()", tests["Attributes_in_one_list"], StringComparison.Ordinal);
        Assert.Contains("Run(Named)", tests["A_constant_of_the_class"], StringComparison.Ordinal);
    }
}
