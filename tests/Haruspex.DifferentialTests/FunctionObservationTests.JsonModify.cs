using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

// What JSON_MODIFY writes: where a key goes, what a NULL value does under a lax and a strict path, what append does, the JSON form
// of each kind of value, and which key a path finds. docs/built-in-functions.md, "JSON paths and UNISTR", gives the rules these rest
// on, and docs/decisions/0160-json-a-function-writes-is-typed-where-its-input-s-shape-is-known.md why each is typed as it is.
public partial class FunctionObservationTests
{
    [Fact]
    public async Task Json_modify_replaces_a_key_in_its_place_and_adds_a_new_one_at_the_end_of_its_object()
    {
        // At any depth, and through an array's item; an index past an array's end adds nothing.
        Assert.Equal(
            """a,b,c,d,e,f,g: {"a":5,"b":"x","o":{"p":1}},{"a":1,"b":"x","o":{"p":1},"z":5},{"a":1,"b":"x","o":{"p":1,"q":5}},{"a":[9,2]},{"a":[{"x":1,"y":2}]},[5,2],{"a":5}""",
            (await Run([], """
                DECLARE @d nvarchar(max) = N'{"a":1,"b":"x","o":{"p":1}}';
                SELECT JSON_MODIFY(@d, '$.a', 5) AS a, JSON_MODIFY(@d, '$.z', 5) AS b, JSON_MODIFY(@d, '$.o.q', 5) AS c,
                       JSON_MODIFY(N'{"a":[1,2]}', '$.a[0]', 9) AS d, JSON_MODIFY(N'{"a":[{"x":1}]}', '$.a[0].y', 2) AS e,
                       JSON_MODIFY(N'[1,2]', '$[0]', 5) AS f, JSON_MODIFY(N'{}', '$.a', 5) AS g;
                """)).ToString());
    }

    [Fact]
    public async Task Under_a_lax_path_json_modify_removes_a_key_for_null_and_changes_nothing_where_its_path_finds_no_place()
    {
        // A NULL value removes the key, and writes nothing where there is none; in an array it writes null, at an index or appended.
        Assert.Equal(
            """a,b,c,d: {"b":2},{"a":1,"b":2},{"a":[null,2]},{"a":[1,null]}""",
            (await Run([], """
                SELECT JSON_MODIFY(N'{"a":1,"b":2}', '$.a', NULL) AS a, JSON_MODIFY(N'{"a":1,"b":2}', '$.z', NULL) AS b,
                       JSON_MODIFY(N'{"a":[1,2]}', '$.a[0]', NULL) AS c, JSON_MODIFY(N'{"a":[1]}', 'append $.a', NULL) AS d;
                """)).ToString());

        // A missing key on the way, an index past the end, a step into a scalar or null, a key of an array and an index of an object
        // each leave the document as it was. SQL Server 2022 writes a key "$" at an index of an object instead.
        const string Kept = """{"o":{"p":1},"n":null,"i":[1,2],"s":1}""";
        const string IndexedOn2022 = """{"o":{"p":1,"$":5},"n":null,"i":[1,2],"s":1}""";
        await server.RequireAsync();
        Assert.Equal(
            $"a,b,c,d,e,f,g: {Kept},{Kept},{Kept},{Kept},{Kept},{(server.Version == ServerVersion.V2022 ? IndexedOn2022 : Kept)},{Kept}",
            (await Run([], """
                DECLARE @d nvarchar(max) = N'{"o":{"p":1},"n":null,"i":[1,2],"s":1}';
                SELECT JSON_MODIFY(@d, '$.m.q', 5) AS a, JSON_MODIFY(@d, '$.i[2]', 5) AS b, JSON_MODIFY(@d, '$.s.x', 5) AS c,
                       JSON_MODIFY(@d, '$.n.x', 5) AS d, JSON_MODIFY(@d, '$.i.x', 5) AS e, JSON_MODIFY(@d, '$.o[0]', 5) AS f,
                       JSON_MODIFY(@d, '$.i[9]', NULL) AS g;
                """)).ToString());
    }

