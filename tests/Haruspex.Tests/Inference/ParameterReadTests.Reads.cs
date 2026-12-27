using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>How each key of a parameter's JSON is read, as the IR lists it (<see cref="IrField.Reads"/>, decision 0253).</summary>
public partial class ParameterReadTests
{
    private const string Certainly = "SELECT c FROM OPENJSON(@p) WITH (c varchar(3) '$.code');";

    private const string Perhaps = "IF @f = 1 SELECT c FROM OPENJSON(@p) WITH (c varchar(3) '$.code');";

    private static string Reads(IrField field) => IrClaimText.Reads(field.Reads);

    [Theory]
    [InlineData(Certainly, "varchar(3) by a WITH column (certain to run)")]
    [InlineData(Perhaps, "varchar(3) by a WITH column")]
    [InlineData("SELECT JSON_VALUE(@p, '$.code') AS c;", "nvarchar(4000) by JSON_VALUE (certain to run)")]
    [InlineData("SELECT c FROM OPENJSON(@p) WITH (c dbo.nowhere '$.code');", "an unknown type by a WITH column (certain to run)")]
    [InlineData("SELECT a, b FROM OPENJSON(@p) WITH (a varchar(3) '$.code', b int '$.code');", "int by a WITH column (certain to run) or varchar(3) by a WITH column (certain to run)")]
    [InlineData("SELECT JSON_VALUE(@p, '$.code') AS c; " + Perhaps, "varchar(3) by a WITH column or nvarchar(4000) by JSON_VALUE (certain to run)")]
    public void A_key_lists_how_it_is_read(string body, string reads) => Assert.Equal(reads, Reads(Field(Infer(body), "code")));

    [Theory]
    [InlineData(Certainly + Perhaps)]
    [InlineData(Perhaps + Certainly)]
    public void Two_reads_alike_but_for_being_certain_are_one_certain_read(string body) =>
        Assert.Equal("varchar(3) by a WITH column (certain to run)", Reads(Field(Infer(body), "code")));

    /// <summary>A callee's read is certain only where it is in the callee and the call is.</summary>
    [Theory]
    [InlineData("EXEC dbo.q @p;", Certainly, true)]
    [InlineData("EXEC dbo.q @p;", Perhaps, false)]
    [InlineData("IF @f = 1 EXEC dbo.q @p;", Certainly, false)]
    [InlineData(Perhaps + " EXEC dbo.q @p;", Certainly, true)]
    [InlineData(Certainly + " EXEC dbo.q @p;", Perhaps, true)]
    [InlineData(Certainly + " IF @f = 1 EXEC dbo.q @p;", Certainly, true)]
    [InlineData(Perhaps + " IF @f = 1 EXEC dbo.q @p;", Certainly, false)]
    public void A_caller_s_read_and_a_callee_s_are_one_certain_where_either_is(string caller, string callee, bool certain)
    {
        var document = InferProcedure.Infer(
            "dbo.p",
            ("p.sql", $"CREATE PROCEDURE dbo.p @p nvarchar(max), @f bit AS {caller}"),
            ("q.sql", $"CREATE PROCEDURE dbo.q @p nvarchar(max), @f bit = 0 AS {callee}"));

        Assert.Equal("varchar(3) by a WITH column" + (certain ? " (certain to run)" : ""), Reads(Field(document, "code")));
    }

    /// <summary>A callee's read that returns the object whole is certain only where the call is too, as its other reads are.</summary>
    [Theory]
    [InlineData("EXEC dbo.q @p;", "", true)]
    [InlineData("IF @f = 1 EXEC dbo.q @p;", "", false)]
    [InlineData("EXEC dbo.q @p;", "IF @f = 1 ", false)]
    [InlineData("IF @f = 1 EXEC dbo.q @p; SELECT JSON_QUERY(@p) AS mine;", "", true)]
    public void A_callee_s_read_of_the_whole_object_is_certain_only_where_the_call_is(string caller, string condition, bool certain)
    {
        var document = InferProcedure.Infer(
            "dbo.p",
            ("p.sql", $"CREATE PROCEDURE dbo.p @p nvarchar(max), @f bit AS SELECT JSON_VALUE(@p, '$.code') AS c; {caller}"),
            ("q.sql", $"CREATE PROCEDURE dbo.q @p nvarchar(max), @f bit = 0 AS {condition}SELECT JSON_QUERY(@p) AS whole;"));

        Assert.Equal("nvarchar(4000) by JSON_VALUE (certain to run) or part of an object kept whole" + (certain ? " (certain to run)" : ""), Reads(Field(document, "code")));
    }

