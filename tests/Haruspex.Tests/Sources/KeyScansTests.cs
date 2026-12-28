using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Dacpacs;

namespace Haruspex.Tests.Sources;

/// <summary>What the sources say may have SQL Server scan a table for a key (<see cref="KeyScans"/>): from a folder's scripts and from a package.</summary>
public class KeyScansTests
{
    private const string Bolt = "CREATE TABLE dbo.bolt (id int NOT NULL CONSTRAINT pk_bolt PRIMARY KEY, code int NOT NULL CONSTRAINT uq_bolt UNIQUE, qty int NOT NULL);\nCREATE TABLE dbo.nut (id int NOT NULL PRIMARY KEY);\n";

    private const string Indexed = "CREATE VIEW dbo.bolts WITH SCHEMABINDING AS SELECT b.code, b.qty FROM dbo.bolt AS b;\n";

    private static Table Read(string sql, string table = "bolt")
    {
        using var folder = new TempDirectory();
        folder.File("schema.sql", sql.Replace("GO;", "\nGO\n", StringComparison.Ordinal));
        return SqlScriptFolder.Read(folder.Path).Model.FindTable(new ObjectName("dbo", table))!;
    }

    [Theory]
    [InlineData("CREATE NONCLUSTERED COLUMNSTORE INDEX cs ON dbo.bolt (qty);")]
    [InlineData("CREATE COLUMNSTORE INDEX cs ON dbo.bolt (qty) WHERE qty > 0;")]
    [InlineData("CREATE CLUSTERED COLUMNSTORE INDEX cs ON dbo.bolt;")]
    [InlineData("IF 1 = 1 CREATE COLUMNSTORE INDEX cs ON dbo.bolt (qty);")]
    [InlineData("CREATE PROCEDURE dbo.tune AS CREATE COLUMNSTORE INDEX cs ON bolt (qty);")]
    [InlineData("CREATE PROCEDURE dbo.tune AS EXEC ('CREATE COLUMNSTORE INDEX cs ON dbo.bolt (qty)');")]
    [InlineData("CREATE COLUMNSTORE INDEX cs ON dbo.bolt (qty); ALTER INDEX cs ON dbo.bolt DISABLE;")]
    [InlineData("CREATE COLUMNSTORE INDEX cs ON dbo.bolt (qty); DROP INDEX cs ON dbo.bolt;")]
    public void A_columnstore_index_counts_wherever_a_script_makes_it_and_though_one_disables_or_drops_it(string index)
    {
        var sql = Bolt + "GO;" + index;

        Assert.Equal(new KeyScanCause(KeyScanKind.Columnstore, "cs"), Read(sql).KeyScan);
        Assert.Null(Read(sql, "nut").KeyScan);
    }

    [Theory]
    [InlineData("INDEX cs CLUSTERED COLUMNSTORE")]
    [InlineData("INDEX cs NONCLUSTERED COLUMNSTORE (id)")]
    public void A_columnstore_index_declared_in_its_table_counts(string index) =>
        Assert.Equal(new KeyScanCause(KeyScanKind.Columnstore, "cs"), Read($"CREATE TABLE dbo.bolt (id int NOT NULL PRIMARY KEY NONCLUSTERED, {index});").KeyScan);

    /// <summary>
    /// Under a collation that ignores accents <c>dbo.cafe</c> is the table, and under one not known it may be. There a unique clustered index on it may be
    /// one of a view that the project doesn't define too, whose tables can't be told.
    /// </summary>
    [Theory]
    [InlineData("Latin1_General_100_CI_AI", null)]
    [InlineData(null, "dbo.cafe")]
    public void An_index_on_a_name_that_the_collation_may_take_for_the_tables_counts(string? collation, string? undefined)
    {
        Assert.Equal(new KeyScanCause(KeyScanKind.Columnstore, "cs"), Scan("CREATE COLUMNSTORE INDEX cs ON dbo.cafe (qty);"));
        Assert.Equal(undefined is null ? null : new KeyScanCause(KeyScanKind.UnreadIndexedView, undefined), Scan("CREATE UNIQUE CLUSTERED INDEX ix ON dbo.cafe (qty);"));
        Assert.Equal(new KeyScanCause(KeyScanKind.IndexedView, "dbo.meals"), Scan("CREATE VIEW dbo.meals WITH SCHEMABINDING AS SELECT c.code FROM dbo.cafe AS c;GO;CREATE UNIQUE CLUSTERED INDEX ix ON dbo.meals (code);"));

        KeyScanCause? Scan(string sql)
        {
            using var folder = new TempDirectory();
            folder.File("schema.sql", ("CREATE TABLE dbo.[café] (id int NOT NULL PRIMARY KEY, code int NOT NULL, qty int NOT NULL);GO;" + sql).Replace("GO;", "\nGO\n", StringComparison.Ordinal));
            return Assert.Single(SqlScriptFolder.Read(folder.Path, collation: collation, catalogCollation: collation is null ? null : "DATABASE_DEFAULT").Model.Tables).KeyScan;
        }
    }