    [Fact]
    public async Task Under_a_strict_path_json_modify_writes_null_for_null_and_errs_where_its_path_finds_no_place()
    {
        Assert.Equal(
            """a,b: {"a":null,"b":2},{"a":[1,2,3]}""",
            (await Run([], """SELECT JSON_MODIFY(N'{"a":1,"b":2}', 'strict $.a', NULL) AS a, JSON_MODIFY(N'{"a":[1,2]}', 'append strict $.a', 3) AS b;""")).ToString());

        // 13608 where a key or an index isn't there, or a step meets a scalar or null; 13621 where append finds no array.
        foreach (var (path, error) in new[]
        {
            ("strict $.z", 13608), ("strict $.m.q", 13608), ("strict $.i[5]", 13608), ("strict $.s.x", 13608), ("strict $.n.x", 13608),
            ("append strict $.z", 13608), ("append strict $.s", 13621), ("append strict $.n", 13621), ("append strict $", 13621),
        })
        {
            var call = $$"""SELECT JSON_MODIFY(N'{"o":{"p":1},"n":null,"i":[1,2],"s":1}', '{{path}}', 5) AS a;""";
            Assert.Equal((path, error), (path, (await Run([], call)).Error));
        }

        // So does a NULL value at a key that isn't there.
        Assert.Equal(13608, (await Run([], """SELECT JSON_MODIFY(N'{"a":1}', 'strict $.z', NULL) AS a;""")).Error);
    }

    [Fact]
    public async Task Json_modify_appends_to_an_array_makes_one_of_a_missing_key_and_changes_nothing_else()
    {
        // Under a lax path: appended to an array, the document's own too; a missing key becomes an array of the value, null too, but
        // only where the object holding it is there; a scalar, null, an object or an index past the end is left as it was.
        Assert.Equal(
            """a,b,c,d,e,f,g,h,k: {"i":[1,2,9]},[1,2,9],{"i":[1,2],"z":[9]},{"i":[1,2],"z":[null]},{"s":1},{"n":null},{"o":{}},{"i":[[1,9]]},{"i":[[1]]}""",
            (await Run([], """
                SELECT JSON_MODIFY(N'{"i":[1,2]}', 'append $.i', 9) AS a, JSON_MODIFY(N'[1,2]', 'append $', 9) AS b,
                       JSON_MODIFY(N'{"i":[1,2]}', 'append $.z', 9) AS c, JSON_MODIFY(N'{"i":[1,2]}', 'append $.z', NULL) AS d,
                       JSON_MODIFY(N'{"s":1}', 'append $.s', 9) AS e, JSON_MODIFY(N'{"n":null}', 'append $.n', 9) AS f,
                       JSON_MODIFY(N'{"o":{}}', 'append $.o', 9) AS g, JSON_MODIFY(N'{"i":[[1]]}', 'append $.i[0]', 9) AS h,
                       JSON_MODIFY(N'{"i":[[1]]}', 'append $.i[5]', 9) AS k;
                """)).ToString());
        Assert.Equal(
            """a,b: {"o":{"p":[2]}},{}""",
            (await Run([], """SELECT JSON_MODIFY(N'{"o":{}}', 'append $.o.p', 2) AS a, JSON_MODIFY(N'{}', 'append $.o.p', 2) AS b;""")).ToString());

        // The path is $ itself only with append: otherwise it is refused when it runs (13619), lax and strict alike.
        foreach (var path in new[] { "$", "lax $", "strict $" })
            Assert.Equal((path, 13619), (path, (await Run([], $"SELECT JSON_MODIFY(N'[1]', '{path}', 2) AS a;")).Error));

        // append comes before lax or strict, never after (13607).
        Assert.Equal(13607, (await Run([], """SELECT JSON_MODIFY(N'{"a":[1]}', 'lax append $.a', 2) AS a;""")).Error);
    }

