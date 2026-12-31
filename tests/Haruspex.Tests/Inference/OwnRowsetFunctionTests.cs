using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Graph;
using Haruspex.SqlServer.Inference;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Sources;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A call of a built-in rowset function by a name that an object of the project has too (<see cref="OwnRowsetFunctions"/>, observed: OwnRowsetFunctionObservationTests). Why:
/// docs/decisions/0294-a-built-in-rowset-function-s-name-is-the-project-s-below-its-level.md.
/// </summary>
public class OwnRowsetFunctionTests
{
    // Each of the five: its call's name and arguments, the parameters of a function of the project's that takes them, and the least level that has it.
    private static readonly (string Name, string Arguments, string Parameters, int From)[] Five =
    [
        ("string_split", "@doc, N','", "@a nvarchar(200), @b nvarchar(5)", 130),
        ("openjson", "@doc", "@a nvarchar(200)", 130),
        ("generate_series", "1, 3", "@a int, @b int", 160),
        ("regexp_matches", "@doc, N'a'", "@a nvarchar(200), @b nvarchar(5)", 170),
        ("regexp_split_to_table", "@doc, N','", "@a nvarchar(200), @b nvarchar(5)", 170),
    ];

    /// <summary>Each of the five.</summary>
    public static TheoryData<string> Names { get; } = [.. Five.Select(f => f.Name)];

    private static (string Name, string Arguments, string Parameters, int From) Of(string name) => Five.Single(f => f.Name == name);

    /// <summary>A table-valued function of the project's: what it gives is neither named nor typed as any built-in's.</summary>
    private static string Own(string name, string parameters, string schema = "dbo") =>
        $"CREATE FUNCTION {schema}.{name}({parameters}) RETURNS TABLE AS RETURN SELECT CAST(7 AS int) AS mine, i.label FROM dbo.item AS i WHERE i.id = 1;";

    private const string Item = "CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, label nvarchar(200) NULL);";

    private static DatabaseModel Model(int? level, string[] scripts, string? collation = null, params UnreadPart[] unread)
    {
        using var dir = new TempDirectory();
        dir.File("schema.sql", string.Join("\nGO\n", scripts));
        var read = SqlScriptFolder.Read(dir.Path, collation: collation, catalogCollation: collation is null ? null : CatalogCollations.DatabaseDefault);
        Assert.True(read.Diagnostics.Count == 0, string.Join("\n", read.Diagnostics));
        var model = unread.Length == 0
            ? read.Model
            : new DatabaseModel(read.Model.Tables, read.Model.UserTypes, read.Model.Procedures, read.Model.Functions, read.Model.Views, read.Model.Synonyms, read.Model.Triggers, read.Model.CascadingKeys, read.Model.TableRedefinitions) { Unread = [.. unread] };
        return model.WithDeclaredCollation(collation).WithDeclaredCatalogCollation(collation is null ? null : CatalogCollations.DatabaseDefault).WithDeclaredLevel(level);
    }

    private static Succeeded<IrDocument> InferIn(DatabaseModel model, string? query = null) => query is null
        ? IrInference.Infer(model, [.. model.Procedures.Select(p => p.Name)])
        : IrInference.Infer(model, [], queries: [QueryFileReader.Parse(query, "queries/q.sql").Expected()]);

    private static Succeeded<IrDocument> Infer(int? level, params string[] scripts) => InferIn(Model(level, scripts));

    private static string[] ColumnNames(IrDocument doc) => [.. IrNavigation.Fields(doc).Select(f => f.Name ?? "")];

