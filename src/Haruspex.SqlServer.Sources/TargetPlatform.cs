using System.Text.RegularExpressions;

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

    /// <summary>Why a source built for another platform is read with SQL Server's rules, for HAR1026; <paramref name="source"/> names it.</summary>
    public static string Warning(string source, string dsp) =>
        $"{source} is built for {dsp}, which isn't SQL Server or Azure SQL Database. It is read with SQL Server's rules, which were observed on SQL Server alone, so what is claimed of it may not hold there. Build it for SQL Server, or check each claim against the platform.";

    /// <summary>A DSP of SQL Server (<c>….Sql160DatabaseSchemaProvider</c>) or of Azure SQL Database (<c>….SqlAzureV12DatabaseSchemaProvider</c>).</summary>
    [GeneratedRegex(@"\.Sql(\d+|AzureV12)DatabaseSchemaProvider$", RegexOptions.CultureInvariant)]
    private static partial Regex SqlServer();
}
