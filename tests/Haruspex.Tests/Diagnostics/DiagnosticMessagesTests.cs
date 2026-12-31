using System.Text;
using Haruspex.Cli;
using Haruspex.Collections;
using Haruspex.Emit.JsonSchema;
using Haruspex.Emit.Mssql;
using Haruspex.Emit.TypeScript;
using Haruspex.Emit.Zod;
using Haruspex.Ir;
using Haruspex.Schemas;
using Haruspex.Tests.Cli;
using Haruspex.Tests.Snapshotting;

namespace Haruspex.Tests.Diagnostics;

/// <summary>
/// Every code is reported by some input, and its text is what a user reads: each case below makes one code happen, through
/// the step that reports it (the CLI, for all but what only a hand-written IR can cause), and the lines are a committed
/// snapshot, read as carefully as code. The pages in <c>docs/diagnostics</c> show the same lines as their examples
/// (<c>DiagnosticPagesTests</c>). A code no case makes happen fails here, so a code can't be declared and never seen.
/// </summary>
public class DiagnosticMessagesTests
{
    /// <summary>A small invented library: a table of books, with a constraint, a binary column and a trigger-free audit.</summary>
    private const string Tables = """
        CREATE TABLE lib.book (
            id int NOT NULL PRIMARY KEY,
            title nvarchar(100) NOT NULL,
            note nvarchar(200) NULL,
            status varchar(10) NOT NULL CHECK (status IN ('open', 'lent')),
            copies int NOT NULL CHECK (copies IN (1, 2)),
            extra nvarchar(max) NULL,
            cover sql_variant NULL);
        """;

    private const string GetBook = "CREATE PROCEDURE lib.get_book AS SELECT b.id, b.title, b.note, b.status, b.copies, b.extra FROM lib.book AS b;";

    private const string BookDynamically = "CREATE PROCEDURE lib.get_book AS EXEC (N'SELECT 1 AS one;');";

    private const string Plain = "\"source\": \"db\", \"out\": \"out\", \"schemas\": { \"lib\": { \"include\": [\"*\"] } }";

