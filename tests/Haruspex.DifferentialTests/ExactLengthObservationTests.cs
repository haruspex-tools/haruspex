using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;
using Haruspex.Ir;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Where a value of <c>char(n)</c>, <c>nchar(n)</c> or <c>binary(n)</c> is n long as the client receives it, with the caller's <c>ANSI_PADDING</c> on and off, and
/// what haruspex claims of each (decision 0285). The length is the client's, since <c>DATALENGTH</c> in the same query may be asked of the value before it is cut.
/// </summary>
public class ExactLengthObservationTests(SqlServerFixture server)
{
    /// <summary>w is padded, and k, nullable in a table made while ANSI_PADDING is off, holds one character or byte.</summary>
    private const string Tables = """
        SET ANSI_PADDING OFF;
        CREATE TABLE dbo.obs_len (id int NOT NULL, cw char(5) NOT NULL, ck char(5) NULL, bw binary(5) NOT NULL, bk binary(5) NULL, nw nchar(5) NOT NULL, nk nchar(5) NULL,
            made AS CAST('a' AS char(5)));
        INSERT dbo.obs_len (id, cw, ck, bw, bk, nw, nk) VALUES (1, 'a', 'a', 0x01, 0x01, N'a', N'a');
        SET ANSI_PADDING ON;
        """;

    private const string Persisted = "CREATE TABLE dbo.obs_len_kept (id int NOT NULL, kept AS CAST('a' AS char(5)) PERSISTED NOT NULL); INSERT dbo.obs_len_kept (id) VALUES (1);";

    private const string Two = "CREATE TABLE dbo.obs_len_two (id int NOT NULL, cw char(5) NOT NULL); INSERT dbo.obs_len_two (id, cw) VALUES (1, 'a'), (2, 'a');";

    private const string Short = """OPENJSON(N'{"c":"a","b":"AQ==","n":"a"}') WITH (c char(5), b binary(5), n nchar(5)) AS j""";

    private static readonly string[] Modules =
    [
        "CREATE VIEW dbo.obs_len_seen AS SELECT t.cw, CAST('a' AS char(5)) AS made FROM dbo.obs_len AS t;",
        "CREATE FUNCTION dbo.obs_len_made() RETURNS TABLE AS RETURN SELECT CAST('a' AS char(5)) AS c;",
        "CREATE PROCEDURE dbo.obs_len_taking @c char(5), @b binary(5), @n nchar(5) AS SELECT @c AS c, @b AS b, @n AS n;",
        "CREATE PROCEDURE dbo.obs_len_giving @c char(5) OUTPUT, @b binary(5) OUTPUT, @n nchar(5) OUTPUT AS SELECT @c = j.c, @b = j.b, @n = j.n FROM " + Short + ";",
        "CREATE FUNCTION dbo.obs_len_b(@p binary(5)) RETURNS binary(5) WITH INLINE = OFF AS BEGIN RETURN @p; END;",
        "CREATE FUNCTION dbo.obs_len_n(@p nchar(5)) RETURNS nchar(5) WITH INLINE = OFF AS BEGIN RETURN @p; END;",
        "CREATE FUNCTION dbo.obs_len_c(@p char(5)) RETURNS char(5) WITH INLINE = OFF AS BEGIN RETURN @p; END;",
        "CREATE FUNCTION dbo.obs_len_rows(@c char(5), @b binary(5), @n nchar(5)) RETURNS TABLE AS RETURN SELECT @c AS c, @b AS b, @n AS n;",
    ];

