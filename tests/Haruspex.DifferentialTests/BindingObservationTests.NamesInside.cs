using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

// Which names a source that holds another table puts in scope: the rule DmlTarget.NamedInside and DmlTarget.Alias state, for every
// table reference ScriptDom has with a table, or a table's name, inside it.
public partial class BindingObservationTests
{
    [Fact]
    public async Task A_source_not_modelled_has_the_names_it_puts_in_scope()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in server.Those(
            "CREATE TABLE dbo.inside (id int NOT NULL PRIMARY KEY, w bigint NOT NULL, v varchar(20) NULL);",
            "CREATE TABLE dbo.d (id int NOT NULL PRIMARY KEY);",
            "ALTER DATABASE CURRENT SET CHANGE_TRACKING = ON;",
            "ALTER TABLE dbo.d ENABLE CHANGE_TRACKING;",
            "ALTER DATABASE SCOPED CONFIGURATION SET PREVIEW_FEATURES = ON;",
            "CREATE TABLE dbo.placed (id int NOT NULL PRIMARY KEY, e vector(3) NOT NULL); INSERT INTO dbo.placed VALUES (5, '[1,2,3]');",
            "CREATE VECTOR INDEX obs_near ON dbo.placed (e) WITH (METRIC = 'cosine');"))
        {
            await scratch.ExecuteAsync(batch, token);
        }

        // Each reads id through the name in a subquery whose enclosing query has a source of that name too, with an nvarchar(5) id:
        // so int (or smallint) says the subquery's source has the name, and nvarchar(5) that it doesn't.
        async Task<string> Read(string from, string name = "d", string column = "id")
        {
            var query = $"{(from.Contains("@v", StringComparison.Ordinal) ? "DECLARE @v vector(3) = '[1,2,3]'; " : "")}SELECT (SELECT TOP (1) {name}.{column} FROM {from}) AS x FROM (SELECT CAST(N'' AS nvarchar(5)) AS {column}) AS {name};";
            await using var connection = await scratch.OpenAsync(token);
#pragma warning disable CA2100 // Observation tests' own batches.
            await using var command = new SqlCommand($"SELECT system_type_name AS t FROM sys.dm_exec_describe_first_result_set(N'{query.Replace("'", "''", StringComparison.Ordinal)}', NULL, 0);", connection);
#pragma warning restore CA2100
            return (await ObservedCall.Read(command, errorsAsMessages: false, token)).ToString();
        }

        // The join inside {oj …}, and the table PREDICT and VECTOR_SEARCH read, are named in the query.
        Assert.Equal("t: int", await Read("{oj dbo.inside AS d LEFT OUTER JOIN dbo.inside AS e ON e.id = d.id}"));
        Assert.Equal("t: int", await Read("{oj dbo.inside AS e LEFT OUTER JOIN dbo.inside AS d ON e.id = d.id}"));
        Assert.Equal("t: int", await Read("{oj dbo.d LEFT OUTER JOIN dbo.inside AS e ON e.id = d.id}"));
        Assert.Equal("t: int", await Read("PREDICT(MODEL = 0x00, DATA = dbo.inside AS d) WITH (score float) AS p"));
        Assert.Equal("t: int", await Read("PREDICT(MODEL = 0x00, DATA = dbo.d) WITH (score float) AS p"));
        if (server.Has(ServerFeature.VectorType))
        {
            Assert.Equal("t: int", await Read("VECTOR_SEARCH(TABLE = dbo.placed AS d, COLUMN = e, SIMILAR_TO = @v, METRIC = 'cosine', TOP_N = 1) AS s"));
            Assert.Equal("t: int", await Read("VECTOR_SEARCH(TABLE = dbo.placed, COLUMN = e, SIMILAR_TO = @v, METRIC = 'cosine', TOP_N = 1) AS s", "placed"));
        }

        // ::fn_name(…) without an alias is named by its function.
        Assert.Equal("t: smallint", await Read("::fn_virtualfilestats(1, 1)", "fn_virtualfilestats", "DbId"));

        // PIVOT, UNPIVOT, CHANGETABLE and a derived table hide the name inside, and a rowset without an alias has none.
        Assert.Equal("t: nvarchar(5)", await Read("dbo.inside AS d PIVOT (MAX(w) FOR v IN ([x])) AS p"));
        Assert.Equal("t: nvarchar(5)", await Read("(SELECT id, w, w AS w2 FROM dbo.inside) AS d UNPIVOT (n FOR c IN (w, w2)) AS u"));
        Assert.Equal("t: nvarchar(5)", await Read("CHANGETABLE(CHANGES dbo.d, 0) AS c"));
        Assert.Equal("t: nvarchar(5)", await Read("CHANGETABLE(VERSION dbo.d, (id), (1)) AS c"));
        Assert.Equal("t: nvarchar(5)", await Read("(SELECT d.w FROM dbo.inside AS d) AS t"));
        Assert.Equal("t: nvarchar(5)", await Read("STRING_SPLIT('a,b', ',')", "string_split", "value"));
        Assert.Equal("t: nvarchar(5)", await Read("OPENJSON('[1]')", "openjson", "value"));
        Assert.Equal("t: nvarchar(5)", await Read("GENERATE_SERIES(1, 2)", "generate_series", "value"));
    }

    [Fact]
    public async Task A_write_through_a_name_inside_another_source_changes_the_table_it_names()
    {
        // A table called d stands by, which neither write touches: the alias inside {oj …} is the one written.
        const string Setup = """
            CREATE TABLE dbo.d (id nvarchar(5) NULL, n int NULL);
            INSERT INTO dbo.d VALUES (N'x', 5);
            CREATE TABLE dbo.obs_inside (id int NOT NULL, n int NULL);
            INSERT INTO dbo.obs_inside VALUES (1, 1);
            """;
        Assert.Equal(
            "before: 1 | n: null | n: 5 | id: 1",
            (await Run([Setup], """
                UPDATE d SET n = NULL OUTPUT deleted.n AS before FROM {oj dbo.obs_inside AS d LEFT OUTER JOIN dbo.obs_inside AS e ON e.id = d.id};
                SELECT n FROM dbo.obs_inside;
                SELECT n FROM dbo.d;
                DELETE d OUTPUT deleted.id FROM {oj dbo.obs_inside AS d LEFT OUTER JOIN dbo.obs_inside AS e ON e.id = d.id};
                """)).ToString());
    }

    [Fact]
    public async Task A_write_names_a_source_inside_an_odbc_join_or_a_vector_search_and_never_the_table_predict_reads()
    {
        // dbo.d, with an nvarchar(5) id, stands beside the source called d inside, whose id is an int: deleted.id says which is
        // written. Through PREDICT it is the table, or the CTE, of that name, and a name neither has is refused (208), though
        // OUTPUT reads d.id from what PREDICT reads.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in server.Those(
            "CREATE TABLE dbo.d (id nvarchar(5) NULL, n int NULL);",
            "CREATE TABLE dbo.inside (id int NOT NULL, n int NULL);",
            "CREATE TABLE dbo.placed (id int NOT NULL PRIMARY KEY, n int NULL, e vector(3) NOT NULL); INSERT INTO dbo.placed VALUES (5, 1, '[1,2,3]');",
            "ALTER DATABASE SCOPED CONFIGURATION SET PREVIEW_FEATURES = ON;",
            "CREATE VECTOR INDEX obs_near ON dbo.placed (e) WITH (METRIC = 'cosine');"))
        {
            await scratch.ExecuteAsync(batch, token);
        }

        async Task<string> Read(string batch)
        {
            await using var connection = await scratch.OpenAsync(token);
#pragma warning disable CA2100 // Observation tests' own batches.
            await using var command = new SqlCommand(batch, connection);
#pragma warning restore CA2100
            return (await ObservedCall.Read(command, errorsAsMessages: false, token)).ToString();
        }

        Task<string> Described(string query) =>
            Read($"SELECT system_type_name AS t FROM sys.dm_exec_describe_first_result_set(N'{query.Replace("'", "''", StringComparison.Ordinal)}', NULL, 0) ORDER BY column_ordinal;");

        const string Join = "{oj dbo.inside AS d LEFT OUTER JOIN dbo.inside AS e ON e.id = d.id}";
        const string Predict = "PREDICT(MODEL = 0x00, DATA = dbo.inside AS d) WITH (score float) AS p";
        const string Search = "VECTOR_SEARCH(TABLE = dbo.placed AS d, COLUMN = e, SIMILAR_TO = @v, METRIC = 'cosine', TOP_N = 1) AS s";
        Assert.Equal("t: int", await Described($"UPDATE d SET n = NULL OUTPUT deleted.id FROM {Join}"));
        Assert.Equal("t: int", await Described($"DELETE d OUTPUT deleted.id FROM {Join}"));
        if (server.Has(ServerFeature.VectorType))
            Assert.Equal("t: int", await Described($"DECLARE @v vector(3); DELETE d OUTPUT deleted.id FROM {Search}"));
        Assert.Equal("t: nvarchar(5)", await Described($"UPDATE d SET n = NULL OUTPUT deleted.id FROM {Predict}"));
        Assert.Equal("t: nvarchar(5)", await Described($"DELETE d OUTPUT deleted.id FROM {Predict}"));
        Assert.Equal("t: nvarchar(5);int", await Described($"UPDATE d SET n = NULL OUTPUT deleted.id, d.id AS read_id FROM {Predict}"));
        Assert.Equal("t: nvarchar(5)", await Described($"WITH c AS (SELECT id, n FROM dbo.d) UPDATE c SET n = NULL OUTPUT deleted.id FROM {Predict.Replace("AS d", "AS c", StringComparison.Ordinal)}"));

        // Run: a name no table has is an invalid one through PREDICT, and a table with a vector index takes no write (42231).
        Assert.Equal(" ! 208", await Read($"UPDATE z SET n = NULL FROM {Predict.Replace("AS d", "AS z", StringComparison.Ordinal)};"));
        if (server.Has(ServerFeature.VectorType))
            Assert.Equal(" ! 42231", await Read($"DECLARE @v vector(3) = '[1,2,3]'; DELETE d FROM {Search};"));
    }
}