    /// <summary>A run of the CLI on a project of <paramref name="sql"/> (one file each), with the arguments, or with the config file and none.</summary>
    /// <param name="sql">The scripts, each in a file of its own.</param>
    /// <param name="config">The config file, if any.</param>
    /// <param name="args">The arguments, when not the standard ones.</param>
    /// <param name="arrange">What else the folder holds.</param>
    /// <param name="held">A file of the folder another process holds open, unshared, while the CLI runs.</param>
    /// <param name="terminal">The terminal it runs in, when not <see cref="FixedBuild.Terminal"/>.</param>
    private static string[] Cli(string[] sql, string? config = null, string[]? args = null, Action<TempDirectory>? arrange = null, string? held = null, Terminal? terminal = null)
    {
        using var folder = new TempDirectory();
        folder.File("db/tables.sql", Tables);
        for (var i = 0; i < sql.Length; i++)
            folder.File($"db/p{i + 1}.sql", sql[i]);
        if (config is not null)
            folder.File("haruspex.json", config);
        arrange?.Invoke(folder);
        using var holder = held is null ? null : new FileStream(Path.Combine(folder.Path, held), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var output = new StringWriter();
        using var error = new StringWriter();
        // --verbose, so that every note is said: the notes are among the messages this test holds.
        HaruspexCli.Run(["generate", "--verbose", .. args ?? (config is null ? ["db", "--include", "*.*", "--out", "out"] : [])], output, error, folder.Path, terminal ?? FixedBuild.Terminal);
        return CliOutput.Shown(error.ToString(), folder.Path).TrimEnd('\n').Split('\n');
    }

    /// <summary>
    /// <c>generate</c> run twice in a folder with the standard settings, <paramref name="change"/> made between the two: what the
    /// second run says. <paramref name="after"/> undoes what the change did that would stop the folder being removed.
    /// </summary>
    private static string[] Regenerated(Action<TempDirectory> change, Action<TempDirectory>? after = null)
    {
        using var folder = new TempDirectory();
        folder.File("db/tables.sql", Tables);
        folder.File("db/p1.sql", GetBook);
        folder.File("haruspex.json", $"{{ {Plain} }}");
        HaruspexCli.Run(["generate"], TextWriter.Null, TextWriter.Null, folder.Path, FixedBuild.Terminal);
        change(folder);
        using var error = new StringWriter();
        try
        {
            HaruspexCli.Run(["generate", "--verbose"], TextWriter.Null, error, folder.Path, FixedBuild.Terminal);
        }
        finally
        {
            after?.Invoke(folder);
        }

        return CliOutput.Shown(error.ToString(), folder.Path).TrimEnd('\n').Split('\n');
    }

    /// <summary>Adds <paramref name="entry"/> to the list of files <c>generate</c> wrote to <c>out</c>, as an edit would.</summary>
    private static void Listing(TempDirectory folder, string entry)
    {
        var list = Path.Combine(folder.Path, "out", "haruspex.files.json");
        File.WriteAllText(list, File.ReadAllText(list).Replace("\"files\": [", $"\"files\": [\n    \"{entry}\",", StringComparison.Ordinal));
    }

    /// <summary>A run of <c>haruspex explain</c> with <paramref name="args"/>, in a folder whose IR <c>generate</c> wrote to <c>out</c>.</summary>
    private static string[] Explained(params string[] args) => ExplainedBeside("", args);

    /// <summary><see cref="Explained"/>, with <paramref name="config"/> as the config file written after the IR, unless it is empty.</summary>
    private static string[] ExplainedBeside(string config, params string[] args)
    {
        using var folder = new TempDirectory();
        folder.File("db/tables.sql", Tables);
        folder.File("db/p1.sql", GetBook);
        HaruspexCli.Run(["generate", "db", "--include", "*.*", "--out", "out"], TextWriter.Null, TextWriter.Null, folder.Path, FixedBuild.Terminal);
        if (config.Length > 0)
            folder.File("haruspex.json", config);
        using var error = new StringWriter();
        HaruspexCli.Run(["explain", .. args], TextWriter.Null, error, folder.Path, FixedBuild.Terminal);
        return CliOutput.Shown(error.ToString(), folder.Path).TrimEnd('\n').Split('\n');
    }

    /// <summary>A run of <c>haruspex init</c> in an empty folder arranged by <paramref name="arrange"/>.</summary>
    private static string[] Init(Action<TempDirectory> arrange)
    {
        using var folder = new TempDirectory();
        arrange(folder);
        using var output = new StringWriter();
        using var error = new StringWriter();
        HaruspexCli.Run(["init"], output, error, folder.Path, FixedBuild.Terminal);
        return CliOutput.Shown(error.ToString(), folder.Path).TrimEnd('\n').Split('\n');
    }

    /// <summary>
    /// A run of <c>haruspex check</c> on a project of <paramref name="sql"/> and the config file of the standard settings and
    /// <paramref name="more"/>, generated first and then changed by <paramref name="change"/>, as a database change or a hand
    /// would change it.
    /// </summary>
    private static string[] Checked(string[] sql, Action<TempDirectory> change, string more = "", string[]? args = null)
    {
        using var folder = new TempDirectory();
        folder.File("db/tables.sql", Tables);
        for (var i = 0; i < sql.Length; i++)
            folder.File($"db/p{i + 1}.sql", sql[i]);
        folder.File("haruspex.json", $"{{ {Plain}{(more.Length == 0 ? "" : ", " + more)} }}");
        using var output = new StringWriter();
        using var error = new StringWriter();
        HaruspexCli.Run(["generate"], output, error, folder.Path, FixedBuild.Terminal);
        change(folder);
        error.GetStringBuilder().Clear();
        HaruspexCli.Run(["check", "--verbose", .. args ?? []], output, error, folder.Path, FixedBuild.Terminal);
        return CliOutput.Shown(error.ToString(), folder.Path).TrimEnd('\n').Split('\n');
    }

    /// <summary>
    /// A run of the CLI on one of the test DACPACs (<c>tests/dacpacs</c>), copied alone into a folder of its own, so that what it
    /// refers to isn't found beside it, selecting <paramref name="include"/>.
    /// </summary>
    private static string[] Package(string group, string package, string include) =>
        Cli([], args: [package, "--include", include, "--out", "out"], arrange: f => File.Copy(Path.Combine(RepositoryPaths.Root, "tests", "dacpacs", group, package), Path.Combine(f.Path, package)));

    /// <summary>
    /// A run of the CLI on the project file <c>db/db.sqlproj</c>, a <c>Microsoft.Build.Sql</c> project of the standard tables and
    /// <see cref="GetBook"/> whose properties and items are <paramref name="inside"/>.
    /// </summary>
    private static string[] Project(string inside, string sdk = "Microsoft.Build.Sql/2.3.0", string[]? sql = null, string dsp = "Sql170DatabaseSchemaProvider") =>
        Cli(sql ?? [GetBook], args: ["db/db.sqlproj", "--include", "*.*", "--out", "out"], arrange: f => f.File("db/db.sqlproj", $"""
            <Project Sdk="{sdk}">
              <PropertyGroup>
                <DSP>Microsoft.Data.Tools.Schema.Sql.{dsp}</DSP>
              </PropertyGroup>
              {inside}
            </Project>
            """));

    /// <summary>
    /// A check against a baseline: the project as released, <paramref name="released"/> in <c>release/</c>, changed to
    /// <paramref name="now"/> and generated, then checked with <c>--baseline</c> naming <paramref name="baseline"/>.
    /// </summary>
    private static string[] AgainstBaseline(string released, string now, string more = "", string baseline = "release", Action<TempDirectory>? arrange = null)
    {
        using var folder = new TempDirectory();
        folder.File("db/tables.sql", Tables);
        folder.File("db/p1.sql", now);
        folder.File("release/tables.sql", Tables);
        folder.File("release/p1.sql", released);
        folder.File("haruspex.json", $"{{ {Plain}{(more.Length == 0 ? "" : ", " + more)} }}");
        arrange?.Invoke(folder);
        using var output = new StringWriter();
        using var error = new StringWriter();

        // Generated with the same baseline, as the application's module is, so the check's comparison with it passes.
        HaruspexCli.Run(["generate", "--baseline", baseline], output, error, folder.Path, FixedBuild.Terminal);
        error.GetStringBuilder().Clear();
        HaruspexCli.Run(["check", "--baseline", baseline], output, error, folder.Path, FixedBuild.Terminal);
        return CliOutput.Shown(error.ToString(), folder.Path).TrimEnd('\n').Split('\n');
    }

    /// <summary>
    /// <c>generate</c> with a baseline: the project as released (in <c>release</c>) is <paramref name="released"/>, and now
    /// <paramref name="now"/>; what the run says.
    /// </summary>
    private static string[] Combined(string released, string now, string baseline = "release", Action<TempDirectory>? arrange = null)
    {
        using var folder = new TempDirectory();
        folder.File("db/tables.sql", Tables);
        folder.File("db/p1.sql", now);
        folder.File("release/tables.sql", Tables);
        folder.File("release/p1.sql", released);
        folder.File("haruspex.json", $"{{ {Plain} }}");
        arrange?.Invoke(folder);
        using var output = new StringWriter();
        using var error = new StringWriter();
        HaruspexCli.Run(["generate", "--baseline", baseline], output, error, folder.Path, FixedBuild.Terminal);
        return CliOutput.Shown(error.ToString(), folder.Path).TrimEnd('\n').Split('\n');
    }

    /// <summary>A script naming <paramref name="schema"/> as the JSON Schema of what <paramref name="levels"/> name, under the schema <c>lib</c>.</summary>
    private static string Annotated(string schema, string levels = "N'TABLE', N'book', N'COLUMN', N'extra'") =>
        $"EXEC sp_addextendedproperty N'haruspex.jsonSchema', N'{schema}', N'SCHEMA', N'lib', {levels};";

    /// <summary>A run with <paramref name="sql"/> and a config file of the standard settings and <paramref name="more"/>.</summary>
    private static string[] Config(string more, params string[] sql) => Cli(sql.Length == 0 ? [GetBook] : sql, $"{{ {Plain}{(more.Length == 0 ? "" : ", " + more)} }}");

    /// <summary>A run whose config file names the query file <c>sql/q.sql</c>, which holds <paramref name="query"/>, beside the standard settings.</summary>
    private static string[] Query(string query) => Cli([GetBook], $"{{ {Plain}, \"queries\": \"sql\" }}", arrange: f => f.File("sql/q.sql", query));

    /// <summary>A run whose config file declares the results of <c>lib.p</c> as <paramref name="results"/>.</summary>
    private static string[] Declares(string results) =>
        Config($"\"procedures\": {{ \"lib.p\": {{ \"results\": {results}, \"why\": \"its SQL is built as it runs\" }} }}",
            "CREATE PROCEDURE lib.p @sql nvarchar(max) AS EXEC sp_executesql @sql;");

    /// <summary>A run whose config file declares <c>lib.book.extra</c> to hold JSON of <paramref name="schema"/>, in a file of its own.</summary>
    private static string[] DeclaresColumn(string schema) =>
        Cli([GetBook], $"{{ {Plain}, \"columns\": {{ \"lib.book.extra\": {{ \"jsonSchema\": \"schemas/extra.schema.json\" }} }} }}", arrange: f => f.File("schemas/extra.schema.json", schema));

    /// <summary>A run whose config file overrides <c>lib.get_book</c>'s path with <paramref name="setting"/>.</summary>
    private static string[] Override(string path, string setting, params string[] sql) =>
        Config($"\"procedures\": {{ \"lib.get_book\": {{ \"paths\": {{ \"{path}\": {setting} }} }} }}", sql.Length == 0 ? [GetBook] : sql);

    /// <summary>What the Zod emitter refuses in an IR written by hand, as the CLI would write it.</summary>
    /// <summary>The IR's schemas, each with the label it describes refused, as a writer that broke the schema would be.</summary>
    private static Dictionary<string, HaruspexSchema> PlantedIrSchemas =>
        HaruspexSchema.IrByVersion.ToDictionary(
            v => v.Key,
            v => HaruspexSchema.FromText(v.Value.Path, v.Value.Text.Replace($"\"const\": \"{v.Key}\"", "\"const\": \"planted\"", StringComparison.Ordinal)),
            StringComparer.Ordinal);

    private static IEnumerable<string> Emitted(IrDocument document) => ZodEmitter.Emit(document).Diagnostics.Select(d => d.ToString());

    private static IrDocument Document(Dictionary<string, IrObjectType> types, params IrObject[] objects) => new(new IrSource("tsql"), [.. objects], types, []);

    private static IrObject Rows(string id, string row) =>
        new(id, id.Split('.')[1], IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(IrEncoding.Rowset, new IrArray(new IrRef(row)), [])]);

