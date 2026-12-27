using System.Reflection;
using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Dacpacs;
using Haruspex.Tests.Sources;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Semantics;

/// <summary>
/// A three-part name read through a DACPAC's reference to another database (<see cref="OtherDatabases"/>), and the system's
/// views through <c>master</c>: what binds, what it carries from its own database, and what stays as it was. Packages built by
/// DacFx are in <c>tests/dacpacs/harbour</c>; the cases they can't show are packages the tests write (<c>TestPackage</c>).
/// </summary>
public class OtherDatabasesTests
{
    private static string Packages => Path.Combine(RepositoryPaths.Root, "tests", "dacpacs");

    /// <summary>The IR of <c>dbo.p</c>, read from app.dacpac, which refers to other.dacpac as <paramref name="database"/>.</summary>
    private static IrDocument Read(string body, string otherElements, string database = "$(Other)", string? collation = "Latin1_General_100_CS_AS", string? more = null, string here = "")
    {
        using var dir = new TempDirectory();
        TestPackage.Write(Path.Combine(dir.Path, "other.dacpac"), otherElements, collation, references: more is null ? [] : [new TestPackage.Reference("more.dacpac")]);
        if (more is not null)
            TestPackage.Write(Path.Combine(dir.Path, "more.dacpac"), more);
        TestPackage.Write(Path.Combine(dir.Path, "app.dacpac"), here + TestPackage.Procedure("dbo", "p", body), references: new TestPackage.Reference("other.dacpac", database));
        return SqlProject.LoadPackage(Path.Combine(dir.Path, "app.dacpac"), []).Infer([new ObjectName("dbo", "p")]).Expected();
    }

    private static readonly string Entry = TestPackage.Table("dbo", "entry", "id int", "note varchar(20)?");

    private static IrScalar Scalar(IrDocument doc, string field) => Assert.IsType<IrScalar>(Field(doc, field).Type);

    [Fact]
    public void A_table_of_another_database_is_typed_through_the_reference_s_variable()
    {
        var doc = Read("SELECT e.id, e.note FROM [$(Other)].dbo.entry AS e;", Entry);

        Assert.Equal("int", Scalar(doc, "id").Sql);
        Assert.False(Field(doc, "id").Nullable);
        Assert.Empty(doc.Unknowns);
    }

    private static readonly string Keyed = TestPackage.Table("dbo", "entry", "id int", "code int") + TestPackage.Table("dbo", "part", "id int")
        + TestPackage.Key("SqlPrimaryKeyConstraint", "dbo", "entry", "pk_entry", "id") + TestPackage.Key("SqlUniqueConstraint", "dbo", "entry", "uq_entry", "code");

    private const string Columnstore = """<Element Type="SqlColumnStoreIndex" Name="[dbo].[entry].[cs]"><Relationship Name="IndexedObject"><Entry><References Name="[dbo].[entry]" /></Entry></Relationship></Element>""";
    private const string Policy = """<Element Type="SqlSecurityPolicy" Name="[dbo].[guard]"><Relationship Name="Predicates"><Entry><Element Type="SqlSecurityPredicate"><Relationship Name="TargetObject"><Entry><References Name="[dbo].[entry]" /></Entry></Relationship></Element></Entry></Relationship></Element>""";

    /// <summary>What a key bounds over a table the server may scan for it (docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md) is the same whichever database reads the table.</summary>
    [Fact]
    public void What_has_a_table_of_another_database_scanned_for_a_key_crosses()
    {
        const string byCode = "SELECT e.id, (SELECT 1) AS n FROM [$(Other)].dbo.entry AS e WHERE e.code = 7;";
        const string byId = "SELECT e.id, (SELECT 1) AS n FROM [$(Other)].dbo.entry AS e WHERE e.id = 7;";
        const string plain = "SELECT e.id FROM [$(Other)].dbo.entry AS e WHERE e.code = 7;";
        var joined = TestPackage.View("dbo", "joined", "SELECT e.id, e.code FROM dbo.entry AS e JOIN dbo.part AS p ON p.id = e.id") + TestPackage.Key("SqlIndex", "dbo", "joined", "ix", "id", isClustered: true);
        static IrCardinality Rows(string body, string more) => Assert.Single(Read(body, Keyed + more).Objects[0].Results!).Cardinality;

        Assert.All([byCode, byId, plain], body => Assert.Equal(IrCardinality.AtMostOne, Rows(body, "")));

        Assert.Equal(IrCardinality.Many, Rows(byCode, Columnstore));
        Assert.Equal(IrCardinality.AtMostOne, Rows(byId, Columnstore));
        Assert.Equal(IrCardinality.Many, Rows(byId, joined));

        Assert.Equal(IrCardinality.AtMostOne, Rows(plain, Columnstore));
        Assert.Equal(IrCardinality.Many, Rows(plain, Columnstore + Policy));
    }

