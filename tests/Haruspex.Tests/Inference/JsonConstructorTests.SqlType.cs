using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Inference;

// The SQL type of JSON built here: json where a value given to the constructor is, and nvarchar(max) otherwise. Observed in
// JsonTypeObservationTests (A_constructor_given_a_json_value_is_json_and_any_other_is_nvarchar_max and the ones after it).
public partial class JsonConstructorTests
{
    /// <summary>Constructors that are of the type json, since a value given to them is.</summary>
    public static TheoryData<string> OfTypeJson =>
    [
        "json_object('a': j.body)",
        "json_array(j.body)",
        "json_object('a': j.id, 'b': j.body)",
        "json_object('a': j.doc ABSENT ON NULL)",
        "json_object('a': json_object('b': j.body))",
        "json_object('a': json_array(j.id RETURNING json))",
        "json_object('a': (SELECT j.body))",
        "json_object('a': json_query(j.body))",
        "json_object('a': json_modify(j.body, '$.z', 1))",
        "json_object('a': isnull(j.doc, j.body))",
        "json_object('a': d.v)",
        "json_object('a': d.w)",
        "json_object('a': j.id RETURNING json)",
        "(SELECT json_arrayagg(k.body) FROM dbo.j AS k)",
        "(SELECT json_objectagg(k.label: k.doc) FROM dbo.jl AS k)",
    ];

    /// <summary>Constructors that are nvarchar(max), since no value given to them is of the type json.</summary>
    public static TheoryData<string> OfTypeText =>
    [
        "json_object('a': j.id)",
        "json_object('a': NULL)",
        "json_object()",
        "json_object('a': json_object('b': j.id))",
        "json_object('a': json_query(j.note))",
        "json_object('a': cast(j.body AS nvarchar(max)))",
        "json_object('a': json_value(j.body, '$.a'))",
        "json_object('a': (SELECT j.body AS b FOR JSON PATH))",
        "json_object('a': d.t)",
        "json_object('a': o.v)",
    ];

    private static IrDocument Built(string select)
    {
        const string Json = """
            CREATE TABLE dbo.j (id int NOT NULL PRIMARY KEY, doc json NULL, body json NOT NULL, note nvarchar(max) NOT NULL);
            GO
            CREATE TABLE dbo.jl (label nvarchar(20) NOT NULL PRIMARY KEY, doc json NULL);
            GO
            """;
        return InferProcedure.Infer("*.*", ("tables.sql", Json), ("p.sql", $"""
            CREATE PROCEDURE dbo.p AS
            SELECT {select} AS r
            FROM dbo.j AS j
            CROSS APPLY (SELECT j.body AS v, json_object('c': j.body) AS w, json_object('c': j.id) AS t) AS d
            CROSS APPLY OPENJSON(j.note) WITH (v nvarchar(max) '$.v' AS JSON) AS o;
            """));
    }

    [Theory]
    [MemberData(nameof(OfTypeJson))]
    public void A_choice_of_json_of_the_type_json_is_never_claimed_to_be_text(string built)
    {
        foreach (var choice in (string[])[$"CASE WHEN j.id < 3 THEN {built} END", $"CASE WHEN j.id < 3 THEN {built} ELSE N'[]' END", $"iif(j.id < 3, {built}, NULL)", $"coalesce({built}, N'[]')"])
        {
            Assert.IsNotType<IrJsonText>(Sub(Built($"json_object('x': {choice})"), "x"));
            Assert.IsNotType<IrJsonText>(Sub(Built($"(SELECT {choice} AS x FOR JSON PATH)"), "x"));
        }
    }

    [Theory]
    [MemberData(nameof(OfTypeText))]
    public void A_case_of_json_built_as_text_is_still_text(string built)
    {
        Assert.IsType<IrJsonText>(Sub(Built($"json_object('x': CASE WHEN j.id < 3 THEN {built} END)"), "x"));
        Assert.IsType<IrJsonText>(Sub(Built($"(SELECT CASE WHEN j.id < 3 THEN {built} END AS x FOR JSON PATH)"), "x"));
    }

    [Theory]
    [MemberData(nameof(OfTypeJson))]
    public void The_length_of_json_of_the_type_json_is_an_int_null_only_where_it_is(string built)
    {
        foreach (var choice in (string[])[$"CASE WHEN j.id < 3 THEN {built} END", $"coalesce({built}, N'[]')", $"coalesce({built}, j.note)", built])
        {
            var length = Field(Built($"datalength({choice})"), "r");
            Assert.Equal((choice, "int"), (choice, Assert.IsType<IrScalar>(length.Type).Sql));
            Assert.Equal((choice, string.Join(",", Rules(Field(Built(choice), "r").NullableBecause))), (choice, string.Join(",", Rules(length.NullableBecause))));
        }
    }

    [Theory]
    [MemberData(nameof(OfTypeText))]
    public void The_length_of_a_case_of_json_built_as_text_is_a_bigint(string built) =>
        Assert.Equal(IrFormat.Int64, Assert.IsType<IrScalar>(Field(Built($"datalength(CASE WHEN j.id < 3 THEN {built} END)"), "r").Type).Format);

