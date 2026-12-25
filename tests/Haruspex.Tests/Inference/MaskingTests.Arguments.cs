using System.Globalization;
using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// A call or an operator masked by an argument its rule doesn't read (Typer.UnreadMask). Each value stands inside JSON, where a mask
// shows: the server gives xxxx for the whole, which is not JSON. Observed in A_call_is_masked_by_any_argument,
// A_users_function_is_masked_by_its_argument_as_the_level_inlines_it, Collate_keeps_the_mask and
// What_only_chooses_or_orders_does_not_mask_the_result.
public partial class MaskingTests
{
    private const string Rack = """
        CREATE TABLE clinic.rack (
            id int NOT NULL PRIMARY KEY,
            m int MASKED WITH (FUNCTION = 'default()') NOT NULL,
            n int NOT NULL,
            ms varchar(20) MASKED WITH (FUNCTION = 'default()') NOT NULL,
            ns varchar(20) NOT NULL,
            day int MASKED WITH (FUNCTION = 'default()') NOT NULL,
            mg geography MASKED WITH (FUNCTION = 'default()') NOT NULL,
            ng geography NOT NULL,
            mh hierarchyid MASKED WITH (FUNCTION = 'default()') NOT NULL,
            nh hierarchyid NOT NULL,
            md datetime2 MASKED WITH (FUNCTION = 'default()') NOT NULL,
            nd datetime2 NOT NULL,
            x xml NOT NULL);
        GO
        CREATE FUNCTION clinic.seven (@x int) RETURNS int AS BEGIN RETURN 7; END
        GO
        CREATE FUNCTION clinic.warns (@x int) RETURNS int AS BEGIN RETURN JSON_VALUE(JSON_OBJECT('a': 1), '$.b'); END
        GO
        CREATE FUNCTION clinic.fixed (@x int) RETURNS TABLE AS RETURN (SELECT 7 AS w)
        GO
        CREATE VIEW clinic.shown AS SELECT id, m AS v FROM clinic.rack
        GO
        CREATE VIEW clinic.open_shelf AS SELECT id, n AS v FROM clinic.rack2
        GO
        CREATE TABLE clinic.rack2 (id int NOT NULL PRIMARY KEY, n int NOT NULL);
        """;

    [Theory]
    [InlineData("COUNT({0}) OVER ()")]
    [InlineData("COUNT_BIG({0}) OVER ()")]
    [InlineData("COUNT({0}) OVER () + 1")]
    [InlineData("(SELECT COUNT(DISTINCT {0}) FROM clinic.rack AS r)")]
    [InlineData("(SELECT CHECKSUM_AGG({0}) FROM clinic.rack AS r)")]
    [InlineData("(SELECT APPROX_COUNT_DISTINCT({0}) FROM clinic.rack AS r)")]
    [InlineData("(SELECT COUNT({0}) AS n FROM clinic.rack AS r FOR JSON PATH)")]
    [InlineData("FORMATMESSAGE('%d', {0})")]
    [InlineData("SQL_VARIANT_PROPERTY({0}, 'BaseType')")]
    [InlineData("OBJECTPROPERTYEX({0}, 'IsTable')")]
    [InlineData("clinic.seven({0})")]
    [InlineData("clinic.seven((SELECT MAX({0}) FROM clinic.rack AS r))")]
    [InlineData("clinic.seven(COUNT({0}) OVER ())")]
    [InlineData("clinic.seven(clinic.seven({0}))")]
    public void A_call_is_masked_by_an_argument_its_rule_does_not_read(string expression) => Masks(expression, "r.m", "r.n");

    [Theory]
    [InlineData("{0} COLLATE Latin1_General_BIN2")]
    [InlineData("JSON_OBJECT({0}: 1)")]
    [InlineData("JSON_OBJECT('k': 1, {0}: 2)")]
    [InlineData("(SELECT JSON_OBJECTAGG({0}: r.id) FROM clinic.rack AS r)")]
    [InlineData("STRING_ESCAPE('a', {0})")]
    [InlineData("SERVERPROPERTY({0})")]
    [InlineData("JSON_VALUE(JSON_OBJECT('a': 1), {0})")]
    [InlineData("JSON_QUERY(N'{{\"a\":[1]}}', {0})")]
    public void A_string_that_names_or_is_collated_masks_the_result(string expression) => Masks(expression, "r.ms", "r.ns");