    /// <summary>As a package of Microsoft's <c>msdb</c> leaves one, whose columns are empty too.</summary>
    [Fact]
    public void An_index_of_another_database_whose_table_its_package_leaves_empty_does_not_stop_the_run()
    {
        const string empty = """<Element Type="SqlIndex" Name="[dbo].[entry].[ix]"><Relationship Name="ColumnSpecifications"><Entry><Element Type="SqlIndexedColumnSpecification"><Relationship Name="Column"><Entry /></Relationship></Element></Entry></Relationship><Relationship Name="IndexedObject"><Entry /></Relationship></Element>""";

        Assert.Equal(IrCardinality.AtMostOne, Assert.Single(Read("SELECT e.id FROM [$(Other)].dbo.entry AS e WHERE e.id = 7;", Keyed + empty).Objects[0].Results!).Cardinality);
    }

    [Theory]
    [InlineData("SqlServerDdlTrigger", true)]
    [InlineData("SqlDatabaseDdlTrigger", false)]
    public void A_trigger_on_the_server_fires_whichever_database_s_project_declares_it(string type, bool fires)
    {
        // Event 21 is CREATE_TABLE. A trigger ON DATABASE is its own database's, and fires for none of this one's statements (observed:
        // A_table_of_another_database_fires_none_of_this_databases_ddl_triggers).
        var trigger = $"""<Element Type="{type}" Name="[watch]"><Property Name="SqlTriggerType" Value="1" /><Property Name="BodyScript"><Value><![CDATA[ SELECT 1 AS seen;]]></Value></Property><Relationship Name="EventType"><Entry><Element Type="SqlTriggerEventTypeSpecifier"><Property Name="EventType" Value="21" /></Element></Entry></Relationship><Annotation Type="SysCommentsObjectAnnotation"><Property Name="HeaderContents" Value="CREATE TRIGGER watch ON {(type == "SqlServerDdlTrigger" ? "ALL SERVER" : "DATABASE")} FOR CREATE_TABLE AS" /></Annotation></Element>""";
        var doc = Read("CREATE TABLE dbo.made (id int); SELECT 1 AS a;", Entry + trigger);

        Assert.Equal(fires ? [IrUnknownReason.TriggerResults] : [], doc.Unknowns.Select(u => u.Reason));
    }

    [Fact]
    public void A_column_of_another_database_is_named_with_its_database_as_the_body_writes_it() =>
        Assert.Equal(
            "[$(Other)].dbo.entry.note",
            Assert.Single(Field(Read("SELECT e.note FROM [$(Other)].dbo.entry AS e;", Entry), "note").NullableBecause).At);

    [Fact]
    public void A_full_name_never_names_a_table_of_another_database()
    {
        // A reference names another database, whose tables a full name of this one never names (observed:
        // A_full_name_binds_a_source_named_with_this_databases_name): in one scope SQL Server refuses it (4104), and from a
        // subquery it reaches the enclosing query's table of that name.
        var alone = Read("SELECT dbo.entry.id FROM [$(Other)].dbo.entry;", Entry);
        var outer = Read(
            "SELECT (SELECT TOP (1) dbo.entry.note FROM [$(Other)].dbo.entry) AS note FROM dbo.entry;",
            Entry,
            here: TestPackage.Table("dbo", "entry", "id int", "note varchar(5)"));

        Assert.Equal(IrUnknownReason.UnresolvedColumn, Assert.Single(alone.Unknowns).Reason);
        Assert.Equal("varchar(5)", Scalar(outer, "note").Sql);
    }

