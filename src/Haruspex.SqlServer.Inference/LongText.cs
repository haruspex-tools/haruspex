namespace Haruspex.SqlServer.Inference;

/// <summary>The types of a string that are neither a <c>varchar</c> nor an <c>nvarchar</c>, in the order the server ranks them.</summary>
internal enum LongText
{
    /// <summary>Neither.</summary>
    None,

    /// <summary>A <c>text</c>.</summary>
    Text,

    /// <summary>An <c>ntext</c>.</summary>
    NText,
}