    /// <summary>
    /// Each form, with the lengths of its columns, row by row, while the setting is on and off, and what is claimed: a number for exactly that long (an <c>nchar</c> computed: that or
    /// one less), one after <c>&lt;=</c> for at most. A short <c>binary(5)</c> given to a variable or parameter of its own type stays short while the setting is on, and is
    /// padded while it is off.
    /// </summary>
    private static readonly (string Form, string Body, string On, string Off, string Claim)[] Cases =
    [
        ("column", "SELECT t.cw, t.ck, t.bw, t.bk, t.nw, t.nk FROM dbo.obs_len AS t;", "5,1,5,1,5,5", "5,1,5,1,5,5", "5,<=5,5,<=5,5,5"),
        ("openjson", $"SELECT j.c, j.b, j.n FROM {Short};", "5,1,1", "5,1,1", "5,<=5,<=5"),
        ("openjson_cast_to_its_type", $"SELECT CAST(j.b AS binary(5)) AS b, CAST(j.n AS nchar(5)) AS n FROM {Short};", "1,1", "1,1", "<=5,<=5"),
        ("openjson_cast_to_another_length", $"SELECT CAST(j.b AS binary(7)) AS b, CAST(j.n AS nchar(7)) AS n, CAST(CAST(j.b AS binary(7)) AS binary(5)) AS back FROM {Short};", "7,7,5", "7,7,5", "7,7,5"),
        ("openjson_from_another_type", $"SELECT CAST(j.n AS char(5)) AS c, CAST(j.c AS nchar(5)) AS n, CAST(CAST(j.b AS varbinary(5)) AS binary(5)) AS b FROM {Short};", "5,5,5", "5,5,5", "5,5,5"),
        ("one_of_its_type", $"SELECT CASE WHEN j.c = 'a' THEN j.b ELSE 0x02 END AS v, CASE WHEN j.c = 'a' THEN j.b ELSE CAST(0x02 AS binary(5)) END AS b, COALESCE(j.n, CAST(N'b' AS nchar(5))) AS n, ISNULL(j.b, 0x02) AS i FROM {Short};", "1,1,1,1", "1,1,1,1", "<=5,<=5,<=5,<=5"),
        ("one_of_a_longer_type", $"SELECT CASE WHEN j.c = 'a' THEN j.b ELSE CAST(0x02 AS binary(7)) END AS b, CASE WHEN j.c = 'a' THEN j.n ELSE CAST(N'b' AS nchar(7)) END AS n FROM {Short};", "7,7", "7,7", "7,7"),
        ("one_cut", "SELECT CASE WHEN t.id = 1 THEN t.bk ELSE t.bw END AS b, ISNULL(t.bk, t.bw) AS i, IIF(t.id = 1, t.bk, NULL) AS f, CASE WHEN t.id = 1 THEN t.bw ELSE CAST(0x02 AS binary(5)) END AS whole FROM dbo.obs_len AS t;", "1,1,1,5", "1,1,1,5", "<=5,<=5,<=5,5"),
        ("aggregate_and_window", "SELECT MAX(t.bk) OVER () AS m, LAG(t.bk, 0, t.bw) OVER (ORDER BY t.id) AS l, LAG(t.ck, 0, t.cw) OVER (ORDER BY t.id) AS c, LAG(t.bw, 0, t.bw) OVER (ORDER BY t.id) AS w FROM dbo.obs_len AS t;", "1,1,1,5", "1,1,1,5", "<=5,<=5,<=5,5"),
        ("greatest", $"SELECT GREATEST(j.n, CAST(N'A' AS nchar(5))) AS n FROM {Short};", "1", "1", "<=5"),
        ("union", $"SELECT j.b, j.n FROM {Short} UNION ALL SELECT t.bw, t.nw FROM dbo.obs_len AS t WHERE t.id = 0;", "1,1", "1,1", "<=5,<=5"),
        ("union_beside_a_shorter_type", $"SELECT CAST(0x01 AS binary(3)) AS b, CAST(N'a' AS nchar(3)) AS n WHERE 1 = 0 UNION ALL SELECT j.b, j.n FROM {Short};", "1,1", "1,1", "<=5,<=5"),
        ("union_of_a_shorter_type", "SELECT CAST(0x01 AS binary(3)) AS b, CAST(N'a' AS nchar(3)) AS n UNION ALL SELECT t.bw, t.nw FROM dbo.obs_len AS t WHERE t.id = 0;", "5,5", "5,5", "5,5"),
        ("sum", $"SELECT j.b + t.bw AS b, j.n + t.nw AS n, t.bk + t.bw AS k, t.bw + t.bw AS w, j.c + t.cw AS c FROM {Short} CROSS JOIN dbo.obs_len AS t;", "6,6,6,10,10", "6,6,6,10,10", "<=10,<=10,<=10,10,10"),
        ("shift", $"SELECT LEFT_SHIFT(j.b, 1) AS l, j.b >> 1 AS r, SET_BIT(j.b, 1) AS s, LEFT_SHIFT(t.bw, 1) AS w, SET_BIT(t.bk, 1) AS k FROM {Short} CROSS JOIN dbo.obs_len AS t;", "1,1,1,5,1", "1,1,1,5,1", "<=5,<=5,<=5,5,<=5"),
        ("bars", $"SELECT j.b || t.bw AS b, j.n || t.nw AS n, t.bw || t.bw AS w, t.cw || t.cw AS c FROM {Short} CROSS JOIN dbo.obs_len AS t;", "6,6,10,10", "6,6,10,6", "<=10,<=10,10,<=10"),
        ("collate", "SELECT t.cw COLLATE Latin1_General_BIN2 AS w, t.made COLLATE Latin1_General_BIN2 AS m, CAST('a' AS char(5)) COLLATE Latin1_General_BIN2 AS c FROM dbo.obs_len AS t;", "5,5,5", "5,1,1", "5,<=5,<=5"),
        ("collate_a_view_a_function_and_a_persisted_column", "SELECT s.made COLLATE Latin1_General_BIN2 AS v, m.c COLLATE Latin1_General_BIN2 AS f, k.kept COLLATE Latin1_General_BIN2 AS p FROM dbo.obs_len_seen AS s CROSS JOIN dbo.obs_len_made() AS m CROSS JOIN dbo.obs_len_kept AS k;", "5,5,5", "1,1,1", "<=5,<=5,<=5"),
        ("collate_through_a_derived_table", "SELECT v.c COLLATE Latin1_General_BIN2 AS c FROM (SELECT CAST('a' AS char(5)) AS c FROM dbo.obs_len AS t) AS v;", "5", "1", "<=5"),
        ("cut_column_cast_to_its_type", "SELECT CAST(t.ck AS char(5)) AS c, CAST(t.bk AS binary(5)) AS b FROM dbo.obs_len AS t;", "5,5", "5,5", "<=5,<=5"),
        ("cut_value_cast_to_its_type", "SELECT CAST(CASE WHEN t.id = 1 THEN CAST('a' AS char(5)) ELSE t.cw END AS char(5)) AS c, CAST(v.c AS char(5)) AS d FROM dbo.obs_len_two AS t CROSS APPLY (SELECT CASE WHEN t.id = 1 THEN CAST('a' AS char(5)) ELSE t.cw END AS c) AS v ORDER BY t.id;", "5,5;5,5", "5,5;1,1", "<=5,<=5"),
        ("variable", $"DECLARE @c char(5), @b binary(5), @n nchar(5); SELECT @c = j.c, @b = j.b, @n = j.n FROM {Short}; SELECT @c AS c, @b AS b, @n AS n;", "5,1,1", "5,5,1", "5,<=5,<=5"),
        ("variable_of_another_type", $"DECLARE @b binary(7), @n nchar(7), @l binary(5) = 0x01; SELECT @b = j.b, @n = j.n FROM {Short}; SELECT @b AS b, @n AS n, @l AS l;", "7,7,5", "7,7,5", "7,7,5"),
        ("char_variable_given_a_cut_char", "DECLARE @c char(5); SELECT @c = t.ck FROM dbo.obs_len AS t; SELECT @c AS c;", "5", "5", "5"),
        ("varying_variable", "DECLARE @b binary(5) = 0x01, @c char(5) = 'a'; DECLARE @w varbinary(5) = @b, @v varchar(5) = @c, @m varbinary(max) = @b; SELECT @w AS w, @v AS v, @m AS m;", "5,5,5", "1,1,5", "<=5,<=5,<=max"),
        ("table_variable", $"DECLARE @t TABLE (b binary(5) NULL, n nchar(5) NULL, w varbinary(9) NULL); INSERT @t SELECT j.b, j.n, t.bw FROM {Short} CROSS JOIN dbo.obs_len AS t; SELECT t.b, t.n, t.w FROM @t AS t;", "5,5,5", "5,5,1", "5,5,<=5"),
        ("temporary_table", $"CREATE TABLE #t (b binary(5) NOT NULL, k binary(5) NULL, n nchar(5) NULL, w varbinary(9) NOT NULL, m varbinary(max) NULL); INSERT #t SELECT j.b, t.bw, j.n, t.bw, t.bw FROM {Short} CROSS JOIN dbo.obs_len AS t; SELECT t.b, t.k, t.n, t.w, t.m FROM #t AS t;", "5,5,5,5,5", "5,1,5,1,5", "5,<=5,5,<=5,5"),
        ("a_write_that_sets_a_variable", $"DECLARE @t TABLE (b binary(5) NULL, n nchar(5) NULL); DECLARE @b binary(5), @n nchar(5); INSERT @t VALUES (0x02, N'b'); UPDATE t SET @b = t.b = j.b, @n = t.n = j.n FROM @t AS t CROSS JOIN {Short}; SELECT @b AS b, @n AS n;", "1,1", "1,1", "<=5,<=5"),
        ("call", $"DECLARE @c char(5), @b binary(5), @n nchar(5); SELECT @c = j.c, @b = j.b, @n = j.n FROM {Short}; EXEC dbo.obs_len_taking @c, @b, @n;", "5,1,1", "5,5,1", "5,<=5,<=5"),
        ("call_that_gives_back", "DECLARE @c char(5), @b binary(5), @n nchar(5); EXEC dbo.obs_len_giving @c OUTPUT, @b OUTPUT, @n OUTPUT; SELECT @c AS c, @b AS b, @n AS n;", "5,1,1", "5,5,1", "5,<=5,<=5"),
        ("scalar_function", $"SELECT dbo.obs_len_c(j.c) AS c, dbo.obs_len_b(j.b) AS b, dbo.obs_len_n(j.n) AS n FROM {Short};", "5,1,1", "5,5,1", "5,<=5,<=5"),
        ("table_function", $"SELECT r.c, r.b, r.n FROM {Short} CROSS APPLY dbo.obs_len_rows(j.c, j.b, j.n) AS r;", "5,1,1", "5,1,1", "5,<=5,<=5"),
        ("declared_result", $"EXEC (N'SELECT j.c, j.b, j.n, j.b AS longer FROM {Short.Replace("'", "''", StringComparison.Ordinal)}') WITH RESULT SETS ((c char(5), b binary(5), n nchar(5), longer binary(7)));", "5,1,1,7", "5,1,1,7", "5,<=5,<=5,<=7"),
        ("surrogate_pairs_cut", """SELECT CAST(j.e COLLATE Latin1_General_100_CI_AS_SC AS nchar(3)) + CAST(j.e COLLATE Latin1_General_100_CI_AS_SC AS nchar(3)) AS n FROM OPENJSON(N'{"e":"😀😀"}') WITH (e nvarchar(9)) AS j;""", "4", "4", "4..6"),
    ];

