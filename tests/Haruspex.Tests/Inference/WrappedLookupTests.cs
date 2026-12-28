using System.Text;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A query behind a name claims no more than the same query written out. SQL Server reads a view, a synonym, a CTE, a derived table and a function as the query each
/// stands for, so a lookup that may repeat a row (docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md) may repeat it behind any of them. Every lookup here is asked
/// about written out and wrapped, under each hint, so a way of writing one that is missed fails without a server. Two deep is asked of one reader and one given value for each, and of the
/// hints that differ in kind, to keep the class to seconds.
/// </summary>
public class WrappedLookupTests
{
    private const string Tables = """
        CREATE TABLE dbo.stock (id int NOT NULL PRIMARY KEY, code int NOT NULL CONSTRAINT uq_stock UNIQUE, kind int NOT NULL, qty int NOT NULL, INDEX ix_qty (qty));
        CREATE TABLE dbo.link (id int NOT NULL PRIMARY KEY, ref int NOT NULL, n int NOT NULL);
        CREATE TABLE dbo.part (a int NOT NULL, b int NOT NULL, qty int NOT NULL, PRIMARY KEY (a, b));

        """;

    // Where a query has what it is given by the query around it: a column of the outer row, a variable or a literal.
    private const string Given = "{given}";
    private static readonly string[] GivenValues = ["l.ref", "@id", "7"];

    /// <summary>The lookups, each a scalar subquery of the table or what wraps it, under the alias <c>s</c>.</summary>
    private static readonly string[] Lookups =
    [
        $"(SELECT s.qty FROM {{s}} WHERE s.code = {Given})",
        $"(SELECT s.qty FROM {{s}} WHERE NOT (s.code <> {Given}))",
        $"(SELECT s.qty FROM {{s}} WHERE s.code BETWEEN {Given} AND {Given})",
        $"(SELECT s.qty FROM {{s}} WHERE s.code IN (SELECT g.ref FROM dbo.link AS g WHERE g.id = {Given}))",
        $"(SELECT s.qty FROM {{s}} WHERE EXISTS (SELECT s.code INTERSECT SELECT g.ref FROM dbo.link AS g WHERE g.id = {Given}))",
        $"(SELECT s.qty FROM {{s}} WHERE s.code = (SELECT g.ref FROM dbo.link AS g WHERE g.id = {Given}))",
        $"(SELECT MAX(s.qty) FROM {{s}} WHERE s.code = {Given})",
        $"(SELECT MAX(s.qty) FROM {{s}} GROUP BY s.code HAVING s.code = {Given})",
        $"(SELECT s.code FROM {{s}} INTERSECT SELECT {Given})",
        $"(SELECT s.qty FROM {{s}} CROSS APPLY (VALUES (s.code)) AS v (c) WHERE v.c = {Given})",
        $"(SELECT s.qty FROM dbo.link AS g LEFT JOIN {{s}} ON s.code = g.ref WHERE g.id = {Given})",
        $"(SELECT s.qty FROM dbo.link AS g JOIN {{s}} ON s.code = g.ref WHERE g.id = {Given})",
        $"(SELECT s.qty FROM {{s}}, dbo.link AS g WHERE s.code = g.ref AND g.id = {Given})",
        $"(SELECT s.qty FROM dbo.link AS g LEFT JOIN {{s}} ON s.code = {Given} WHERE g.id = 7)",
        $"(SELECT s.qty FROM dbo.link AS g LEFT JOIN ({{s}} CROSS APPLY (VALUES (s.code)) AS v (c)) ON v.c = g.ref WHERE g.id = {Given})",
        $"(SELECT s.qty FROM (SELECT TOP (1) k.ref FROM dbo.link AS k) AS g LEFT JOIN {{s}} ON s.code = g.ref WHERE {Given} > 0)",
        $"(SELECT x.qty FROM dbo.link AS g OUTER APPLY (SELECT s.qty FROM {{s}} WHERE s.code = g.ref) AS x WHERE g.id = {Given})",
        $"(SELECT x.qty FROM dbo.link AS g CROSS APPLY (SELECT s.qty FROM {{s}} WHERE s.code = g.ref) AS x WHERE g.id = {Given})",
        $"(SELECT (SELECT s.qty FROM {{s}} WHERE s.code = g.ref) FROM dbo.link AS g WHERE g.id = {Given})",
        $"(SELECT MAX(s.qty) FROM dbo.link AS g LEFT JOIN {{s}} ON s.code = g.ref WHERE g.id = {Given})",
        $"(SELECT COUNT(*) FROM dbo.part AS g WHERE (SELECT s.qty FROM {{s}} WHERE s.code = {Given}) > 0)",
        $"(SELECT TOP (1) s.qty FROM {{s}} WHERE s.code = {Given})",
        $"CASE WHEN EXISTS (SELECT 1 FROM dbo.part AS g WHERE (SELECT s.qty FROM {{s}} WHERE s.code = {Given}) > 0) THEN 1 END",
    ];