    /// <summary>
    /// A column's own collation decides which characters it keeps, so two reads that differ in it are two, and neither makes the other certain:
    /// observed in <c>A_with_column_s_own_collation_decides_which_characters_it_keeps</c>.
    /// </summary>
    [Theory]
    [InlineData("a varchar(3) COLLATE Japanese_CI_AS '$.code', b varchar(3) '$.code'", "varchar(3) by a WITH column (certain to run) or varchar(3), at most 3 bytes (double-byte) collated Japanese_CI_AS by a WITH column (certain to run)")]
    [InlineData("b varchar(3) '$.code', a varchar(3) COLLATE japanese_ci_as '$.code'", "varchar(3) by a WITH column (certain to run) or varchar(3), at most 3 bytes (double-byte) collated Japanese_CI_AS by a WITH column (certain to run)")]
    [InlineData("a varchar(3) COLLATE Japanese_CI_AS '$.code', b varchar(3) COLLATE Greek_CI_AS '$.code'", "varchar(3), at most 3 bytes (single-byte) collated Greek_CI_AS by a WITH column (certain to run) or varchar(3), at most 3 bytes (double-byte) collated Japanese_CI_AS by a WITH column (certain to run)")]
    [InlineData("a varchar(3) COLLATE DATABASE_DEFAULT '$.code', b varchar(3) '$.code'", "varchar(3) by a WITH column (certain to run)")]
    public void A_column_s_own_collation_is_part_of_its_read(string columns, string reads) =>
        Assert.Equal(reads, Reads(Field(Infer($"SELECT * FROM OPENJSON(@p) WITH ({columns});"), "code")));

    [Fact]
    public void A_read_in_another_collation_isn_t_made_certain_by_one_that_is()
    {
        var document = Infer(Certainly + " IF @f = 1 SELECT c FROM OPENJSON(@p) WITH (c varchar(3) COLLATE Japanese_CI_AS '$.code');");

        Assert.Equal("varchar(3) by a WITH column (certain to run) or varchar(3), at most 3 bytes (double-byte) collated Japanese_CI_AS by a WITH column", Reads(Field(document, "code")));
    }

    /// <summary>A length in bytes is counted in the encoding of the column's own collation, not of the database's.</summary>
    [Fact]
    public void A_read_s_length_is_counted_in_its_column_s_own_collation()
    {
        var read = Assert.Single(Field(Infer("SELECT c FROM OPENJSON(@p) WITH (c varchar(3) COLLATE Latin1_General_100_CI_AS_SC_UTF8 '$.code');"), "code").Reads);

        Assert.Equal(IrByteEncoding.Utf8, read.Type?.Facets?.Length?.Encoding);
    }

    /// <summary>An alias and the type it is an alias of are one read, whichever statement comes first.</summary>
    [Theory]
    [InlineData("a dbo.code '$.code', b varchar(3) '$.code'")]
    [InlineData("b varchar(3) '$.code', a dbo.code '$.code'")]
    [InlineData("a dbo.code '$.code'")]
    public void An_alias_reads_as_the_type_it_is_an_alias_of(string columns)
    {
        static IrField Code(string of) => Field(
            InferProcedure.Infer(
                "dbo.p",
                ("code.sql", "CREATE TYPE dbo.code FROM varchar(3);"),
                ("p.sql", $"CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT * FROM OPENJSON(@p) WITH ({of});")),
            "code");

        Assert.Equal(Code("b varchar(3) '$.code'").Reads, Code(columns).Reads);
        Assert.Equal("varchar(3) by a WITH column (certain to run)", Reads(Code(columns)));
    }