    // The value a method or a property is read from, and what stands inside a kind of expression no rule reads (Typer.UnreadMask). None of
    // these is modelled, so each stands as an argument of a call that is: an int, whatever it is given. Observed in
    // A_method_or_property_is_masked_by_the_value_it_is_read_from_and_by_its_arguments.
    [Theory]
    [InlineData("{0}.STAsText()", "r.mg", "r.ng")]
    [InlineData("({0}).STAsText()", "r.mg", "r.ng")]
    [InlineData("{0}.STAsText()", "mg", "ng")]
    [InlineData("{0}.Lat", "r.mg", "r.ng")]
    [InlineData("{0}.Lat", "mg", "ng")]
    [InlineData("({0}).Lat", "r.mg", "r.ng")]
    [InlineData("{0}.GetAncestor(1).ToString()", "r.mh", "r.nh")]
    [InlineData("CAST('/1/' AS hierarchyid).GetAncestor({0}).ToString()", "r.m", "r.n")]
    [InlineData("geography::Point(1, 2, 4326).STBuffer({0}).STArea()", "r.m", "r.n")]
    [InlineData("geography::Point({0}, 2, 4326).Lat", "r.m", "r.n")]
    [InlineData("{{fn EXTRACT(YEAR FROM {0})}}", "r.md", "r.nd")]
    public void A_call_is_masked_by_a_masked_value_anywhere_beneath_its_argument(string argument, string masked, string plain) =>
        Masks($"clinic.seven({argument})", masked, plain);

    // Observed in A_column_an_xml_method_s_path_names_masks_what_it_gives.
    [Theory]
    [InlineData("r.x.value('sql:column(\"{0}\")', 'int')", true)]
    [InlineData("r.x.value('sql:column(\"r.{0}\")', 'int')", true)]
    [InlineData("r.x.value('sql:column(\"[r].[{0}]\")', 'int')", true)]
    [InlineData("r.x.value('sql:column(''{0}'')', 'int')", true)]
    [InlineData("r.x.value('sql:column ( \"{0}\" )', 'int')", true)]
    [InlineData("r.x.value('1 + sql:column(\"n\") + sql:column(\"{0}\")', 'int')", true)]
    [InlineData("clinic.seven(r.x.query('sql:column(\"{0}\")').value('.', 'int'))", true)]
    [InlineData("r.x.exist('/a[. = sql:column(\"{0}\")]')", false)]
    public void A_column_an_xml_methods_path_names_masks_what_it_gives(string expression, bool masks)
    {
        if (masks)
            Masks(expression, "m", "n");
        else
            Assert.NotNull(Within(string.Format(CultureInfo.InvariantCulture, expression, "m"), SessionOptions.NotKnown));
    }

    // A path names a column in more ways than are read, so any other use of the word is taken to name a masked one. Observed in the same test.
    [Theory]
    [InlineData("sql:column((: a note :) \"{0}\")")]
    [InlineData("sql:column(: a note :)(\"{0}\")")]
    [InlineData("sql:column (: a (: b :) c :) (\"{0}\")")]
    [InlineData("sql:column(\"\"\"{0}\"\"\")")]
    [InlineData("sql:column(\"&quot;{0}&quot;\")")]
    [InlineData("sql:column(''\"{0}\"'')")]
    [InlineData("sql:column(\"&#109;\") + sql:column(\"n\")")]
    [InlineData("declare namespace z=\"urn:schemas-microsoft-com:xml-sql\"; z:column(\"{0}\")")]
    [InlineData("declare default function namespace \"urn:schemas-microsoft-com:xml-sql\"; column(\"{0}\")")]
    [InlineData("$(path)")]
    public void A_path_that_names_a_column_in_another_way_masks_what_it_gives(string path)
    {
        var expression = $"r.x.value('{path.Replace("{0}", "m", StringComparison.Ordinal)}', 'int')";

        Assert.Null(Within(expression, SessionOptions.NotKnown));
        Assert.NotNull(Within(expression, new SessionOptions(Unmask: true)));
    }

