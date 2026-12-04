using System.Collections.Frozen;

namespace Haruspex.SqlServer.Model;

/// <summary>
/// The .NET Framework libraries SQL Server loads from the Global Assembly Cache itself, so that an assembly that refers to one needs
/// no <c>CREATE ASSEMBLY</c> of it: the list Microsoft documents as "Supported .NET Framework libraries" in "CLR integration
/// programming model restrictions" (learn.microsoft.com/sql/relational-databases/clr-integration/database-objects/supported-net-framework-libraries).
/// This is the only copy of the list: a reference to any other assembly must be to one the database holds.
/// </summary>
public static class ClrServerLibraries
{
    /// <summary>The libraries' names, as an assembly's metadata refers to them.</summary>
    public static FrozenSet<string> Names { get; } = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "CustomMarshalers",
        "Microsoft.VisualBasic",
        "Microsoft.VisualC",
        "mscorlib",
        "System",
        "System.Configuration",
        "System.Core",
        "System.Data",
        "System.Data.OracleClient",
        "System.Data.SqlXml",
        "System.Deployment",
        "System.Security",
        "System.Transactions",
        "System.Web.Services",
        "System.Xml",
        "System.Xml.Linq");
}
