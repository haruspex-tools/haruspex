namespace Haruspex.SqlServer.Semantics;

/// <summary>What SQL Server makes of the name of an element or attribute that <c>FOR XML</c> writes (<see cref="XmlNames"/>).</summary>
public enum XmlNameKind
{
    /// <summary>It takes the name.</summary>
    Taken,

    /// <summary>It is no XML name (6850).</summary>
    None,

    /// <summary>It has a prefix that nothing declares (6846).</summary>
    Undeclared,

    /// <summary>It is <c>xmlns</c>, or has that prefix (6867).</summary>
    IsXmlns,

    /// <summary>It isn't known here which it is.</summary>
    Unknown,
}