    [Theory]
    [InlineData("CASE WHEN j.id < 3 THEN j.body ELSE json_object('z': j.id) END")]
    [InlineData("CASE WHEN j.id < 3 THEN json_object('z': j.id) ELSE j.body END")]
    [InlineData("CASE WHEN j.id < 3 THEN json_query(j.body) ELSE (SELECT j.id AS z FOR JSON PATH) END")]
    [InlineData("CASE WHEN j.id < 3 THEN json_object('a': 1 RETURNING json) ELSE json_object('z': j.id) END")]
    public void One_result_of_the_type_json_makes_the_whole_case_json(string choice) =>
        Assert.IsNotType<IrJsonText>(Sub(Built($"(SELECT {choice} AS x FOR JSON PATH)"), "x"));

    [Theory]
    [InlineData("SELECT json_object('a': j.body) AS v FROM dbo.j AS j UNION ALL SELECT N'[]'")]
    [InlineData("SELECT json_object('a': j.id) AS v FROM dbo.j AS j UNION ALL SELECT j.body FROM dbo.j AS j")]
    public void A_union_with_json_of_the_type_json_is_never_claimed_to_be_text(string union)
    {
        var doc = InferProcedure.Infer("*.*", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p AS\nSELECT d.v FROM ({union}) AS d FOR JSON PATH;"));
        Assert.IsNotType<IrJsonText>(Field(doc, "v").Type);
    }

    [Theory]
    [InlineData("CASE WHEN j.id < 3 THEN json_object('a': j.body) END", IrNullRule.NoBranchMatched)]
    [InlineData("iif(j.id < 3, json_object('a': j.body), NULL)", IrNullRule.NullLiteral)]
    [InlineData("CASE WHEN j.id < 3 THEN json_object('a': j.id) ELSE json_object('a': j.body) END", null)]
    [InlineData("coalesce(json_object('a': j.body), N'{\"a\":1}')", null)]
    [InlineData("CASE WHEN j.id < 3 THEN json_object('a': j.body) ELSE N'{\"a\":1}' END", null)]
    public void A_choice_of_the_type_json_nests_as_the_json_of_its_results(string choice, IrNullRule? rule)
    {
        foreach (var built in (string[])[$"json_object('x': {choice})", $"(SELECT {choice} AS x FOR JSON PATH)"])
        {
            var doc = Built(built);
            var x = SubField(doc, "x");
            Assert.Equal(rule is { } only ? [only] : [], Rules(x.NullableBecause));
            Assert.All(Objects(x.Type), o => Assert.Equal("a", Assert.Single(doc.Types[o.Name].Fields).Name));
        }
    }

    /// <summary>Choices of a value of the type json and text that may not be JSON, with why each may be NULL.</summary>
    public static TheoryData<string, IrNullRule?> BesideText => new()
    {
        { "CASE WHEN j.id < 3 THEN j.body ELSE j.note END", null },
        { "CASE WHEN j.id < 3 THEN j.note ELSE j.body END", null },
        { "CASE WHEN j.id < 3 THEN j.note WHEN j.id < 5 THEN j.body END", IrNullRule.NoBranchMatched },
        { "CASE WHEN j.id < 3 THEN json_object('a': j.body) ELSE N'zz' END", null },
        { "CASE j.id WHEN 3 THEN j.doc ELSE j.note END", IrNullRule.NullableColumn },
        { "iif(j.id < 3, j.body, cast(j.note AS varchar(20)))", null },
        { "coalesce(j.doc, j.note)", null },
        { "isnull(j.doc, j.note)", null },
        { "isnull(json_query(j.doc), N'zz')", null },
        { "choose(2, j.body, j.note)", null },
        { "choose(j.id, j.note, j.body)", IrNullRule.OutOfRange },
        { "choose(j.id, j.body, json_object('a': j.id))", IrNullRule.OutOfRange },
    };

    [Theory]
    [MemberData(nameof(BesideText))]
    public void Text_beside_the_type_json_is_json_of_unknown_content_wherever_it_goes(string choice, IrNullRule? rule)
    {
        foreach (var built in (string[])[$"json_object('x': {choice})", $"(SELECT {choice} AS x FOR JSON PATH)"])
        {
            var x = SubField(Built(built), "x");
            Assert.Equal(IrUnknownReason.JsonShapeUnknown, Assert.IsType<IrUnknownType>(x.Type).Reason);
            Assert.Equal(rule is { } only ? [only] : [], Rules(x.NullableBecause));
        }

        // The value itself is JSON, as a json column is, and so is what json_query and a cast to json make of it.
        foreach (var read in (string[])[choice, $"json_query({choice})", $"cast({choice} AS json)", $"try_cast({choice} AS json)"])
        {
            var r = Field(Built(read), "r");
            var column = Field(Built(read.Replace(choice, "j.body", StringComparison.Ordinal)), "r");
            Assert.Equal((read, column.Type.GetType()), (read, r.Type.GetType()));
        }
    }

    [Theory]
    [InlineData("CASE WHEN j.id < 3 THEN j.body ELSE j.id END")]
    [InlineData("coalesce(j.doc, j.id)")]
    [InlineData("isnull(j.note, j.body)")]
    [InlineData("CASE WHEN j.id < 3 THEN json_query(j.note) ELSE N'zz' END")]
    [InlineData("isnull(json_query(j.note), N'zz')")]
    public void Json_beside_what_does_not_convert_to_it_and_text_beside_json_held_as_text_are_not_claimed_to_be_json(string choice)
    {
        var doc = Built($"json_object('x': {choice})");
        Assert.True(doc.Objects.All(o => o.Results is null) || Field(doc, "r").Type is IrUnknownType);
    }

    // Observed in Any_other_type_beside_json_is_refused_and_so_is_isnull_of_text_and_json.
    [Theory]
    [InlineData("j.id")]
    [InlineData("0x01")]
    [InlineData("CAST(j.id AS decimal(9,2))")]
    [InlineData("CAST(j.id AS bit)")]
    [InlineData("GETDATE()")]
    [InlineData("NEWID()")]
    [InlineData("CAST(j.note AS xml)")]
    public void A_constructor_of_the_type_json_beside_what_does_not_convert_to_json_is_not_claimed_to_be_json(string other)
    {
        foreach (var from in (string[])[
            $"(SELECT CASE WHEN j.id < 3 THEN json_object('a': j.body) ELSE {other} END AS v FROM dbo.j AS j) AS d",
            $"(SELECT coalesce(json_object('a': j.body), {other}) AS v FROM dbo.j AS j) AS d",
            $"(SELECT json_object('a': j.body) AS v FROM dbo.j AS j UNION ALL SELECT {other} FROM dbo.j AS j) AS d"])
        {
            var doc = Built($"(SELECT TOP (1) json_object('x': d.v) FROM {from})");
            Assert.True(doc.Objects.All(o => o.Results is null) || Field(doc, "r").Type is IrUnknownType, from);
        }
    }

    [Theory]
    [InlineData("N'[]'", false)]
    [InlineData("c.note", false)]
    [InlineData("json_object('a': 1)", true)]
    [InlineData("json_object('a': c.body)", true)]
    public void A_union_with_json_that_may_be_of_the_type_json_is_claimed_to_be_neither_text_nor_json(string other, bool holderIsKnown)
    {
        // Beside plain text, not even the object that holds it is known to be JSON.
        // What SELECT … INTO makes of a json column isn't tracked, so whether JSON built of it is of the type json isn't known.
        foreach (var union in (string[])["UNION", "UNION ALL"])
        {
            var doc = InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", $"""
                CREATE PROCEDURE dbo.p AS
                SELECT j.id, j.body, CAST(j.id AS nvarchar(20)) AS note INTO #c FROM dbo.j AS j;
                SELECT json_object('x': d.v) AS r FROM (SELECT json_object('a': c.body) AS v FROM #c AS c {union} SELECT {other} FROM #c AS c) AS d;
                """));
            Assert.IsType<IrUnknownType>(holderIsKnown ? Sub(doc, "x") : Field(doc, "r").Type);
        }
    }

    [Theory]
    [InlineData("SELECT j.body AS v FROM dbo.j AS j UNION ALL SELECT j.note FROM dbo.j AS j")]
    [InlineData("SELECT j.note AS v FROM dbo.j AS j UNION ALL SELECT json_object('a': j.body) FROM dbo.j AS j")]
    public void A_union_all_of_json_and_text_is_json_of_unknown_content(string union)
    {
        var doc = Built($"(SELECT TOP (1) json_object('x': d.v) FROM ({union}) AS d)");
        var x = SubField(doc, "x");
        Assert.Equal((IrUnknownReason.JsonShapeUnknown, 0), (Assert.IsType<IrUnknownType>(x.Type).Reason, x.NullableBecause.Count));
    }

    [Fact]
    public void A_union_all_with_json_of_the_type_json_nests_as_the_json_of_its_queries()
    {
        var doc = InferProcedure.Infer("*.*", ("tables.sql", Tables), ("p.sql", "CREATE PROCEDURE dbo.p AS\nSELECT d.v FROM (SELECT json_object('a': j.body) AS v FROM dbo.j AS j UNION ALL SELECT json_object('a': j.id) FROM dbo.j AS j) AS d FOR JSON PATH;"));
        Assert.NotEmpty(Objects(Field(doc, "v").Type));
    }

    [Theory]
    [InlineData("json_object('a': c.body)")]
    [InlineData("json_array(c.body)")]
    [InlineData("json_object('a': c.id, 'b': c.body)")]
    public void A_choice_of_json_that_may_be_of_the_type_json_is_claimed_to_be_neither_text_nor_json(string built)
    {
        // A column SELECT … INTO makes of a json column is json, which isn't tracked, so what is built of it has no known type.
        foreach (var choice in (string[])[$"CASE WHEN c.id < 3 THEN {built} END", $"coalesce({built}, N'[]')"])
        {
            Assert.IsType<IrUnknownType>(Sub(Made($"json_object('x': {choice})"), "x"));
            Assert.IsType<IrUnknownType>(Sub(Made($"(SELECT {choice} AS x FOR JSON PATH)"), "x"));
            Assert.IsType<IrUnknownType>(Field(Made($"datalength({choice})"), "r").Type);
        }

        static IrDocument Made(string select) => InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", $"""
            CREATE PROCEDURE dbo.p AS
            SELECT j.id, j.body INTO #c FROM dbo.j AS j;
            SELECT {select} AS r FROM #c AS c;
            """));
    }

    [Theory]
    [InlineData("json_object('b': @i)")]
    [InlineData("json_object('b': @i RETURNING json)")]
    public void What_a_function_returning_json_gives_is_of_the_type_json_whatever_it_builds(string returned)
    {
        foreach (var choice in (string[])["CASE WHEN j.id < 3 THEN dbo.fs(j.id) END", "CASE WHEN j.id < 3 THEN json_object('a': dbo.fs(j.id)) END"])
        {
            Assert.NotEmpty(Objects(Sub(Called($"json_object('x': {choice})"), "x")));
            Assert.NotEmpty(Objects(Sub(Called($"(SELECT {choice} AS x FOR JSON PATH)"), "x")));

            // It is an int on the server, and a bigint only over nvarchar(max).
            Assert.NotEqual("bigint", (Field(Called($"datalength({choice})"), "r").Type as IrScalar)?.Sql);
        }

        IrDocument Called(string select) => InferProcedure.Infer(
            "dbo.p",
            ("tables.sql", Tables),
            ("fs.sql", $"CREATE FUNCTION dbo.fs (@i int) RETURNS json AS\nBEGIN\n    RETURN {returned};\nEND;"),
            ("p.sql", $"CREATE PROCEDURE dbo.p AS\nSELECT {select} AS r FROM dbo.j AS j;"));
    }

    [Theory]
    [InlineData("OPENJSON(j.note) WITH (v json '$.v') AS o")]
    [InlineData("OPENJSON(json_object('v': j.note)) WITH (v json) AS o")]
    [InlineData("OPENJSON(json_object('v': j.id)) WITH (v json 'strict $.v') AS o")]
    [InlineData("OPENJSON(j.note) WITH (v json '$.v' AS JSON) AS o")]
    [InlineData("OPENJSON(json_object('v': json_object('a': j.id))) WITH (v json '$.v' AS JSON) AS o")]
    public void A_column_declared_json_in_an_openjson_is_of_the_type_json_with_as_json_or_without(string source)
    {
        foreach (var given in (string[])["o.v", "json_object('a': o.v)", "CASE WHEN j.id < 3 THEN o.v END", "CASE WHEN j.id < 3 THEN json_object('a': o.v) END"])
        {
            NeverText(Read($"json_object('x': {given})"), "x");
            NeverText(Read($"(SELECT {given} AS x FOR JSON PATH)"), "x");
            Assert.NotEqual("bigint", (Field(Read($"datalength({given})"), "r").Type as IrScalar)?.Sql);
        }

        // Without AS JSON, null, an object or an array at the path gives NULL.
        if (!source.Contains("AS JSON", StringComparison.Ordinal))
            Assert.NotEmpty(Field(Read("o.v"), "r").NullableBecause);

        IrDocument Read(string select) => InferProcedure.Infer(
            "dbo.p",
            ("tables.sql", "CREATE TABLE dbo.j (id int NOT NULL PRIMARY KEY, note nvarchar(max) NOT NULL);"),
            ("p.sql", $"CREATE PROCEDURE dbo.p AS\nSELECT {select} AS r FROM dbo.j AS j CROSS APPLY {source};"));
    }

    [Theory]
    [InlineData("@held")]
    [InlineData("@given")]
    public void A_json_variable_or_parameter_is_of_the_type_json(string name)
    {
        foreach (var choice in (string[])[$"CASE WHEN j.id < 3 THEN {name} END", $"CASE WHEN j.id < 3 THEN json_object('a': {name}) END", $"coalesce(json_array({name}), N'[]')"])
        {
            NeverText(Read($"json_object('x': {choice})"), "x");
            NeverText(Read($"(SELECT {choice} AS x FOR JSON PATH)"), "x");
            Assert.NotEqual("bigint", (Field(Read($"datalength({choice})"), "r").Type as IrScalar)?.Sql);
        }

        static IrDocument Read(string select) =>
            Procedure($"DECLARE @held json = (SELECT TOP (1) k.body FROM dbo.j AS k ORDER BY k.id);\nSELECT {select} AS r FROM dbo.j AS j;", "@given json");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_vector_converted_to_json_is_of_the_type_json(bool overflowIsAnError)
    {
        foreach (var choice in (string[])["CASE WHEN e.id < 3 THEN CAST(e.v AS json) END", "CASE WHEN e.id < 3 THEN json_object('a': CAST(e.v AS json)) END"])
        {
            NeverText(Read($"json_object('x': {choice})"), "x");
            NeverText(Read($"(SELECT {choice} AS x FOR JSON PATH)"), "x");
            Assert.NotEqual("bigint", (Field(Read($"datalength({choice})"), "r").Type as IrScalar)?.Sql);
        }

        IrDocument Read(string select) => InferProcedure.Infer(
            "dbo.p",
            new SessionOptions(AnsiWarnings: overflowIsAnError, ArithAbort: overflowIsAnError),
            ("tables.sql", "CREATE TABLE dbo.e (id int NOT NULL PRIMARY KEY, v vector(2) NOT NULL);"),
            ("p.sql", $"CREATE PROCEDURE dbo.p AS\nSELECT {select} AS r FROM dbo.e AS e;"));
    }

    /// <summary>What <paramref name="select"/> holds as JSON, with the caller's options declared on or not declared.</summary>
    private static IrType? Ranged(string select, bool overflowIsAnError) =>
        Assert.IsType<IrJsonText>(Field(RangedDocument(select, overflowIsAnError), "r").Type).Content;

    private static IrDocument RangedDocument(string select, bool overflowIsAnError)
    {
        const string W = "CREATE TABLE dbo.w (id int NOT NULL PRIMARY KEY, j json NOT NULL, jn json NULL, v vector(2) NOT NULL, f float NOT NULL, r real NOT NULL, x sql_variant NOT NULL, n int NULL);";
        const string Held = "CREATE FUNCTION dbo.held (@i int) RETURNS json AS BEGIN RETURN (SELECT CAST(N'[1,2]' AS vector(2))); END";
        return InferProcedure.Infer("dbo.p", overflowIsAnError ? new SessionOptions(AnsiWarnings: true) : new SessionOptions(), ("w.sql", W), ("held.sql", Held), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{select}"));
    }

    // Observed in A_number_past_the_range_of_json_is_left_out_of_what_is_of_the_type_json: json leaves out an item of a vector past its
    // range with the caller's options off, wherever the server converts the vector.
    [Theory]
    [InlineData("SELECT CASE WHEN w.id = 1 THEN json_object('b': w.j) ELSE w.v END AS r FROM dbo.w AS w;")]
    [InlineData("SELECT iif(w.id = 1, w.v, json_object('b': w.j)) AS r FROM dbo.w AS w;")]
    [InlineData("SELECT coalesce(iif(w.id = 1, json_object('b': w.j), NULL), w.v) AS r FROM dbo.w AS w;")]
    [InlineData("SELECT isnull(iif(w.id = 1, json_object('b': w.j), NULL), w.v) AS r FROM dbo.w AS w;")]
    [InlineData("SELECT json_query(CASE WHEN w.id = 1 THEN json_object('b': w.j) ELSE w.v END) AS r FROM dbo.w AS w;")]
    [InlineData("SELECT json_query(choose(w.id, json_object('b': w.j), w.v)) AS r FROM dbo.w AS w;")]
    [InlineData("SELECT json_query(coalesce(w.v, json_object('b': w.j))) AS r FROM dbo.w AS w;")]
    [InlineData("SELECT json_object('b': w.j) AS r FROM dbo.w AS w UNION ALL SELECT w.v FROM dbo.w AS w;")]
    [InlineData("SELECT json_array(w.v, w.j) AS r FROM dbo.w AS w;")]
    [InlineData("SELECT json_array(w.v RETURNING json) AS r FROM dbo.w AS w;")]
    [InlineData("SELECT dbo.held(w.id) AS r FROM dbo.w AS w;")]
    public void A_vector_the_server_converts_to_json_may_lose_items_unless_an_overflow_is_an_error(string select)
    {
        Assert.Equal((2, 2), Vector(Ranged(select, overflowIsAnError: true)));
        Assert.Equal((null, 2), Vector(Ranged(select, overflowIsAnError: false)));

        static (int?, int?) Vector(IrType? type) => type switch
        {
            IrUnion union => Vector(Assert.Single(union.Variants, v => v is IrArray)),
            IrTuple tuple => Vector(tuple.Items[0].Type),
            _ => Assert.IsType<IrArray>(type) is var array ? (array.MinItems, array.MaxItems) : default,
        };
    }

    [Theory]
    [InlineData("SELECT CASE WHEN w.id = 1 THEN json_object('b': w.id) ELSE w.v END AS r FROM dbo.w AS w;")]
    [InlineData("SELECT json_array(w.v) AS r FROM dbo.w AS w;")]
    public void A_vector_beside_or_in_json_held_as_text_keeps_its_items(string select)
    {
        var held = Ranged(select, overflowIsAnError: false);
        var array = Assert.IsType<IrArray>(held is IrTuple tuple ? tuple.Items[0].Type : Assert.Single(Assert.IsType<IrUnion>(held).Variants, v => v is IrArray));
        Assert.Equal((2, 2), (array.MinItems, array.MaxItems));
    }

    // The same test: a float, a real and a sql_variant holding one are left out of a json_array of the type json, under NULL ON NULL too.
    [Theory]
    [InlineData("json_array(w.f, 1, w.j)", 2, 3, false)]
    [InlineData("json_array(w.r, 1 RETURNING json)", 1, 2, false)]
    [InlineData("json_array(w.x, 1, w.j)", 2, 3, false)]
    [InlineData("json_array(w.f RETURNING json)", null, 1, false)]
    [InlineData("json_array(w.f, w.n, w.j)", 1, 3, false)]
    [InlineData("json_array(w.f, w.n, w.j NULL ON NULL)", 2, 3, true)]
    public void A_number_json_may_leave_out_makes_json_array_an_array_unless_an_overflow_is_an_error(string built, int? fewest, int most, bool nulls)
    {
        var array = Assert.IsType<IrArray>(Ranged($"SELECT {built} AS r FROM dbo.w AS w;", overflowIsAnError: false));
        Assert.Equal((fewest, most, nulls), (array.MinItems, array.MaxItems, array.ItemsNullableBecause.Count > 0));
        if (!built.Contains("w.n,", StringComparison.Ordinal) || nulls)
            Assert.IsType<IrTuple>(Ranged($"SELECT {built} AS r FROM dbo.w AS w;", overflowIsAnError: true));
    }

    [Theory]
    [InlineData("json_array(w.f, 1)")]
    [InlineData("json_array(w.id, CAST(w.f AS decimal(38,4)), w.j)")]
    public void A_json_array_that_leaves_out_no_number_is_still_a_tuple(string built) =>
        Assert.IsType<IrTuple>(Ranged($"SELECT {built} AS r FROM dbo.w AS w;", overflowIsAnError: built.Contains("decimal", StringComparison.Ordinal)));

    // Observed in Json_object_of_the_type_json_leaves_out_the_key_of_a_number_past_its_range.
    [Theory]
    [InlineData("json_object('j': w.j, 'k': w.f)", IrPresence.OmittedWhenNull)]
    [InlineData("json_object('j': w.j, 'k': w.f ABSENT ON NULL)", IrPresence.OmittedWhenNull)]
    [InlineData("json_object('a': 1, 'k': w.r RETURNING json)", IrPresence.OmittedWhenNull)]
    [InlineData("json_object('j': w.j, 'k': w.x)", IrPresence.OmittedWhenNull)]
    [InlineData("json_object('j': w.j, 'k': nullif(w.f, 2))", IrPresence.Optional)]
    [InlineData("json_object('j': w.j, 'k': nullif(w.f, 2) ABSENT ON NULL)", IrPresence.OmittedWhenNull)]
    public void A_key_json_object_may_leave_out_with_its_number_says_so_unless_an_overflow_is_an_error(string built, IrPresence presence)
    {
        var key = Key(built, overflowIsAnError: false);
        Assert.Equal(presence, key.Presence);
        Assert.Contains(IrNullRule.ArithmeticOverflow, Rules(key.NullableBecause));
        Assert.DoesNotContain(IrNullRule.ArithmeticOverflow, Rules(Key(built, overflowIsAnError: true).NullableBecause));
    }

    [Theory]
    [InlineData("json_object('a': 1, 'k': w.f)")]
    [InlineData("json_object('j': w.j, 'k': CAST(w.id AS decimal(38,4)))")]
    [InlineData("json_object('j': w.j, 'k': w.v)")]
    public void A_key_json_object_always_writes_is_always_there(string built) =>
        Assert.Equal((IrPresence.Always, false), (Key(built, overflowIsAnError: built.Contains("decimal", StringComparison.Ordinal)).Presence, Key(built, overflowIsAnError: built.Contains("decimal", StringComparison.Ordinal)).Nullable));

    // Observed by hand only, as the server may end the connection: once a number is left out, no key after it is found.
    [Theory]
    [InlineData("json_object('j': w.j, 'f': w.f, 'k': w.id)", IrPresence.OmittedWhenNull)]
    [InlineData("json_object('j': w.j, 'f': w.f, 'm': 1, 'k': w.n)", IrPresence.Optional)]
    [InlineData("json_object('j': w.j, 'f': w.f, 'm': 1, 'k': w.n ABSENT ON NULL)", IrPresence.OmittedWhenNull)]
    public void A_key_after_a_number_json_object_may_leave_out_may_be_left_out_too(string built, IrPresence presence)
    {
        Assert.Equal(presence, Key(built, overflowIsAnError: false).Presence);
        Assert.DoesNotContain(IrNullRule.ArithmeticOverflow, Rules(Key(built, overflowIsAnError: true).NullableBecause));
        Assert.Equal(IrPresence.Always, SubField(RangedDocument($"SELECT {built} AS r FROM dbo.w AS w;", overflowIsAnError: false), "j").Presence);
        Assert.NotEmpty(Field(RangedDocument($"SELECT json_value({built}, '$.k') AS r FROM dbo.w AS w;", overflowIsAnError: false), "r").NullableBecause);
    }

    [Fact]
    public void Json_value_of_a_key_json_object_may_leave_out_may_be_null()
    {
        Assert.Equal([IrNullRule.JsonNullOrAbsent], Rules(Field(RangedDocument("SELECT json_value(json_object('j': w.j, 'k': w.f), '$.k') AS r FROM dbo.w AS w;", overflowIsAnError: false), "r").NullableBecause));
        Assert.Empty(Field(RangedDocument("SELECT json_value(json_object('j': w.j, 'k': w.f), '$.k') AS r FROM dbo.w AS w;", overflowIsAnError: true), "r").NullableBecause);
    }

    [Fact]
    public void A_key_json_object_may_leave_out_or_write_as_null_is_explained_by_the_range_of_json()
    {
        var doc = RangedDocument("SELECT json_object('j': w.j, 'k': nullif(w.f, 2)) AS r FROM dbo.w AS w;", overflowIsAnError: false);
        Assert.Equal(IrFieldText.JsonLeavesOutANumber, IrFieldText.LeftOutWhateverItsValue(doc, SubField(doc, "k")));
    }

    private static IrField Key(string built, bool overflowIsAnError) => SubField(RangedDocument($"SELECT {built} AS r FROM dbo.w AS w;", overflowIsAnError), "k");

    // Observed in A_path_to_an_item_that_closes_up_over_a_null_finds_the_one_after_it: the first item may be left out, and what is then
    // first is not known.
    [Theory]
    [InlineData("json_query(json_array({0}, j.body), '$[0]')", "")]
    [InlineData("json_query(json_array({0}, json_query(j.note)), '$[0]')", "")]
    [InlineData("json_query(json_array({0}, json_query(j.note)), 'strict $[0]')", "")]
    [InlineData("q.v", "CROSS APPLY OPENJSON(json_array({0}, j.body)) WITH (v nvarchar(max) '$' AS JSON) AS q")]
    [InlineData("q.z", "CROSS APPLY OPENJSON(json_array({0}, j.body), '$[0]') WITH (z nvarchar(max) '$.z' AS JSON) AS q")]
    public void A_path_that_may_find_an_item_not_known_is_not_claimed_to_find_the_one_that_is(string read, string from)
    {
        const string Item = "json_query(CASE WHEN j.id = 1 THEN json_object('z': json_object('y': 1)) END)";
        const string J = "CREATE TABLE dbo.j (id int NOT NULL PRIMARY KEY, body json NOT NULL, note nvarchar(max) NOT NULL);";
        var known = Read("json_object('z': json_object('y': 2))");
        Assert.True(known.Type is IrJsonText { Content: not null }, $"{known.Type}");
        var field = Read(null);
        Assert.True(field.Type is IrUnknownType or IrJsonText { Content: null } or IrScalar, $"{field.Type}");

        IrField Read(string? second)
        {
            string Of(string text) => (second is null ? text : text.Replace("json_query(j.note)", second, StringComparison.Ordinal).Replace("j.body", second, StringComparison.Ordinal)).Replace("{0}", Item, StringComparison.Ordinal);
            return Field(InferProcedure.Infer("dbo.p", ("j.sql", J), ("p.sql", $"CREATE PROCEDURE dbo.p AS\nSELECT {Of(read)} AS r FROM dbo.j AS j {Of(from)};")), "r");
        }
    }

    // Observed in Openjson_gives_the_object_it_opens_as_json_only_from_the_type_json.
    [Theory]
    [InlineData("json_object('z': j.id)", "$", null)]
    [InlineData("json_object('z': j.id)", "strict $", null)]
    [InlineData("json_object('k': json_object('z': j.id)), '$.k'", "$", null)]
    [InlineData("json_object('z': j.id RETURNING json)", "$", false)]
    [InlineData("json_object('k': json_object('z': j.id), 'b': j.body), '$.k'", "strict $", false)]
    [InlineData("json_array(json_object('z': j.id))", "$", false)]
    [InlineData("json_query(CASE WHEN j.id = 1 THEN json_object('z': j.id) ELSE json_array(json_object('z': j.id)) END)", "$", true)]
    [InlineData("json_query(CASE WHEN j.id = 1 THEN json_object('z': j.id) ELSE json_array(json_object('z': j.id)) END)", "strict $", false)]
    public void The_object_openjson_opens_is_given_as_json_only_from_the_type_json(string document, string path, bool? mayBeNull)
    {
        var field = Field(InferProcedure.Infer("dbo.p", ("j.sql", "CREATE TABLE dbo.j (id int NOT NULL PRIMARY KEY, body json NOT NULL);"), ("p.sql", $"CREATE PROCEDURE dbo.p AS\nSELECT q.v AS r FROM dbo.j AS j CROSS APPLY OPENJSON({document}) WITH (v nvarchar(max) '{path}' AS JSON) AS q;")), "r");
        if (mayBeNull is null)
            Assert.True(field.Type is IrJsonText { Content: null } or IrUnknownType, $"{field.Type}");
        else
            Assert.NotNull(Assert.IsType<IrJsonText>(field.Type).Content);
        Assert.Equal(mayBeNull ?? true, field.NullableBecause.Count > 0);
    }

    [Fact]
    public void A_path_that_may_find_a_recursive_functions_json_is_claimed_to_find_that_too()
    {
        const string Tree = """
            CREATE FUNCTION dbo.tree (@id int) RETURNS nvarchar(max) AS
            BEGIN
                RETURN (SELECT t.id, json_query(dbo.tree(t.id)) AS below FROM dbo.t AS t WHERE t.parent = @id FOR JSON PATH);
            END
            """;
        var doc = InferProcedure.Infer("dbo.p", ("t.sql", "CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, parent int NULL);"), ("tree.sql", Tree), ("p.sql", """
            CREATE PROCEDURE dbo.p AS
            SELECT json_query(json_array(json_query(CASE WHEN t.id = 1 THEN json_object('z': 1) END), json_query(dbo.tree(t.id))), '$[0]') AS r FROM dbo.t AS t;
            """));
        var union = Assert.IsType<IrUnion>(Assert.IsType<IrJsonText>(Field(doc, "r").Type).Content);
        Assert.Equal(2, union.Variants.Count);
    }

    [Fact]
    public void A_path_that_may_find_a_recursive_functions_object_is_claimed_to_find_that_too()
    {
        // Without its array the function's own object is what the path finds, not a list of them. Observed: the second row gives {"id":3}.
        const string Tree = """
            CREATE FUNCTION dbo.tree (@id int) RETURNS nvarchar(max) AS
            BEGIN
                RETURN (SELECT TOP (1) t.id, json_query(dbo.tree(t.id)) AS below FROM dbo.w AS t WHERE t.parent = @id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
            END
            """;
        var doc = InferProcedure.Infer("dbo.p", ("w.sql", "CREATE TABLE dbo.w (id int NOT NULL PRIMARY KEY, parent int NULL);"), ("tree.sql", Tree), ("p.sql", """
            CREATE PROCEDURE dbo.p AS
            SELECT json_query(json_array(json_query(CASE WHEN w.id = 1 THEN json_object('z': 1) END), json_query(dbo.tree(w.id))), '$[0]') AS r FROM dbo.w AS w;
            """));
        var union = Assert.IsType<IrUnion>(Assert.IsType<IrJsonText>(Field(doc, "r").Type).Content);
        Assert.Equal(2, union.Variants.Count);
        Assert.Contains(new IrRef("TreeNode"), union.Variants);
    }

    [Fact]
    public void A_number_past_the_range_of_json_may_be_left_out_of_a_constructor_whose_type_is_not_known()
    {
        // The column is of a database the source doesn't hold, so it may be of the type json, which makes the constructor json too. Observed with
        // one that is and both options off: json_value of $.k is NULL and json_path_exists 0.
        const string Built = "json_object('a': json_query(m.c), 'k': w.f)";
        var doc = InferProcedure.Infer("dbo.p", ("w.sql", "CREATE TABLE dbo.w (id int NOT NULL PRIMARY KEY, f float NOT NULL);"), ("p.sql", $"""
            CREATE PROCEDURE dbo.p AS
            SELECT {Built} AS r, json_value({Built}, '$.k') AS k FROM dbo.w AS w CROSS JOIN other.dbo.m AS m;
            """));

        Assert.Equal(IrPresence.OmittedWhenNull, SubField(doc, "k").Presence);
        Assert.NotEmpty(Field(doc, "k").NullableBecause);
    }

    [Fact]
    public void The_object_openjson_opens_may_not_be_given_as_json_where_its_type_is_not_known()
    {
        // Observed: NULL in every row, as over any object held as text.
        var field = Field(InferProcedure.Infer("dbo.p", ("w.sql", "CREATE TABLE dbo.w (id int NOT NULL PRIMARY KEY);"), ("p.sql", """
            CREATE PROCEDURE dbo.p AS
            SELECT q.v AS r FROM dbo.w AS w
            CROSS APPLY OPENJSON(json_query(ISNULL(CASE WHEN w.id = 1 THEN json_object('z': w.id) END, json_object('z': w.id)))) WITH (v nvarchar(max) '$' AS JSON) AS q;
            """)), "r");

        Assert.NotEmpty(field.NullableBecause);
    }

    // Observed in Json_modify_of_the_type_json_does_not_write_a_number_past_its_range.
    [Theory]
    [InlineData("json_modify(json_object('b': w.j), '$.x', w.f)")]
    [InlineData("json_modify(json_object('b': w.j), '$.b', w.r)")]
    [InlineData("json_modify(json_array(w.j, 1), '$[1]', w.x)")]
    public void A_number_json_modify_may_not_write_into_the_type_json_leaves_its_shape_unknown_unless_an_overflow_is_an_error(string built)
    {
        Assert.Null(Ranged($"SELECT {built} AS r FROM dbo.w AS w;", overflowIsAnError: false));
        if (!built.Contains("w.x", StringComparison.Ordinal))
            Assert.NotNull(Ranged($"SELECT {built} AS r FROM dbo.w AS w;", overflowIsAnError: true));
        Assert.IsType<IrRef>(Ranged("SELECT json_modify(json_object('b': w.id), '$.x', w.f) AS r FROM dbo.w AS w;", overflowIsAnError: false));
    }

    /// <summary>Asserts that the key <paramref name="name"/> isn't claimed to hold a string.</summary>
    private static void NeverText(IrDocument doc, string name)
    {
        var type = Sub(doc, name);
        Assert.False(type is IrJsonText or IrScalar, $"{name} is claimed to hold a string: {type}");
    }

    /// <summary>The object types a type is, itself or as a union's variants; the test fails where any is something else.</summary>
    private static List<IrRef> Objects(IrType type) =>
        type is IrUnion union ? [.. union.Variants.SelectMany(Objects)] : [Assert.IsType<IrRef>(type)];

    [Fact]
    public void A_column_select_into_makes_of_a_constructor_given_a_json_value_is_not_claimed_to_hold_text()
    {
        var doc = Procedure("SELECT json_object('a': j.body) AS v, json_object('a': j.id) AS t INTO #v FROM dbo.j AS j;\nSELECT v.v, v.t FROM #v AS v FOR JSON PATH;");
        Assert.IsNotType<IrJsonText>(Field(doc, "v").Type);
        Assert.IsType<IrJsonText>(Field(doc, "t").Type);
    }

    [Theory]
    [InlineData("concat(json_object('a': j.body), N'')")]
    [InlineData("json_object('a': j.body) + N''")]
    public void Text_beside_a_constructor_of_the_type_json_is_refused_and_not_typed(string text) =>
        Assert.IsType<IrUnknownType>(Field(Built(text), "r").Type);

    [Fact]
    public void A_cast_of_a_constructor_of_the_type_json_to_nvarchar_max_is_text()
    {
        Assert.IsType<IrJsonText>(Sub(Built("json_object('x': cast(json_object('a': j.body) AS nvarchar(max)))"), "x"));
        Assert.IsNotType<IrJsonText>(Sub(Built("json_object('x': cast(json_object('a': j.id) AS nvarchar(max)))"), "x"));
    }

    /// <summary>The type of the key <paramref name="key"/> of the one object that the column r's JSON holds, itself or in an array.</summary>
    private static IrType Sub(IrDocument doc, string key) => SubField(doc, key).Type;

    /// <summary>The key <paramref name="key"/> of the one object that the column r's JSON holds, itself or in an array.</summary>
    private static IrField SubField(IrDocument doc, string key)
    {
        var content = Assert.IsType<IrJsonText>(Field(doc, "r").Type).Content;
        var type = content is IrArray { Items: var item } ? item : content;
        return Fields(doc, Assert.IsType<IrRef>(type)).Single(f => f.Name == key);
    }
}