    [Fact]
    public void A_variable_is_not_taken_for_a_database_of_that_literal_name() =>
        Assert.Contains("to another database is not modelled yet", Assert.Single(Read("SELECT e.id FROM [Other].dbo.entry AS e;", Entry).Unknowns).Detail, StringComparison.Ordinal);

    [Fact]
    public void A_literal_database_is_bound_only_to_a_reference_of_that_literal()
    {
        Assert.Empty(Read("SELECT e.id FROM ledger.dbo.entry AS e;", Entry, database: "ledger").Unknowns);
        Assert.Single(Read("SELECT e.id FROM [$(ledger)].dbo.entry AS e;", Entry, database: "ledger").Unknowns);
    }

    [Fact]
    public void A_database_no_reference_names_stays_unknown_as_it_was() =>
        Assert.Equal(
            "The reference nowhere.dbo.entry to another database is not modelled yet.",
            Assert.Single(Read("SELECT e.id FROM nowhere.dbo.entry AS e;", Entry).Unknowns).Detail);

    [Fact]
    public void A_name_of_another_database_without_a_schema_depends_on_the_caller_there_and_is_unknown() =>
        Assert.Contains("names no schema", Assert.Single(Read("SELECT e.id FROM [$(Other)]..entry AS e;", Entry).Unknowns).Detail, StringComparison.Ordinal);

    [Fact]
    public void A_column_of_another_database_s_alias_type_takes_the_type_it_stands_for_and_its_not_null()
    {
        var doc = Read(
            "SELECT k.code FROM [$(Other)].dbo.kind AS k;",
            TestPackage.AliasType("dbo", "code", "varchar", 5, notNull: true) + TestPackage.Table("dbo", "kind", "code dbo.code"));

        Assert.Equal("varchar(5)", Scalar(doc, "code").Sql);
        Assert.False(Field(doc, "code").Nullable);
    }

    [Fact]
    public void A_column_of_another_database_takes_that_database_s_collation_not_this_one_s()
    {
        var read = DacpacReader.Read(Path.Combine(Packages, "harbour", "harbour.dacpac")).Model;
        var tally = read.Databases["$(Tally)"];

        var entry = OtherDatabases.AsSeenHere(tally.FindTable(new ObjectName("ledger", "entry"))!, tally, "$(Tally)")!;

        Assert.Equal("Latin1_General_100_CI_AS_SC_UTF8", read.Settings!.Collation);
        Assert.Equal("SQL_Latin1_General_CP1_CI_AS", entry.Column("state")!.Collation);
        Assert.Equal("Latin1_General_BIN2", OtherDatabases.AsSeenHere(new Table(new ObjectName("dbo", "t"), entry.Span, [entry.Column("state")! with { Collation = "Latin1_General_BIN2" }], [], [], []), tally, "$(Tally)")!.Column("state")!.Collation);
    }

    [Fact]
    public void A_table_of_a_database_whose_package_records_no_collation_is_not_read() =>
        Assert.Contains("records no collation", Assert.Single(Read("SELECT e.id FROM [$(Other)].dbo.entry AS e;", Entry, collation: null).Unknowns).Detail, StringComparison.Ordinal);

    [Fact]
    public void A_table_of_another_database_keeps_its_checks_and_their_value_sets()
    {
        var doc = SqlProject.LoadPackage(Path.Combine(Packages, "harbour", "harbour.dacpac"), []).Infer([new ObjectName("dock", "crane_fees")]).Expected();

        Assert.Equal("decimal(9,2)", Scalar(doc, "fee").Sql);
        var state = Scalar(doc, "state").Facets!.Values!;
        Assert.Equal(["due", "paid"], state.Items.Select(v => v.Text));
        Assert.Equal("SQL_Latin1_General_CP1_CI_AS.codepage", Assert.IsType<IrCanonicalMatch>(state.Match).FoldName);
    }

