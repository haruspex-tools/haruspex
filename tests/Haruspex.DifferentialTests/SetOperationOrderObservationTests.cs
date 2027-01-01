using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which error SQL Server gives first for a set operation whose columns it can't convert to one type or can't compare, and that haruspex says no other as if it were sure (docs/decisions/0288).
/// </summary>
public partial class SetOperationOrderObservationTests(SqlServerFixture server)
{
    private const string Collation = "Latin1_General_100_CI_AS";

    /// <summary>A column of each type, by the name the tests give it.</summary>
    private static readonly (string Name, string Type)[] Columns =
    [
        ("t", "text"), ("nt", "ntext"), ("im", "image"), ("x", "xml"), ("j", "json"), ("v3", "vector(3)"), ("v4", "vector(4)"), ("g", "geography"), ("gm", "geometry"), ("h", "hierarchyid"), ("sv", "sql_variant"),
        ("i", "int"), ("bi", "bigint"), ("ti", "tinyint"), ("b", "bit"), ("dc", "decimal(9,2)"), ("f", "float"), ("m", "money"), ("d", "date"), ("tm", "time(3)"), ("dt", "datetime"), ("sd", "smalldatetime"), ("d2", "datetime2(3)"),
        ("ds", "datetimeoffset(3)"), ("u", "uniqueidentifier"), ("bn", "binary(8)"), ("vb", "varbinary(20)"), ("vm", "varbinary(max)"), ("rv", "rowversion"), ("c", "char(5)"), ("vc", "varchar(10)"), ("nc", "nchar(5)"),
        ("nv", "nvarchar(10)"), ("sm", "varchar(max)"), ("nm", "nvarchar(max)"),
    ];

    private static readonly string Schema =
        $"CREATE TABLE dbo.k (id int NOT NULL, {string.Join(", ", Columns.Select(c => $"{c.Name} {c.Type} NULL"))}, la varchar(10) COLLATE Latin1_General_BIN2 NULL, ge varchar(10) COLLATE German_PhoneBook_CI_AS NULL);";

    private static readonly string[] Operations = ["UNION", "UNION ALL", "INTERSECT", "EXCEPT"];

