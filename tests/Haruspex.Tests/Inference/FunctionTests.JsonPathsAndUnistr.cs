using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

public partial class FunctionTests
{
    [Fact]
    public void Json_path_exists_is_an_int_of_0_or_1_null_only_with_its_document()
    {
        // Json_path_exists_is_an_int_of_0_or_1_and_null_only_for_a_null_document: a NULL path is an error, not NULL.
        var doc = Procedure("""
            SELECT JSON_PATH_EXISTS(s, '$.a') AS a, JSON_PATH_EXISTS(doc, ns) AS b, JSON_PATH_EXISTS(c, vm) AS c, JSON_PATH_EXISTS(JSON_OBJECT('k': n), '$.k') AS d,
                   JSON_PATH_EXISTS(s, NULL) AS g, JSON_PATH_EXISTS(NULL, '$') AS h,
                   JSON_PATH_EXISTS(s, 'x') AS k, JSON_PATH_EXISTS(s, 'strict $.a[0]') AS l
            FROM dbo.t;
            """);
        Assert.Equal("int", Typed(doc, "a"));
        Assert.Equal(("0", "1", "JSON_PATH_EXISTS"), Range(doc, "a"));
        Assert.Equal("int nullable-column", Typed(doc, "b"));
        Assert.Equal("int", Typed(doc, "c"));
        Assert.Equal("int", Typed(doc, "d"));
        Unknown(doc, "g");
        Assert.Equal("int null-literal", Typed(doc, "h"));
        Unknown(doc, "k");
        Assert.Equal("int", Typed(doc, "l"));

        Refused("JSON_PATH_EXISTS(n, '$')", "int as argument 1", 8116);
        Refused("JSON_PATH_EXISTS(s, n)", "int as argument 2", 8116);
    }

    [Fact]
    public void Json_modify_is_json_text_whose_content_is_unknown_null_only_with_its_document()
    {
        // Json_modify_is_nvarchar_max_or_json_of_a_json_document_and_null_only_for_a_null_document: a row carries it as text holding
        // JSON, claiming nothing of its content, as it does a json column's.
        var doc = Procedure("SELECT JSON_MODIFY(JSON_QUERY(doc), '$.a', n) AS a, JSON_MODIFY(N'{}', ns, v) AS b, JSON_MODIFY(N'{}', ns, NULL) AS c FROM dbo.t;");
        Assert.Null(Assert.IsType<IrJsonText>(Field(doc, "a").Type).Content);
        Assert.Equal([IrNullRule.Unknown], Field(doc, "a").NullableBecause.Select(r => r.Rule)); // As json_query of a column is.
        Assert.Empty(Field(doc, "b").NullableBecause);
        Assert.Empty(Field(doc, "c").NullableBecause);
    }

    [Fact]
    public void Json_modify_in_for_json_and_under_json_query_is_unknown_for_its_content()
    {
        // Json_modify_nests_as_json_in_for_json_and_the_constructors_but_not_through_a_variable. Under FOR JSON and JSON_QUERY the
        // key is unknown, json-shape-unknown, rather than a string. That it nests rather than being escaped changes nothing seen
        // here while its content is unknown: a string escaped from unknown text is unknown too. The row test above shows it is
        // live JSON (text holding JSON); typing its content is what will make nesting observable, and test it.
        var doc = Procedure("SELECT t.id, JSON_MODIFY(JSON_QUERY(t.s), '$.a', 1) AS m, JSON_QUERY(JSON_MODIFY(t.s, '$.a', 1)) AS q FROM dbo.t AS t FOR JSON PATH;");
        Assert.Contains(doc.Unknowns, u => u.Path.EndsWith(".m", StringComparison.Ordinal) && u.Reason == IrUnknownReason.JsonShapeUnknown);
        Assert.Contains(doc.Unknowns, u => u.Path.EndsWith(".q", StringComparison.Ordinal) && u.Reason == IrUnknownReason.JsonShapeUnknown);
    }

    [Fact]
    public void A_json_modify_call_the_server_refuses_when_it_is_created_is_not_modelled()
    {
        // Json_modify_is_nvarchar_max_or_json_of_a_json_document_and_null_only_for_a_null_document.
        var doc = Procedure("""
            SELECT JSON_MODIFY(s, 'x', 1) AS g, JSON_MODIFY(N'{}', 'append $.a', 1) AS h
            FROM dbo.t;
            """);
        Assert.Contains(doc.Unknowns, u => u.Path.EndsWith(".g", StringComparison.Ordinal) && u.Reason == IrUnknownReason.UnsupportedExpression);
        Assert.IsType<IrJsonText>(Field(doc, "h").Type);

        Refused("JSON_MODIFY(n, '$.a', 1)", "int as argument 1", 8116);
        Refused("JSON_MODIFY(s, n, 1)", "int as argument 2", 8116);
        Refused("JSON_MODIFY(s, NULL, 1)", "NULL as argument 2", 8116);
        Refused("JSON_MODIFY(s, '$.a', da)", "date as argument 3", 8116);
        Refused("JSON_MODIFY(s, '$.a', m)", "money as argument 3", 8116);
        Refused("JSON_MODIFY(s, '$.a', NEWID())", "uniqueidentifier as argument 3", 8116);
    }

    [Fact]
    public void Unistr_keeps_its_strings_length_varying_and_is_null_with_its_arguments()
    {
        // Unistr_keeps_its_strings_type_and_length_varying_and_is_null_only_for_a_null_argument.
        var doc = Procedure("""
            SELECT UNISTR(ns) AS a, UNISTR(nc) AS b, UNISTR(nm) AS c, UNISTR(N'ab\0041') AS d, UNISTR(s, ns) AS e, UNISTR(c) AS f,
                   UNISTR(ns, N'#') AS g, UNISTR(ns, N'##') AS k, UNISTR(ns, N'') AS l
            FROM dbo.t;
            """);
        Assert.Equal("nvarchar(20) nullable-column", Typed(doc, "a"));
        Assert.Equal("nvarchar(4) nullable-column", Typed(doc, "b"));
        Assert.Equal("nvarchar(max) nullable-column", Typed(doc, "c"));
        Assert.Equal("nvarchar(7)", Typed(doc, "d"));
        Assert.Equal("varchar(10) nullable-column", Typed(doc, "e"));
        Assert.Equal("varchar(5)", Typed(doc, "f"));
        Assert.Equal("nvarchar(20) nullable-column", Typed(doc, "g"));
        foreach (var name in new[] { "k", "l" })
            Unknown(doc, name);
        Refused("UNISTR(n)", "int", 8116);
        Refused("UNISTR(ns, n)", "int as argument 2", 8116);
    }
}
