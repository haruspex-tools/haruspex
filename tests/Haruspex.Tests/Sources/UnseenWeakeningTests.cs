using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;

namespace Haruspex.Tests.Sources;

/// <summary>
/// Statements that weaken a claim where they can be missed: through a name that holds a variable.
/// </summary>
public class UnseenWeakeningTests
{
    private const string Bin = "CREATE TABLE dbo.bin (id int NOT NULL CONSTRAINT pk_bin PRIMARY KEY, qty int NOT NULL CONSTRAINT ck_bin CHECK (qty > 0));\nGO\n";

    private const string NoCheck = "ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL";

    private static DatabaseModel Read(params (string File, string Sql)[] files)
    {
        using var folder = new TempDirectory();
        foreach (var (file, sql) in files)
            folder.File(file, sql);
        return SqlScriptFolder.Read(folder.Path).Model;
    }

    private static readonly ObjectName Name = new("dbo", "bin");

    private static (bool Check, bool Key, bool Definition) Trusted(DatabaseModel model) =>
        (model.FindTable(Name)!.Checks[0].DisabledAt is null, model.FindTable(Name)!.UniqueKeys[0].DisabledAt is null, model.FindTableRedefinition(Name) is null);

    [Fact]
    public void A_table_a_script_creates_after_it_drops_one_through_a_variable_stands()
    {
        const string drop = "DROP TABLE [$(Schema)].[$(Table)];\nGO\n";

        Assert.True(Trusted(Read(("bin.sql", drop + Bin))).Definition);
        Assert.False(Trusted(Read(("bin.sql", Bin + drop))).Definition);
        Assert.False(Trusted(Read(("bin.sql", Bin), ("drop.sql", drop))).Definition);
    }

    [Theory]
    [InlineData("ALTER TABLE [$(Schema)].bin NOCHECK CONSTRAINT ALL;", false, true, true)]
    [InlineData("ALTER TABLE dbo.[$(Table)] NOCHECK CONSTRAINT ALL;", false, true, true)]
    [InlineData("ALTER TABLE [$(Schema)].[$(Table)] NOCHECK CONSTRAINT ALL;", false, true, true)]
    [InlineData("ALTER TABLE dbo.[b$(Rest)] NOCHECK CONSTRAINT ALL;", false, true, true)]
    [InlineData("ALTER TABLE dbo.bin NOCHECK CONSTRAINT [$(Check)];", false, true, true)]
    [InlineData("BULK INSERT [$(Schema)].bin FROM '/data/bin.csv';", false, true, true)]
    [InlineData("ALTER INDEX pk_bin ON [$(Schema)].bin DISABLE;", true, false, true)]
    [InlineData("ALTER INDEX [$(Key)] ON dbo.bin DISABLE;", true, false, true)]
    [InlineData("ALTER TABLE [$(Schema)].bin ALTER COLUMN qty int NULL;", true, true, false)]
    [InlineData("IF 1 = 1 CREATE TABLE [$(Schema)].bin (id int);", true, true, false)]
    [InlineData("DROP TABLE [$(Schema)].[$(Table)];", true, true, false)]

    // What is written of the name says it is another table, constraint or key.
    [InlineData("ALTER TABLE [$(Schema)].other NOCHECK CONSTRAINT ALL;", true, true, true)]
    [InlineData("ALTER TABLE far.[$(Table)] NOCHECK CONSTRAINT ALL;", true, true, true)]
    [InlineData("ALTER TABLE dbo.[$(Prefix)_x] NOCHECK CONSTRAINT ALL;", true, true, true)]
    [InlineData("ALTER TABLE dbo.bin NOCHECK CONSTRAINT [uq_$(Check)];", true, true, true)]
    [InlineData("ALTER TABLE [$(Schema)].other ALTER COLUMN qty int NULL;", true, true, true)]
    [InlineData("ALTER TABLE [$(Schema)].bin REBUILD;", true, true, true)]

    // The script sets it, so it is known.
    [InlineData(":setvar Schema far\nALTER TABLE [$(Schema)].bin NOCHECK CONSTRAINT ALL;", true, true, true)]
    [InlineData(":setvar Schema dbo\nALTER TABLE [$(Schema)].bin NOCHECK CONSTRAINT ALL;", false, true, true)]
    public void A_name_through_a_variable_nothing_sets_may_be_any_table_the_rest_of_it_allows(string script, bool check, bool key, bool definition) =>
        Assert.Equal((check, key, definition), Trusted(Read(("bin.sql", Bin), ("load.sql", script))));

    [Fact]
    public void A_check_validated_through_a_variable_is_not_trusted_again()
    {
        Assert.False(Trusted(Read(("bin.sql", $"{Bin}{NoCheck};\nGO\nALTER TABLE [$(Schema)].bin WITH CHECK CHECK CONSTRAINT ALL;"))).Check);
        Assert.True(Trusted(Read(("bin.sql", $"{Bin}ALTER TABLE [$(Schema)].bin NOCHECK CONSTRAINT ALL;\nGO\nALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL;"))).Check);
    }

    [Fact]
    public void A_table_defined_through_a_variable_may_be_the_one_a_statement_names()
    {
        const string defined = "CREATE TABLE [$(Schema)].bin (id int NOT NULL PRIMARY KEY, qty int NOT NULL CHECK (qty > 0));\nGO\n";
        static Table Defined(string script, out Redefinition? changed)
        {
            var model = Read(("bin.sql", defined), ("load.sql", script));
            changed = model.FindTableRedefinition(new ObjectName("$(Schema)", "bin"));
            return model.FindTable(new ObjectName("$(Schema)", "bin"))!;
        }

        Assert.NotNull(Defined(NoCheck, out _).Checks[0].DisabledAt);
        Assert.Null(Defined("ALTER TABLE dbo.other NOCHECK CONSTRAINT ALL", out _).Checks[0].DisabledAt);
        Defined("ALTER TABLE dbo.bin ALTER COLUMN qty int NULL", out var altered);
        Defined("ALTER TABLE dbo.other ALTER COLUMN qty int NULL", out var other);
        Assert.NotNull(altered);
        Assert.Null(other);
    }

    [Fact]
    public void A_mask_added_through_a_variable_masks_and_one_dropped_through_one_stays()
    {
        const string masked = "CREATE TABLE dbo.bin (id int NOT NULL, tag varchar(9) MASKED WITH (FUNCTION = 'default()') NOT NULL);\nGO\n";
        static string?[] Masks(string sql) => [.. Read(("bin.sql", sql)).FindTable(Name)!.Columns.Select(c => c.Mask)];

        Assert.Equal([null, "default()"], Masks(masked));
        Assert.Equal(["default()", "default()"], Masks(masked + "ALTER TABLE [$(Schema)].bin ALTER COLUMN id ADD MASKED WITH (FUNCTION = 'default()');"));
        Assert.Equal([null, null], Masks(masked + "ALTER TABLE dbo.bin ALTER COLUMN tag DROP MASKED;"));
        Assert.Equal([null, "default()"], Masks(masked + "ALTER TABLE [$(Schema)].bin ALTER COLUMN tag DROP MASKED;"));
        Assert.Equal([null, "default()"], Masks(masked + "ALTER TABLE dbo.bin ALTER COLUMN [$(Column)] DROP MASKED;"));
    }
}