    /// <summary>What haruspex says a statement is refused with.</summary>
    /// <param name="Error">The error.</param>
    /// <param name="Hedged">Whether the message says that it may be another for the same values.</param>
    private sealed record Claim(string Error, bool Hedged);

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task Each_pair_of_types_is_refused_by_the_rank_of_the_one_the_column_takes(int level)
    {
        await server.RequireAsync();
        List<string> names = [.. Columns.Where(c => server.HasAllIn(c.Type)).Select(c => c.Name), "NULL"];
        List<string> statements = [.. from how in Operations from a in names from b in names select $"SELECT {a} AS z FROM dbo.k {how} SELECT {b} FROM dbo.k"];
        var (errors, said) = await Compared(statements, level);

        // Vectors of two lengths in a UNION ALL are all that is refused and goes unsaid.
        Assert.Equal(Read("SELECT v3 AS z FROM dbo.k UNION ALL SELECT v4 FROM dbo.k", "SELECT v4 AS z FROM dbo.k UNION ALL SELECT v3 FROM dbo.k"), statements.Where((s, i) => said[i] is null && errors[i] is not null));
        Assert.All(statements.Where((s, i) => said[i] is { Hedged: true }), s => Assert.Matches(@"\bv[34]\b.*\b(bn|vb)\b|\b(bn|vb)\b.*\bv[34]\b", s));

        // The published list has sql_variant above xml. A vector ranks with the first varbinary(n) written.
        string Error(string first, string how, string second) => errors[statements.IndexOf($"SELECT {first} AS z FROM dbo.k {how} SELECT {second} FROM dbo.k")] ?? "";
        Assert.Equal(["5335", "5335", "206", "5335"], [Error("x", "UNION", "sv"), Error("sv", "UNION", "x"), Error("t", "UNION", "sv"), Error("t", "UNION", "u")]);
        Assert.Equal(["206", "5335"], [Error("t", "EXCEPT", "u"), Error("t", "EXCEPT", "vc")]);
        if (!server.Has(ServerFeature.VectorType))
            return;
        Assert.Equal(["5335", "206", "5335", "5335", "206"], [Error("v3", "UNION", "vb"), Error("vb", "UNION", "v3"), Error("v3", "UNION", "bn"), Error("bn", "UNION", "v3"), Error("v3", "UNION", "vm")]);
        Assert.Equal(["42204", "42204"], [Error("v3", "EXCEPT", "v4"), Error("v4", "INTERSECT", "v3")]);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task An_intersect_or_an_except_inside_another_is_refused_by_the_type_it_gives(int level)
    {
        await server.RequireAsync();
        var refusedInside = Read("t", "g", "v3");
        var some = Read("t", "x", "g", "v3", "h", "i", "d", "vc", "vm", "f", "bn", "sv");
        string[] forms =
        [
            "{0} EXCEPT {1} EXCEPT {2}", "{0} EXCEPT ({1} EXCEPT {2})", "{0} INTERSECT {1} EXCEPT {2}", "{0} EXCEPT ({1} INTERSECT {2})", "({0} EXCEPT {1}) INTERSECT {2}", "{0} INTERSECT ({1} EXCEPT {2})",
            "{0} INTERSECT {1} INTERSECT {2}", "{0} INTERSECT ({1} INTERSECT {2})", "{0} UNION {1} UNION {2}", "{0} UNION ({1} UNION {2})", "{0} UNION {1} EXCEPT {2}", "{0} EXCEPT {1} UNION {2}", "{0} UNION ALL {1} EXCEPT {2}",
        ];
        List<string> statements = [.. from form in forms from a in some from b in some from c in some where form.Contains("UNION", StringComparison.Ordinal) ? a != c : a != "sv" || b != "sv" select Written(form, a, b, c)];
        var (errors, said) = await Compared(statements, level);

        string? Error(string form, params string[] columns) => errors[statements.IndexOf(Written(form, columns))];
        string[] inside = server.Has(ServerFeature.VectorType) ? ["402", "403", "8117"] : ["402", "403"];
        Assert.Equal([.. inside, "206", "5335"], refusedInside.Append("x").Select(c => Error(forms[0], c, c, "i")).Append(Error(forms[0], "x", "x", "vc")));
        Assert.Equal([.. inside, "206"], refusedInside.Append("x").Select(c => Error(forms[5], "i", c, c)));

        // INTERSECTs are one operation, brackets or not, so a binary beside a float is taken where a sql_variant is the third.
        Assert.All(forms[6..8], f => Assert.Null(Error(f, "bn", "f", "sv")));
        Assert.Equal("206", Error(forms[2], "bn", "f", "sv"));

        // What is said of nothing though it is refused: a string becomes a vector's type or a max one, which is then beside another type.
        Assert.All(statements.Where((s, i) => said[i] is null && errors[i] is not null), s => Assert.Matches(@"\bvc\b.*\b(v3|vm)\b|\b(v3|vm)\b.*\bvc\b", s));
        Assert.True(said.Count(c => c is { Hedged: false }) > statements.Count / 2);

        static string Written(string form, params string[] columns) => string.Format(CultureInfo.InvariantCulture, form, [.. columns.Select((c, i) => $"SELECT {c}{(i == 0 ? " AS z" : "")} FROM dbo.k")]);
    }

    /// <summary>Each query has at most one value that doesn't convert, each kind by an error of its own, so that the first error tells which the server looked at first.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task Values_are_converted_query_by_query_and_in_each_column_by_column(int level)
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        (string Good, string Bad, string Error)[] kinds = [("i", "t", "206"), ("d", "vb", "257"), ("v4", "v3", "42204")];
        int[][] orders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
        List<(string Statement, string First, bool IsUnsaid)> written = [];
        foreach (var how in new[] { "UNION ALL", "INTERSECT", "EXCEPT" })
        {
            foreach (var order in orders)
            {
                foreach (var bad in Bad(how == "EXCEPT" ? 2 : 3).Where(b => b.Contains(-1) && b.Count(k => k >= 0) == b.Count - 1))
                {
                    var queries = bad.Select(b => $"SELECT {string.Join(", ", order.Select((k, i) => $"{(k == b ? kinds[k].Bad : kinds[k].Good)} AS z{i}"))} FROM dbo.k");
                    written.Add((string.Join($" {how} ", queries), kinds[bad.First(b => b >= 0)].Error, how == "UNION ALL" && bad.TrueForAll(b => b is 2 or -1)));
                }

                // Two in one query, which the order of its columns decides.
                var both = $"SELECT {string.Join(", ", order.Select((k, i) => $"{kinds[k].Bad} AS z{i}"))} FROM dbo.k {how} SELECT {string.Join(", ", order.Select(k => kinds[k].Good))} FROM dbo.k";
                written.Add((both, kinds[order[0]].Error, false));
            }
        }

        var (errors, said) = await Compared([.. written.Select(w => w.Statement)], level);
        Assert.Equal(written.Select(w => w.First), errors);
        Assert.Contains(said, c => c is { Hedged: false, Error: "42204" });

        // Only a UNION ALL that nothing but the vectors' lengths is refused for goes unsaid.
        Assert.Equal(written.Select(w => w.IsUnsaid), said.Select(c => c is null));

        static IEnumerable<List<int>> Bad(int queries) =>
            queries == 0 ? [[]] : from rest in Bad(queries - 1) from one in Enumerable.Range(-1, 4) select (List<int>)[one, .. rest];
    }

    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task What_is_beside_a_set_operation_s_types_comes_before_them_or_after(int level)
    {
        await server.RequireAsync();
        string[] pairs = ["t|t", "t|i", "x|x", "x|i", "g|g", "v3|v3", "v3|v4", "i|t", "d|vb"];
        string[] around = ["la|ge", "i|t", "d|vb", "x|x", "t|t"];
        string[] both = ["one", "other"], repeated = ["t", "x", "g", "v3"], beside = ["ABS(d)", "d + d", "id, 1"], third = ["u", "d", "sv", "vm"];
        List<string> statements =
        [
            .. from how in Operations from one in pairs from other in around from two in both select Two(how, two == "one" ? one : other, two == "one" ? other : one),
            .. from c in repeated from last in beside.Append("la") select $"SELECT {c} AS z FROM dbo.k EXCEPT SELECT {c} FROM dbo.k EXCEPT SELECT {last} FROM dbo.k",
            .. from c in repeated from last in beside select $"SELECT {last} AS z FROM dbo.k INTERSECT (SELECT {c} FROM dbo.k EXCEPT SELECT {c} FROM dbo.k)",
            "SELECT t AS z FROM dbo.k EXCEPT SELECT t FROM dbo.k EXCEPT SELECT m.a FROM dbo.missing AS m", "SELECT x AS z FROM dbo.k EXCEPT SELECT x FROM dbo.k EXCEPT SELECT m.a FROM dbo.missing AS m",
            .. from how in Operations from last in third select $"SELECT vc AS z FROM dbo.k {how} (SELECT t FROM dbo.k {how} SELECT {last} FROM dbo.k)",
            "SELECT la AS z FROM dbo.k INTERSECT SELECT t FROM dbo.k INTERSECT SELECT vm FROM dbo.k", "SELECT la AS z FROM dbo.k INTERSECT SELECT ge FROM dbo.k INTERSECT SELECT i FROM dbo.k",
        ];
        statements = [.. Read([.. statements])];
        var (errors, said) = await Compared(statements, level, alone: s => s.Replace("SELECT v4, ge", "SELECT v3, ge", StringComparison.Ordinal));

        string? Error(string statement) => errors[statements.IndexOf(statement)];

        // Two strings of one collation beside another type leave no doubt.
        Assert.Equal(new Claim("206", false), said[statements.IndexOf("SELECT vc AS z FROM dbo.k UNION ALL (SELECT t FROM dbo.k UNION ALL SELECT u FROM dbo.k)")]);

        // An inner EXCEPT is refused before the query after it is looked at, over a missing table too; one of xml values isn't.
        Assert.Equal("402", Error("SELECT t AS z FROM dbo.k EXCEPT SELECT t FROM dbo.k EXCEPT SELECT ABS(d) FROM dbo.k"));
        Assert.Equal("402", Error("SELECT t AS z FROM dbo.k EXCEPT SELECT t FROM dbo.k EXCEPT SELECT m.a FROM dbo.missing AS m"));
        Assert.Null(Error("SELECT x AS z FROM dbo.k EXCEPT SELECT x FROM dbo.k EXCEPT SELECT m.a FROM dbo.missing AS m"));

        // A UNION looks at what each column can't compare, or whose collations conflict, before it converts any.
        Assert.Equal(["5335", "468", "468", "5335"], [Error(Two("UNION", "t|t", "la|ge")), Error(Two("UNION", "la|ge", "t|t")), Error(Two("UNION", "t|i", "la|ge")), Error(Two("UNION", "i|t", "x|x"))]);

        static string Two(string how, string one, string other) => $"SELECT {one.Split('|')[0]} AS z, {other.Split('|')[0]} AS y FROM dbo.k {how} SELECT {one.Split('|')[1]}, {other.Split('|')[1]} FROM dbo.k";
    }