    [Fact]
    public void A_synonym_here_for_a_table_of_another_database_reads_it()
    {
        using var dir = new TempDirectory();
        TestPackage.Write(Path.Combine(dir.Path, "other.dacpac"), Entry);
        TestPackage.Write(
            Path.Combine(dir.Path, "app.dacpac"),
            TestPackage.Synonym("dbo", "entries", "[$(Other)].dbo.entry") + TestPackage.Procedure("dbo", "p", "SELECT e.id FROM dbo.entries AS e;"),
            references: new TestPackage.Reference("other.dacpac", "$(Other)"));

        var doc = SqlProject.LoadPackage(Path.Combine(dir.Path, "app.dacpac"), []).Infer([new ObjectName("dbo", "p")]).Expected();

        Assert.Equal("int", Scalar(doc, "id").Sql);
    }

    [Fact]
    public void A_synonym_of_another_database_for_one_of_its_tables_reads_that_table() =>
        Assert.Equal("int", Scalar(Read("SELECT e.id FROM [$(Other)].dbo.entries AS e;", Entry + TestPackage.Synonym("dbo", "entries", "dbo.entry")), "id").Sql);

    [Fact]
    public void A_view_of_another_database_is_unknown_with_the_reason_that_it_is_not_read_across_databases_yet() =>
        Assert.Equal(
            "[$(Other)].dbo.v is a view of the database $(Other), which is not read across databases yet.",
            Assert.Single(Read("SELECT v.id FROM [$(Other)].dbo.v AS v;", Entry + TestPackage.View("dbo", "v", "SELECT e.id FROM dbo.entry AS e;")).Unknowns).Detail);

    [Fact]
    public void Another_database_s_own_packages_of_its_database_are_read_with_it() =>
        Assert.Equal("int", Scalar(Read("SELECT e.id FROM [$(Other)].dbo.entry AS e;", TestPackage.Table("dbo", "unused", "id int"), more: Entry), "id").Sql);

    [Fact]
    public void A_system_view_master_lists_binds_by_its_two_part_name_and_its_columns_are_unknown_for_that_reason()
    {
        using var dir = new TempDirectory();
        foreach (var name in new[] { "harbour", "crane", "quay", "tally" })
            File.Copy(Path.Combine(Packages, "harbour", name + ".dacpac"), Path.Combine(dir.Path, name + ".dacpac"));
        File.Copy(Path.Combine(Packages, "master-shape", "master.dacpac"), Path.Combine(dir.Path, "master.dacpac"));

        var doc = SqlProject.LoadPackage(Path.Combine(dir.Path, "harbour.dacpac"), []).Infer([new ObjectName("dock", "own_tables")]).Expected();

        var unknown = Assert.Single(doc.Unknowns);
        Assert.Equal(IrUnknownReason.UnsupportedSource, unknown.Reason);
        Assert.Equal("sys.objects is a system view, whose columns master.dacpac lists without their types.", unknown.Detail);
    }