    [Theory]
    [MemberData(nameof(Names))]
    public void Below_its_level_a_call_gives_what_the_project_s_function_called_with_its_schema_gives(string name)
    {
        var (_, arguments, parameters, from) = Of(name);
        var full = name == "openjson" ? "dbo.[openjson]" : $"dbo.{name}";

        // The call's name is alone on its line, so that every place in the text is the same however it is written. Each stands alone, since one that can't be read hides the others.
        var inner = arguments.Replace("@doc", "i.label", StringComparison.Ordinal);
        (string Before, string Arguments, string After, bool IsTyped)[] statements =
        [
            ("SELECT * FROM", arguments, " AS x;", true),
            ("SELECT i.id, x.mine, x.label FROM dbo.item AS i LEFT JOIN", arguments, " AS x ON x.mine = i.id;", true),
            ("SELECT mine = (SELECT COUNT(*) FROM", arguments, ");", true),
            ("SELECT i.id, (SELECT x.label, x.mine FROM", inner, " AS x FOR JSON PATH) AS doc FROM dbo.item AS i;", true),
            ("SELECT i.id, x.mine FROM dbo.item AS i CROSS APPLY", inner, " AS x FOR JSON AUTO;", true),
            ("SELECT i.label AS mine FROM dbo.item AS i WHERE EXISTS (SELECT mine FROM", inner, ");", true),
            ("SELECT nowhere FROM", arguments, ";", false),
            ("DELETE x FROM", arguments, " AS x;", false),
            ("DELETE FROM", arguments, ";", false),
        ];

        foreach (var (before, given, after, isTyped) in statements)
        {
            string Text(string called) => $"{before}\n{called}(\n{given}){after}";
            string Module(string called) => Said(Infer(from - 10, Item, Own(name, parameters), $"CREATE PROCEDURE dbo.p @doc nvarchar(200) AS\n{Text(called)}"));
            string File(string called) => Said(InferIn(Model(from - 10, [Item, Own(name, parameters)]), Text(called)));

            Assert.Equal(Module(full), Module(name));
            Assert.Equal(File(full), File(name));
            Assert.Equal(isTyped, Module(name).Contains("\"mine\"", StringComparison.Ordinal));
        }

        // The text of the call aside, the whole document and every warning.
        string Said(Succeeded<IrDocument> inferred) =>
            (IrJsonWriter.Write(inferred.Value) + string.Join("\n", inferred.Diagnostics)).Replace(full + "(", name + "(", StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void From_its_level_a_call_gives_the_built_in_s_rows_whatever_the_project_has(string name)
    {
        var (_, arguments, parameters, from) = Of(name);
        string[] scripts = [Item, $"CREATE PROCEDURE dbo.p @doc nvarchar(200) AS SELECT * FROM {name}({arguments}) AS x;"];

        var without = Infer(from, scripts);
        var with = Infer(from, [.. scripts, Own(name, parameters)]);

        Assert.Equal(IrJsonWriter.Write(without.Value), IrJsonWriter.Write(with.Value));
        Assert.DoesNotContain("mine", ColumnNames(with.Value));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Where_the_level_is_not_known_a_call_the_project_s_function_may_answer_is_unknown(string name)
    {
        var (_, arguments, parameters, from) = Of(name);
        string[] scripts = [Item, Own(name, parameters)];
        var query = $"SELECT * FROM {name}({arguments}) AS x;";
        var full = name == "openjson" ? "dbo.[openjson]" : $"dbo.{name}";
        var why = $"below compatibility level {from} it is the project's function {full}, and from it SQL Server's own; the project doesn't give the level. Declare it as compatibilityLevel in the config file, or write {full} for the project's.";

        foreach (var inferred in new[] { Infer(null, [.. scripts, $"CREATE PROCEDURE dbo.p @doc nvarchar(200) AS {query}"]), InferIn(Model(null, scripts), arguments.Contains("@doc", StringComparison.Ordinal) ? $"-- @param @doc nvarchar(200)\n{query}" : query) })
        {
            Assert.EndsWith(why, Assert.Single(inferred.Value.Unknowns).Detail, StringComparison.Ordinal);
            Assert.Empty(inferred.Diagnostics);
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Where_the_project_has_no_object_of_the_name_nothing_changes(string name)
    {
        var (_, arguments, _, from) = Of(name);
        var procedure = $"CREATE PROCEDURE dbo.p @doc nvarchar(200) AS SELECT * FROM {name}({arguments}) AS x;";

        // One that has none, and one whose sales.f a procedure of dbo never finds.
        Assert.Equal(IrJsonWriter.Write(Infer(from, procedure).Value), IrJsonWriter.Write(Infer(null, procedure).Value));
        Assert.Equal(IrJsonWriter.Write(Infer(null, procedure).Value), IrJsonWriter.Write(Infer(null, procedure, Item, "CREATE SCHEMA sales;", Own(name, Of(name).Parameters, "sales")).Value));
        Assert.Single(Infer(from - 10, procedure).Diagnostics, d => d.Code == InferenceCodes.FailingStatement);
    }

    [Theory]
    // A call that succeeds can only be the built-in's: SQL Server refuses or fails every other.
    [InlineData("CREATE FUNCTION dbo.generate_series(@a int) RETURNS TABLE AS RETURN SELECT 1 AS mine;", true)]
    [InlineData("CREATE FUNCTION dbo.generate_series(@a int, @b int, @c int = 1) RETURNS TABLE AS RETURN SELECT 1 AS mine;", true)]
    [InlineData("CREATE FUNCTION dbo.generate_series(@a int, @b int) RETURNS int AS BEGIN RETURN 1; END;", true)]
    [InlineData("CREATE PROCEDURE dbo.generate_series @a int, @b int AS RETURN;", true)]
    [InlineData("CREATE TABLE dbo.generate_series (mine int);", true)]
    [InlineData("CREATE VIEW dbo.generate_series AS SELECT 1 AS mine;", true)]
    // The project's may answer.
    [InlineData("CREATE FUNCTION dbo.generate_series(@a int, @b int) RETURNS @r TABLE (mine int) AS BEGIN RETURN; END;", false)]
    [InlineData("CREATE SYNONYM dbo.generate_series FOR dbo.steps;", false)]
    [InlineData("CREATE SYNONYM dbo.generate_series FOR elsewhere.dbo.steps;", false)]
    public void Where_the_level_is_not_known_only_what_could_answer_the_call_makes_it_unknown(string script, bool isBuiltIns)
    {
        var doc = IrInference.Infer(Model(null, [script, "CREATE PROCEDURE dbo.p AS SELECT * FROM generate_series(1, 3) AS x;"]), [new ObjectName("dbo", "p")]).Value;

        Assert.Equal(isBuiltIns, doc.Unknowns.Count == 0);
    }

    [Fact]
    public void An_inline_function_of_the_name_means_the_built_in_by_it_and_a_multi_statement_one_may_mean_itself()
    {
        const string Caller = "CREATE PROCEDURE dbo.p AS SELECT * FROM dbo.generate_series(1, 3) AS x;";

        const string Wrapper = "CREATE FUNCTION dbo.generate_series(@a int, @b int) RETURNS TABLE AS RETURN SELECT s.value AS mine FROM generate_series(@a, @b) AS s;";

        Assert.Empty(Infer(null, Wrapper, Caller).Value.Unknowns);

        // Below the level it would read itself, which SQL Server refuses, so nothing is claimed of it.
        Assert.NotEmpty(Infer(150, Wrapper, Caller).Value.Unknowns);
        var model = Model(null, ["CREATE FUNCTION dbo.generate_series(@a int, @b int) RETURNS @r TABLE (mine int) AS BEGIN INSERT INTO @r SELECT * FROM generate_series(@a, @b); RETURN; END;"]);
        InferIn(model);
        Assert.IsType<SchemaObjectFunctionTableReference>(Assert.Single(Sources(((SqlBody)((TableFunction)model.Functions[0]).Body).Statements)));
    }

    [Fact]
    public void In_a_query_file_the_caller_s_schema_decides_so_any_schema_s_function_may_answer()
    {
        string[] scripts = [Item, "CREATE SCHEMA sales;", Own("generate_series", "@a int, @b int", "sales")];
        const string Query = "SELECT * FROM generate_series(1, 3) AS x;";

        Assert.Contains("the project's function sales.generate_series", Assert.Single(InferIn(Model(null, scripts), Query).Value.Unknowns).Detail, StringComparison.Ordinal);
        Assert.Contains("mine", ColumnNames(InferIn(Model(150, scripts), Query).Value));
        Assert.Contains(
            "the project's function dbo.generate_series or function sales.generate_series",
            Assert.Single(InferIn(Model(null, [.. scripts, Own("generate_series", "@a int, @b int")]), Query).Value.Unknowns).Detail,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_module_finds_its_own_schema_s_function_first_and_then_dbo_s()
    {
        string[] scripts = [Item, "CREATE SCHEMA sales;", "CREATE PROCEDURE sales.p AS SELECT * FROM generate_series(1, 3) AS x;", Own("generate_series", "@a int, @b int")];

        Assert.Contains("mine", ColumnNames(Infer(150, scripts).Value));
        Assert.Contains("function dbo.generate_series", Assert.Single(Infer(null, scripts).Value.Unknowns).Detail, StringComparison.Ordinal);

        // A procedure of the name in its own schema hides dbo's function, and the call fails.
        Assert.Empty(IrInference.Infer(Model(null, [.. scripts, "CREATE PROCEDURE sales.generate_series AS RETURN;"]), [new ObjectName("sales", "p")]).Value.Unknowns);
    }

    [Fact]
    public void The_collation_decides_whether_a_name_in_another_case_is_the_function_s()
    {
        string[] scripts = [Item, Own("generate_series", "@a int, @b int"), "CREATE PROCEDURE dbo.p AS SELECT * FROM GENERATE_SERIES(1, 3) AS x;"];

        Assert.NotEmpty(InferIn(Model(null, scripts, "Latin1_General_100_CI_AS")).Value.Unknowns);
        Assert.Empty(InferIn(Model(null, scripts, "Latin1_General_100_CS_AS")).Value.Unknowns);
        Assert.Contains("mine", ColumnNames(InferIn(Model(150, scripts, "Latin1_General_100_CI_AS")).Value));
    }

    [Fact]
    public void A_parameter_the_project_s_openjson_may_take_is_not_claimed_to_hold_json()
    {
        static IrParameter Doc(int? level, params string[] more) =>
            Assert.Single(IrNavigation.Object(Infer(level, [Item, .. more, "CREATE PROCEDURE dbo.p @doc nvarchar(200) AS SELECT x.[key] FROM openjson(@doc) AS x;"]).Value, "dbo.p").Parameters);
        var own = Own("openjson", "@a nvarchar(200)");

        Assert.NotNull(Doc(null).InferredContent);
        Assert.NotNull(Doc(130, own).InferredContent);
        Assert.Null(Doc(null, own).InferredContent);
        Assert.Null(Doc(120, own).InferredContent);
    }

    [Fact]
    public void Openjson_with_a_with_clause_and_a_name_in_brackets_mean_what_they_do_without_a_project_s_function()
    {
        const string With = "CREATE PROCEDURE dbo.p @doc nvarchar(200) AS SELECT * FROM openjson(@doc) WITH (a int) AS x;";
        var own = Own("openjson", "@a nvarchar(200)");

        Assert.Equal(["a"], ColumnNames(Infer(null, Item, own, With).Value));
        Assert.Equal(IrJsonWriter.Write(Infer(120, Item, With).Value), IrJsonWriter.Write(Infer(120, Item, With, own).Value));
        Assert.Contains("mine", ColumnNames(Infer(null, Item, own, "CREATE PROCEDURE dbo.p @doc nvarchar(200) AS SELECT * FROM [openjson](@doc) AS x;").Value));
    }

    [Fact]
    public void Below_its_level_a_name_that_may_find_an_object_ends_no_call_and_is_not_warned_of()
    {
        const string Procedure = "CREATE PROCEDURE dbo.p AS SELECT 1 AS first; SELECT * FROM string_split(N'a', N',') AS x;";
        string[] steps = [Item, Own("steps", "@a nvarchar(200), @b nvarchar(5)")];

        var synonym = Infer(120, [.. steps, "CREATE SYNONYM dbo.string_split FOR dbo.steps;", Procedure]);
        Assert.Empty(synonym.Diagnostics);
        Assert.Equal(["mine", "label"], [.. IrNavigation.Fields(synonym.Value, 1).Select(f => f.Name ?? "")]);

        var renamed = Infer(120, [.. steps, "EXEC sp_rename 'dbo.steps', 'string_split';", Procedure]);
        Assert.DoesNotContain(renamed.Diagnostics, d => d.Code == InferenceCodes.FailingStatement);
        Assert.Equal(2, IrNavigation.Results(renamed.Value).Count);

        Assert.Single(Infer(120, [.. steps, Procedure]).Diagnostics, d => d.Code == InferenceCodes.FailingStatement);
    }

    [Theory]
    [InlineData(120, false)]
    [InlineData(null, false)]
    [InlineData(130, true)]
    public void Where_a_part_of_the_project_was_not_read_the_function_may_be_in_it(int? level, bool isBuiltIns)
    {
        var inferred = InferIn(Model(level, ["CREATE PROCEDURE dbo.p AS SELECT * FROM string_split(N'a', N',') AS x;"], null, new UnreadPart("quay.dacpac", "crane.dacpac")));

        Assert.Empty(inferred.Diagnostics);
        if (isBuiltIns)
            Assert.Equal(["value"], ColumnNames(inferred.Value));
        else
            Assert.EndsWith("It may be defined in quay.dacpac, which crane.dacpac refers to and which was not found.", Assert.Single(inferred.Value.Unknowns).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_view_that_finds_only_another_schema_s_function_is_refused_and_warned_of()
    {
        var inferred = Infer(120, Item, "CREATE SCHEMA sales;", Own("string_split", "@a nvarchar(200), @b nvarchar(5)", "sales"), "CREATE VIEW dbo.v AS SELECT x.value FROM string_split(N'a', N',') AS x;");

        Assert.Contains("STRING_SPLIT needs compatibility level 130", Assert.Single(inferred.Diagnostics, d => d.Code == InferenceCodes.RefusedObject).Message, StringComparison.Ordinal);
    }

    /// <summary>The built-in fails with an empty separator, so a query of it writes nothing; the project's function takes one, and may give several rows.</summary>
    [Theory]
    [InlineData(120, true)]
    [InlineData(null, true)]
    [InlineData(130, false)]
    public void A_constant_the_built_in_refuses_says_nothing_of_the_project_s_function(int? level, bool isWarned)
    {
        var inferred = Infer(
            level,
            Item,
            "CREATE FUNCTION dbo.string_split(@a nvarchar(200), @b nvarchar(5)) RETURNS TABLE AS RETURN SELECT i.label AS value FROM dbo.item AS i;",
            "CREATE PROCEDURE dbo.p AS SELECT x.value FROM string_split(N'a', N'') AS x FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;");

        Assert.Equal(isWarned, inferred.Diagnostics.Any(d => d.Code == InferenceCodes.SeveralObjects));
    }

    /// <summary>A module of another database is read by that database's level and objects, whatever the level of the one that reads it.</summary>
    [Theory]
    [InlineData(120, "string_split", true)]
    [InlineData(120, "dbo.string_split", true)]
    [InlineData(null, "string_split", true)]
    [InlineData(170, "string_split", false)]
    public void Another_database_s_call_loses_the_rows_its_own_function_loses(int? level, string called, bool isLost)
    {
        var other = Model(level,
        [
            "CREATE FUNCTION dbo.string_split(@a nvarchar(50), @b nvarchar(5)) RETURNS TABLE AS RETURN SELECT u.v AS value FROM (SELECT CAST(NULL AS nvarchar(50)) AS k) AS d UNPIVOT (v FOR n IN (k)) AS u;",
            $"CREATE VIEW dbo.crane AS SELECT s.value FROM {called}(N'a', N',') AS s;",
            $"CREATE FUNCTION dbo.first_crane() RETURNS nvarchar(50) AS BEGIN RETURN (SELECT TOP (1) s.value FROM {called}(N'a', N',') AS s); END;",
        ]);
        foreach (var (read, isView) in new[] { ("(SELECT TOP (1) v.value FROM quay.dbo.crane AS v)", true), ("quay.dbo.first_crane()", false) })
        {
            var condition = $"CASE WHEN {read} IS NULL THEN 1 ELSE 2 END";
            var own = Model(170, [$"CREATE PROCEDURE dbo.p AS DECLARE @x int; SET @x = {condition}; SELECT @x AS x; SELECT {condition} AS y;"]);
            var doc = InferIn(new DatabaseModel(own.Tables, own.UserTypes, own.Procedures, own.Functions, own.Views, own.Synonyms, own.Triggers, own.CascadingKeys, own.TableRedefinitions)
            {
                Databases = new Dictionary<string, DatabaseModel> { ["quay"] = other },
            }.WithDeclaredLevel(170)).Value;

            Assert.Equal(isLost, IrNavigation.Field(doc, "x").NullableBecause.Count > 0);

            // A call of a scalar function may repeat the row whatever it reads, so nothing is claimed there.
            Assert.Equal(!isView ? IrCardinality.Many : isLost ? IrCardinality.AtMostOne : IrCardinality.One, IrNavigation.Results(doc)[1].Cardinality);
        }
    }

    [Fact]
    public void One_tree_is_read_at_each_level_in_turn()
    {
        // The same bodies in three models, as DatabaseModel.WithLevel shares them.
        var model = Model(null, [Item, Own("string_split", "@a nvarchar(200), @b nvarchar(5)"), "CREATE PROCEDURE dbo.p AS SELECT * FROM string_split(N'a', N',') AS x;"]);

        for (var round = 0; round < 2; round++)
        {
            Assert.Equal(["mine", "label"], ColumnNames(InferIn(model.WithLevel(120)).Value));
            Assert.Equal(["value"], ColumnNames(InferIn(model.WithLevel(170)).Value));
            Assert.Single(InferIn(model).Value.Unknowns);
        }
    }

    /// <summary>A model read for a graph holds a second reading of each definition over the same tree, and a function that calls itself by the name is known in both.</summary>
    [Fact]
    public void A_graph_of_the_objects_leaves_a_wrapper_of_the_built_in_typed()
    {
        using var dir = new TempDirectory();
        dir.File("schema.sql", """
            CREATE FUNCTION dbo.generate_series(@a int, @b int) RETURNS TABLE AS RETURN SELECT s.value AS mine FROM generate_series(@a, @b) AS s;
            GO
            CREATE PROCEDURE dbo.p AS SELECT x.mine FROM dbo.generate_series(1, 3) AS x;
            GO
            SELECT g.value FROM generate_series(1, 3) AS g;
            """);
        var model = SqlScriptFolder.Read(dir.Path, statements: true).Model;
        var before = IrJsonWriter.Write(InferIn(model).Value);
        var wrapper = ((InlineFunction)model.Functions[0]).Query;

        ObjectGraph.Of(model);

        Assert.IsType<GlobalFunctionTableReference>(Assert.Single(Sources(wrapper)));
        Assert.Equal(before, IrJsonWriter.Write(InferIn(model).Value));
        Assert.Empty(InferIn(model).Value.Unknowns);

        // A script's own statement is no function's, so the project's may be what it calls.
        var statement = Assert.Single(model.Kept!.Statements).Statements;
        var once = Assert.Single(Sources(statement));
        Assert.IsType<SchemaObjectFunctionTableReference>(once);
        OwnRowsetFunctions.Settle(model);
        Assert.Same(once, Assert.Single(Sources(statement)));
    }

    [Fact]
    public void Reading_a_model_again_changes_no_tree()
    {
        var model = Model(null, [Item, Own("string_split", "@a nvarchar(200), @b nvarchar(5)"), "CREATE PROCEDURE dbo.p AS SELECT * FROM string_split(N'a', N',') AS x;"]);
        var body = ((SqlBody)model.Procedures[0].Body).Statements;

        OwnRowsetFunctions.Settle(model);
        var once = Assert.Single(Sources(body));

        // As another reader goes through a tree: a list that is written to, though with what it held, fails its enumeration.
        var sources = ((QuerySpecification)((SelectStatement)body.Statements[0]).QueryExpression).FromClause.TableReferences;
        using var reading = sources.GetEnumerator();
        OwnRowsetFunctions.Settle(model);
        Assert.True(reading.MoveNext());

        Assert.Same(once, Assert.Single(Sources(body)));
    }

    [Fact]
    public void Every_place_the_parser_keeps_a_table_source_in_is_looked_at()
    {
        // One that a later parser adds would be read as the built-in's whatever the level. OUTPUT … INTO and RECEIVE … INTO take a table's or a variable's name, and VECTOR_SEARCH a
        // table's, never a call; a write's target is an ordinary call already.
        var places = typeof(TSqlFragment).Assembly.GetExportedTypes()
            .SelectMany(t => t.GetProperties().Where(p => p.DeclaringType == t && (typeof(TableReference).IsAssignableFrom(p.PropertyType) || typeof(IEnumerable<TableReference>).IsAssignableFrom(p.PropertyType))).Select(p => $"{t.Name}.{p.Name}"))
            .Order(StringComparer.Ordinal);

        Assert.Equal(
            [
                "DataModificationSpecification.Target",
                "FromClause.PredictTableReference",
                "FromClause.TableReferences",
                "JoinParenthesisTableReference.Join",
                "JoinTableReference.FirstTableReference",
                "JoinTableReference.SecondTableReference",
                "MergeSpecification.TableReference",
                "OdbcQualifiedJoinTableReference.TableReference",
                "OutputIntoClause.IntoTable",
                "PivotedTableReference.TableReference",
                "PredictTableReference.DataSource",
                "ReceiveStatement.Into",
                "UnpivotedTableReference.TableReference",
                "VectorSearchTableReference.Table",
            ],
            places);
    }

    [Theory]
    [InlineData("SELECT * FROM string_split(N'a', N',') AS s")]
    [InlineData("SELECT * FROM dbo.item AS i CROSS JOIN string_split(N'a', N',') AS s")]
    [InlineData("SELECT * FROM string_split(N'a', N',') AS s LEFT JOIN dbo.item AS i ON 1 = 1")]
    [InlineData("SELECT * FROM (string_split(N'a', N',') AS s CROSS JOIN dbo.item AS i)")]
    [InlineData("SELECT * FROM {oj string_split(N'a', N',') AS s LEFT OUTER JOIN dbo.item AS i ON 1 = 1}")]
    [InlineData("SELECT * FROM string_split(N'a', N',') AS s PIVOT (MAX(label) FOR mine IN ([7])) AS q")]
    [InlineData("SELECT * FROM string_split(N'a', N',') AS s UNPIVOT (v FOR n IN (label)) AS q")]
    [InlineData("MERGE INTO dbo.item AS i USING string_split(N'a', N',') AS s ON i.id = s.mine WHEN MATCHED THEN DELETE")]
    [InlineData("INSERT INTO dbo.item (id) SELECT mine FROM string_split(N'a', N',')")]
    [InlineData("WITH c AS (SELECT * FROM string_split(N'a', N',')) SELECT * FROM c")]
    [InlineData("IF EXISTS (SELECT * FROM string_split(N'a', N',')) PRINT 'one'")]
    public void A_call_is_the_project_s_wherever_it_stands(string statement)
    {
        var model = Model(120, [Item, Own("string_split", "@a nvarchar(200), @b nvarchar(5)"), $"CREATE PROCEDURE dbo.p AS {statement};"]);

        OwnRowsetFunctions.Settle(model);

        Assert.IsType<SchemaObjectFunctionTableReference>(Assert.Single(Sources(((SqlBody)model.Procedures[0].Body).Statements)));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void The_parser_reads_a_write_s_direct_target_as_an_ordinary_call(string name)
    {
        // As SQL Server does at every level (observed), so nothing need settle one.
        var call = $"{name}({Of(name).Arguments})";
        foreach (var statement in new[]
        {
            $"DELETE FROM {call}", $"DELETE {call}", $"UPDATE {call} SET label = N'b'", $"INSERT INTO {call} (label) VALUES (N'b')",
            $"MERGE INTO {call} AS s USING dbo.item AS i ON i.id = s.mine WHEN MATCHED THEN DELETE",
        })
        {
            var model = Model(null, [Item, $"CREATE PROCEDURE dbo.p @doc nvarchar(200) AS {statement};"]);
            Assert.IsType<SchemaObjectFunctionTableReference>(Assert.Single(Sources(((SqlBody)model.Procedures[0].Body).Statements)));
        }
    }

    /// <summary>The calls in a fragment, as the parser's nodes for a built-in or an ordinary one.</summary>
    private static List<TableReference> Sources(TSqlFragment fragment)
    {
        var finder = new CallFinder();
        fragment.Accept(finder);
        return finder.Found;
    }

    private sealed class CallFinder : TSqlFragmentVisitor
    {
        public List<TableReference> Found { get; } = [];

        public override void Visit(TableReference node)
        {
            if (node is GlobalFunctionTableReference or OpenJsonTableReference or SchemaObjectFunctionTableReference)
                Found.Add(node);
        }
    }
}
