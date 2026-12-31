using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server refuses at CREATE for a FOR XML AUTO or FOR JSON that is a value or a relation: AUTO over no table (6800, 13600), a
/// FOR JSON column without a name (13605) and PATH names that are no path (13603) or share a key (13601); that a statement's own
/// document is checked only when it runs; and the order beside other refusals. ForQueries, JsonPathKeys and HAR2109 for them
/// (RefusedObjectTests.ForClauses). Each at the lowest level that has what it uses, and at 160 and 170.
/// </summary>
public partial class RefusedDocumentObservationTests(SqlServerFixture server) : NewDatabaseObservations(server)
{
    private static readonly int[] DocumentLevels = [100, 160, 170];

    /// <summary>Each document, and its error where it is checked at CREATE, or none.</summary>
    private static readonly (string Query, string Outcome)[] Documents =
    [
        ("SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH", "! 13601"),
        ("SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH, ROOT('r'), INCLUDE_NULL_VALUES", "! 13601"),
        ("SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH, WITHOUT_ARRAY_WRAPPER", "! 13601"),
        ("SELECT id AS a, qty AS [a.b] FROM dbo.item FOR JSON PATH", "! 13601"),
        ("SELECT id AS [a.b], qty AS a FROM dbo.item FOR JSON PATH", "! 13601"),
        ("SELECT id AS [a.b], 3 AS q, qty AS [a.c] FROM dbo.item FOR JSON PATH", "! 13601"),
        ("SELECT id AS [a.b.c], qty AS [a.b] FROM dbo.item FOR JSON PATH", "! 13601"),
        ("SELECT 1 AS a, 2 AS a, 3 AS [b.] FOR JSON PATH", "! 13601"),
        ("SELECT 3 AS [b.], 1 AS a, 2 AS a FOR JSON PATH", "! 13603"),
        ("SELECT 1 AS [.a] FOR JSON PATH", "! 13603"),
        ("SELECT 1 AS [a..b] FOR JSON PATH", "! 13603"),
        ("SELECT 1 AS a, 2 AS a, 3 FOR JSON PATH", "! 13605"),
        ("SELECT 3 AS [b.], 1 FOR JSON PATH", "! 13605"),
        ("SELECT id + 1, qty FROM dbo.item FOR JSON AUTO", "! 13605"),
        ("SELECT 1 AS a FOR XML AUTO", "! 6800"),
        ("SELECT 1 FOR XML AUTO, ELEMENTS, TYPE", "! 6800"),
        ("SELECT 1, 2 AS b FOR JSON AUTO", "! 13600"),
        ("SELECT id AS [a.b], qty AS [a.c] FROM dbo.item FOR JSON PATH", ""),
        ("SELECT id AS [a.b.c], qty AS [a.b.d], 3 AS [a.e] FROM dbo.item FOR JSON PATH", ""),
        ("SELECT id AS a, qty AS A FROM dbo.item FOR JSON PATH", ""),
        ("SELECT id AS [a.b], qty AS [A.c] FROM dbo.item FOR JSON PATH", ""),
        ("SELECT id AS a, qty AS [a ] FROM dbo.item FOR JSON PATH", ""),
        ("SELECT id AS a, qty AS a FROM dbo.item FOR JSON AUTO", ""),
        ("SELECT id AS a, qty AS [a.b] FROM dbo.item FOR JSON AUTO", ""),
        ("SELECT id FROM dbo.item FOR XML AUTO", ""),
        ("SELECT 1 AS a FROM dbo.item FOR XML AUTO", ""),
        ("SELECT a FROM (VALUES (1)) AS v (a) FOR XML AUTO", ""),
        ("SELECT a FROM (SELECT 1 AS a) AS d FOR JSON AUTO", ""),
        ("SELECT name FROM sys.objects FOR XML AUTO", ""),
        ("SELECT 1 AS a FOR XML RAW", ""),
        ("SELECT 1 AS a FOR XML PATH", ""),
    ];