    // What the source doesn't hold, or can't be read, may be a masked column of a table that isn't here. Observed in What_is_not_read_may_be_masked.
    [Theory]
    [InlineData("COUNT(g.secret) OVER ()", "clinic.gone AS g")]
    [InlineData("ISNULL(5, g.secret)", "clinic.gone AS g")]
    [InlineData("LEN(CONCAT('a', g.secret))", "clinic.gone AS g")]
    [InlineData("LEN(CONCAT('a', secret))", "clinic.gone AS g")]
    [InlineData("LEN(CONCAT('a', g.place.Lat))", "clinic.gone AS g")]
    [InlineData("COUNT(d.m) OVER ()", "(SELECT k.*, g.* FROM clinic.rack AS k JOIN clinic.gone AS g ON g.id = k.id) AS d")]
    [InlineData("LEN(CONCAT('a', d.v))", "(SELECT g.secret AS v FROM clinic.gone AS g) AS d")]
    [InlineData("LEN(CONCAT('a', MI))", "clinic.alike")]
    [InlineData("LEN(CONCAT('a', x.value('sql:column(\"MI\")', 'int')))", "clinic.alike")]
    [InlineData("LEN(CONCAT('a', clinic.gone_function(1)))", "clinic.rack2 AS r")]
    [InlineData("clinic.seven(clinic.gone_function(1))", "clinic.rack2 AS r")]
    [InlineData("LEN(CONCAT('a', f.v))", "clinic.gone_rows(1) AS f")]
    [InlineData("LEN(CONCAT('a', (SELECT TOP (1) * FROM clinic.gone)))", "clinic.rack2 AS r")]
    [InlineData("clinic.reads_gone()", "clinic.rack2 AS r")]
    [InlineData("clinic.reads_through()", "clinic.rack2 AS r")]
    [InlineData("LEN(CONCAT('a', s.secret))", "clinic.gone_too AS s")]
    [InlineData("LEN(CONCAT('a', v.v))", "clinic.shows_gone AS v")]
    [InlineData("clinic.seven((SELECT MAX(v.v) FROM clinic.shows_gone AS v))", "clinic.rack2 AS r")]
    [InlineData("LEN(CONCAT('a', x.v))", "elsewhere.dbo.gone AS x")]
    public void What_can_not_be_read_is_taken_to_be_masked_where_any_column_is(string expression, string from)
    {
        Assert.Null(FromIn(expression, from, SessionOptions.NotKnown));
        Assert.NotNull(FromIn(expression, from, new SessionOptions(Unmask: true)));
    }

    [Theory]
    [InlineData("LEN(CONCAT('a', t.v))", "#t AS t")]
    [InlineData("LEN(CONCAT('a', o.name))", "sys.objects AS o")]
    [InlineData("LEN(CONCAT('a', r.place))", "clinic.alike AS r")]
    [InlineData("LEN(CONCAT('a', d.place))", "(SELECT r.place FROM clinic.alike AS r) AS d")]
    [InlineData("clinic.reads_objects()", "clinic.rack2 AS r")]
    [InlineData("clinic.seven({fn TIMESTAMPADD(SQL_TSI_DAY, r.id, SYSDATETIME())})", "clinic.rack2 AS r")]
    [InlineData("clinic.seven({fn timestampdiff(SQL_TSI_DAY, SYSDATETIME(), SYSDATETIME())})", "clinic.rack2 AS r")]
    public void What_can_not_be_masked_is_not_taken_to_be(string expression, string from) =>
        Assert.NotNull(FromIn(expression, from, SessionOptions.NotKnown));

    private const string Unread = """
        CREATE TABLE clinic.rack (id int NOT NULL PRIMARY KEY, m int MASKED WITH (FUNCTION = 'default()') NOT NULL);
        GO
        CREATE TABLE clinic.rack2 (id int NOT NULL PRIMARY KEY);
        GO
        CREATE TABLE clinic.alike (id int NOT NULL PRIMARY KEY, mi int NOT NULL, [mé] int NOT NULL, x xml NOT NULL, place geography NOT NULL);
        GO
        CREATE FUNCTION clinic.seven (@x int) RETURNS int AS BEGIN RETURN 7; END
        GO
        CREATE FUNCTION clinic.reads_gone () RETURNS int AS BEGIN RETURN (SELECT MAX(g.secret) FROM clinic.gone AS g); END
        GO
        CREATE SYNONYM clinic.gone_too FOR clinic.gone;
        GO
        CREATE FUNCTION clinic.reads_through () RETURNS int AS BEGIN RETURN (SELECT MAX(s.secret) FROM clinic.gone_too AS s); END
        GO
        CREATE FUNCTION clinic.reads_objects () RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM sys.objects AS o); END
        GO
        CREATE VIEW clinic.shows_gone AS SELECT g.secret AS v FROM clinic.gone AS g;
        GO

        """;

