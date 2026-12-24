using System.Text.RegularExpressions;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// What a shrunk case is but for its names and its literals: its procedure's body, with each literal, alias and table replaced by a
/// mark and each column and parameter by its declared type. A parameter the body doesn't read is no part of it, since the shrinker
/// leaves those there. A finding is a known case only when it breaks the same claim and has the same shape. The claim alone would
/// not do: two causes can break one claim, and the second would hide behind the first.
/// </summary>
internal static partial class CaseShape
{
    public static string Of(string script)
    {
        // The generator writes keywords and functions in capitals, and types and names in small letters.
        script = script.ReplaceLineEndings("\n");
        var types = ColumnLine().Matches(script).GroupBy(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => string.Join('/', g.Distinct(StringComparer.Ordinal)), StringComparer.Ordinal);
        var start = script.IndexOf("CREATE PROCEDURE", StringComparison.Ordinal);
        var end = script.LastIndexOf("\nGO", StringComparison.Ordinal);
        var procedure = start < 0 ? script : end > start ? script[start..end] : script[start..];

        // The body alone, with the type of each parameter it reads.
        if (Header().Match(procedure) is { Success: true } header)
        {
            foreach (Match parameter in ParameterLine().Matches(header.Value))
                types[parameter.Groups[1].Value] = parameter.Groups[2].Value;
            procedure = procedure[header.Length..];
        }

        procedure = Literal().Replace(procedure, m => m.Value[0] is 'N' ? "N''" : m.Value[0] is '\'' ? "''" : m.Value.StartsWith("0x", StringComparison.Ordinal) ? "0x" : "0");
        procedure = Name().Replace(procedure, m =>
        {
            var last = m.Groups[2].Success ? m.Groups[2].Value : m.Value[0] is '@' ? m.Value : m.Groups[1].Value;
            return types.TryGetValue(last, out var type) ? $"<{type}>" : !m.Groups[2].Success && IsType(last) ? last : "_";
        });
        return Space().Replace(procedure, " ").Trim();
    }

    private static bool IsType(string word) => word is
        "int" or "bigint" or "smallint" or "tinyint" or "bit" or "decimal" or "numeric" or "money" or "smallmoney" or "float" or "real"
        or "char" or "varchar" or "nchar" or "nvarchar" or "binary" or "varbinary" or "max" or "date" or "time" or "datetime"
        or "smalldatetime" or "datetime2" or "datetimeoffset" or "uniqueidentifier" or "json" or "xml";

    [GeneratedRegex(@"^\s+([a-z_][a-z0-9_]*)\s+([a-z][a-z0-9]*(?:\([^)]*\))?)", RegexOptions.Multiline)]
    private static partial Regex ColumnLine();

    [GeneratedRegex(@"N?'(?:[^']|'')*'|\b0x[0-9A-Fa-f]*\b|(?<![\w@])\$?\d+(?:\.\d*)?(?:[eE][+-]?\d+)?(?!\w)")]
    private static partial Regex Literal();

    [GeneratedRegex(@"\ACREATE PROCEDURE .*?^AS$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex Header();

    [GeneratedRegex(@"^\s+(@\w+)\s+([a-z][a-z0-9]*(?:\([^)]*\))?)", RegexOptions.Multiline)]
    private static partial Regex ParameterLine();

    // A column through its alias, a table through its schema, a parameter, or a name alone.
    [GeneratedRegex(@"@?\b([a-z_][a-z0-9_]*)(?:\.([a-z_][a-z0-9_]*))?\b")]
    private static partial Regex Name();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();
}
