using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Dacpacs;

namespace Haruspex.Tests.Sources;

/// <summary>What a package says of whether SQL Server creates its tables, types and sequences, read as a folder's scripts are.</summary>
public class PackageCreationTests
{
    [Theory]
    [MemberData(nameof(DacpacEquivalenceTests.Fixtures), MemberType = typeof(DacpacEquivalenceTests))]
    public void A_fixture_s_package_declares_what_its_folder_does_wherever_it_is_read(string name)
    {
        var fixture = Fixture.Named(name);
        var folder = SqlScriptFolder.Read(fixture.Database).Model;
        var package = DacpacReader.Read(DacpacEquivalenceTests.PackageOf(fixture)).Model;

        foreach (var table in folder.Tables)
        {
            var built = package.FindTable(table.Name)!.Creation!;
            var declared = table.Creation!;

            // A package leaves out no clause a folder doubts, but doubts some a folder reads: a period, whose history table it holds as another table.
            Assert.False(built.NotRead is null && declared.NotRead is not null, $"{table.Name}: a folder doubts {declared.NotRead}");
            if (built.NotRead is not null)
            {
                Assert.True(declared.NotRead is not null || declared.Period is not null, $"{table.Name}: only the package doubts {built.NotRead}");
                continue;
            }

            Assert.Equal(Keys(declared), Keys(built));
            Assert.Equal(declared.ForeignKeys.Select(k => (k.Name, string.Join(",", k.Columns), k.Referenced, k.OnDelete, k.OnUpdate)).Order(), built.ForeignKeys.Select(k => (k.Name, string.Join(",", k.Columns), k.Referenced, k.OnDelete, k.OnUpdate)).Order());

            // A package doesn't say where in a script a name is written.
            Assert.Equal(declared.ConstraintNames.Select(n => n.Name).Order(), built.ConstraintNames.Select(n => n.Name).Order());
            Assert.All(built.ConstraintNames, n => Assert.Null(n.At));
            Assert.Equal(declared.Identity, built.Identity);
        }

        foreach (var type in folder.UserTypes.OfType<TableType>())
            Assert.Equal(type.Creation!.NotRead is null, ((TableType)package.FindUserType(type.Name)!).Creation!.NotRead is null);
        foreach (var sequence in folder.Sequences)
            Assert.Equal(sequence.Creation, package.FindSequence(sequence.Name)!.Creation);
    }

    [Theory]
    [InlineData("""<Property Name="Durability" Value="1" />""", "Durability")]
    [InlineData("""<Property Name="LedgerOption" Value="1" />""", "LedgerOption")]
    [InlineData("""<Relationship Name="Filegroup"><Entry><References ExternalSource="BuiltIns" Name="[PRIMARY]" /></Entry></Relationship>""", null)]
    [InlineData("""<Relationship Name="Filegroup"><Entry><References Name="[archive]" /></Entry></Relationship>""", "Filegroup")]
    [InlineData("""<Relationship Name="DataCompressionOptions"><Entry><Element Type="SqlDataCompressionOption" /></Entry></Relationship>""", "DataCompressionOptions")]
    [InlineData("""<Annotation Type="SqlInlineIndexAnnotation" Disambiguator="9" />""", "a part of another kind")]
    [InlineData("""<AttachedAnnotation Disambiguator="1" />""", null)]
    [InlineData("", null)]
    public void A_package_s_table_is_read_only_where_each_thing_it_says_is_known(string said, string? notRead)
    {
        var table = Read(TestPackage.Table("dbo", "t", "id int")[..^"</Element>".Length] + said + "</Element>" + TestPackage.Check("dbo", "t", "id > 0")).FindTable(new ObjectName("dbo", "t"));

        Assert.Equal(notRead, table!.Creation!.NotRead);
    }

    /// <summary>A key by the columns that are left would be one of fewer columns, and a key by none would give the table one row.</summary>
    [Theory]
    [InlineData("SqlPrimaryKeyConstraint", "SqlTableTypePrimaryKeyConstraint")]
    [InlineData("SqlUniqueConstraint", "SqlTableTypeUniqueConstraint")]
    [InlineData("SqlIndex", "SqlTableTypeIndex")]
    public void A_key_with_a_column_the_package_leaves_empty_is_none(string type, string ofType)
    {
        const string id = """<Entry><References Name="[dbo].[t].[id]" /></Entry>""";
        const string empty = "<Entry />";

        Assert.Equal(["id"], Assert.Single(Table(id).UniqueKeys).Columns);
        Assert.Null(Table(id).Creation!.NotRead);
        Assert.Equal(["id"], Assert.Single(TableType(id).UniqueKeys).Columns);
        foreach (var columns in new[] { [id, empty], [empty, id], [empty], ["<Entry><References /></Entry>"], Array.Empty<string>() })
        {
            Assert.Empty(Table(columns).UniqueKeys);
            Assert.Empty(Table(columns).PrimaryKey);
            Assert.Equal("a key without all its columns", Table(columns).Creation!.NotRead);
            Assert.Empty(TableType(columns).UniqueKeys);
        }

        Table Table(params string[] columns) => Read(TestPackage.Table("dbo", "t", "id int")[..^"</Element>".Length] + """<AttachedAnnotation Disambiguator="3" /></Element>"""
            + Key(type, columns, $"""<Relationship Name="{(type == "SqlIndex" ? "IndexedObject" : "DefiningTable")}"><Entry><References Name="[dbo].[t]" /></Entry></Relationship><Annotation Type="SqlInlineConstraintAnnotation" Disambiguator="3" />"""))
            .FindTable(new ObjectName("dbo", "t"))!;

        TableType TableType(params string[] columns) => (TableType)Read(
            """<Element Type="SqlTableType" Name="[dbo].[t]"><Relationship Name="Columns"><Entry><Element Type="SqlTableTypeSimpleColumn" Name="[dbo].[t].[id]"><Relationship Name="TypeSpecifier"><Entry><Element Type="SqlTypeSpecifier"><Relationship Name="Type"><Entry><References ExternalSource="BuiltIns" Name="[int]" /></Entry></Relationship></Element></Entry></Relationship></Element></Entry></Relationship>"""
            + $"""<Relationship Name="Constraints"><Entry>{Key(ofType, columns, "")}</Entry></Relationship></Element>""").FindUserType(new ObjectName("dbo", "t"))!;

        static string Key(string type, string[] columns, string more) =>
            $"""<Element Type="{type}" Name="[dbo].[t].[k]">{(type.EndsWith("Index", StringComparison.Ordinal) ? """<Property Name="IsUnique" Value="True" />""" : "")}<Relationship Name="ColumnSpecifications">{string.Concat(columns.Select(c => $"""<Entry><Element Type="SqlIndexedColumnSpecification"><Relationship Name="Column">{c}</Relationship></Element></Entry>"""))}</Relationship>{more}</Element>""";
    }

