using System.Globalization;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A statement that names an object in another case than the script's own, where an object of the name it writes stood before the script. Where case counts, it runs, and says
/// nothing of the script's.
/// </summary>
public partial class NameClaimObservationTests
{
    private const string CaseCounts = "Latin1_General_100_CS_AS";
    private const string CaseIgnored = "Latin1_General_100_CI_AS";

    private const string WithoutKey = "CREATE TABLE dbo.obs_Item (id int NOT NULL);";
    private const string Checks = "CREATE TABLE dbo.obs_Item (k varchar(5) NOT NULL CONSTRAINT ck_k CHECK (k IN ('a','b')));";
    private const string SchemaOfA = "N'<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\" targetNamespace=\"urn:a\"><xs:element name=\"a\"/></xs:schema>'";
    private const string SchemaOfB = "N'<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\" targetNamespace=\"urn:b\"><xs:element name=\"b\"/></xs:schema>'";

    /// <summary>What stood before the script, the script, which haruspex is given alone but for its rows, and what <c>dbo.p</c> returns.</summary>
    public static TheoryData<string, string[], string> BesideAnother { get; } = new()
    {
        {
            "CREATE TABLE dbo.obs_item (id int NOT NULL);",
            [WithoutKey, "ALTER TABLE dbo.obs_item ADD CONSTRAINT pk_item PRIMARY KEY (id);", "INSERT dbo.obs_Item VALUES (1), (1);", "CREATE PROCEDURE dbo.p AS SELECT id FROM dbo.obs_Item WHERE id = 1;"],
            "1, 1"
        },
        {
            "CREATE TABLE dbo.obs_item (id int NOT NULL);",
            [WithoutKey, "ALTER TABLE dbo.obs_item ADD CONSTRAINT uq_item UNIQUE (id);", "INSERT dbo.obs_Item VALUES (1), (1);", "CREATE PROCEDURE dbo.p AS SELECT id FROM dbo.obs_Item WHERE id = 1;"],
            "1, 1"
        },
        {
            "CREATE TABLE dbo.obs_item (id int NOT NULL);",
            [WithoutKey, "CREATE UNIQUE INDEX ux_item ON dbo.obs_item (id);", "INSERT dbo.obs_Item VALUES (1), (1);", "CREATE PROCEDURE dbo.p AS SELECT id FROM dbo.obs_Item WHERE id = 1;"],
            "1, 1"
        },
        {
            "CREATE TABLE dbo.obs_item (k varchar(5) NOT NULL);",
            [
                Checks + "\nGO\nALTER TABLE dbo.obs_Item NOCHECK CONSTRAINT ALL;\nGO\nALTER TABLE dbo.obs_item WITH CHECK CHECK CONSTRAINT ALL;",
                "INSERT dbo.obs_Item VALUES ('zz');", "CREATE PROCEDURE dbo.p AS SELECT k FROM dbo.obs_Item;",
            ],
            "zz"
        },
        {
            "CREATE TABLE dbo.obs_item (k varchar(5) MASKED WITH (FUNCTION = 'default()') NOT NULL);",
            [
                "CREATE TABLE dbo.obs_Item (k varchar(5) MASKED WITH (FUNCTION = 'default()') NOT NULL CONSTRAINT ck_k CHECK (k IN ('a','b')));\nGO\nALTER TABLE dbo.obs_item ALTER COLUMN k DROP MASKED;",
                "INSERT dbo.obs_Item VALUES ('a');", "CREATE PROCEDURE dbo.p AS SELECT k FROM dbo.obs_Item;",
            ],
            "xxxx"
        },
    };

    [Theory]
    [MemberData(nameof(BesideAnother))]
    public async Task What_a_statement_adds_to_a_table_that_stood_before_is_not_claimed_of_one_in_another_case(string stood, string[] script, string returned)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(CaseCounts);

        // Called by one who sees a masked column's mask.
        foreach (var batch in script.Prepend(stood).Append("CREATE USER obs_caller WITHOUT LOGIN;\nGO\nGRANT EXECUTE ON dbo.p TO obs_caller;").SelectMany(b => b.Split("\nGO\n")))
            await scratch.ExecuteAsync(batch, token);
        await using var connection = await scratch.OpenAsync(token);
        await using var command = new SqlCommand("EXECUTE AS USER = 'obs_caller'; EXEC dbo.p;", connection);
        await using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<string>();
        while (await reader.ReadAsync(token))
            rows.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);
        Assert.Equal(returned, string.Join(", ", rows));

        var read = string.Join("\nGO\n", script.Where(b => !b.StartsWith("INSERT", StringComparison.Ordinal)));
        foreach (var catalog in new[] { "DATABASE_DEFAULT", null })
            Assert.Null(Broken(InferProcedure.InferUnder(CaseCounts, catalog, "dbo.p", ("a.sql", read)), rows));
    }

    [Theory]
    [InlineData(CaseCounts, 1)]
    [InlineData(CaseIgnored, 2)]
    public async Task A_schema_added_to_a_collection_in_another_case_is_its_own_where_case_is_ignored(string collation, int elements)
    {
        const string script = "CREATE XML SCHEMA COLLECTION dbo.obs_Item AS " + SchemaOfA + ";\nGO\nALTER XML SCHEMA COLLECTION dbo.obs_item ADD " + SchemaOfB + ";";
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(collation);
        if (collation == CaseCounts)
            await scratch.ExecuteAsync("CREATE XML SCHEMA COLLECTION dbo.obs_item AS " + SchemaOfA, token);
        foreach (var batch in script.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var connection = await scratch.OpenAsync(token);
        await using var command = new SqlCommand(
            "SELECT COUNT(*) FROM sys.xml_schema_elements AS e JOIN sys.xml_schema_collections AS c ON c.xml_collection_id = e.xml_collection_id WHERE c.name = 'obs_Item';", connection);
        Assert.Equal(elements, await command.ExecuteScalarAsync(token));

        // Each schema has one element.
        using var dir = new TempDirectory();
        dir.File("a.sql", script);
        var read = SqlScriptFolder.Read(dir.Path, collation: collation, catalogCollation: CatalogCollations.DatabaseDefault);
        Assert.Equal(elements, Assert.Single(read.Model.XmlSchemaCollections).Schemas.Count);
    }
}