    /// <summary>CHOOSE gives its values' type, which haruspex doesn't work out.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task What_is_said_beside_a_type_haruspex_does_not_know_allows_for_another_error(int level)
    {
        await server.RequireAsync();
        string[] known = ["t", "x", "g", "v3", "i"], chosen = ["i", "d", "vc"];
        string[] forms = ["SELECT {0} AS z FROM dbo.k {2} SELECT CHOOSE(1, {1}) FROM dbo.k", "SELECT CHOOSE(1, {1}) AS z, {0} AS y FROM dbo.k {2} SELECT i, i FROM dbo.k"];
        List<string> statements =
        [
            .. from how in Operations from a in known from b in chosen from form in forms select string.Format(CultureInfo.InvariantCulture, form, a, b, how),
            "SELECT i AS z, CHOOSE(1, i) AS y FROM dbo.k EXCEPT SELECT i, i FROM dbo.k",
        ];
        statements = [.. Read([.. statements])];
        var (errors, said) = await Compared(statements, level);

        Assert.Null(errors[^1]);
        Assert.Contains(said, c => c is { Hedged: true, Error: "5335" });

        // Beside a vector it may be a string, which is what the two become.
        if (server.Has(ServerFeature.VectorType))
            Assert.Null(errors[statements.IndexOf("SELECT v3 AS z FROM dbo.k EXCEPT SELECT CHOOSE(1, vc) FROM dbo.k")]);
    }