    /// <summary>What an object holding the expression, read from a source, is known to hold; null when its text isn't claimed to be JSON.</summary>
    private static IrType? FromIn(string expression, string from, SessionOptions session) =>
        (Field(Procedure($"SELECT JSON_OBJECT('x': {expression}) AS v FROM {from};", session, ("unread.sql", Unread)), "v").Type as IrJsonText)?.Content;

    [Theory]
    [InlineData("clinic.seven((SELECT MAX(s.v) FROM clinic.shown AS s))", true)]
    [InlineData("clinic.seven((SELECT MAX(s.v) FROM clinic.open_shelf AS s))", false)]
    [InlineData("clinic.seven((SELECT MAX(f.w) FROM clinic.fixed(r.m) AS f))", true)]
    [InlineData("clinic.seven((SELECT MAX(f.w) FROM clinic.fixed(r.n) AS f))", false)]
    [InlineData("clinic.seven((SELECT MAX(s.id) FROM clinic.rack AS s WHERE s.m = 1))", false)]
    [InlineData("COUNT(*) OVER (PARTITION BY r.m ORDER BY r.m)", false)]
    [InlineData("RANK() OVER (ORDER BY r.m)", false)]
    [InlineData("NULLIF(r.n, r.m)", false)]
    [InlineData("CASE WHEN COUNT(r.m) OVER () > 0 THEN 1 ELSE 0 END", false)]
    [InlineData("DATEADD(day, r.n, '2020-01-01')", false)]
    [InlineData("DATEDIFF(day, '2020-01-01', '2020-01-02')", false)]
    public void An_argument_masks_by_its_value_and_not_by_what_only_chooses_or_orders(string expression, bool masked) =>
        Assert.Equal(masked, Within(expression, SessionOptions.NotKnown) is null);

    // An argument no rule reads is read for its mask alone, which enters no body: a table's function is masked by what its body names.
    [Theory]
    [InlineData("masked_rows", true)]
    [InlineData("open_rows", false)]
    public void A_table_function_s_body_masks_an_argument_read_for_its_mask_alone(string function, bool masked)
    {
        var doc = Procedure(
            $"SELECT JSON_OBJECT('x': clinic.seven(CASE WHEN 1 = 2 THEN 1 ELSE LEN(CAST((SELECT f.v FROM clinic.{function}(r.id) AS f) AS nvarchar(100))) END)) AS v FROM clinic.rack AS r;",
            more: [("rack.sql", Rack),
                   ("masked_rows.sql", "CREATE FUNCTION clinic.masked_rows (@i int) RETURNS TABLE AS RETURN (SELECT MAX(r.m) AS v FROM clinic.rack AS r WHERE r.id = @i)"),
                   ("open_rows.sql", "CREATE FUNCTION clinic.open_rows (@i int) RETURNS TABLE AS RETURN (SELECT MAX(r.n) AS v FROM clinic.rack2 AS r WHERE r.id = @i)")]);

        Assert.Equal(masked, Field(doc, "v").Type is not IrJsonText { Content: not null });
    }

