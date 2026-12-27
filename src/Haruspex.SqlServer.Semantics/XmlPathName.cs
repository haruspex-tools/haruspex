namespace Haruspex.SqlServer.Semantics;

/// <summary>What the next column's name means to the element <c>FOR XML PATH</c> writes a row as (<see cref="XmlPathElements"/>).</summary>
public enum XmlPathName
{
    /// <summary>It fits the columns before it.</summary>
    Fits,

    /// <summary>It is an attribute of an element that has content already (6852).</summary>
    AttributeAfterContent,

    /// <summary>It is an attribute its element has already (6810).</summary>
    AttributeTwice,

    /// <summary>It isn't a path read here, such as <c>a//b</c> or a name with a prefix, which SQL Server may refuse for itself.</summary>
    NotRead,
}
