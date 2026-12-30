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

    /// <summary>It has a step with nothing in it, <c>/a</c> or <c>a//b</c> (6849).</summary>
    EmptyStep,

    /// <summary>It has a step that is no XML name, <c>a b</c> or <c>@a/b</c> (6850).</summary>
    NoName,

    /// <summary>It has a step with a prefix that nothing declares, <c>a:b</c> (6846).</summary>
    Undeclared,

    /// <summary>It has a step named <c>xmlns</c>, or with that prefix (6867).</summary>
    IsXmlns,

    /// <summary>It isn't a path read here, such as one with a letter beyond Latin-1, which SQL Server may refuse for itself.</summary>
    NotRead,
}