    /// <summary>Each document over rowset functions, the level each needs, and its error there; below it the function is a missing object (208).</summary>
    private static readonly (string Query, int Needs, string Outcome)[] RowsetDocuments =
    [
        ("SELECT value FROM STRING_SPLIT('a', ',') FOR XML AUTO", 130, "! 6800"),
        ("SELECT value FROM OPENJSON('[1]') FOR JSON AUTO", 130, "! 13600"),
        ("SELECT v FROM OPENJSON('[1]') WITH (v int) FOR XML AUTO", 130, "! 6800"),
        ("SELECT s.value FROM (GENERATE_SERIES(1, 2) AS s CROSS JOIN OPENJSON('[1]') AS j) FOR XML AUTO", 160, "! 6800"),
        ("SELECT value FROM REGEXP_SPLIT_TO_TABLE('a', ',') FOR JSON AUTO", 170, "! 13600"),
        ("SELECT match_id FROM REGEXP_MATCHES('a', 'a') FOR XML AUTO", 170, "! 6800"),
        ("SELECT s.value FROM dbo.item CROSS JOIN STRING_SPLIT('a', ',') AS s FOR XML AUTO", 130, ""),
        ("SELECT value FROM (SELECT value FROM STRING_SPLIT('a', ',')) AS d FOR XML AUTO", 130, ""),
    ];

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_for_json_value_s_names_are_refused_at_create(string kind) =>
        await DocumentsRefused(kind, d => d.Contains("FOR JSON PATH", StringComparison.Ordinal) || d.Contains("item FOR JSON AUTO", StringComparison.Ordinal));

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task An_auto_document_with_no_table_is_refused_at_create_unless_it_is_a_statement_s_own(string kind)
    {
        await DocumentsRefused(kind, d => !d.Contains("FOR JSON PATH", StringComparison.Ordinal) && !d.Contains("item FOR JSON AUTO", StringComparison.Ordinal));

        foreach (var level in Server.Levels(130, 160, 170))
        {
            var found = RowsetDocuments.Where(d => d.Needs <= level).ToList();
            Assert.Equal(found.Select(d => $" {AsValue(d.Query)}: {d.Outcome}"), await EachCreated(level, kind, found.Select(d => ("", AsValue(d.Query)))));
            var lacked = RowsetDocuments.Where(d => d.Needs > level).ToList();
            Assert.Equal(lacked.Select(d => $" {AsValue(d.Query)}: {(kind is "view" or "inline" or "batch" ? "! 208" : "run ! 208")}"), await EachCreated(level, kind, lacked.Select(d => ("", AsValue(d.Query)))));
        }
    }

    private static string AsValue(string query) => $"SELECT CASE WHEN ({query}) IS NULL THEN 1 END AS z";

    /// <summary>Each of <see cref="Documents"/> asked for, as a value, under <c>EXISTS</c>, a derived table and a CTE, refused alike in <paramref name="kind"/>.</summary>
    private async Task DocumentsRefused(string kind, Func<string, bool> asked)
    {
        var forms = Documents.Where(d => asked(d.Query)).SelectMany(d => new (string With, string Query, string Outcome)[]
        {
            ("", AsValue(d.Query), d.Outcome),
            ("", $"SELECT 5 AS z WHERE EXISTS ({d.Query})", d.Outcome),
            ("", $"SELECT 5 AS z FROM ({d.Query}) AS d (doc)", d.Outcome),
            ("", $"SELECT 5 AS z FROM ({d.Query}) AS d", d.Outcome.Length > 0 ? d.Outcome : "! 8155"),
            ($"WITH c (doc) AS ({d.Query})", "SELECT 5 AS z FROM c", d.Outcome),
        }).ToList();
        foreach (var level in Server.Levels(DocumentLevels))
            Assert.Equal(forms.Select(f => $"{f.With} {f.Query}: {f.Outcome}"), await EachCreated(level, kind, forms.Select(f => (f.With, f.Query))));
    }

