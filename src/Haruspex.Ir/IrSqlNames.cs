namespace Haruspex.Ir;

/// <summary>How the database writes a name the IR holds by its parts.</summary>
internal static class IrSqlNames
{
    /// <summary>A schema and a name, each in brackets, a bracket in either doubled (<c>[sales].[line_list]</c>).</summary>
    public static string Bracketed(string schema, string name) =>
        $"[{schema.Replace("]", "]]", StringComparison.Ordinal)}].[{name.Replace("]", "]]", StringComparison.Ordinal)}]";
}