    private static IrObjectType Row(IrType type) => new([new IrField("v", type, IrPresence.Always, [])]);

    private static readonly IrScalar Number = new(IrScalarKind.Number, IrFormat.Int32, "int");

    /// <summary>Each code, and what makes it happen.</summary>
    private static readonly (int Code, Func<IEnumerable<string>> Run)[] Cases =
    [
        (1001, () => Cli(["CREATE PROCEDURE lib.p AS SELECT FROM;"])),
        (1002, () => Cli([GetBook, GetBook])),
        (1003, () => Package("harbour", "crane.dacpac", "dock.*")),
        (1004, () => Cli([], args: ["post.dacpac", "--include", "post.*", "--out", "out"], arrange: f => Sources.TestPackage.Write(
            Path.Combine(f.Path, "post.dacpac"),
            Sources.TestPackage.Procedure("post", "send", "SELECT 1 AS sent;") + """<Element Type="SqlQueue" Name="[post].[outbox]" />"""))),
        (1005, () => Cli([GetBook], args: ["broken.dacpac", "--include", "*.*", "--out", "out"], arrange: f => f.File("broken.dacpac", "not a zip"))),
        (1007, () => Project("<ItemGroup><ProjectReference Include=\"..\\shelf\\shelf.sqlproj\" /></ItemGroup>")),
        (1008, () => Project("<PropertyGroup><DefaultCollation>$(LibraryCollation)</DefaultCollation></PropertyGroup>")),
        (1009, () => Project("<ItemGroup><Build Include=\"..\\archive\\loans.sql\" /></ItemGroup>")),
        (1010, () => Project("", sdk: "MSBuild.Sdk.SqlProj/3.0.0")),
        (1012, () => Project("<ItemGroup><ProjectReference Include=\"..\\archive\\archive.sqlproj\"><DatabaseSqlCmdVariable>Archive</DatabaseSqlCmdVariable><ServerSqlCmdVariable>Annexe</ServerSqlCmdVariable></ProjectReference></ItemGroup>")),
        (1013, () => Cli(["CREATE TABLE lib.scan WITH (DISTRIBUTION = ROUND_ROBIN) AS SELECT b.id, b.title FROM lib.book AS b;", GetBook])),
        (1014, () => Query("SELECT 1 AS one;\nGO\nSELECT 2 AS two;\n")),
        (1015, () => Query("-- @param @client_id int\nSELECT b.title FROM lib.book AS b WHERE b.id = @customer_id;\n")),
        (1016, () => Query("SELECT @x AS v; DECLARE @x int = 1;")),
        (1017, () => Query("SELECT 1 AS one; RETURN 5;")),
        (1018, () => Query("-- @sets books\n-- @sets titles\nSELECT b.title FROM lib.book AS b;\n")),
        (1019, () => Query("-- @module lending desk\nSELECT b.title FROM lib.book AS b;\n")),
        (1020, () => Cli([GetBook, "CREATE PROCEDURE lib.q AS SELECT b.id FROM lib.book AS b;"], held: "db/p2.sql")),
        (1021, () => Project("<ItemGroup><PostDeploy Include=\"p2.sql\" /></ItemGroup>", sql: [GetBook, ":on error exit\nUPDATE lib.book SET note = NULL;"])),
        (1022, () => Cli(["CREATE PROCEDURE lib.p @Total int AS DECLARE @total varchar(10) = 'x'; SELECT b.id FROM lib.book AS b WHERE b.copies = @Total;"])),
        (1023, () => Cli([GetBook], args: ["db", "db/inner", "--include", "*.*", "--out", "out"], arrange: f => f.File("db/inner/p9.sql", "CREATE PROCEDURE lib.r AS SELECT 1 AS one;"))),
        (1024, () => Cli([GetBook, "EXEC sp_addextendedproperty 'MS_Description', 'A book.', 'SCHEMA', 'lib', 'TABLE', 'book';\nGO\nEXEC sp_addextendedproperty 'MS_Description', 'A volume.', 'SCHEMA', 'lib', 'TABLE', 'book';"])),
        (1025, () => Cli([GetBook, "CREATE PROCEDURE lib.get_book;2 AS SELECT b.title FROM lib.book AS b;"])),
        (1026, () => Project("", dsp: "SqlDwDatabaseSchemaProvider")),
        (1027, () => Query("CREATE VIEW lib.recent AS SELECT b.title FROM lib.book AS b;")),
        (1028, () => Cli([$"CREATE PROCEDURE lib.p AS SELECT b.id FROM lib.book AS b WHERE {string.Concat(Enumerable.Repeat("NOT ", 25_001))}b.id = 1;"])),
        (1029, () => Cli([GetBook, "CREATE PROCEDURE dbo.sp_who AS SELECT b.id FROM lib.book AS b;"])),

        (2001, () => Cli(["CREATE PROCEDURE lib.p AS SET NOCOUNT, NOEXEC ON;\nSELECT b.id FROM lib.book AS b;"])),
        (2003, () => Cli(["CREATE PROCEDURE lib.p AS SELECT b.id FROM lib.book AS b;", "ALTER PROCEDURE lib.p AS SELECT b.title AS id FROM lib.book AS b;"])),
        (2004, () => Cli(["CREATE PROCEDURE lib.p AS SELECT b.id FROM lib.book AS b FOR BROWSE;"])),
        (2005, () => Cli(["CREATE PROCEDURE lib.p AS SELECT here.lib.book.id AS c FROM lib.book;"])),
        (2006, () => Cli(["CREATE PROCEDURE lib.p AS SELECT s.value FROM OPENQUERY(other, N'SELECT 1 AS value') AS s;"])),
        (2007, () => Cli(["CREATE PROCEDURE lib.p AS SELECT b.cover FROM lib.book AS b;"])),
        (2008, () => Cli(["CREATE PROCEDURE lib.p AS SELECT x.a FROM lib.missing AS x;"])),
        (2009, () => Cli(["CREATE PROCEDURE lib.p AS SELECT b.nope AS gone FROM lib.book AS b;"])),
        (2010, () => Cli(["CREATE PROCEDURE lib.p AS SELECT (b.id + 1) FROM lib.book AS b FOR JSON PATH;"])),
        (2011, () => Cli(["CREATE PROCEDURE lib.p AS SELECT b.id AS a, b.title AS a FROM lib.book AS b FOR JSON PATH;"])),
        (2012, () => Cli(["CREATE FUNCTION lib.again(@n int) RETURNS nvarchar(max) AS BEGIN RETURN json_query(lib.again(@n)); END", "CREATE PROCEDURE lib.p AS SELECT json_query(lib.again(b.id)) AS v FROM lib.book AS b FOR JSON PATH;"])),
        (2013, () => Cli(["CREATE PROCEDURE lib.p AS SELECT json_query(b.extra) AS data FROM lib.book AS b FOR JSON PATH;"])),
        (2014, () => Cli(["CREATE PROCEDURE lib.p AS SELECT t.id FROM #caller AS t;"])),
        (2015, () => Cli(["CREATE PROCEDURE lib.p @x int AS WHILE @x > 0 BEGIN SELECT b.id FROM lib.book AS b; SET @x = 0; END"])),
        (2021, () => Cli(["CREATE TRIGGER lib.book_seen ON lib.book AFTER UPDATE AS SELECT i.id FROM inserted AS i;", "CREATE PROCEDURE lib.p AS UPDATE lib.book SET note = NULL;"])),
        (2022, () => Cli(["CREATE PROCEDURE lib.p AS DECLARE c CURSOR LOCAL FOR SELECT b.id FROM lib.book AS b; OPEN c; FETCH NEXT FROM c; CLOSE c; DEALLOCATE c;"])),
        (2023, () => Cli(["CREATE PROCEDURE lib.p AS SELECT '$(Region)' AS region;"])),
        (2024, () => Query("SELECT @label AS label;")),
        (2025, () => Cli(["CREATE PROCEDURE lib.p AS SELECT N'[' + string_agg(convert(nvarchar(max), b.id), N',') + N']' AS ids FROM lib.book AS b;"])),
        (2026, () => Cli(["CREATE PROCEDURE lib.p AS SELECT b.id FROM lib.book AS b FOR XML PATH('book'), ROOT('books');"])),
        (2027, () => Cli(["CREATE VIEW lib.pair AS SELECT b.id, b.id FROM lib.book AS b;", "CREATE PROCEDURE lib.p AS SELECT x.id FROM lib.pair AS x;"])),
        (2101, () => Cli(["CREATE PROCEDURE lib.p AS INSERT INTO audit.trail (id) VALUES (1);"])),
        (2102, () => Cli(["CREATE PROCEDURE lib.p AS SELECT json_value(N'{\"shelf\": 3}', '$.room') AS room;"])),
        (2103, () => Cli(["CREATE PROCEDURE lib.p WITH EXECUTE AS OWNER AS SELECT 1 AS one;"], $"{{ {Plain}, \"session\": {{ \"unmask\": true }} }}")),
        (2104, () => Cli(["CREATE PROCEDURE lib.q AS SELECT b.id FROM lib.book AS b;", "CREATE PROCEDURE lib.p AS EXEC lib.q WITH RESULT SETS ((id varchar(3) NOT NULL));"])),
        (2105, () => Cli(["CREATE PROCEDURE lib.q AS SELECT b.id FROM lib.book AS b;", "CREATE PROCEDURE lib.p AS EXEC lib.q WITH RESULT SETS ((id int), (more int));"])),
        (2106, () => Cli(["CREATE PROCEDURE lib.p AS SELECT b.id, (b.id + 1) FROM lib.book AS b;"])),
        (2107, () => Cli(
            ["CREATE PROCEDURE lib.place @lines nvarchar(max) AS SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku');"],
            $$"""{ {{Plain}}, "parameters": { "lib.place.@lines": { "jsonSchema": "schemas/lines.schema.json" } } }""",
            arrange: f => f.File("schemas/lines.schema.json", """{ "type": "array", "items": { "type": "object", "properties": { "sku": { "type": "string" } } } }"""))),
        (2108, () => Cli(
            ["CREATE PROCEDURE lib.price @lines nvarchar(max) AS SELECT price FROM OPENJSON(@lines) WITH (price decimal(9,2) '$.price');"],
            $$"""{ {{Plain}}, "parameters": { "lib.price.@lines": { "jsonSchema": "schemas/lines.schema.json" } } }""",
            arrange: f => f.File("schemas/lines.schema.json", """{ "type": "array", "items": { "type": "object", "properties": { "price": { "type": "number", "minimum": 0, "maximum": 1000 } } } }"""))),
        (2109, () => Cli(["CREATE VIEW lib.pair AS SELECT b.id, b.id FROM lib.book AS b;", "CREATE PROCEDURE lib.p AS SELECT 1 AS one;"])),
        (2110, () => Cli(["CREATE PROCEDURE lib.p AS SELECT b.id FROM lib.book AS b WHERE b.shelf = 1;"])),
        (2111, () => Cli(["CREATE PROCEDURE lib.p AS SELECT b.id, b.title FROM lib.book AS b FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"])),
        (2112, () => Cli(["CREATE PROCEDURE lib.p @id int AS SELECT b.id, o.title FROM lib.book AS b LEFT JOIN lib.book AS o ON o.id = b.copies WHERE b.id = @id;"])),
        (2113, () => Cli(["CREATE PROCEDURE lib.p AS CREATE TABLE #d (a int, a int); SELECT 1 AS one;"])),

        (3001, () => Cli([GetBook], $"{{ {Plain}, \"procedures\": {{ \"lib.get_book\": {{ \"results\": {{ \"rowset\": \"schemas\" }}, \"why\": \"w\" }} }} }}", arrange: f => Directory.CreateDirectory(Path.Combine(f.Path, "schemas")))),
        (3002, () => Cli([GetBook], "{ \"source\": ")),
        (3003, () => Config("\"objects\": \"strip\", \"objects\": \"strict\"")),
        (3004, () => Config("\"colour\": \"blue\"")),
        (3005, () => Config("\"objects\": \"loose\"")),
        (3006, () => Cli([GetBook], "{ \"source\": \"db\", \"out\": \"out\", \"schemas\": { \"lib\": { \"include\": [\"[get\"] } } }")),
        (3007, () => Config("\"procedures\": { \"lib.get_*\": { \"name\": \"Books\" } }")),
        (3008, () => Cli([GetBook], "{ \"source\": \"db\", \"out\": \"out\", \"schemas\": { \"lib\": { \"include\": [\"*\"] }, \"LIB\": { \"include\": [\"*\"] } } }")),
        (3009, () => Cli([GetBook], "{ \"source\": \"db\", \"out\": \"out\", \"schemas\": { \"lib\": { \"include\": [\"*\"] }, \"audit\": { \"exclude\": [\"*\"] } } }")),
        (3010, () => Config("\"naming\": { \"replace\": [{ \"pattern\": \"(\", \"with\": \"\" }] }")),
        (3011, () => Override("[].note", "{ \"nullable\": false }")),
        (3012, () => Override("[].extra", "{ \"type\": \"BookExtraSchema\" }")),
        (3013, () => Override("[].title", "{ \"name\": \"T\", \"why\": \"w\" }")),
        (3014, () => Config("\"procedures\": { \"lib.get_book\": { \"results\": \"none\", \"why\": \"w\", \"paths\": { \"[].id\": { \"name\": \"N\" } } } }")),
        (3015, () => Declares("{ \"mayBeAbsent\": true }")),
        (3016, () => Declares("{ \"rowset\": { \"type\": \"object\", \"properties\": { \"a\": { \"type\": \"integer\" } } }, \"mayBeAbsent\": true }")),
        (3017, () => Override("a..b", "{ \"name\": \"X\" }")),
        (3018, () => Override("[].note", "{ \"nullable\": true, \"why\": \"w\" }")),
        (3019, () => Config("\"procedures\": { \"lib.get_book\": { \"name\": \"delete\" } }")),
        (3020, () => Override("[].note", "{ }")),

        (3021, () => Config("\"references\": [\"no/such/folder\"]")),
        (3022, () => Config("\"queries\": \"../shared/sql\"")),
        (3023, () => Config("\"procedures\": { \"lib.get_book\": { \"sets\": [\"books\", \"output\"] } }")),
        (3024, () => Config("\"split\": { \"lending desk\": [\"lib\"] }")),
        (3025, () => Config("\"split\": { \"loans\": [\"lib\"], \"stock\": [\"LIB\"] }")),
        (3101, () => Declares("{ \"rowset\": { \"type\": \"string\" } }")),
        (3102, () => Declares("{ \"rowset\": { \"type\": \"object\", \"properties\": { \"a\": { \"type\": \"integer\" }, \"b\": { \"type\": \"integer\" } }, \"required\": [\"a\"] } }")),
        (3103, () => Declares("{ \"rowset\": { \"type\": \"object\", \"properties\": { \"a\": { \"type\": \"array\", \"items\": { \"type\": \"integer\" } } } } }")),
        (3104, () => Declares("{ \"json\": { \"type\": [\"array\", \"null\"], \"items\": { \"type\": \"integer\" } } }")),
        (3105, () => Declares("{ \"json\": { \"type\": \"object\", \"properties\": { \"a\": { \"type\": \"null\" } } } }")),
        (3107, () => Declares("{ \"json\": { \"type\": \"date\" } }")),
        (3109, () => Declares("{ \"json\": { \"type\": \"object\", \"properties\": { \"a\": { \"type\": \"integer\" } }, \"required\": [\"b\"] } }")),
        (3110, () => Declares("{ \"json\": { \"type\": \"object\", \"properties\": { \"a\": { \"type\": [\"integer\", \"null\"] } } } }")),
        (3112, () => Declares("{ \"json\": { \"$ref\": \"https://example.com/order.schema.json\" } }")),
        (3113, () => Declares("{ \"json\": { \"$ref\": \"#/$defs/missing\" } }")),
        (3114, () => Declares("{ \"json\": { \"$ref\": \"#/$defs/node\", \"$defs\": { \"node\": { \"type\": \"object\", \"properties\": { \"next\": { \"$ref\": \"#/$defs/node\" } } } } } }")),
        (3115, () => DeclaresColumn("{ \"type\": [\"object\", \"null\"], \"properties\": {} }")),
        (3116, () => Cli([GetBook], $"{{ {Plain}, \"services\": [{{ \"url\": \"https://loans.example/api\", \"openapi\": \"openapi/loans.json\" }}] }}", arrange: f => f.File("openapi/loans.json", "{ \"swagger\": \"2.0\", \"paths\": {} }"))),
        (3117, () => Cli([GetBook], $"{{ {Plain}, \"services\": [{{ \"url\": \"https://loans.example/api\", \"openapi\": \"openapi/loans.yaml\" }}] }}", arrange: f => f.File("openapi/loans.yaml", "openapi: 3.1.0\nopenapi: 3.0.3\n"))),
        (4113, () => Cli([GetBook], $"{{ {Plain}, \"columns\": {{ \"lib.book.copies\": {{ \"jsonSchema\": \"schemas/copies.schema.json\" }} }} }}", arrange: f => f.File("schemas/copies.schema.json", "{}"))),
        (4114, () => Cli(
            [GetBook, Annotated("schemas/extra-v2.schema.json")],
            $"{{ {Plain}, \"columns\": {{ \"lib.book.extra\": {{ \"jsonSchema\": \"schemas/extra.schema.json\" }} }} }}",
            arrange: f =>
            {
                f.File("schemas/extra.schema.json", "{}");
                f.File("schemas/extra-v2.schema.json", "{}");
            })),
        (4115, () => Cli([GetBook, Annotated("schemas/extra.schema.json", "N'TABLE', N'book', N'COLUMN', N'extras'")], $"{{ {Plain} }}", arrange: f => f.File("schemas/extra.schema.json", "{}"))),
        (4116, () => Cli([GetBook, Annotated("schemas/extra.schema.json", "N'PROCEDURE', N'save_book'"), "CREATE PROCEDURE lib.save_book @extra nvarchar(max) AS SELECT 1 AS one;"], $"{{ {Plain} }}", arrange: f => f.File("schemas/extra.schema.json", "{}"))),
        (4117, () => Cli([GetBook, "CREATE PROCEDURE lib.save_book @copies int AS SELECT 1 AS one;"], $$"""{ {{Plain}}, "parameters": { "lib.save_book.@copies": { "jsonSchema": "schemas/extra.schema.json" } } }""", arrange: f => f.File("schemas/extra.schema.json", "{}"))),
        (4118, () => Cli([GetBook, "CREATE FUNCTION lib.title_of(@id int) RETURNS nvarchar(max) AS BEGIN RETURN N'{}'; END;"], $$"""{ {{Plain}}, "functions": { "lib.title_of": { "jsonSchema": "schemas/extra.schema.json" } } }""", arrange: f => f.File("schemas/extra.schema.json", "{}"))),
        (3150, () => Declares("{ \"json\": { \"type\": \"string\", \"format\": \"ipv4\" } }")),
        (3151, () => Declares("{ \"json\": { \"type\": \"string\", \"pattern\": \"^a\" } }")),
        (3152, () => Declares("{ \"json\": { \"$ref\": \"#/$defs/a\", \"type\": \"string\", \"$defs\": { \"a\": { \"type\": \"string\" } } } }")),
        (3153, () => Declares("{ \"json\": { \"$schema\": \"https://vocabulary.example/book\", \"type\": \"object\" } }")),
        (3154, () => Cli([GetBook], $"{{ {Plain}, \"columns\": {{ \"lib.book.extra\": {{ \"jsonSchema\": \"extra.json\" }} }} }}", arrange: f =>
        {
            f.File("extra.json", "{ \"$defs\": { \"part\": { \"$id\": \"part.json\", \"type\": \"object\", \"properties\": {} } }, \"$ref\": \"part.json\" }");
            f.File("part.json", "{ \"type\": \"object\", \"properties\": { \"shelf\": { \"type\": \"string\" } } }");
        })),

        (4001, () => Cli([GetBook], "{ \"source\": \"db\", \"out\": \"out\", \"schemas\": { \"lib\": { \"include\": [\"*\"] }, \"shelf\": { \"include\": [\"*\"] } } }")),
        (4002, () => Cli([GetBook], "{ \"source\": \"db\", \"out\": \"out\", \"schemas\": { \"lib\": { \"include\": [\"get_*\", \"list_*\"] } } }")),
        (4003, () => Cli([GetBook], "{ \"source\": \"db\", \"out\": \"out\", \"schemas\": { \"lib\": { \"include\": [\"*\"], \"exclude\": [\"*_old\"] } } }")),
        (4004, () => Cli([GetBook], "{ \"source\": \"db\", \"out\": \"out\", \"schemas\": { \"lib\": { \"include\": [\"get_*\"], \"exclude\": [\"get_*\"] } } }")),
        (4005, () => Cli([GetBook], args: ["db", "--include", "lib.list_*", "--out", "out"])),
        (4006, () => Cli([GetBook], "{ \"source\": \"db\", \"out\": \"out\", \"schemas\": { \"lib\": { \"include\": [\"*\"], \"exclude\": [\"get_*\"] } } }", ["--include", "lib.get_book"])),
        (4007, () => Config("\"queries\": \"sql/**/*.query\"")),
        (4008, () => Config("\"split\": { \"loans\": [\"loan\"] }")),
        (4009, () => Query("-- @module loans\nSELECT b.title FROM lib.book AS b;\n")),
        (4101, () => Config("\"procedures\": { \"lib.lost_book\": { \"name\": \"LostBook\" } }")),
        (4102, () => Cli([GetBook, "CREATE PROCEDURE lib.purge AS DELETE FROM lib.book;"], "{ \"source\": \"db\", \"out\": \"out\", \"schemas\": { \"lib\": { \"include\": [\"get_*\"] } }, \"procedures\": { \"lib.purge\": { \"name\": \"Purge\" } } }")),
        (4103, () => Config("\"procedures\": { \"lib.get_book\": { \"name\": \"Books\" }, \"LIB.GET_BOOK\": { \"name\": \"Volumes\" } }")),
        (4104, () => Override("[].nope", "{ \"name\": \"Nope\" }")),
        (4105, () => Override("[].u<json>[].a", "{ \"nullable\": false, \"why\": \"w\" }", "CREATE PROCEDURE lib.get_book AS SELECT json_array(json_object('a': 1), (SELECT b.id FROM lib.book AS b FOR JSON PATH)) AS u;")),
        (4106, () => Override("[].children[]", "{ \"name\": \"Child\" }",
            "CREATE FUNCTION lib.tree(@id int) RETURNS nvarchar(max) AS BEGIN RETURN (SELECT b.id, json_query(lib.tree(b.id)) AS children FROM lib.book AS b WHERE b.id > @id FOR JSON PATH); END",
            "CREATE PROCEDURE lib.get_book AS SELECT b.id, json_query(lib.tree(b.id)) AS children FROM lib.book AS b FOR JSON PATH;")),
        (4107, () => Override("[].one<json>", "{ \"nullable\": false, \"why\": \"w\" }", "CREATE PROCEDURE lib.get_book AS SELECT (SELECT b.id FROM lib.book AS b FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS one;")),
        (4108, () => Override("[].title", "{ \"values\": \"exact\", \"why\": \"w\" }")),
        (4109, () => Override("[].title", "{ \"name\": \"Title\" }")),
        (4110, () => Override("[].id", "{ \"nullable\": false, \"why\": \"w\" }")),
        (4111, () => Override("[].copies", "{ \"values\": \"exact\", \"why\": \"w\" }")),
        (4112, () => Config("\"procedures\": { \"lib.get_book\": { \"sets\": [\"books\", \"totals\"] } }")),
        (4201, () => Config("\"procedures\": { \"lib.get_book\": { \"results\": \"none\", \"why\": \"w\" } }")),
        (4202, () => Config("\"procedures\": { \"lib.count_books\": { \"results\": { \"rowset\": { \"type\": \"object\", \"properties\": { \"n\": { \"type\": [\"integer\", \"null\"] } } } }, \"why\": \"w\" } }", GetBook, "CREATE PROCEDURE lib.count_books AS SELECT COUNT(*) AS n FROM lib.book AS b;")),
        (4203, () => Config("\"procedures\": { \"other.thing\": { \"results\": \"none\", \"why\": \"w\" } }")),
        (4204, () => Cli(["CREATE PROCEDURE lib.p @sql nvarchar(max) AS\nEXEC sp_executesql @sql;"])),
        (4205, () => Cli(["CREATE PROCEDURE lib.p AS\nCREATE TABLE #s (id int NOT NULL);\nINSERT INTO #s EXEC (N'SELECT 1');\nSELECT s.id FROM #s AS s;"])),
        (4301, () => Config("\"naming\": { \"case\": \"preserve\" }", "CREATE PROCEDURE lib.[book#] AS SELECT b.id FROM lib.book AS b;")),
        (4302, () => Config("\"naming\": { \"case\": \"preserve\" }",
            "CREATE FUNCTION lib.[tree#](@id int) RETURNS nvarchar(max) AS BEGIN RETURN (SELECT b.id, json_query(lib.[tree#](b.id)) AS children FROM lib.book AS b WHERE b.id > @id FOR JSON PATH); END",
            "CREATE PROCEDURE lib.GetBook AS SELECT b.id, json_query(lib.[tree#](b.id)) AS children FROM lib.book AS b FOR JSON PATH;")),
        (4303, () => Cli([GetBook, "CREATE PROCEDURE lib.[get_book#] AS SELECT b.id FROM lib.book AS b;"], $"{{ {Plain} }}")),
        (4304, () => Config("\"procedures\": { \"lib.get_book\": { \"name\": \"GetBook\" } }")),

        (5001, () => Emitted(Document(new() { ["string"] = Row(Number) }, Rows("s.p", "string")))),
        (5002, () => Emitted(Document(new() { ["Row"] = Row(new IrImport("class", "./a")) }, Rows("s.p", "Row")))),
        (5003, () => Config("\"procedures\": { \"lib.get_book\": { \"paths\": { \"[].title\": { \"type\": \"TextSchema\", \"import\": \"./a\", \"why\": \"w\" }, \"[].note\": { \"type\": \"TextSchema\", \"import\": \"./b\", \"why\": \"w\" } } } }")),
        (5004, () => Override("[].title", "{ \"type\": \"z\", \"import\": \"./a\", \"why\": \"w\" }")),
        (5005, () => Emitted(Document(
            new() { ["Shared"] = Row(Number) },
            Rows("s.rows", "Shared"),
            new IrObject("s.json", "json", IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(IrEncoding.Json, new IrRef("Shared"), [])])))),
        (5006, () => Emitted(Document(
            new() { ["GetOrderParams"] = Row(Number) },
            Rows("shop.list_orders", "GetOrderParams"),
            new IrObject("shop.get_order", "GetOrder", IrObjectKind.Procedure, "p.sql:1:1", [new IrParameter("@order_id", Number, false, new IrPassedIn())], [])))),
        (5101, () => JsonSchemaEmitter.Emit(Document(
            new() { ["GetBasket"] = Row(Number) },
            new IrObject("shop.get_basket", "GetBasket", IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(IrEncoding.Json, new IrRef("GetBasket"), [])]))).Diagnostics.Select(d => d.ToString())),

        (5007, () => Emitted(Document([], new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(IrEncoding.Rowset, new IrArray(new IrScalar(IrScalarKind.Number, IrFormat.Int32, "int")), []) { Name = "__proto__" }])))),
        (5008, () => Emitted(Document(new() { ["Row"] = new([new IrField("__proto__", Number, IrPresence.Always, [])]) }, Rows("s.p", "Row")))),
        (5009, () => Emitted(Document(new() { ["Row"] = new([new IrField("constructor", Number, IrPresence.Always, [])]) }, Rows("s.p", "Row")))),
        (5010, () => Emitted(Document([], new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [new IrParameter("@constructor", Number, true, new IrPassedIn())], [])))),
        (5011, () => Emitted(Document(
            new() { ["Card"] = new([new IrField("constructor", Number, IrPresence.Optional, [])]) },
            new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(IrEncoding.Json, new IrRef("Card"), [])])))),
        (5205, () => MssqlEmitter.Emit(
            Document([], new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [new IrParameter("@__proto__", Number, false, new IrPassedIn())], [])),
            new MssqlOptions()).Diagnostics.Select(d => d.ToString())),
        (5206, () => MssqlEmitter.Emit(
            Document([], new IrObject("shop.describe_product", "DescribeProduct", IrObjectKind.Procedure, "p.sql:1:1", [new IrParameter("@spec", new IrScalar(IrScalarKind.Xml, null, "xml"), false, new IrPassedOut())], [])),
            new MssqlOptions()).Diagnostics.Select(d => d.ToString())),
        (5207, () => MssqlEmitter.Emit(
            Document([], new IrObject("lab.[get", "Get", IrObjectKind.Procedure, "p.sql:1:1", [], [])),
            new MssqlOptions()).Diagnostics.Select(d => d.ToString())),
        (5203, () => MssqlEmitter.Emit(
            Document([], new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(IrEncoding.Rowset, new IrArray(new IrScalar(IrScalarKind.Number, IrFormat.Int32, "int")), []) { Name = "__proto__" }])),
            new MssqlOptions()).Diagnostics.Select(d => d.ToString())),
        (5204, () => MssqlEmitter.Emit(
            Document(
                new() { ["LinesRow"] = new([new IrField("qty", new IrScalar(IrScalarKind.Number, null, "numeric"), IrPresence.Always, [])]) { Identity = new IrTypeIdentity(IrTypeOwner.TableType, "s.lines", "<s.lines>") } },
                new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [new IrParameter("@t", new IrArray(new IrRef("LinesRow")), true, new IrPassedTable("s.lines"))], [])) with
            {
                TableTypes = new Dictionary<string, IrTableType> { ["s.lines"] = new("s", "lines", [new IrTableColumn("qty", "numeric", false)], "t.sql:1:1") }.ToEquatableMap(t => t.Key, t => t.Value),
            },
            new MssqlOptions()).Diagnostics.Select(d => d.ToString())),
        (5201, () => MssqlEmitter.Emit(
            Document([], new IrObject("shop.delete", "Delete", IrObjectKind.Procedure, "p.sql:1:1", [], [])),
            new MssqlOptions { IsReserved = TypeScriptNames.IsReserved }).Diagnostics.Select(d => d.ToString())),
        (5202, () => Cli([GetBook], $"{{ {Plain}, \"queries\": \"sql\", \"emit\": [\"zod\", \"mssql\"] }}", arrange: f => f.File("sql/label.sql", "SELECT @label AS label;"))),

        (6001, () => Cli([GetBook], args: ["--colour"])),
        (6002, () => Cli([GetBook], args: ["db", "--config", "nowhere.json", "--include", "*.*", "--out", "out"])),
        (6003, () => Cli([GetBook], args: ["--include", "*.*", "--out", "out"])),
        (6004, () => Cli([GetBook], args: ["nowhere", "--include", "*.*", "--out", "out"])),
        (6005, () => Cli([GetBook], args: ["db", "--include", "*.*"])),
        (6006, () => Cli([GetBook], args: ["db", "--include", "a.b.c", "--out", "out"])),
        (6007, () => Cli([GetBook], args: ["db", "--out", "out"])),
        (6008, () => Cli([GetBook], arrange: f => f.File("out", "a file where the output folder would be"))),
        (6009, () => Config("\"references\": [\"db\"]")),
        (6010, () => Cli(
            [],
            """{ "source": "atelier.dacpac", "out": "out", "collation": "Latin1_General_100_CI_AS", "schemas": { "studio": { "include": ["list_pots"] } } }""",
            arrange: f => File.Copy(Path.Combine(RepositoryPaths.Root, "tests", "dacpacs", "atelier", "atelier.dacpac"), Path.Combine(f.Path, "atelier.dacpac")))),
        (6011, () => Checked([GetBook], f => Directory.Delete(Path.Combine(f.Path, "out"), recursive: true))),
        (6012, () => Checked([GetBook], f => f.File("out/haruspex.ir.json", "{ \"irVersion\": \"0.9\" }"))),
        (6013, () => Checked([GetBook], f => f.File("out/haruspex.ir.json", $"{{ \"irVersion\": \"{IrDocument.CurrentVersion}\" }}"))),
        (6014, () => Checked([GetBook], f => f.File("db/p1.sql", GetBook.Replace("b.note, ", "", StringComparison.Ordinal)))),
        (6015, () => Checked([GetBook], f => File.AppendAllText(Path.Combine(f.Path, "out", "haruspex.zod.ts"), "// edited\n"))),
        (6016, () => Checked(["CREATE PROCEDURE lib.p @sql nvarchar(max) AS EXEC sp_executesql @sql;"], _ => { })),
        (6018, () => Cli([GetBook], args: ["--all", "db"])),
        (6019, () => Cli([GetBook], args: ["--all", "--out", "out"])),
        (6020, () => Cli([GetBook], args: ["-c", "a/haruspex.json", "-c", "b/haruspex.json"], arrange: f =>
        {
            f.File("a/haruspex.json", "{ \"source\": \"../db\", \"out\": \"../out\", \"schemas\": { \"lib\": { \"include\": [\"*\"] } } }");
            f.File("b/haruspex.json", "{ \"source\": \"../db\", \"out\": \"../out\", \"schemas\": { \"lib\": { \"include\": [\"*\"] } } }");
        })),
        (6024, () => Config("\"acknowledge\": [{ \"code\": \"HAR1001\", \"subject\": \"db/p1.sql\", \"why\": \"it parses on the server\" }]")),
        (6025, () => Config("\"acknowledge\": [{ \"code\": \"HAR2101\", \"subject\": \"lib.audit\", \"why\": \"it has no triggers\" }]")),
        (6026, () => AgainstBaseline(GetBook, GetBook.Replace("b.title, ", "", StringComparison.Ordinal))),
        (6027, () => AgainstBaseline(GetBook.Replace(", b.extra", "", StringComparison.Ordinal), GetBook)),
        (6049, () => AgainstBaseline(
            "CREATE PROCEDURE lib.shelve @books nvarchar(max) AS SELECT id, note FROM OPENJSON(@books) WITH (id int '$.id', note nvarchar(50) '$.note');",
            "CREATE PROCEDURE lib.shelve @books nvarchar(max) AS SELECT id, CAST(NULL AS nvarchar(50)) AS note FROM OPENJSON(@books) WITH (id int '$.id');")),
        (6050, () => Cli(
            [],
            """{ "source": "atelier.dacpac", "out": "out", "compatibilityLevel": 120, "schemas": { "studio": { "include": ["list_pots"] } } }""",
            arrange: f => File.Copy(Path.Combine(RepositoryPaths.Root, "tests", "dacpacs", "atelier", "atelier.dacpac"), Path.Combine(f.Path, "atelier.dacpac")))),
        (6028, () => AgainstBaseline(GetBook, GetBook + "\nSELECT count(*) AS books FROM lib.book;", "\"emit\": [\"zod\", \"mssql\"]")),
        (6029, () => AgainstBaseline(GetBook, GetBook, baseline: "release/Library.dacpac")),
        (6030, () => AgainstBaseline(GetBook, GetBook, baseline: "release.ir.json", arrange: f => f.File("release.ir.json", "{ \"irVersion\": \"0.9\" }"))),
        (6045, () => Cli([GetBook], terminal: new Terminal
        {
            // A fault in haruspex, planted: the IR's schema with the version the IR names refused, as a writer that broke the schema would be.
            Version = FixedBuild.Version,
            Schemas = new OwnSchemas { Ir = PlantedIrSchemas },
        })),
        (6044, () => Cli([GetBook], args: ["db", "release.dacpac", "--include", "*.*", "--out", "out"], arrange: f => f.File("release.dacpac", ""))),
        (6043, () => AgainstBaseline(GetBook, GetBook, baseline: "release.ir.json", arrange: f =>
        {
            // The release's IR, written by an earlier build from another commit.
            HaruspexCli.Run(["generate", "release", "--include", "*.*", "--out", "earlier"], TextWriter.Null, TextWriter.Null, f.Path, new Terminal { Version = "0.0.0-test+1111111111111111111111111111111111111111" });
            f.File("release.ir.json", File.ReadAllText(Path.Combine(f.Path, "earlier", HaruspexCli.IrFileName)));
        })),
        (6031, () => AgainstBaseline(GetBook, GetBook, "\"queries\": \"sql\"", arrange: f => f.File("sql/titles.sql", "SELECT b.title FROM lib.book AS b;"))),
        (6032, () => Checked([GetBook], _ => { }, args: ["--fit-only"])),
        (6033, () => Combined(GetBook, GetBook.Replace("lib.get_book AS", "lib.get_book @shelf int AS", StringComparison.Ordinal))),
        (6034, () => Combined(GetBook, GetBook.Replace("b.note,", "b.note AS remark,", StringComparison.Ordinal))),
        (6035, () => Combined(GetBook, GetBook + "\nGO\nCREATE PROCEDURE lib.count_books AS SELECT count(*) AS books FROM lib.book AS b;")),
        (6036, () => Combined(GetBook, GetBook, baseline: "release.ir.json", arrange: f =>
        {
            // A combined IR, as generate with a baseline writes one.
            HaruspexCli.Run(["generate", "--baseline", "release"], TextWriter.Null, TextWriter.Null, f.Path, FixedBuild.Terminal);
            f.File("release.ir.json", File.ReadAllText(Path.Combine(f.Path, "out", HaruspexCli.IrFileName)));
        })),
        (6048, () => Combined(BookDynamically, BookDynamically, baseline: "release.ir.json", arrange: f =>
        {
            // The release's IR, written before the config file declared the procedure's results.
            HaruspexCli.Run(["generate", "release", "--out", "earlier"], TextWriter.Null, TextWriter.Null, f.Path, FixedBuild.Terminal);
            f.File("release.ir.json", File.ReadAllText(Path.Combine(f.Path, "earlier", HaruspexCli.IrFileName)));
            f.File("haruspex.json", $"{{ {Plain}, \"procedures\": {{ \"lib.get_book\": {{ \"results\": {{ \"rowset\": {{ \"type\": \"object\", \"properties\": {{ \"one\": {{ \"type\": \"integer\" }} }}, \"required\": [\"one\"] }} }}, \"why\": \"It returns one.\" }} }} }}");
        })),
        (6037, () => Explained("lib.get_book")),
        (6038, () => Explained("lib.get_book", "nothing", "--ir", "out/haruspex.ir.json")),
        (6051, () => ExplainedBeside("""{ "source": "db", "out": 5 }""", "lib.get_book", "--ir", "out/haruspex.ir.json")),
        (6039, () => Regenerated(f => f.File("out/haruspex.files.json", "{ \"files\": "))),
        (6040, () => Regenerated(f => Listing(f, "../notes.ts"))),
        (6041, () => Regenerated(
            f =>
            {
                f.File("out/held/old.zod.ts", "// Generated by haruspex. Do not edit.\n");
                Listing(f, "held/old.zod.ts");
                // As root no removal fails, so the case gives no line, and the snapshot says so: run the tests as another user, as CI does.
                _ = StaleFilesTests.Hold(Path.Combine(f.Path, "out", "held", "old.zod.ts"));
            },
            f => StaleFilesTests.Release(Path.Combine(f.Path, "out", "held", "old.zod.ts")))),
        (6042, () => Checked([GetBook], f =>
        {
            f.File("out/old.zod.ts", "// Generated by haruspex. Do not edit.\n");
            Listing(f, "old.zod.ts");
        })),
        (6021, () => Init(f => f.File("haruspex.json", "{}"))),
        (6022, () => Init(_ => { })),
        (6023, () => Init(f =>
        {
            f.File("Sales/Sales.sqlproj", "<Project />");
            f.File("Audit/Audit.sqlproj", "<Project />");
        })),
        (6017, () => Checked(["CREATE PROCEDURE lib.p AS SELECT json_query(b.extra) AS extra FROM lib.book AS b FOR JSON PATH;"], _ => { }, "\"check\": { \"unknowns\": \"fail\" }")),

        // A deprecated name, of the tests' invented table: the table haruspex ships is empty.
        (3026, () => Cli([GetBook], $"{{ {Plain.Replace("\"out\": ", "\"outFolder\": ", StringComparison.Ordinal)} }}", terminal: Invented)),
        (6047, () => Cli([GetBook], args: ["db", "--include", "*.*", "--output", "out"], terminal: Invented)),
    ];

    /// <summary>The fixed build, reading the tests' invented deprecations (<see cref="Surface.InventedDeprecations"/>).</summary>
    private static Terminal Invented => new() { Version = FixedBuild.Version, Deprecations = Surface.InventedDeprecations.Table };

    /// <summary>
    /// Where a message ends with the operating system's own words, which differ between Windows, macOS and Linux: the line is
    /// pinned up to there, and the rest shown as <c>…</c>.
    /// </summary>
    private static readonly Dictionary<int, string> SystemMessageAfter = new()
    {
        [3001] = "cannot read the schema schemas: ",
        [6008] = "cannot write to out: ",
        [6041] = "the last run wrote this file and this one doesn't, but it can't be removed: ",
    };

    /// <summary>The first line each case writes with its code, by code: what the snapshot and the pages show.</summary>
    internal static IReadOnlyDictionary<string, string> Lines { get; } = Cases.ToDictionary(
        c => $"HAR{c.Code:D4}",
        c => Pinned(c.Code, c.Run().FirstOrDefault(line => line.Contains($" HAR{c.Code:D4}: ", StringComparison.Ordinal)) ?? $"(no line with HAR{c.Code:D4}: {string.Join(" | ", c.Run())})"),
        StringComparer.Ordinal);

    private static string Pinned(int code, string line) =>
        SystemMessageAfter.TryGetValue(code, out var before) && line.IndexOf(before, StringComparison.Ordinal) is var at and >= 0
            ? line[..(at + before.Length)] + "…"
            : line;

    [Fact]
    public void Every_code_in_use_is_made_to_happen_by_a_case()
    {
        var declared = DiagnosticCodesTests.Declared(DiagnosticCodesTests.Layers()).Where(c => !c.Code.Retired).Select(c => c.Code.ToString()).Order(StringComparer.Ordinal);

        Assert.Equal(declared, Lines.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Each_case_writes_a_line_with_its_code() =>
        Assert.Empty(Lines.Where(l => l.Value.StartsWith("(no line", StringComparison.Ordinal)).Select(l => $"{l.Key}: {l.Value}"));

    [Fact]
    public void The_message_of_every_code_is_as_committed()
    {
        var text = new StringBuilder();
        foreach (var (code, line) in Lines.OrderBy(l => l.Key, StringComparer.Ordinal))
            text.Append(code).Append('\n').Append(line).Append("\n\n");

        Snapshot.Match(text.ToString(), "DiagnosticMessagesTests.Messages", "txt");
    }
}
