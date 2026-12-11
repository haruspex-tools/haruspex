namespace Haruspex.Tests.Ir;

/// <summary>
/// A table type's json or vector column, judged as a parameter of its type is: the application sends JSON text, which the
/// database's column must still take. Why: docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md.
/// </summary>
public partial class IrFitTests
{
    private const string JsonLines = "CREATE TYPE shop.lines AS TABLE (id int NOT NULL, attrs json NULL, embedding vector(3) NULL);";

    public static TheoryData<string, string, string?> JsonColumnChanges { get; } = new()
    {
        { "nothing", JsonLines, null },
        { "a vector column of other dimensions", Edit(JsonLines, "vector(3)", "vector(4)"), "number of items changed from exactly 3 to exactly 4" },
        { "a vector column that became NOT NULL", Edit(JsonLines, "vector(3) NULL", "vector(3) NOT NULL"), "became non-null" },
        { "a json column that became NOT NULL", Edit(JsonLines, "attrs json NULL", "attrs json NOT NULL"), "became non-null" },
        { "a json column that became a vector column", Edit(JsonLines, "attrs json", "attrs vector(3)"), "type changed from JSON text to JSON text of an array" },
        { "a vector column that became a string", Edit(JsonLines, "embedding vector(3)", "embedding nvarchar(max)"), "type changed from JSON text of an array of number (float) to string" },

        // Refused though nvarchar(max) takes any text: a json parameter changed to nvarchar(max) is refused as well.
        { "a json column that became a string", Edit(JsonLines, "attrs json", "attrs nvarchar(max)"), "type changed from JSON text to string" },
    };

    [Theory]
    [MemberData(nameof(JsonColumnChanges))]
    public void A_json_or_vector_column_changed_fits_exactly_when_the_json_text_the_application_sends_is_still_taken(string change, string after, string? refused)
    {
        var findings = Fit(Taking(JsonLines), Taking(after));

        if (refused is null)
            Assert.True(findings.Count == 0, $"{change}: {string.Join("; ", findings)}");
        else
            Assert.Contains(refused, Assert.Single(findings), StringComparison.Ordinal);
    }

    [Fact]
    public void A_vector_column_that_became_a_json_column_still_takes_what_the_application_sends()
    {
        // Observed: a json column takes an array, so the text of a vector's array goes on being taken.
        var vector = Edit(JsonLines, "attrs json", "attrs vector(3)");

        Assert.Empty(Fit(Taking(vector), Taking(JsonLines)));
    }
}
