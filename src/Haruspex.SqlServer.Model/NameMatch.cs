namespace Haruspex.SqlServer.Model;

/// <summary>Whether SQL Server takes two names for one, as a <see cref="NameComparison"/> can tell.</summary>
public enum NameMatch
{
    /// <summary>It never takes them for one.</summary>
    Different,

    /// <summary>It may or may not, by rules of the collation haruspex doesn't model.</summary>
    Unsure,

    /// <summary>It always takes them for one.</summary>
    Same,
}