    /// <summary>Each document as a view's, an inline function's or a statement's own query, and the error it has.</summary>
    private static readonly (string Query, int Error)[] OwnDocuments =
    [
        ("SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH", 13601),
        ("SELECT id AS a, qty AS [a.b] FROM dbo.item FOR JSON PATH", 13601),
        ("SELECT 1 AS [a.] FOR JSON PATH", 13603),
        ("SELECT 1, 2 AS b FOR JSON PATH", 13605),
        ("SELECT 1 AS a FOR JSON AUTO", 13600),
        ("SELECT 1 AS a FOR XML AUTO", 6800),
    ];

    /// <summary>Each procedure's body, and what it gives.</summary>
    private static readonly (string Body, string Outcome)[] DocumentsInAProcedure =
    [
        // TYPE has a statement's own FOR XML AUTO checked at CREATE for a missing table.
        ("SELECT 1 AS a FOR XML AUTO, TYPE", "! 6800"),
        ("SELECT 1 AS a FOR XML AUTO, ELEMENTS, TYPE, ROOT('r')", "! 6800"),
        ("(SELECT 1 AS a) FOR XML AUTO, TYPE", "! 6800"),
        ("SELECT id FROM dbo.item FOR XML AUTO, TYPE", ""),
        // Where the clause itself is refused.
        ("DECLARE k CURSOR LOCAL FOR SELECT 1 AS a FOR XML AUTO, TYPE", "! 6819"),
        ("DECLARE k CURSOR LOCAL FOR SELECT 1 AS a, 2 AS a FOR JSON PATH", "! 13602"),
        ("SELECT 1 AS a INTO #q FOR XML AUTO, TYPE", "! 6819"),
        // A missing table in the query, or in one around it, has it wait until it runs.
        ("SELECT (SELECT id AS a, qty AS a FROM dbo.nowhere FOR JSON PATH) AS z", "run ! 208"),
        ("SELECT (SELECT 1 AS a FOR XML AUTO) AS z FROM dbo.nowhere", "run ! 208"),
        ("CREATE TABLE #w (a int); SELECT (SELECT 1 AS a, 2 AS a FROM #w FOR JSON PATH) AS z", "run ! 13601"),
        // After what its query holds, and before its relation's columns; two in a select list from the left.
        ("SELECT (SELECT 1 AS a, 2 AS a FROM (SELECT 1) AS e FOR JSON PATH) AS z", "! 8155"),
        ("SELECT (SELECT 1 AS a FROM (SELECT 1) AS e FOR JSON AUTO) AS z", "! 8155"),
        ("SELECT (SELECT 1 AS a, 2 AS a FOR JSON PATH) AS z WHERE EXISTS (SELECT * FROM (SELECT 1) AS e)", "! 8155"),
        ("SELECT (SELECT 1 AS a, 2 AS a FOR JSON PATH) AS z, (SELECT 1 AS a FOR XML AUTO) AS y", "! 13601"),
        ("SELECT (SELECT 1 AS a FOR XML AUTO) AS y, (SELECT 1 AS a, 2 AS a FOR JSON PATH) AS z", "! 6800"),
        ("SELECT (SELECT 1 AS a, 2 AS a FOR JSON PATH) AS z; SELECT 1 AS z FROM (SELECT 1) AS d", "! 13601"),
        ("SELECT 1 AS a FOR XML AUTO; SELECT 5 AS z FROM (SELECT 1) AS d", "! 8155"),
    ];

    [Theory]
    [InlineData("view", "")]
    [InlineData("inline", "")]
    [InlineData("batch", "")]
    [InlineData("procedure", "run ")]
    [InlineData("trigger", "run ")]
    public async Task A_statement_s_own_document_is_checked_when_it_runs_and_a_view_s_at_create(string kind, string when)
    {
        foreach (var level in Server.Levels(DocumentLevels))
            Assert.Equal(OwnDocuments.Select(d => $" {d.Query}: {when}! {d.Error}"), await EachCreated(level, kind, OwnDocuments.Select(d => ("", d.Query))));
    }

