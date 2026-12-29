using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haruspex.DifferentialTests.Validation;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Broken claims that the documentation gives as limits, which a batch counts apart instead of reporting as findings, so that a
/// new finding stands out. The check still runs: a claim is set aside only when its shape is the limit's, and every other is
/// reported. It is set aside only where haruspex warns of it too, by HAR2111 (decision 0240): several objects that no warning
/// speaks of are a finding. The warning is looked for in the whole procedure, not at the query. A bug is never set aside here:
/// it is a case in <c>cases/</c> (README.md), replayed by the suite.
/// </summary>
internal static class KnownDifferences
{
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
    /// on the rows of, or as a column's text that is objects separated by commas, two or more, and nothing else. A set that fits none
    /// of its several types has a known cause when all it breaks of one of them has: that is the type of the statement it came from.
    /// </summary>
    public static string? Of(Violation violation, Inferred inferred)
    {
        if (!inferred.SeveralObjects || inferred.Object is not { } target)
            return null;
        return OfOne(violation, target)
            ?? violation.OfOtherTypes.Select(o => o.Select(v => OfOne(v, target)).ToList()).FirstOrDefault(o => !o.Contains(null))?[0];
    }

    private static string? OfOne(Violation violation, IrObject target)
    {
        if (violation.Claim == "a string holding JSON" && SeveralObjects(violation.Text ?? Quoted(violation.Value)))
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

    // The text a value written as a JSON string holds, or null.
    private static string? Quoted(string value)
    {
        try
        {
            return JsonNode.Parse(JsonText.WithoutHalves(value)) is JsonValue quoted && quoted.TryGetValue<string>(out var text) ? text : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Whether a text is not JSON but in brackets is an array of two or more objects: what WITHOUT_ARRAY_WRAPPER writes over
    // several rows.
    private static bool SeveralObjects(string? text)
    {
        if (text is null)
            return false;
        text = JsonText.WithoutHalves(text);
        try
        {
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
}