    private static string Procedure((string Form, string Body, string On, string Off, string Claim) c) =>
        $"CREATE PROCEDURE dbo.obs_len_{c.Form} AS\nSET NOCOUNT ON;\n{c.Body}";

    private static IrDocument Infer((string Form, string Body, string On, string Off, string Claim) c) =>
        InferProcedure.Infer($"dbo.obs_len_{c.Form}", [("t.sql", Tables.Split("INSERT", 2)[0]), ("k.sql", Persisted.Split("INSERT", 2)[0]), ("w.sql", Two.Split("INSERT", 2)[0]), .. Modules.Select((m, i) => ($"m{i}.sql", m)), ("p.sql", Procedure(c))]);

    private static string Lengths(ObservedResultSet set) =>
        string.Join(";", set.Rows.Select(r => string.Join(",", r.Select(v => v switch { byte[] b => b.Length, string s => s.Length, _ => -1 }))));

    [Fact]
    public async Task A_fixed_length_value_is_as_long_as_the_value_it_comes_from_and_no_claim_says_more()
    {
        await server.RequireAsync();
        var cancel = TestContext.Current.CancellationToken;
        await using var session = await server.WriteAsync(cancel);
        var cases = Cases.Where(c => server.HasAllIn(c.Body)).ToList();
        foreach (var batch in (string[])[Tables, Persisted, Two, .. Modules, .. cases.Select(Procedure)])
        {
            await using var command = session.Command(batch);
            await command.ExecuteNonQueryAsync(cancel);
        }

        var wrong = new List<string>();
        foreach (var c in cases)
        {
            var name = $"dbo.obs_len_{c.Form}";
            var ir = Infer(c);
            foreach (var (setting, expected) in new[] { ("ON", c.On), ("OFF", c.Off) })
            {
                await using (var set = session.Command($"SET ANSI_PADDING {setting};"))
                    await set.ExecuteNonQueryAsync(cancel);
                var observed = await ProcedureRunner.RunAsync(session, new ProcedureRun(name, setting, name, new Dictionary<string, RunArgument>()));
                var lengths = Lengths(Assert.Single(observed));
                if (lengths != expected)
                    wrong.Add($"{c.Form} {setting}: SQL Server gives {lengths}, not {expected}");
                wrong.AddRange(IrValidator.Validate(ir, name, observed).Violations.Select(v => $"{c.Form} {setting}: {v}"));
            }
        }

        await using (var reset = session.Command("SET ANSI_PADDING ON;"))
            await reset.ExecuteNonQueryAsync(cancel);
        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }

    [Fact]
    public void Each_form_is_claimed_as_long_as_it_is_known_to_be()
    {
        // The claims the run above checks: one that says less than is known would pass there.
        var wrong = new List<string>();
        foreach (var c in Cases)
        {
            var ir = Infer(c);
            Assert.Empty(ir.Unknowns);
            var claimed = string.Join(",", Assert.Single(ir.Types.Values).Fields.Select(f => Claim(Assert.IsType<IrScalar>(f.Type))));
            if (claimed != c.Claim)
                wrong.Add($"{c.Form}: {claimed}, not {c.Claim}");
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));

        static string Claim(IrScalar scalar) => scalar.Facets switch
        {
            { Length: { IsFixed: true } length } => length.Value.ToString(CultureInfo.InvariantCulture),
            { Length: { } length, MinLength: { } least } when least.Value == length.Value - 1 => length.Value.ToString(CultureInfo.InvariantCulture),
            { Length: { } length, MinLength: { } least } => string.Create(CultureInfo.InvariantCulture, $"{least.Value}..{length.Value}"),
            { Length: { } length } => string.Create(CultureInfo.InvariantCulture, $"<={length.Value}"),
            _ => "<=max",
        };
    }

    [Fact]
    public async Task An_output_parameter_gives_back_a_short_binary_or_nchar_as_it_is()
    {
        await server.RequireAsync();
        var cancel = TestContext.Current.CancellationToken;
        await using var session = await server.WriteAsync(cancel);
        await using (var create = session.Command(Modules.Single(m => m.StartsWith("CREATE PROCEDURE dbo.obs_len_giving", StringComparison.Ordinal))))
            await create.ExecuteNonQueryAsync(cancel);

        await using var call = session.Command("dbo.obs_len_giving");
        call.CommandType = System.Data.CommandType.StoredProcedure;
        var given = new[] { ("@c", System.Data.SqlDbType.Char), ("@b", System.Data.SqlDbType.Binary), ("@n", System.Data.SqlDbType.NChar) }
            .Select(p => call.Parameters.Add(new SqlParameter(p.Item1, p.Item2, 5) { Direction = System.Data.ParameterDirection.Output })).ToList();
        await call.ExecuteNonQueryAsync(cancel);

        Assert.Equal([5, 1, 1], given.Select(p => p.Value switch { byte[] b => b.Length, string s => s.Length, _ => -1 }));
    }
}