    /// <summary>The queries a lookup is read by.</summary>
    private static readonly string[] Readers =
    [
        "SELECT l.id, {lookup} AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id FROM dbo.link AS l WHERE l.id = @id AND {lookup} > 0;",
        "SELECT l.id, x.v FROM dbo.link AS l OUTER APPLY (SELECT {lookup} AS v) AS x WHERE l.id = @id;",
    ];

    /// <summary>The same, where the statement itself reads the table or what wraps it.</summary>
    private static readonly string[] Statements =
    [
        $"SELECT l.id, s.qty FROM dbo.link AS l LEFT JOIN {{s}} ON s.code = {Given} WHERE l.id = @id;",
        $"SELECT l.id, s.qty FROM dbo.link AS l JOIN {{s}} ON s.code = {Given} WHERE l.id = @id;",
        $"SELECT l.id, x.qty FROM dbo.link AS l OUTER APPLY (SELECT s.qty FROM {{s}} WHERE s.code = {Given}) AS x WHERE l.id = @id;",
        $"SELECT l.id, x.qty FROM dbo.link AS l CROSS APPLY (SELECT s.qty FROM {{s}} WHERE s.code = {Given}) AS x WHERE l.id = @id;",
    ];

    /// <summary>A part of a query, with the CTEs and the objects it needs.</summary>
    /// <param name="Text">A source's name or a lookup's query.</param>
    /// <param name="Hint">What follows a source's alias.</param>
    /// <param name="Ctes">The CTEs, separated by commas.</param>
    /// <param name="Objects">Batches that create the objects.</param>
    /// <param name="Takes">Which of what a query is given this can be: a CTE can't read the outer row, nor a view a variable.</param>
    private sealed record Part(string Text, string Hint, string Ctes, string Objects, string[] Takes)
    {
        public string With => Ctes.Length == 0 ? "" : $"WITH {Ctes} ";

        public string AndCte(string cte) => Ctes.Length == 0 ? cte : $"{Ctes}, {cte}";

        /// <summary>The CTEs and what follows them, inside an object that gives its query <paramref name="given"/>.</summary>
        public string Inside(string query, string given) => (With + query).Replace(Given, given, StringComparison.Ordinal);
    }

    private delegate Part Wrap(Part part, string name);

    private static string Rows(Part source) => $"SELECT s.id, s.code, s.qty FROM {source.Text} AS s{source.Hint}";

    /// <summary>What a table can be read through.</summary>
    private static readonly (string Name, Wrap Wrap)[] Sources =
    [
        ("view", (s, n) => s with { Text = $"dbo.{n}", Hint = "", Ctes = "", Objects = $"{s.Objects}CREATE VIEW dbo.{n} AS {s.Inside(Rows(s), "7")};\nGO\n" }),
        ("cte", (s, n) => s with { Text = n, Hint = "", Ctes = s.AndCte($"{n} AS ({Rows(s).Replace(Given, "7", StringComparison.Ordinal)})") }),
        ("derived table", (s, _) => s with { Text = $"({Rows(s)})", Hint = "" }),
        ("inline function", (s, n) => s with { Text = $"dbo.{n}({Given})", Hint = "", Ctes = "", Objects = $"{s.Objects}CREATE FUNCTION dbo.{n} (@c int) RETURNS TABLE AS RETURN {s.Inside(Rows(s), "@c")};\nGO\n" }),
        ("synonym", (s, n) => s.Text.StartsWith("dbo.", StringComparison.Ordinal) && !s.Text.Contains('(', StringComparison.Ordinal)
            ? s with { Text = $"dbo.{n}", Objects = $"{s.Objects}CREATE SYNONYM dbo.{n} FOR {s.Text};\nGO\n" }
            : s),
    ];