    /// <summary>
    /// Where case counts, a table <c>dbo.bolt</c> and a view <c>dbo.Bolt</c> can stand side by side, so the index may be of a view that the project doesn't define. Where it isn't known
    /// to count, the name is taken for the table's.
    /// </summary>
    [Theory]
    [InlineData("Latin1_General_100_CS_AS", true)]
    [InlineData("Latin1_General_100_CI_AS", false)]
    [InlineData(null, false)]
    public void An_index_on_a_tables_name_in_another_case_is_of_another_object_where_case_counts(string? collation, bool isAnother)
    {
        using var folder = new TempDirectory();
        folder.File("schema.sql", Bolt + "GO\nCREATE UNIQUE CLUSTERED INDEX ix ON dbo.Bolt (qty);");
        var model = SqlScriptFolder.Read(folder.Path, collation: collation, catalogCollation: collation is null ? null : "DATABASE_DEFAULT").Model;

        Assert.All(model.Tables, t => Assert.Equal(isAnother ? new KeyScanCause(KeyScanKind.UnreadIndexedView, "dbo.Bolt") : null, t.KeyScan));
    }

    [Theory]
    [InlineData("CREATE INDEX ix ON dbo.bolt (qty);")]
    [InlineData("CREATE UNIQUE CLUSTERED INDEX ix ON dbo.bolt (qty);")]
    [InlineData("CREATE COLUMNSTORE INDEX cs ON #bolt (qty);")]
    [InlineData("CREATE PROCEDURE dbo.load AS SELECT 1 AS a INTO dbo.made; CREATE UNIQUE CLUSTERED INDEX ix ON dbo.made (a);")]
    [InlineData("CREATE UNIQUE CLUSTERED INDEX ix ON elsewhere.dbo.other (a);")]
    [InlineData("CREATE UNIQUE INDEX ix ON dbo.other (a);")]
    [InlineData(Indexed)]
    public void An_index_of_rows_a_temporary_table_s_and_a_view_without_one_don_t_count(string sql) => Assert.Null(Read(Bolt + "GO;" + sql).KeyScan);

    [Theory]
    [InlineData("CREATE UNIQUE CLUSTERED INDEX ix ON dbo.bolts (code);")]
    [InlineData("CREATE UNIQUE CLUSTERED INDEX ix ON dbo.bolts (code); ALTER INDEX ix ON dbo.bolts DISABLE;")]
    [InlineData("CREATE UNIQUE CLUSTERED INDEX ix ON dbo.bolts (code); DROP INDEX ix ON dbo.bolts;")]
    [InlineData("CREATE PROCEDURE dbo.tune AS CREATE UNIQUE CLUSTERED INDEX ix ON bolts (code);")]
    public void An_indexed_view_counts_for_each_table_its_text_names_and_no_other(string index)
    {
        var sql = Bolt + "GO;" + Indexed + "GO;" + index;

        Assert.Equal(new KeyScanCause(KeyScanKind.IndexedView, "dbo.bolts"), Read(sql).KeyScan);
        Assert.Null(Read(sql, "nut").KeyScan);
    }

    [Theory]

    // Defined twice, so that its query isn't read: every definition's tables count.
    [InlineData(Indexed + "GO;ALTER VIEW dbo.bolts WITH SCHEMABINDING AS SELECT n.id FROM dbo.nut AS n;")]

    // Made by a statement that needn't run, and by SQL in a string.
    [InlineData("IF 1 = 1 EXEC ('CREATE VIEW dbo.bolts WITH SCHEMABINDING AS SELECT b.code, n.id FROM dbo.bolt AS b CROSS JOIN dbo.nut AS n');GO;CREATE PROCEDURE dbo.make AS EXEC ('CREATE VIEW dbo.bolts AS SELECT b.code, n.id FROM dbo.bolt AS b CROSS JOIN dbo.nut AS n');")]