    [Theory]
    [InlineData("MASKED WITH (FUNCTION = 'default()')", true)]
    [InlineData("", false)]
    public void A_mask_in_another_database_alone_masks_what_is_computed_from_it(string mask, bool masked)
    {
        using var dir = new TempDirectory();
        const string Sdk = """<Project Sdk="Microsoft.Build.Sql/2.3.0"><PropertyGroup><DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP></PropertyGroup>{0}</Project>""";
        dir.File("almanac/almanac.sqlproj", string.Format(CultureInfo.InvariantCulture, Sdk, ""));
        dir.File("almanac/season.sql", $"CREATE TABLE dbo.season (id int NOT NULL PRIMARY KEY, tide int {mask} NOT NULL);");
        dir.File("here/p.sql", "CREATE PROCEDURE dbo.p AS\nSELECT JSON_OBJECT('x': COUNT(s.tide) OVER ()) AS v, JSON_OBJECT('x': LEN(CONCAT('a', s.tide))) AS w FROM almanac.dbo.season AS s;");
        var project = SqlProject.LoadProject(dir.File("here/here.sqlproj", string.Format(
            CultureInfo.InvariantCulture, Sdk, """<ItemGroup><ProjectReference Include="../almanac/almanac.sqlproj" DatabaseVariableLiteralValue="almanac" /></ItemGroup>""")), []);
        Assert.Empty(project.Diagnostics);
        var doc = project.Infer([new ObjectName("dbo", "p")]).Expected();

        Assert.All((string[])["v", "w"], f => Assert.Equal((f, masked), (f, Field(doc, f).Type is not IrJsonText { Content: not null })));
    }

    // Observed in An_inline_functions_parameter_holds_its_arguments_mask_whatever_it_is_converted_to.
    [Theory]
    [InlineData("bigint", "r.{0}")]
    [InlineData("int", "r.{0}")]
    [InlineData("varchar(3)", "r.{0}")]
    [InlineData("decimal(9,2)", "r.{0} + 1")]
    [InlineData("sql_variant", "r.{0}")]
    [InlineData("bigint", "(SELECT MAX(z.{0}) FROM clinic.rack AS z)")]
    [InlineData("varchar(20)", "COALESCE(r.n, r.{0})")]
    public void An_inline_functions_parameter_holds_its_arguments_mask_through_its_conversion(string type, string argument)
    {
        Assert.True(Known("f.j", "n"));
        Assert.True(Known("g.j", "n"));
        Assert.False(Known("f.j", "m"));
        Assert.False(Known("g.j", "m"));
        Assert.True(Known("f.c", "m"));

        bool Known(string read, string column)
        {
            var given = string.Format(CultureInfo.InvariantCulture, argument, column);
            var doc = Procedure(
                $"SELECT {read} AS v FROM clinic.rack AS r CROSS APPLY clinic.held({given}, DEFAULT) AS f CROSS APPLY clinic.around({given}) AS g;",
                more: [("rack.sql", Rack),
                       ("held.sql", $"CREATE FUNCTION clinic.held (@x {type}, @y int = 3) RETURNS TABLE AS RETURN (SELECT JSON_OBJECT('q': @x) AS j, JSON_OBJECT('y': @y) AS c)"),
                       ("around.sql", $"CREATE FUNCTION clinic.around (@x {type}) RETURNS TABLE AS RETURN (SELECT h.j FROM clinic.held(@x, DEFAULT) AS h)")]);
            return Field(doc, "v").Type is IrJsonText { Content: not null };
        }
    }

    [Fact]
    public void A_char_parameter_given_a_masked_string_has_no_fixed_length()
    {
        var doc = Procedure(
            "SELECT f.x AS masked, g.x AS plain FROM clinic.rack AS r CROSS APPLY clinic.padded(r.ms) AS f CROSS APPLY clinic.padded(r.ns) AS g;",
            more: [("rack.sql", Rack), ("padded.sql", "CREATE FUNCTION clinic.padded (@x char(20)) RETURNS TABLE AS RETURN (SELECT @x AS x)")]);

        Assert.False(Facets(doc, "masked")!.Length!.IsFixed);
        Assert.True(Facets(doc, "plain")!.Length!.IsFixed);
    }

    // Observed in Unpivot_masks_its_value_and_its_name_when_one_listed_column_is_masked.
    [Theory]
    [InlineData("m, n", "c", true)]
    [InlineData("n, m", "c", true)]
    [InlineData("n, m", "v", true)]
    [InlineData("n, m", "id", false)]
    [InlineData("n, id", "c", false)]
    [InlineData("n, id", "v", false)]
    [InlineData("n, id", "m", true)]
    public void Unpivot_masks_its_value_and_its_name_when_a_listed_column_is_masked(string listed, string read, bool masked)
    {
        var doc = Procedure($"SELECT JSON_OBJECT('x': u.{read}) AS v FROM clinic.rack UNPIVOT (v FOR c IN ({listed})) AS u;", more: ("rack.sql", Rack));

        Assert.Equal(masked, Field(doc, "v").Type is not IrJsonText { Content: not null });
    }