    /// <summary>What a whole lookup can be written in.</summary>
    private static readonly (string Name, Wrap Wrap)[] Wholes =
    [
        ("view", (l, n) => new($"(SELECT x.q FROM dbo.{n} AS x)", "", "", $"{l.Objects}CREATE VIEW dbo.{n} AS {l.Inside($"SELECT {l.Text} AS q", "7")};\nGO\n", ["7"])),
        ("cte", (l, n) => l with { Text = $"(SELECT x.q FROM {n} AS x)", Ctes = l.AndCte($"{n} AS (SELECT {l.Text} AS q)"), Takes = [.. l.Takes.Where(g => g != "l.ref")] }),
        ("derived table", (l, _) => l with { Text = $"(SELECT x.q FROM (SELECT {l.Text} AS q) AS x)" }),
        ("inline function", (l, n) => l with { Text = $"(SELECT x.q FROM dbo.{n}({Given}) AS x)", Ctes = "", Objects = $"{l.Objects}CREATE FUNCTION dbo.{n} (@c int) RETURNS TABLE AS RETURN {l.Inside($"SELECT {l.Text} AS q", "@c")};\nGO\n" }),
        ("scalar function", (l, n) => l with
        {
            Text = $"dbo.{n}({Given})",
            Ctes = "",
            Objects = $"{l.Objects}CREATE FUNCTION dbo.{n} (@c int) RETURNS int AS BEGIN {(l.Ctes.Length == 0 ? l.Inside($"RETURN {l.Text}", "@c") : $"DECLARE @q int; {l.Inside($"SELECT @q = {l.Text}", "@c")}; RETURN @q")}; END;\nGO\n",
        }),
    ];

    /// <summary>Each of <paramref name="wraps"/>, and each in each.</summary>
    private static IEnumerable<(string Name, Wrap Wrap, bool IsDeep)> Nested((string Name, Wrap Wrap)[] wraps) =>
        wraps.Select(w => (w.Name, w.Wrap, false)).Concat(wraps.SelectMany(inner => wraps.Select(outer => ($"{outer.Name} of a {inner.Name}", (Wrap)((p, n) => outer.Wrap(inner.Wrap(p, n + "i"), n)), true))));

