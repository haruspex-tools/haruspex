using Haruspex.Collections;

namespace Haruspex.SqlServer.Model;

/// <summary>
/// The collations a database may compare its names by, as <c>sys.databases.catalog_collation_type_desc</c> shows them: its own, or
/// one it was created with apart from it (<c>CATALOG_COLLATION</c>), or a contained database's
/// (docs/decisions/0248-a-name-is-claimed-only-where-each-catalog-collation-agrees.md).
/// </summary>
public static class CatalogCollations
{
    /// <summary>The database's own collation.</summary>
    public const string DatabaseDefault = "DATABASE_DEFAULT";

    /// <summary>The one other collation <c>CATALOG_COLLATION</c> takes.</summary>
    public const string Latin1 = "SQL_Latin1_General_CP1_CI_AS";

    /// <summary>A contained database's, which it can't be given another than (error 12845).</summary>
    public const string Contained = "Latin1_General_100_CI_AS_KS_WS_SC";

    /// <summary>Every value, in the order above.</summary>
    public static EquatableArray<string> Values { get; } = [DatabaseDefault, Latin1, Contained];
}