    [Theory]
    [InlineData(true, "a CHECK before a DEFAULT of NEXT VALUE FOR")]
    [InlineData(false, null)]
    public void A_package_s_table_with_a_check_and_a_sequence_s_default_is_doubted_since_their_order_isn_t_known(bool isChecked, string? notRead)
    {
        var table = Read(TestPackage.Table("dbo", "t", "id int")[..^"</Element>".Length] + """<AttachedAnnotation Disambiguator="1" /></Element>""" + TestPackage.Default("dbo", "t", "id", "NEXT VALUE FOR [dbo].[s]", inline: true) + (isChecked ? TestPackage.Check("dbo", "t", "id > 0") : "")).FindTable(new ObjectName("dbo", "t"));

        Assert.Equal(notRead, table!.Creation!.NotRead);
    }

    [Fact]
    public void A_full_text_index_which_a_package_names_as_its_table_takes_no_name_in_the_schema()
    {
        const string FullText = """<Element Type="SqlFullTextIndex" Name="[dbo].[t]"><Relationship Name="IndexedObject"><Entry><References Name="[dbo].[t]" /></Entry></Relationship></Element>""";

        Assert.Empty(Read(TestPackage.Table("dbo", "t", "id int") + FullText).OtherNames);
    }

    [Fact]
    public void A_key_a_package_s_table_does_not_declare_itself_is_left_to_the_statement_that_adds_it()
    {
        // The unique constraint shares no Disambiguator with its table, as one an ALTER TABLE adds shares none.
        const string Added = """<Element Type="SqlUniqueConstraint" Name="[dbo].[uq_t]"><Relationship Name="ColumnSpecifications"><Entry><Element Type="SqlIndexedColumnSpecification"><Relationship Name="Column"><Entry><References Name="[dbo].[t].[id]" /></Entry></Relationship></Element></Entry></Relationship><Relationship Name="DefiningTable"><Entry><References Name="[dbo].[t]" /></Entry></Relationship></Element>""";
        var model = Read(TestPackage.Table("dbo", "t", "id int") + Added);
        var table = model.FindTable(new ObjectName("dbo", "t"))!;

        Assert.Empty(table.Creation!.Keys);
        Assert.Null(table.Creation.NotRead);
        Assert.Single(table.UniqueKeys);
        Assert.Equal([new ObjectName("dbo", "uq_t")], model.OtherNames);
    }

    [Theory]
    [InlineData("""<Property Name="Increment" Value="0" /><Property Name="StartValue" Value="0" />""", 0, 0, null)]
    [InlineData("""<Property Name="StartValue" Value="5" /><Property Name="CacheSize" Value="7" />""", 5, null, null)]
    [InlineData("""<Property Name="CacheSize" Value="0" />""", null, null, "CacheSize")]
    [InlineData("""<Property Name="StartValue" Value="1.5" />""", null, null, "StartValue")]
    [InlineData("""<Property Name="Unheard" Value="1" />""", null, null, "Unheard")]
    public void A_package_s_sequence_says_its_numbers(string said, int? start, int? increment, string? notRead)
    {
        var sequence = Assert.Single(Read($"""<Element Type="SqlSequence" Name="[dbo].[s]">{said}</Element>""").Sequences);

        Assert.Equal(new SequenceCreation(start, increment, null, null) { NotRead = notRead }, sequence.Creation);
    }

    private static DatabaseModel Read(string elements)
    {
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "forge.dacpac");
        TestPackage.Write(path, elements);
        return DacpacReader.Read(path).Model;
    }

    private static List<string> Keys(TableCreation creation) =>
        [.. creation.Keys.Select(k => $"{k.Name} {k.Kind} {k.IsUnique} {k.Clustered ?? (k.Kind == DeclaredKeyKind.PrimaryKey)} {string.Join(",", k.Columns)} {string.Join(",", k.Included)}").Order(StringComparer.Ordinal)];
}
