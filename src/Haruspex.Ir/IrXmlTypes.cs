namespace Haruspex.Ir;

/// <summary>
/// What an <c>xml</c> scalar's SQL type says, as the IR spells it: <c>xml</c> untyped, <c>xml(shop.order_schema)</c> typed by a
/// collection whose instances may be fragments, <c>xml(DOCUMENT shop.order_schema)</c> by one whose instances are each one document.
/// </summary>
internal static class IrXmlTypes
{
    private const string Document = "DOCUMENT ";

    /// <summary>The collection a typed <c>xml</c> names, as written in it (<c>shop.order_schema</c>); null for untyped <c>xml</c> or any other text.</summary>
    public static string? Collection(string? sql)
    {
        if (sql is null || !sql.StartsWith("xml(", StringComparison.OrdinalIgnoreCase) || !sql.EndsWith(')'))
            return null;
        var inside = sql["xml(".Length..^1];
        return inside.StartsWith(Document, StringComparison.OrdinalIgnoreCase) ? inside[Document.Length..] : inside;
    }

    /// <summary>Whether a typed <c>xml</c> takes only a whole document (<c>DOCUMENT</c>), not content of several top-level nodes.</summary>
    public static bool IsDocument(string? sql) =>
        sql is not null && Collection(sql) is not null && sql["xml(".Length..].StartsWith(Document, StringComparison.OrdinalIgnoreCase);
}