    /// <summary>An operation inside another is refused first, for a type haruspex doesn't work out too, so the error of the one around it may be another for the same values.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task What_an_operation_inside_may_be_refused_for_leaves_the_one_around_it_in_doubt(int level)
    {
        await server.RequireAsync();
        string[] around = ["x|sv", "la|ge", "i|t", "t|t"], inner = ["CHOOSE(1, sv)|h", "CHOOSE(1, d)|i", "CHOOSE(1, i)|i", "i|i"], inside = ["UNION ALL", "EXCEPT"], seen = ["x", "t", "nt", "g"], firsts = ["CHOOSE(1, sv)", "CHOOSE(1, h)", "CHOOSE(1, i)", "g"], lasts = ["EXCEPT", "UNION"];
        string[] forms = ["SELECT {0} AS z, h AS y FROM dbo.k {4} (SELECT {1}, {2} FROM dbo.k {5} SELECT {1}, {3} FROM dbo.k)", "(SELECT {1} AS z, {2} AS y FROM dbo.k {5} SELECT {1}, {3} FROM dbo.k) {4} SELECT {0}, h FROM dbo.k"];
        List<string> statements =
        [
            .. from how in Operations from within in inside where how != within from one in around from two in inner from form in forms
               select string.Format(CultureInfo.InvariantCulture, form, one.Split('|')[0], one.Split('|')[1], two.Split('|')[0], two.Split('|')[1], how, within),
            .. from how in Operations from within in inside where how != within from one in firsts from last in lasts where how != last from other in seen
               select $"(SELECT {one} AS z FROM dbo.k {within} SELECT g FROM dbo.k) {how} (SELECT {other} FROM dbo.k {last} SELECT {other} FROM dbo.k)",
            .. from how in Operations where how != "UNION ALL" from type in seen
               select $"SELECT CHOOSE(1, nv) AS z FROM dbo.k {how} (SELECT {type} FROM dbo.k UNION ALL SELECT CHOOSE(1, nv) FROM dbo.k); SELECT d + d AS y FROM dbo.k",
            .. from how in Operations where how != "UNION ALL" from statement in Read($"SELECT CHOOSE(1, vc) AS z FROM dbo.k {how} (SELECT v3 FROM dbo.k UNION ALL SELECT CHOOSE(1, vc) FROM dbo.k)") select statement,
        ];
        var (errors, said) = await Compared(statements, level, alone: s => firsts.Aggregate(s, (t, f) => t.Replace($"(SELECT {f} AS z FROM dbo.k UNION ALL SELECT g ", "(SELECT g AS z FROM dbo.k UNION ALL SELECT g ", StringComparison.Ordinal)));
        Assert.Contains(statements.Where((_, i) => said[i] is { Hedged: true } claim && claim.Error != errors[i]), s => s.Contains("CHOOSE(1, sv)", StringComparison.Ordinal));
        Assert.Equal(new Claim("5335", true), said[statements.FindIndex(s => s.Contains("INTERSECT (SELECT x ", StringComparison.Ordinal))]);
        Assert.Contains(statements.Where((_, i) => said[i] is { Hedged: false }), s => !s.Contains("CHOOSE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_view_ranks_a_vector_beside_a_binary_by_its_length()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        string[] pairs = ["v3|vb", "vb|v3", "v3|bn", "bn|v3", "v4|vb", "v3|vm"];
        List<string> statements = [.. from how in Operations from pair in pairs select $"SELECT {pair.Split('|')[0]} AS z FROM dbo.k {how} SELECT {pair.Split('|')[1]} FROM dbo.k"];
        statements.AddRange(["SELECT v3 AS z FROM dbo.k UNION ALL SELECT vb FROM dbo.k UNION ALL SELECT v4 FROM dbo.k", "SELECT v3 AS z FROM dbo.k UNION ALL SELECT CAST(NULL AS varbinary(40)) FROM dbo.k UNION ALL SELECT v4 FROM dbo.k"]);
        foreach (var level in new[] { 100, 170 })
        {
            var (errors, said) = await Compared(statements, level, "VIEW");
            Assert.Equal(["5335", "206", "206", "206", "5335", "206"], errors.Take(6));

            // Of vectors of two lengths and a binary, the binary's error comes first where it is the longest.
            Assert.Equal(["42204", "206"], errors.TakeLast(2));
            Assert.All(said.TakeLast(2), c => Assert.Equal(new Claim("206", true), c));
        }
    }

    /// <summary>Those of <paramref name="texts"/>, columns or statements, that name no column of a type the server lacks.</summary>
    private string[] Read(params string[] texts) => [.. texts.Where(t => server.CanRead(t, Columns))];

    /// <summary>What the server gives first for each statement and what haruspex says of it, once it is known that haruspex refuses nothing the server takes and firmly says no error that the server gives neither first nor, for a statement of two faults, once the other is taken out (<paramref name="alone"/>).</summary>
    private async Task<(IReadOnlyList<string?> Errors, IReadOnlyList<Claim?> Said)> Compared(List<string> statements, int level, string kind = "PROCEDURE", Func<string, string>? alone = null)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await scratch.ExecuteAsync(server.WithTypesItHas(Schema), token);
        await using var session = await scratch.SessionAsync(token);

        var errors = new List<string?>();
        foreach (var statement in statements)
            errors.Add(await RefusedModules.FirstError(session, $"CREATE OR ALTER {kind} dbo.many AS {statement}", token));
        var messages = RefusedModules.Messages(Schema, statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE {kind} dbo.p{i} AS {s}")), level).Select(m => Warning().Match(m)).Where(m => m.Success)
            .ToDictionary(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), m => new Claim(m.Groups[2].Value, m.Groups[3].Success));
        var said = statements.Select((_, i) => messages.GetValueOrDefault(i)).ToList();

        var untrue = new List<string>();
        foreach (var (statement, error, claim) in statements.Zip(errors, said))
        {
            if (claim is null || claim.Error == error || (claim.Hedged && error is not null))
                continue;
            var other = error is null || alone is null ? null : await RefusedModules.FirstError(session, $"CREATE OR ALTER {kind} dbo.many AS {alone(statement)}", token);
            if (other != claim.Error)
                untrue.Add($"{statement} haruspex {claim}, SQL Server {error ?? "takes it"}, with one fault {other}");
        }

        Assert.True(untrue.Count == 0, $"{untrue.Count} of {statements.Count} are untrue at {level}:\n" + string.Join("\n", untrue.Take(60)));
        return (errors, said);
    }

    [GeneratedRegex(@"^dbo\.p(\d+): .*\(error (\d+)(, or another for the same values)?\)", RegexOptions.Singleline)]
    private static partial Regex Warning();
}
