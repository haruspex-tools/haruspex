namespace Haruspex.SqlServer.Inference;

/// <summary>How many nodes SQL Server takes an XML method's path to give, over an instance without a schema collection (<see cref="UntypedXmlPath"/>).</summary>
internal enum XmlPathNodes
{
    /// <summary>The path isn't of a form read here, so the server may find any error in it, or none.</summary>
    Unread,

    /// <summary>At most one, which <c>value()</c> takes.</summary>
    One,

    /// <summary>Perhaps several, for which <c>value()</c> is refused (2389).</summary>
    Several,
}