    [Theory]
    [InlineData("", true)]
    [InlineData(" WITH (INDEX(ix_qty))", true)]
    [InlineData(" WITH (FORCESCAN)", false)]
    [InlineData(" WITH (INDEX(0))", false)]
    [InlineData(" WITH (NOLOCK)", false)]
    [InlineData(" WITH (READUNCOMMITTED)", false)]
    [InlineData(" WITH (UPDLOCK)", false)]
    [InlineData(" WITH (HOLDLOCK)", false)]
    [InlineData(" WITH (INDEX(uq_stock))", false)]
    public void A_lookup_behind_a_name_claims_no_more_than_the_same_lookup_written_out(string hint, bool twoDeep)
    {
        var sql = new StringBuilder(Tables).Append("GO\n");
        var asked = new List<(string Id, string? WrittenOut, string Says)>();

        // A statement that joins one of these has no bound whatever a scan does: a derived table, a CTE and a view or a function over another pass on no key.
        var keyless = new HashSet<string>(StringComparer.Ordinal);
        string Ask(Part part, string statement, string given, string? writtenOut, string how)
        {
            var id = $"dbo.p_{asked.Count}";
            var body = (part.With + statement).Replace(Given, given, StringComparison.Ordinal);
            sql.Append($"CREATE PROCEDURE {id} @id int AS {body}\nGO\n");
            asked.Add((id, writtenOut, $"{how}: {body}"));
            return id;
        }

        var table = new Part("dbo.stock", hint, "", "", GivenValues);
        var sources = Nested(Sources).Select((s, i) => (s.Name, Part: s.Wrap(table, $"r{i}"), s.IsDeep)).Where(s => twoDeep || !s.IsDeep).ToList();
        foreach (var (_, source, _) in sources)
            sql.Append(source.Objects);
        static string Reader(string lookup) => Readers[1].Replace("{lookup}", lookup, StringComparison.Ordinal);
        static string Reads(Part source, string text) => text.Replace("{s}", $"{source.Text} AS s{source.Hint}", StringComparison.Ordinal);

        foreach (var given in GivenValues)
        {
            foreach (var statement in Statements)
            {
                var bare = Ask(table, Reads(table, statement), given, null, "written out");
                foreach (var (name, source, _) in sources)
                {
                    var id = Ask(source, Reads(source, statement), given, bare, name);
                    var parts = name.Split(" of a ");
                    if (parts.Any(p => p is "cte" or "derived table") || parts.Count(p => p != "synonym") > 1)
                        keyless.Add(id);
                }
            }
        }

        for (var i = 0; i < Lookups.Length; i++)
        {
            var written = new Part(Reads(table, Lookups[i]), "", "", "", GivenValues);
            var wrapped = sources.Select(s => (Name: $"the table in a {s.Name}", Part: s.Part with { Text = Reads(s.Part, Lookups[i]), Objects = "" }, s.IsDeep)).ToList();
            wrapped.AddRange(Nested(Wholes).Where(w => twoDeep || !w.IsDeep).Select((w, n) => ($"the lookup in a {w.Name}", w.Wrap(written, $"w{i}_{n}"), w.IsDeep)));
            wrapped.AddRange(Sources.Where(_ => twoDeep).SelectMany((s, n) => Wholes.Select((w, m) =>
            {
                var source = s.Wrap(table, $"r{n}");
                return ($"the table in a {s.Name}, the lookup in a {w.Name}", w.Wrap(source with { Text = Reads(source, Lookups[i]), Objects = "" }, $"b{i}_{n}_{m}"), true);
            })));
            foreach (var (_, part, _) in wrapped)
                sql.Append(part.Objects);

            // Given a column of another source beside it, by an APPLY inside the subquery.
            var applied = Ask(written, Reader($"(SELECT x.q FROM dbo.link AS h OUTER APPLY (SELECT {written.Text} AS q) AS x WHERE h.id = 7)"), "h.ref", null, "written out");
            foreach (var (name, whole) in Wholes.Where(w => w.Name.EndsWith("function", StringComparison.Ordinal)))
            {
                var part = whole(written, $"a{i}{name[0]}");
                sql.Append(part.Objects);
                Ask(part, Reader($"(SELECT x.q FROM dbo.link AS h OUTER APPLY (SELECT {part.Text} AS q) AS x WHERE h.id = 7)"), "h.ref", applied, $"applied, the lookup in a {name}");
                if (name == "inline function")
                    Ask(part, Reader($"(SELECT x.q FROM dbo.link AS h OUTER APPLY dbo.a{i}i({Given}) AS x WHERE h.id = 7)"), "h.ref", applied, "the lookup in an inline function that is applied");
            }

            foreach (var reader in hint.Length == 0 ? Readers : Readers[1..2])
            {
                foreach (var given in GivenValues)
                {
                    var bare = Ask(written, reader.Replace("{lookup}", written.Text, StringComparison.Ordinal), given, null, "written out");
                    foreach (var (name, part, _) in wrapped.Where(w => w.Part.Takes.Contains(given) && ((hint.Length == 0 && !w.IsDeep) || (reader == Readers[1] && given == w.Part.Takes[i % w.Part.Takes.Length]))))
                        Ask(part, reader.Replace("{lookup}", part.Text, StringComparison.Ordinal), given, bare, name);
                }
            }
        }

        var claims = InferProcedure.Infer("dbo.p_*", ("all.sql", sql.ToString())).Objects.ToDictionary(o => o.Id, o => o.Results?[^1].Cardinality);

        // One that couldn't be read would claim nothing, and pass.
        Assert.DoesNotContain(asked, a => claims[a.Id] is null);

        // Written out, some keep a claim and some don't, or this would hold of nothing.
        Assert.Contains(asked, a => a.WrittenOut is null && claims[a.Id] == IrCardinality.Many);
        Assert.Contains(asked, a => a.WrittenOut is null && claims[a.Id] == IrCardinality.AtMostOne);
        var more = asked.Where(a => a.WrittenOut is { } written && claims[written] == IrCardinality.Many && claims[a.Id] is not (null or IrCardinality.Many)).Select(a => a.Says).ToList();
        Assert.True(more.Count == 0, $"{more.Count} of {asked.Count} claim a row bound that they don't have written out:\n{string.Join("\n", more)}");

        // Where the project assumes that a scan finds each key once, a lookup that reads uncommitted claims what it did, whatever it is behind, and every other has its bound. The server
        // refuses a synonym of a synonym, so that one names nothing haruspex can read.
        var isUncommitted = hint.Contains("NOLOCK", StringComparison.Ordinal) || hint.Contains("UNCOMMITTED", StringComparison.Ordinal);
        var assumed = InferProcedure.Infer("dbo.p_*", Assumptions.None with { ScansFindEachKeyOnce = true }, ("all.sql", sql.ToString())).Objects.ToDictionary(o => o.Id, o => o.Results?[^1].Cardinality);
        var wrong = asked.Where(a => assumed[a.Id] != (isUncommitted || keyless.Contains(a.Id) || a.Says.Contains("synonym of a synonym", StringComparison.Ordinal) ? claims[a.Id] : IrCardinality.AtMostOne)).Select(a => $"{assumed[a.Id]}, {a.Says}").ToList();
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {asked.Count} claim another bound under the setting:\n{string.Join("\n", wrong)}");
    }
}