    // A query the server refuses to index, with a table at a depth.
    [InlineData("CREATE VIEW dbo.bolts AS SELECT d.code FROM (SELECT b.code FROM dbo.bolt AS b WHERE EXISTS (SELECT 1 FROM nut)) AS d;")]
    public void An_indexed_view_haruspex_can_t_read_counts_for_every_table_its_text_names(string view)
    {
        var sql = Bolt + "GO;" + view + "GO;CREATE UNIQUE CLUSTERED INDEX ix ON dbo.bolts (code);";

        Assert.Equal(KeyScanKind.IndexedView, Read(sql).KeyScan?.Kind);
        Assert.Equal(KeyScanKind.IndexedView, Read(sql, "nut").KeyScan?.Kind);
    }

    [Theory]
    [InlineData("SELECT b.code FROM dbo.bolt AS b", false)]
    [InlineData("SELECT b.code FROM dbo.bolt AS b JOIN dbo.nut AS n ON n.id = b.id", true)]
    [InlineData("SELECT b.code FROM dbo.bolt AS b, dbo.nut AS n WHERE n.id = b.id", true)]
    [InlineData("SELECT b.code FROM dbo.bolt AS b JOIN dbo.elsewhere AS e ON e.id = b.id", true)]
    public void A_view_that_names_more_than_one_table_may_have_the_clustered_key_scanned_too(string query, bool joins)
    {
        var sql = Bolt + $"GO;CREATE VIEW dbo.bolts WITH SCHEMABINDING AS {query};GO;CREATE UNIQUE CLUSTERED INDEX ix ON dbo.bolts (code);";
        var cause = new KeyScanCause(KeyScanKind.IndexedView, "dbo.bolts");
        var both = Read(sql + "GO;CREATE COLUMNSTORE INDEX cs ON dbo.bolt (qty);");

        Assert.Equal((cause, joins ? cause : null), (Read(sql).KeyScan, Read(sql).ClusteredKeyScan));
        Assert.Equal((new KeyScanCause(KeyScanKind.Columnstore, "cs"), joins ? cause : null), (both.KeyScan, both.ClusteredKeyScan));
    }

    [Fact]
    public void An_index_that_may_make_an_unread_view_an_indexed_one_counts_for_every_table()
    {
        var sql = Bolt + "GO;CREATE UNIQUE CLUSTERED INDEX ix ON dbo.unread (code);";

        Assert.Equal(new KeyScanCause(KeyScanKind.UnreadIndexedView, "dbo.unread"), Read(sql).KeyScan);
        Assert.Equal(new KeyScanCause(KeyScanKind.UnreadIndexedView, "dbo.unread"), Read(sql, "nut").KeyScan);
        Assert.Equal(new KeyScanCause(KeyScanKind.UnreadIndexedView, "dbo.unread"), Read(sql).ClusteredKeyScan);
    }

    [Theory]
    [InlineData("PRIMARY KEY", "UNIQUE", "", "id")]
    [InlineData("PRIMARY KEY CLUSTERED", "UNIQUE", "", "id")]
    [InlineData("PRIMARY KEY NONCLUSTERED", "UNIQUE", "", "")]
    [InlineData("PRIMARY KEY", "UNIQUE CLUSTERED", "", "code")]
    [InlineData("PRIMARY KEY NONCLUSTERED", "UNIQUE", ", INDEX cx UNIQUE CLUSTERED (qty)", "qty")]
    [InlineData("PRIMARY KEY", "UNIQUE", ", INDEX cx CLUSTERED (qty)", "")]
    [InlineData("PRIMARY KEY", "UNIQUE", " INDEX cx CLUSTERED", "")]
    [InlineData("PRIMARY KEY NONCLUSTERED", "UNIQUE", "); CREATE UNIQUE CLUSTERED INDEX cx ON dbo.bolt (qty", "qty")]
    [InlineData("PRIMARY KEY", "UNIQUE", "); CREATE CLUSTERED INDEX cx ON dbo.bolt (qty", "")]
    [InlineData("PRIMARY KEY", "UNIQUE", "); CREATE CLUSTERED COLUMNSTORE INDEX cx ON dbo.bolt; SELECT (1", "")]
    public void A_key_is_clustered_as_written_and_a_primary_key_that_says_neither_unless_another_index_is(string primary, string unique, string index, string clustered)
    {
        var table = Read($"CREATE TABLE dbo.bolt (id int NOT NULL {primary}, code int NOT NULL {unique}, qty int NOT NULL{index});");

        Assert.Equal(clustered, string.Join(",", table.UniqueKeys.Where(k => k.IsClustered).SelectMany(k => k.Columns)));
    }