    // Observed in Pivot_is_masked_by_what_it_aggregates_and_not_by_what_it_spreads.
    [Theory]
    [InlineData("id, m", "COUNT(m) FOR id", true)]
    [InlineData("n, m", "MAX(n) FOR m", false)]
    public void Pivot_is_masked_by_what_it_aggregates(string columns, string pivot, bool masked)
    {
        var doc = Procedure($"SELECT JSON_OBJECT('x': p.[1]) AS v FROM (SELECT {columns} FROM clinic.rack) AS s PIVOT ({pivot} IN ([1])) AS p;", more: ("rack.sql", Rack));

        Assert.Equal(masked, Field(doc, "v").Type is not IrJsonText { Content: not null });
    }

    /// <summary>
    /// Reading an argument for its mask adds nothing else. The argument here holds a path that never finds a value, which is a warning
    /// where it is read, and so does the body of the function it calls.
    /// </summary>
    [Theory]
    [InlineData("COUNT(JSON_VALUE(JSON_OBJECT('a': 1), '$.b')) OVER ()")]
    [InlineData("COUNT(clinic.warns(r.n)) OVER ()")]
    [InlineData("clinic.seven((SELECT MAX(clinic.warns(s.n)) FROM clinic.rack AS s))")]
    [InlineData("FORMATMESSAGE('%d', (SELECT TOP (1) JSON_VALUE(JSON_OBJECT('a': 1), '$.b') FROM clinic.rack AS s))")]
    public void Reading_an_argument_for_its_mask_reports_nothing(string expression)
    {
        var masks = Run(SessionOptions.NotKnown);
        var lifted = Run(new SessionOptions(Unmask: true));

        Assert.Equal(lifted.Diagnostics.Select(d => d.ToString()), masks.Diagnostics.Select(d => d.ToString()));
        Assert.Equal(lifted.Expected().Unknowns, masks.Expected().Unknowns);

        Outcome<IrDocument> Run(SessionOptions session) => InferProcedure.Inferred(
            "clinic.p", session, ("rack.sql", $"CREATE SCHEMA clinic;\nGO\n{Rack}"), ("p.sql", $"CREATE PROCEDURE clinic.p AS SELECT {expression} AS v FROM clinic.rack AS r;"));
    }

    /// <summary>
    /// The name before another database's function is no column. Reading it for its mask finds none, and HAR2110 would say that the server refuses the
    /// procedure, which it accepts.
    /// </summary>
    [Fact]
    public void Reading_another_databases_function_for_its_mask_reports_no_missing_column()
    {
        var inferred = InferProcedure.Inferred("clinic.p", SessionOptions.NotKnown, ("rack.sql", $"CREATE SCHEMA clinic;\nGO\n{Rack}"),
            ("p.sql", "CREATE PROCEDURE clinic.p AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', held.dbo.counts(1)))) AS v FROM clinic.rack AS r;"));

        Assert.IsType<IrUnknownType>(Field(inferred.Expected(), "v").Type);
        Assert.DoesNotContain(inferred.Diagnostics, d => d.ToString().Contains("HAR2110", StringComparison.Ordinal));
    }

    private static void Masks(string expression, string masked, string plain)
    {
        Assert.Null(Within(With(masked), SessionOptions.NotKnown));
        Assert.NotNull(Within(With(plain), SessionOptions.NotKnown));
        Assert.NotNull(Within(With(masked), new SessionOptions(Unmask: true)));

        string With(string argument) => string.Format(CultureInfo.InvariantCulture, expression, argument);
    }

    /// <summary>The JSON of an object with the expression as its one key, or null when what it holds isn't known.</summary>
    private static IrType? Within(string expression, SessionOptions session) =>
        (Field(Procedure($"SELECT JSON_OBJECT('x': {expression}) AS v FROM clinic.rack AS r;", session, ("rack.sql", Rack)), "v").Type as IrJsonText)?.Content;
}
