using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Type differences of a cause already known and recorded as a bug of its own, which a batch counts apart instead of reporting
/// as findings, so that a new finding stands out. The check still runs: a difference is set aside only when its shape is the
/// known cause's, and every other difference is reported.
/// </summary>
internal static class KnownDifferences
{
    /// <summary>
    /// QM1-a, recorded as a bug of its own: SQL Server folds a <c>CASE</c> or <c>IIF</c> whose condition is a constant, and a
    /// <c>COALESCE</c> whose first argument is one, to the branch that survives, and describes that branch's type alone, where
    /// the IR gives the type of every branch combined. Folding keeps the family of the precedence type, so it changes only the
    /// length and digits, never wider than the IR's, the spelling of numeric and decimal (a literal's is numeric, a column's
    /// decimal, so it follows the branch left), and a varying type to the fixed one of a branch (varchar(12) to char(4)).
    /// </summary>
    public const string Folding = "QM1-a: the server folds a constant CASE, IIF or COALESCE and describes a narrower type";

    /// <summary>The known cause of the difference between the IR's <paramref name="ours"/> and the server's <paramref name="theirs"/>, or null.</summary>
    public static string? Of(string ours, string theirs)
    {
        var (ourName, ourSizes) = Parse(ours);
        var (theirName, theirSizes) = Parse(theirs);
        if (!(ourName == theirName || Folds.Contains((ourName, theirName))) || ourSizes.Length != theirSizes.Length)
            return null;
        if (ourSizes.Zip(theirSizes).Any(p => p.Second > p.First))
            return null;

        // A decimal's whole digits too: decimal(10,0) is not narrower than decimal(10,4), whose whole part is six digits.
        if (IsDecimal(ourName) && ourSizes.Length == 2 && theirSizes[0] - theirSizes[1] > ourSizes[0] - ourSizes[1])
            return null;
        return Folding;
    }

    private static bool IsDecimal(string name) => name is "DECIMAL" or "NUMERIC";

    // The IR's type, then the server's, where folding changes the name. A fixed type in the IR and a varying one from the
    // server was never seen, and is still reported.
    private static readonly HashSet<(string, string)> Folds =
        [("NUMERIC", "DECIMAL"), ("DECIMAL", "NUMERIC"), ("VARCHAR", "CHAR"), ("NVARCHAR", "NCHAR"), ("VARBINARY", "BINARY")];

    /// <summary>
    /// A documented limit (the Inference README's claims, on <c>WITHOUT_ARRAY_WRAPPER</c>): a <c>FOR JSON</c> result without
    /// its array wrapper is claimed as one object even where the query may return several rows, whose text is then several
    /// values, which no parser accepts, so the claim can't be silently wrong.
    /// </summary>
    public const string WithoutArrayWrapper = "documented: FOR JSON WITHOUT_ARRAY_WRAPPER over several rows is several values";

    /// <summary>
    /// The same limit reached through a column: a <c>FOR JSON … WITHOUT_ARRAY_WRAPPER</c> subquery is JSON text, claimed as
    /// one object, and over several rows its text is several objects, which no parser accepts either. The README words the
    /// limit for a query's result; its reason, that the claim can't be silently wrong, holds for the column too.
    /// </summary>
    public const string WithoutArrayWrapperColumn = "documented, through a column: a FOR JSON WITHOUT_ARRAY_WRAPPER subquery over several rows is several values";

    /// <summary>
    /// The known cause of a broken claim, or null: only JSON text that is several values, as a result the IR claims no bound
    /// on the rows of, or as a column's text that is objects separated by commas, two or more, and nothing else.
    /// </summary>
    public static string? Of(Validation.Violation violation, IrObject target)
    {
        if (violation.Claim == "a string holding JSON" && SeveralObjects(violation.Value))
            return WithoutArrayWrapperColumn;
        if (violation.Claim != "valid JSON" || !violation.Value.Contains("is invalid after a single JSON value", StringComparison.Ordinal))
            return null;
        var index = violation.Path.StartsWith("results[", StringComparison.Ordinal) && violation.Path.EndsWith(']')
            && int.TryParse(violation.Path["results[".Length..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : -1;
        return target.Results is { } results && index >= 0 && index < results.Count
            && results[index] is { Encoding: IrEncoding.Json, Cardinality: IrCardinality.Many }
            ? WithoutArrayWrapper
            : null;
    }

    // Whether a violation's value, written as a JSON string and not cut short, holds text that is not JSON but in brackets is
    // an array of two or more objects: what WITHOUT_ARRAY_WRAPPER writes over several rows.
    private static bool SeveralObjects(string value)
    {
        try
        {
            if (JsonNode.Parse(value) is not JsonValue quoted || !quoted.TryGetValue<string>(out var text))
                return false;
            try
            {
                JsonNode.Parse(text);
                return false;
            }
            catch (JsonException)
            {
            }

            return JsonNode.Parse("[" + text + "]") is JsonArray { Count: >= 2 } items && items.All(i => i is JsonObject);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>A type's name and the numbers in its parentheses, with <c>max</c> as the largest.</summary>
    private static (string Name, long[] Sizes) Parse(string type)
    {
        var open = type.IndexOf('(', StringComparison.Ordinal);
        if (open < 0)
            return (type.Trim().ToUpperInvariant(), []);
        var name = type[..open].Trim().ToUpperInvariant();
        var sizes = type[(open + 1)..].TrimEnd(')').Split(',')
            .Select(s => s.Trim() is var t && t.Equals("max", StringComparison.OrdinalIgnoreCase) ? long.MaxValue : long.Parse(t, CultureInfo.InvariantCulture))
            .ToArray();
        return (name, sizes);
    }
}