    [Theory]
    [InlineData("CREATE SECURITY POLICY dbo.guard ADD FILTER PREDICATE dbo.sees(id) ON dbo.bolt;")]
    [InlineData("CREATE SECURITY POLICY dbo.guard ADD FILTER PREDICATE dbo.sees(id) ON dbo.bolt WITH (STATE = OFF);")]
    [InlineData("ALTER SECURITY POLICY dbo.guard ADD FILTER PREDICATE dbo.sees(id) ON dbo.bolt;")]
    public void A_security_policy_is_known_by_each_table_it_names(string policy)
    {
        Assert.Equal(new ObjectName("dbo", "guard"), Read(Bolt + "GO;" + policy).SecurityPolicy);
        Assert.Null(Read(Bolt + "GO;" + policy, "nut").SecurityPolicy);
    }

    private static string Index(string type, string on, string name, params string[] properties) =>
        $"""<Element Type="{type}" Name="{on}.[{name}]">{string.Concat(properties.Select(p => $"""<Property Name="{p}" Value="True" />"""))}<Relationship Name="IndexedObject"><Entry><References Name="{on}" /></Entry></Relationship></Element>""";

    private static DatabaseModel Package(string elements)
    {
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "bolts.dacpac");
        TestPackage.Write(path, TestPackage.Table("dbo", "bolt", "id int", "code int") + TestPackage.Table("dbo", "nut", "id int") + elements);
        return DacpacReader.Read(path).Model;
    }

    private static KeyScanKind?[] Kinds(string elements)
    {
        var model = Package(elements);
        return [model.FindTable(new ObjectName("dbo", "bolt"))!.KeyScan?.Kind, model.FindTable(new ObjectName("dbo", "nut"))!.KeyScan?.Kind];
    }

    [Fact]
    public void A_package_s_columnstore_index_counts_unless_it_is_marked_disabled()
    {
        Assert.Equal([KeyScanKind.Columnstore, null], Kinds(Index("SqlColumnStoreIndex", "[dbo].[bolt]", "cs", "IsClustered")));
        Assert.Equal([KeyScanKind.Columnstore, null], Kinds(Index("SqlColumnStoreIndex", "[dbo].[bolt]", "cs")));
        Assert.Equal([null, null], Kinds(Index("SqlColumnStoreIndex", "[dbo].[bolt]", "cs", "IsDisabled")));
        Assert.Equal([null, null], Kinds(Index("SqlIndex", "[dbo].[bolt]", "ix", "IsClustered", "IsUnique")));
    }

    /// <summary>An index whose relationships the package leaves empty, as a package of Microsoft's <c>msdb</c> does.</summary>
    private static string Empty(string type, string name, params string[] properties) =>
        $"""<Element Type="{type}" Name="{name}">{string.Concat(properties.Select(p => $"""<Property Name="{p}" Value="True" />"""))}<Relationship Name="IndexedObject"><Entry /></Relationship></Element>""";

    /// <summary>The index's own name says what it is of, and where that has no table's name either, it may be any table's or view's.</summary>
    [Fact]
    public void A_package_s_index_whose_table_is_left_empty_is_read_by_its_own_name()
    {
        var view = TestPackage.View("dbo", "bolts", "SELECT b.code FROM dbo.bolt AS b");

        Assert.Equal([null, null], Kinds(Empty("SqlIndex", "[dbo].[bolt].[ix]", "IsClustered", "IsUnique")));
        Assert.Equal([KeyScanKind.IndexedView, null], Kinds(view + Empty("SqlIndex", "[dbo].[bolts].[ix]", "IsClustered", "IsUnique")));
        Assert.Equal([KeyScanKind.Columnstore, null], Kinds(Empty("SqlColumnStoreIndex", "[dbo].[bolt].[cs]")));

        Assert.Equal([KeyScanKind.UnreadIndexedView, KeyScanKind.UnreadIndexedView], Kinds(Empty("SqlIndex", "[dbo].[ix]", "IsClustered", "IsUnique")));
        Assert.Equal([KeyScanKind.Columnstore, KeyScanKind.Columnstore], Kinds(Empty("SqlColumnStoreIndex", "[dbo].[cs]")));

        // A view's first index is clustered and unique, so one that isn't both comes with another that is.
        Assert.Equal([null, null], Kinds(Empty("SqlIndex", "[dbo].[ix]", "IsUnique")));
        Assert.Equal([null, null], Kinds(Empty("SqlColumnStoreIndex", "[dbo].[cs]", "IsDisabled")));
    }

    /// <summary>Its columns are left empty too, so a unique one is no key: one of no column would say that the table has one row.</summary>
    [Fact]
    public void A_package_s_unique_index_whose_table_is_left_empty_is_no_key() =>
        Assert.Empty(Package(Empty("SqlIndex", "[dbo].[bolt].[ix]", "IsUnique")).FindTable(new ObjectName("dbo", "bolt"))!.UniqueKeys);

    [Theory]
    [InlineData("""<Relationship Name="TargetObject"><Entry><References Name="[dbo].[bolt]" /></Entry></Relationship>""", false)]
    [InlineData("""<Relationship Name="TargetObject"><Entry /></Relationship>""", true)]
    [InlineData("""<Relationship Name="TargetObject"><Entry><References /></Entry></Relationship>""", true)]
    [InlineData("", true)]
    public void A_package_s_security_policy_whose_table_is_left_empty_may_filter_any(string target, bool any)
    {
        var model = Package($"""<Element Type="SqlSecurityPolicy" Name="[dbo].[guard]"><Relationship Name="Predicates"><Entry><Element Type="SqlSecurityPredicate">{target}</Element></Entry></Relationship></Element>""");

        Assert.Equal(new ObjectName("dbo", "guard"), model.FindTable(new ObjectName("dbo", "bolt"))!.SecurityPolicy);
        Assert.Equal(any ? new ObjectName("dbo", "guard") : null, model.FindTable(new ObjectName("dbo", "nut"))!.SecurityPolicy);
    }

    [Fact]
    public void A_package_s_indexed_view_counts_unless_its_index_is_marked_disabled_and_for_every_table_without_its_text()
    {
        var view = TestPackage.View("dbo", "bolts", "SELECT b.code FROM dbo.bolt AS b");
        var encrypted = """<Element Type="SqlView" Name="[dbo].[bolts]"><Property Name="IsEncrypted" Value="True" /></Element>""";

        Assert.Equal([null, null], Kinds(view));
        Assert.Equal([KeyScanKind.IndexedView, null], Kinds(view + Index("SqlIndex", "[dbo].[bolts]", "ix", "IsClustered", "IsUnique")));
        Assert.Equal([null, null], Kinds(view + Index("SqlIndex", "[dbo].[bolts]", "ix", "IsClustered", "IsUnique", "IsDisabled")));
        Assert.Equal([KeyScanKind.UnreadIndexedView, KeyScanKind.UnreadIndexedView], Kinds(encrypted + Index("SqlIndex", "[dbo].[bolts]", "ix", "IsClustered", "IsUnique")));
        Assert.Equal([null, null], Kinds(encrypted));
    }

    [Theory]
    [InlineData("SqlPrimaryKeyConstraint", null, true)]
    [InlineData("SqlPrimaryKeyConstraint", true, true)]
    [InlineData("SqlPrimaryKeyConstraint", false, false)]
    [InlineData("SqlUniqueConstraint", null, false)]
    [InlineData("SqlUniqueConstraint", true, true)]
    [InlineData("SqlIndex", null, false)]
    [InlineData("SqlIndex", true, true)]
    public void A_package_s_key_is_clustered_as_it_says_and_only_a_primary_key_that_says_neither(string type, bool? says, bool isClustered)
    {
        var key = Assert.Single(Package(TestPackage.Key(type, "dbo", "bolt", "k", "id", says)).FindTable(new ObjectName("dbo", "bolt"))!.UniqueKeys);

        Assert.Equal(isClustered, key.IsClustered);
    }

    [Fact]
    public void A_real_package_s_columnstore_indexes_clustered_keys_and_security_policy_are_read()
    {
        var model = DacpacReader.Read(Path.Combine(RepositoryPaths.Root, "tests", "dacpacs", "corpus", "WideWorldImporters-ssdt.dacpac")).Model;

        var lines = model.FindTable(new ObjectName("Sales", "InvoiceLines"))!.KeyScan!;
        Assert.Equal(KeyScanKind.Columnstore, lines.Kind);
        Assert.EndsWith("_Sales_InvoiceLines", lines.Name, StringComparison.Ordinal);
        Assert.Equal(new KeyScanCause(KeyScanKind.Columnstore, "CCX_Application_Logs"), model.FindTable(new ObjectName("Application", "Logs"))!.KeyScan);
        var customers = model.FindTable(new ObjectName("Sales", "Customers"))!;
        Assert.Null(customers.KeyScan);
        Assert.Equal(new ObjectName("Application", "FilterCustomersBySalesTerritoryRole"), customers.SecurityPolicy);
        Assert.Equal([true], customers.UniqueKeys.Where(k => k.IsPrimaryKey).Select(k => k.IsClustered));
        Assert.All(customers.UniqueKeys.Where(k => !k.IsPrimaryKey), k => Assert.False(k.IsClustered));
    }
}