    /// <summary>What keeps the object around the key whole, at any depth, and what doesn't.</summary>
    [Theory]
    [InlineData("SELECT JSON_QUERY(@p) AS whole;", "@p nvarchar(max)", " or part of an object kept whole (certain to run)")]
    [InlineData("SELECT value FROM OPENJSON(@p);", "@p nvarchar(max)", " or part of an object kept whole (certain to run)")]
    [InlineData("SELECT [key] FROM OPENJSON(@p);", "@p nvarchar(max)", "")]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@p);", "@p nvarchar(max)", "")]
    [InlineData("SELECT JSON_QUERY(@p, '$.a') AS a;", "@p nvarchar(max)", " or part of an object kept whole (certain to run)")]
    [InlineData("SELECT a FROM OPENJSON(@p) WITH (a nvarchar(max) '$.a' AS JSON);", "@p nvarchar(max)", " or part of an object kept whole (certain to run)")]
    [InlineData("IF @f = 1 SELECT JSON_QUERY(@p) AS whole;", "@p nvarchar(max), @f bit", " or part of an object kept whole")]
    [InlineData("SELECT JSON_QUERY(@p) AS whole; IF @f = 1 SELECT JSON_QUERY(@p, '$.a') AS a;", "@p nvarchar(max), @f bit", " or part of an object kept whole (certain to run)")]
    [InlineData("SELECT JSON_QUERY(@p, '$.a.code') AS code;", "@p nvarchar(max)", "")]
    [InlineData("SELECT JSON_QUERY(@p, '$.b') AS b;", "@p nvarchar(max)", "")]
    [InlineData("SELECT x FROM OPENJSON(@p) WITH (x nvarchar(max) '$' AS JSON);", "@p nvarchar(max)", "")]
    [InlineData("SELECT x FROM OPENJSON(@p) WITH (x int '$');", "@p json", "")]
    [InlineData("SELECT x FROM OPENJSON(@p) WITH (x nvarchar(max) '$' AS JSON);", "@p json", " or part of an object kept whole (certain to run)")]
    [InlineData("SELECT x FROM OPENJSON(@p) WITH (x json '$');", "@p json", "")]
    [InlineData("SELECT x FROM OPENJSON(@p) WITH (x json '$' AS JSON);", "@p json", " or part of an object kept whole (certain to run)")]
    public void A_key_of_an_object_a_read_returns_whole_lists_that_read(string whole, string parameters, string added)
    {
        var document = Infer(whole + " SELECT c FROM OPENJSON(@p) WITH (c varchar(3) 'strict $.a.code');", parameters);

        var a = Field(document, "a").Type;
        var inner = (a as IrUnion)?.Variants.OfType<IrRef>().First() ?? Assert.IsType<IrRef>(a);
        Assert.Equal("varchar(3) by a WITH column (certain to run)" + added, Reads(Assert.Single(document.Types[inner.Name].Fields)));
    }

    /// <summary>
    /// Two databases that take the same JSON but read it differently: the content is kept, and the reads of the key they read differently
    /// aren't said.
    /// </summary>
    [Fact]
    public void Two_databases_that_differ_only_in_a_key_s_reads_keep_the_content_without_them()
    {
        const string Same = "SELECT n FROM OPENJSON(@p) WITH (n int '$.n'); ";

        var baseline = Infer(Same + Certainly);
        var candidate = Infer(Same + Perhaps);

        var combined = IrCombination.Of(baseline, candidate, new IrFitOptions()).Document;

        Assert.Equal(Parameter(candidate).InferredContent, Parameter(combined).InferredContent);
        Assert.Equal(Field(candidate, "code").Type, Field(combined, "code").Type);
        Assert.Equal("not said", Reads(Field(combined, "code")));
        Assert.Equal("int by a WITH column (certain to run)", Reads(Field(combined, "n")));
        Assert.Equal(combined, IrJsonReader.Read(IrJsonWriter.Write(combined)));
    }

    [Fact]
    public void A_key_read_another_way_is_a_change_where_its_type_is_the_same()
    {
        // In the object, and in each object of the array.
        var changes = IrComparison.Compare(Infer(Certainly), Infer(Perhaps)).Where(c => c.Kind == IrChangeKind.ReadsChanged).ToList();
        Assert.Equal(["parameters[\"@p\"]<json>.code", "parameters[\"@p\"]<json>[].code"], changes.Select(c => c.Path));
        Assert.All(changes, c => Assert.Equal("is read as varchar(3) by a WITH column, and was read as varchar(3) by a WITH column (certain to run)", c.Description));

        // A length that changed says it already.
        Assert.DoesNotContain(IrComparison.Compare(Infer(Certainly), Infer(Certainly.Replace("(3)", "(5)", StringComparison.Ordinal))), c => c.Kind == IrChangeKind.ReadsChanged);
    }

    /// <summary>An element <c>AS JSON</c> returns is an object kept whole, though the object in the array's place, from a string, isn't.</summary>
    [Theory]
    [InlineData("", " (certain to run)")]
    [InlineData("IF @f = 1 ", "")]
    public void A_key_of_an_element_returned_as_json_lists_that_read(string condition, string certain)
    {
        const string Strict = "SELECT n FROM OPENJSON(@p) WITH (n varchar(3) 'strict $.n');";
        var document = Infer($"{Strict} {condition}SELECT j FROM OPENJSON(@p) WITH (j nvarchar(max) '$' AS JSON, n varchar(3) '$.n');");

        var item = Assert.Single(document.Types.Values, t => t.Open);
        Assert.Equal($"varchar(3) by a WITH column (certain to run) or part of an object kept whole{certain}", Reads(item.Fields.Single(f => f.Name == "n")));
        Assert.Equal("varchar(3) by a WITH column (certain to run)", Reads(Root(document).Fields.Single(f => f.Name == "n")));
    }

    [Fact]
    public void A_key_read_only_as_an_object_or_an_array_lists_no_read() =>
        Assert.Empty(Field(Infer("SELECT JSON_QUERY(@p, '$.code') AS c;"), "code").Reads);

    [Fact]
    public void A_key_of_a_row_lists_its_reads_in_the_object_and_in_the_array()
    {
        var document = Infer("SELECT sku FROM OPENJSON(@p) WITH (sku varchar(20) '$.sku');");

        var rows = document.Types.Values.Where(t => t.Identity?.Path.StartsWith("parameters", StringComparison.Ordinal) == true).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, t => Assert.Equal("varchar(20) by a WITH column (certain to run)", Reads(t.Fields[0])));

        // A result's column has no such reads.
        Assert.Empty(Assert.Single(document.Types.Values.Except(rows)).Fields[0].Reads);
    }

    /// <summary>
    /// A strict column fails on a key that holds <c>null</c> where the parameter is of type <c>json</c>, whatever the column's type, and gives NULL for it from a
    /// string (observed in <c>A_null_key_read_by_a_strict_column_fails_from_a_json_parameter_and_not_from_a_string</c>).
    /// </summary>
    [Theory]
    [InlineData("int 'strict $.n'")]
    [InlineData("nvarchar(max) 'strict $.n'")]
    [InlineData("varbinary(10) 'strict $.n'")]
    [InlineData("nvarchar(max) 'strict $.n' AS JSON")]
    [InlineData("json 'strict $.n'")]
    [InlineData("int 'strict $.k.n'")]
    public void A_key_a_strict_column_of_a_json_parameter_reads_is_never_null(string column)
    {
        // The object itself and an item of an array may each have a type, which say the same of the key.
        static (IrPresence Presence, bool Nullable, bool MayBeRequired) Key(IrDocument document) =>
            Assert.Single(document.Types.Values.SelectMany(t => t.Fields).Where(f => f.Name == "n").Select(f => (f.Presence, f.Nullable, f.MayBeRequired)).Distinct());
        var sql = $"SELECT a FROM OPENJSON(@p) WITH (a {column});";
        var strict = Key(Infer(sql, "@p json"));
        Assert.Equal((IrPresence.Always, false), (strict.Presence, strict.Nullable));

        var text = Key(Infer(sql, "@p nvarchar(max)"));
        Assert.Equal((IrPresence.Always, true), (text.Presence, text.Nullable));

        var lax = Key(Infer(sql.Replace("strict", "lax", StringComparison.Ordinal), "@p json"));
        Assert.Equal((IrPresence.Optional, true), (lax.Presence, lax.Nullable));

        // Not certain to run, it fails no call for certain.
        var perhaps = Key(Infer("IF @f = 1 " + sql, "@p json, @f bit"));
        Assert.Equal((IrPresence.Optional, true, true), (perhaps.Presence, perhaps.Nullable, perhaps.MayBeRequired));
    }

    /// <summary>
    /// A key a strict <c>JSON_VALUE</c> or <c>JSON_QUERY</c> of a <c>json</c> parameter reads may be null, as from a string, unless a strict column reads it too.
    /// </summary>
    [Fact]
    public void A_key_only_a_strict_function_of_a_json_parameter_reads_may_be_null()
    {
        Assert.True(Field(Infer("SELECT JSON_VALUE(@p, 'strict $.n') AS a;", "@p json"), "n").Nullable);
        Assert.True(Field(Infer("SELECT JSON_QUERY(@p, 'strict $.n') AS a;", "@p json"), "n").Nullable);
        Assert.False(Field(Infer("SELECT JSON_VALUE(@p, 'strict $.n') AS a; SELECT a FROM OPENJSON(@p) WITH (a int 'strict $.n');", "@p json"), "n").Nullable);
    }
}