    [Fact]
    public async Task A_document_in_a_procedure_is_refused_in_its_place_or_waits_until_it_runs()
    {
        foreach (var level in Server.Levels(DocumentLevels))
            Assert.Equal(DocumentsInAProcedure.Select(d => $"{d.Body}: {d.Outcome}"), await BodiesCreated(level, "procedure", DocumentsInAProcedure.Select(d => (d.Body, d.Body))));
    }

    [Theory]
    [InlineData("view")]
    [InlineData("inline")]
    public async Task A_document_is_refused_before_a_view_s_column_without_a_name(string kind)
    {
        (string Query, int Error)[] documents = [("SELECT (SELECT 1 AS a FOR XML AUTO)", 6800), ("SELECT (SELECT 1 AS a, 2 AS a FOR JSON PATH)", 13601), ("SELECT 1 FOR JSON PATH", 13605), ("SELECT 1 FOR XML AUTO", 6800)];
        foreach (var level in Server.Levels(DocumentLevels))
            Assert.Equal(documents.Select(d => $" {d.Query}: ! {d.Error}"), await EachCreated(level, kind, documents.Select(d => ("", d.Query))));
    }

    [Theory]
    [InlineData("view", "! 208")]
    [InlineData("procedure", "run ! 208")]
    public async Task A_document_is_refused_alike_at_every_level(string kind, string missing)
    {
        foreach (var level in Server.Levels(EveryLevel))
        {
            (string Query, string Outcome)[] forms =
            [
                ("SELECT (SELECT 1 AS a FOR XML AUTO) AS z", "! 6800"),
                ("SELECT id FROM dbo.item FOR BROWSE", kind == "view" ? "! 176" : ""),
                ("SELECT (SELECT 1 AS a FOR JSON AUTO) AS z", "! 13600"),
                ("SELECT (SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH) AS z", "! 13601"),
                ("SELECT 5 AS z FROM (SELECT id AS a, qty AS [a.b] FROM dbo.item FOR JSON PATH) AS j (doc)", "! 13601"),
                ("SELECT (SELECT id AS [a..b] FROM dbo.item FOR JSON PATH) AS z", "! 13603"),
                ("SELECT (SELECT id + 1 FROM dbo.item FOR JSON PATH) AS z", "! 13605"),
                ("SELECT (SELECT id + 1 FROM dbo.item FOR JSON AUTO) AS z", "! 13605"),
                ("SELECT 1 AS a FOR XML AUTO, TYPE", "! 6800"),
                ("SELECT 1 AS a FOR XML AUTO", kind == "view" ? "! 6800" : "run ! 6800"),
                ("SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH", kind == "view" ? "! 13601" : "run ! 13601"),
                ("SELECT (SELECT value FROM STRING_SPLIT('a', ',') FOR XML AUTO) AS z", level < 130 ? missing : "! 6800"),
                ("SELECT (SELECT value FROM GENERATE_SERIES(1, 2) FOR XML AUTO) AS z", level < 160 ? missing : "! 6800"),
                ("SELECT (SELECT value FROM REGEXP_SPLIT_TO_TABLE('a', ',') FOR JSON AUTO) AS z", level < 170 ? missing : "! 13600"),
                ("SELECT (SELECT chunk FROM AI_GENERATE_CHUNKS(SOURCE = 'abc', CHUNK_TYPE = FIXED, CHUNK_SIZE = 2) AS c FOR XML AUTO) AS z", level < 170 ? "! 102" : "! 6800"),
                ("SELECT (SELECT chunk FROM AI_GENERATE_CHUNKS(SOURCE = 'abc', CHUNK_TYPE = FIXED, CHUNK_SIZE = 2) AS c FOR JSON AUTO) AS z", level < 170 ? "! 102" : "! 13600"),
            ];
            Assert.Equal(forms.Select(f => $" {f.Query}: {f.Outcome}"), await EachCreated(level, kind, forms.Select(f => ("", f.Query))));
        }
    }
}