    [Fact]
    public async Task Json_modify_writes_a_value_as_for_json_does_a_string_escaped_and_json_nested()
    {
        // A string, a string holding JSON and JSON text built without its wrapper are strings, escaped as FOR JSON escapes them (/ as
        // \/); JSON_QUERY, a FOR JSON subquery, a constructor and JSON_MODIFY's own result nest as JSON; bit is true or false; a
        // number is written as FOR JSON writes it; char keeps its padding.
        Assert.Equal(
            """a,b,c,d,e,f,g,h,k: {"a":"he\"l\\lo\/"},{"a":"{\"x\":1}"},{"a":"{\"x\":1}"},{"a":{"x":1}},{"a":[{"x":1}]},{"a":{"x":1}},{"a":[1,2]},{"a":{"y":2}},{"a":"[{\"x\":1}]"}""",
            (await Run([], """
                DECLARE @v nvarchar(max) = (SELECT 1 AS x FOR JSON PATH);
                SELECT JSON_MODIFY(N'{}', '$.a', N'he"l\lo/') AS a, JSON_MODIFY(N'{}', '$.a', N'{"x":1}') AS b,
                       JSON_MODIFY(N'{}', '$.a', (SELECT 1 AS x FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)) AS c,
                       JSON_MODIFY(N'{}', '$.a', JSON_QUERY(N'{"x":1}')) AS d, JSON_MODIFY(N'{}', '$.a', (SELECT 1 AS x FOR JSON PATH)) AS e,
                       JSON_MODIFY(N'{}', '$.a', JSON_OBJECT('x': 1)) AS f, JSON_MODIFY(N'{}', '$.a', JSON_ARRAY(1, 2)) AS g,
                       JSON_MODIFY(N'{}', '$.a', JSON_MODIFY(N'{"y":1}', '$.y', 2)) AS h, JSON_MODIFY(N'{}', '$.a', @v) AS k;
                """)).ToString());
        Assert.Equal(
            """a,b,c,d,e,f,g: {"a":true},{"a":false},{"a":1.50},{"a":1.000000000000000e-001},{"a":9007199254740993},{"a":"ab   "},{"a":"ab   "}""",
            (await Run([], """
                SELECT JSON_MODIFY(N'{}', '$.a', CAST(1 AS bit)) AS a, JSON_MODIFY(N'{}', '$.a', CAST(0 AS bit)) AS b,
                       JSON_MODIFY(N'{}', '$.a', CAST(1.5 AS decimal(5,2))) AS c, JSON_MODIFY(N'{}', '$.a', CAST(0.1 AS float)) AS d,
                       JSON_MODIFY(N'{}', '$.a', CAST(9007199254740993 AS bigint)) AS e, JSON_MODIFY(N'{}', '$.a', CAST('ab' AS char(5))) AS f,
                       JSON_OBJECT('a': CAST('ab' AS char(5))) AS g;
                """)).ToString());
    }

    [Fact]
    public async Task Json_modify_finds_a_key_only_as_it_is_spelled_and_otherwise_writes_it_a_second_time()
    {
        // As a path read does (EscapedKeyObservationTests): a key stored as a isn't the path's a, so a value is added beside it
        // and NULL removes nothing; a key FOR JSON writes as a\/b isn't the path's "a/b". The key it adds is written as the path
        // spells it. The escapes are built with NCHAR(92), a backslash.
        Assert.Equal(
            """a,b,c,d: {"#u0061":1,"a":5},{"#u0061":1},{"a#/b":1,"a/b":5},{"a/b":5}""".Replace('#', '\\'),
            (await Run([], """
                DECLARE @d nvarchar(100) = REPLACE(N'{"#u0061":1}', N'#', NCHAR(92));
                SELECT JSON_MODIFY(@d, '$.a', 5) AS a, JSON_MODIFY(@d, '$.a', NULL) AS b,
                       JSON_MODIFY((SELECT 1 AS [a/b] FOR JSON PATH, WITHOUT_ARRAY_WRAPPER), '$."a/b"', 5) AS c, JSON_MODIFY(N'{}', '$."a/b"', 5) AS d;
                """)).ToString());
    }

    [Fact]
    public async Task Json_modify_writes_a_value_whose_json_form_differs_by_row_as_raw_text_where_it_is_not_json()
    {
        // A CASE of a column's string and JSON_QUERY is written as JSON where it gives the JSON and as the string unquoted where it
        // gives the string, which makes text that isn't JSON. Over a table's column: a constant condition is folded, and then the
        // string is escaped.
        string[] setup = ["CREATE TABLE dbo.obs_mixed (id int NOT NULL PRIMARY KEY, label nvarchar(20) NOT NULL); INSERT INTO dbo.obs_mixed VALUES (1, N'one'), (2, N'Two words');"];
        Assert.Equal(
            """id,m,j: 1,{"a":1,"b":{"x":1}},1;2,{"a":1,"b":Two words},0""",
            (await Run(setup, """
                SELECT x.id, d.m, ISJSON(d.m) AS j
                FROM dbo.obs_mixed AS x
                CROSS APPLY (SELECT JSON_MODIFY(N'{"a":1}', '$.b', CASE WHEN x.id > 1 THEN x.label ELSE JSON_QUERY(N'{"x":1}') END) AS m) AS d
                ORDER BY x.id;
                """)).ToString());
    }
}
