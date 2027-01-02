using System.Text.RegularExpressions;

namespace Haruspex.Tests.Workflows;

/// <summary>
/// CI runs the differential tests in parts (<c>.github/workflows/ci.yml</c>), and between them the parts run every test once: each
/// part but the last runs the classes its list names, and the last runs every class no list names. Every part runs on each version
/// of SQL Server the tests know.
/// </summary>
public partial class DifferentialPartsTests
{
    private static readonly string Job = WorkflowText.Jobs(File.ReadAllText(Path.Combine(RepositoryPaths.Root, ".github", "workflows", "ci.yml")))["differential"];

    /// <summary>The classes of each part that has a list, by the part's number.</summary>
    private static readonly Dictionary<int, string[]> Listed = PartList().Matches(Job).ToDictionary(
        m => int.Parse(m.Groups["part"].Value, System.Globalization.CultureInfo.InvariantCulture),
        m => m.Groups["classes"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public void Each_listed_class_is_a_class_of_the_differential_tests_and_is_listed_once()
    {
        var classes = Directory.EnumerateFiles(Path.Combine(RepositoryPaths.Root, "tests", "Haruspex.DifferentialTests"), "*.cs")
            .Select(File.ReadAllText)
            .Where(text => text.Contains("\nnamespace Haruspex.DifferentialTests;", StringComparison.Ordinal))
            .SelectMany(text => TestClass().Matches(text).Select(m => $"Haruspex.DifferentialTests.{m.Groups["name"].Value}"))
            .ToHashSet(StringComparer.Ordinal);
        var listed = Listed.Values.SelectMany(l => l).ToList();

        Assert.NotEmpty(listed);
        Assert.Empty(listed.Except(classes));
        Assert.Equal(listed.Distinct(), listed);
    }

    [Fact]
    public void The_last_part_runs_every_class_that_no_other_part_lists()
    {
        Assert.Equal([1, 2], Listed.Keys.Order());
        Assert.Contains("\n        part: [1, 2, 3]\n", Job, StringComparison.Ordinal);
        Assert.Contains("\n    name: Differential tests (SQL Server ${{ matrix.server }}, ${{ matrix.part }} of 3)\n", "\n" + Job, StringComparison.Ordinal);
        Assert.Equal(["      PART: ${{ matrix.part }}"], Job.Split('\n').Where(l => l.TrimStart().StartsWith("PART:", StringComparison.Ordinal)));
        Assert.DoesNotContain("continue-on-error", Job, StringComparison.Ordinal);

        // The job's last step, whole: a line of it that changes may leave tests out, or their failures unseen.
        Assert.EndsWith(
            """

                  - run: |
                      read -ra first <<< "$PART_1"
                      read -ra second <<< "$PART_2"
                      classes=(--filter-not-class "${first[@]}" "${second[@]}")
                      if [ "$PART" = 1 ]; then classes=(--filter-class "${first[@]}"); fi
                      if [ "$PART" = 2 ]; then classes=(--filter-class "${second[@]}"); fi
                      dotnet test --no-build --configuration Release --output Detailed \
                        --project tests/Haruspex.DifferentialTests/Haruspex.DifferentialTests.csproj "${classes[@]}"
            """.ReplaceLineEndings("\n"),
            Job.TrimEnd(),
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Without the variable a container is of 2025, so a job named for 2022 would pass and say nothing of it; and without a server every
    /// test would be skipped, which passes unless the server is required.
    /// </summary>
    [Fact]
    public void Each_part_runs_on_sql_server_2025_and_2022_and_fails_without_its_server()
    {
        Assert.Contains("\n      matrix:\n        server: [2025, 2022]\n        part: [1, 2, 3]\n    runs-on:", Job, StringComparison.Ordinal);
        Assert.Equal(
            ["      HARUSPEX_REQUIRE_SQLSERVER: \"1\"", "      HARUSPEX_TEST_SQLSERVER_VERSION: ${{ matrix.server }}"],
            Job.Split('\n').Where(l => l.Contains("SQLSERVER", StringComparison.Ordinal) && !l.TrimStart().StartsWith('#')));
    }

    [GeneratedRegex(@"^      PART_(?<part>\d+): >-\n(?<classes>(?:        \S+\n)+)", RegexOptions.Multiline)]
    private static partial Regex PartList();

    [GeneratedRegex(@"^public (?:sealed )?(?:partial )?class (?<name>\w+Tests)\b", RegexOptions.Multiline)]
    private static partial Regex TestClass();
}