    [Fact]
    public void An_information_schema_view_binds_as_a_system_view_does()
    {
        using var dir = new TempDirectory();
        File.Copy(Path.Combine(Packages, "master-shape", "master.dacpac"), Path.Combine(dir.Path, "master.dacpac"));
        TestPackage.Write(Path.Combine(dir.Path, "app.dacpac"), TestPackage.Procedure("dbo", "p", "SELECT t.TABLE_NAME FROM INFORMATION_SCHEMA.TABLES AS t;"), references: new TestPackage.Reference("master.dacpac", "master"));

        var doc = SqlProject.LoadPackage(Path.Combine(dir.Path, "app.dacpac"), []).Infer([new ObjectName("dbo", "p")]).Expected();

        Assert.Contains("is a system view", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_master_a_system_view_is_missing_as_it_was() =>
        Assert.StartsWith(
            "There is no table sys.objects in the project.",
            Assert.Single(SqlProject.LoadPackage(Path.Combine(Packages, "harbour", "harbour.dacpac"), []).Infer([new ObjectName("dock", "own_tables")]).Expected().Unknowns).Detail,
            StringComparison.Ordinal);

    [Fact]
    public void Microsoft_s_master_dacpac_has_the_shape_the_stand_in_has()
    {
        // Microsoft's package can't be committed: the test project restores it (Microsoft.SqlServer.Dacpacs.Master, its hash in
        // the lock file) and its build records where (AssemblyMetadata MasterDacpacPackage), so this runs wherever the tests do.
        var package = typeof(OtherDatabasesTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "MasterDacpacPackage").Value;
        var master = Path.Combine(package ?? "", "tools", "master.dacpac");
        Assert.True(File.Exists(master), $"master.dacpac isn't at {master}: restore the solution, which restores Microsoft.SqlServer.Dacpacs.Master.");

        var model = DacpacReader.Read(master).Model;
        var objects = Assert.IsType<View>(model.FindReadable(new ObjectName("sys", "objects")));
        Assert.Null(objects.Query);
        Assert.False(objects.IsEncrypted);
        Assert.Contains("name", objects.Columns);
        Assert.NotNull(model.FindReadable(new ObjectName("INFORMATION_SCHEMA", "TABLES")));
    }

    /// <summary>The unknowns of <c>dbo.p</c> read from a folder of the scripts given.</summary>
    private static List<IrUnknown> FromFolder(params string[] scripts) =>
        [.. InferProcedure.Infer("dbo.p", [.. scripts.Select((sql, i) => ($"s{i}.sql", sql))]).Unknowns];

    [Theory]
    [InlineData("CREATE SYNONYM dbo.a FOR dbo.b;", "CREATE SYNONYM dbo.b FOR dbo.a;")]
    [InlineData("CREATE SYNONYM dbo.a FOR dbo.a;", "CREATE TABLE dbo.unused (id int NOT NULL);")]
    [InlineData("CREATE SYNONYM dbo.a FOR dbo.b;", "CREATE SYNONYM dbo.b FOR dbo.t;")]
    public void A_synonym_for_a_synonym_is_unknown_since_sql_server_refuses_a_chain_and_a_cycle_ends(string first, string second)
    {
        // Observed: Synonym_chaining_is_refused_when_read (Msg 470), for a chain, a cycle and a synonym for itself.
        var unknown = Assert.Single(FromFolder("CREATE TABLE dbo.t (id int NOT NULL);", first, second, "CREATE PROCEDURE dbo.p AS SELECT x.id FROM dbo.a AS x;"));

        Assert.Contains("Msg 470", unknown.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_synonym_here_for_a_synonym_of_another_database_is_unknown_as_a_chain()
    {
        using var dir = new TempDirectory();
        TestPackage.Write(Path.Combine(dir.Path, "other.dacpac"), Entry + TestPackage.Synonym("dbo", "entries", "dbo.entry"));
        TestPackage.Write(
            Path.Combine(dir.Path, "app.dacpac"),
            TestPackage.Synonym("dbo", "remote", "[$(Other)].dbo.entries") + TestPackage.Procedure("dbo", "p", "SELECT e.id FROM dbo.remote AS e;"),
            references: new TestPackage.Reference("other.dacpac", "$(Other)"));

        var doc = SqlProject.LoadPackage(Path.Combine(dir.Path, "app.dacpac"), []).Infer([new ObjectName("dbo", "p")]).Expected();

        Assert.Contains("Msg 470", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_synonym_of_another_database_for_one_of_its_synonyms_is_unknown_as_a_chain() =>
        Assert.Contains(
            "Msg 470",
            Assert.Single(Read("SELECT e.id FROM [$(Other)].dbo.a AS e;", Entry + TestPackage.Synonym("dbo", "a", "dbo.b") + TestPackage.Synonym("dbo", "b", "dbo.entry")).Unknowns).Detail,
            StringComparison.Ordinal);

    [Fact]
    public void A_column_of_another_database_s_type_that_is_no_alias_there_is_never_taken_for_a_type_here()
    {
        // Here dbo.code is an alias of int; there it is a CLR type. The column must not become an int.
        using var dir = new TempDirectory();
        TestPackage.Write(Path.Combine(dir.Path, "other.dacpac"), """<Element Type="SqlUserDefinedType" Name="[dbo].[code]" />""" + TestPackage.Table("dbo", "kind", "code dbo.code"));
        TestPackage.Write(
            Path.Combine(dir.Path, "app.dacpac"),
            TestPackage.AliasType("dbo", "code", "int") + TestPackage.Procedure("dbo", "p", "SELECT k.code FROM [$(Other)].dbo.kind AS k;"),
            references: new TestPackage.Reference("other.dacpac", "$(Other)"));

        var doc = SqlProject.LoadPackage(Path.Combine(dir.Path, "app.dacpac"), []).Infer([new ObjectName("dbo", "p")]).Expected();

        Assert.IsType<IrUnknownType>(Field(doc, "code").Type);
    }

    [Fact]
    public void A_package_both_databases_hold_is_read_into_each()
    {
        using var dir = new TempDirectory();
        TestPackage.Write(Path.Combine(dir.Path, "common.dacpac"), TestPackage.Table("common", "cfg", "k int"));
        TestPackage.Write(Path.Combine(dir.Path, "other.dacpac"), Entry, references: new TestPackage.Reference("common.dacpac"));
        TestPackage.Write(
            Path.Combine(dir.Path, "app.dacpac"),
            TestPackage.Procedure("dbo", "p", "SELECT c.k, o.k AS other_k FROM common.cfg AS c CROSS JOIN [$(Other)].common.cfg AS o;"),
            references: [new TestPackage.Reference("common.dacpac"), new TestPackage.Reference("other.dacpac", "$(Other)")]);

        var doc = SqlProject.LoadPackage(Path.Combine(dir.Path, "app.dacpac"), []).Infer([new ObjectName("dbo", "p")]).Expected();

        Assert.Empty(doc.Unknowns);
        Assert.Equal("int", Scalar(doc, "other_k").Sql);
    }

    [Fact]
    public void A_fact_from_another_database_s_check_names_the_check_with_its_database()
    {
        var doc = SqlProject.LoadPackage(Path.Combine(Packages, "harbour", "harbour.dacpac"), []).Infer([new ObjectName("dock", "crane_fees")]).Expected();

        Assert.Equal("[$(Tally)].ledger.ck_entry_state", Assert.Single(Scalar(doc, "state").Facets!.Values!.From).Ref);
    }

    [Fact]
    public void Master_s_system_objects_that_are_not_read_are_not_noted_on_every_run()
    {
        using var dir = new TempDirectory();
        File.Copy(Path.Combine(Packages, "master-shape", "master.dacpac"), Path.Combine(dir.Path, "master.dacpac"));
        TestPackage.Write(Path.Combine(dir.Path, "app.dacpac"), TestPackage.Procedure("dbo", "p", "SELECT 1 AS one;"), references: new TestPackage.Reference("master.dacpac", "master"));

        var project = SqlProject.LoadPackage(Path.Combine(dir.Path, "app.dacpac"), []);

        Assert.Empty(project.Diagnostics);
    }

    [Fact]
    public void A_database_on_another_server_is_noted_and_not_bound_even_by_its_database_alone()
    {
        using var dir = new TempDirectory();
        TestPackage.Write(Path.Combine(dir.Path, "other.dacpac"), Entry);
        TestPackage.Write(
            Path.Combine(dir.Path, "app.dacpac"),
            TestPackage.Procedure("dbo", "p", "SELECT e.id FROM [$(Other)].dbo.entry AS e;"),
            references: new TestPackage.Reference("other.dacpac", "$(Other)", "$(Annexe)"));
        var project = SqlProject.LoadPackage(Path.Combine(dir.Path, "app.dacpac"), []);
        var doc = project.Infer([new ObjectName("dbo", "p")]).Expected();

        Assert.Equal(SourceCodes.OtherServer, Assert.Single(project.Diagnostics).Code);
        Assert.Contains("to another database is not modelled yet", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
        Assert.Empty(doc.Source.References);
    }
}
