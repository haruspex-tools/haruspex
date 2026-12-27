using System.Text.RegularExpressions;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// The platform a project or package is built for, by its DSP (<c>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</c>):
/// a version of SQL Server or Azure SQL Database, whose rules haruspex follows, or another, such as Azure Synapse's dedicated pools
/// (<c>SqlDwDatabaseSchemaProvider</c>) or Fabric Warehouse (<c>SqlDwUnifiedDatabaseSchemaProvider</c>), where it is not known to.
/// </summary>
internal static partial class TargetPlatform
{
    /// <summary>
    /// Whether <paramref name="dsp"/> names SQL Server or Azure SQL Database. Every rule haruspex has was observed on SQL Server, and
    /// a warehouse breaks some: there every primary key and unique constraint is <c>NOT ENFORCED</c>, so rows may share it.
    /// </summary>
    public static bool IsSqlServer(string dsp) => SqlServer().IsMatch(dsp);

    /// <summary>Whether <paramref name="dsp"/> names Azure SQL Database.</summary>
    public static bool IsAzure(string dsp) => dsp.EndsWith(".SqlAzureV12DatabaseSchemaProvider", StringComparison.Ordinal);

    /// <summary>
    /// <paramref name="table"/> as a platform other than SQL Server holds it: no key holds, each kept with its own place as where it
    /// stops (<see cref="UniqueKey.DisabledAt"/>), and no column is proved non-null by the primary key. A warehouse checks no key: a
    /// dedicated pool's build refuses any that isn't <c>NOT ENFORCED</c> (SQL70643, SQL70644), Fabric Warehouse's takes one
    /// written as enforced, and neither package records which, so what the source says can't be told from what the engine does.
    /// </summary>
    public static Table WithoutKeys(Table table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return table with { PrimaryKey = [], UniqueKeys = [.. table.UniqueKeys.Select(k => k with { DisabledAt = k.DisabledAt ?? k.At })] };
    }

    /// <summary>Why a source built for another platform is read with SQL Server's rules, for HAR1026; <paramref name="source"/> names it.</summary>
    public static string Warning(string source, string dsp) =>
        $"{source} is built for {dsp}, which isn't SQL Server or Azure SQL Database. It is read with SQL Server's rules, which were observed on SQL Server alone, so what is claimed of it may not hold there, and its keys are read as not holding. Build it for SQL Server, or check each claim against the platform.";

    /// <summary>A DSP of SQL Server (<c>….Sql160DatabaseSchemaProvider</c>) or of Azure SQL Database (<c>….SqlAzureV12DatabaseSchemaProvider</c>).</summary>
    [GeneratedRegex(@"\.Sql(\d+|AzureV12)DatabaseSchemaProvider$", RegexOptions.CultureInvariant)]
    private static partial Regex SqlServer();
}
