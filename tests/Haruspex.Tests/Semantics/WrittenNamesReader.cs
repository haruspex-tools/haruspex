using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Sources;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using WrittenName = Haruspex.SqlServer.Semantics.WrittenName;

namespace Haruspex.Tests.Semantics;

/// <summary>
/// Reads a script's names against a small invented project, and writes each on a line: what is done, to what, and what isn't sure. <c>reads apiary.hive</c> is a
/// sure read of the object; <c>reads apiary.hive?</c> a possible one; <c>reads dbo.lost: missing</c> a name that finds nothing; <c>! DynamicSql EXECUTE</c> what
/// can't be followed. A <c>*</c> says it depends on the whole list of columns, <c>dynamic</c> that the statement is in SQL run from a string, and <c>in string</c> that only a string
/// has the name.
/// </summary>
internal static class WrittenNamesReader
{
    /// <summary>The project: <c>hive</c> is in <c>apiary</c> alone, <c>swarm</c> in both schemas.</summary>
    public const string Apiary = """
        CREATE TYPE apiary.weight FROM decimal(9, 2);
        GO
        CREATE TYPE apiary.ids AS TABLE (id int NOT NULL);
        GO
        CREATE XML SCHEMA COLLECTION apiary.notes AS N'<xsd:schema xmlns:xsd="http://www.w3.org/2001/XMLSchema"><xsd:element name="n" type="xsd:string"/></xsd:schema>';
        GO
        CREATE TABLE apiary.hive (id int NOT NULL, n int NULL, doc xml NULL, body text NULL);
        GO
        CREATE TABLE apiary.swarm (id int NOT NULL, n int NULL);
        GO
        CREATE TABLE dbo.swarm (id int NOT NULL, n int NULL);
        GO
        CREATE TABLE dbo.h (id int NOT NULL, n int NULL);
        GO
        CREATE SEQUENCE apiary.tag AS int;
        GO
        CREATE VIEW apiary.strong AS SELECT s.id, s.n FROM apiary.hive AS s;
        GO
        CREATE FUNCTION apiary.price (@n int) RETURNS int AS BEGIN RETURN @n; END;
        GO
        CREATE FUNCTION apiary.near (@n int) RETURNS TABLE AS RETURN (SELECT h.id, h.n FROM apiary.hive AS h WHERE h.id = @n);
        GO
        CREATE PROCEDURE apiary.tidy AS SELECT 1 AS one;
        GO
        CREATE PROCEDURE dbo.sp_tidy AS SELECT 1 AS one;
        GO
        CREATE TRIGGER apiary.hive_audit ON apiary.hive AFTER UPDATE AS RETURN;
        GO
        CREATE TRIGGER guard ON DATABASE FOR DROP_TABLE AS RETURN;
        GO
        CREATE SYNONYM apiary.nest FOR apiary.hive;
        """;

    private static readonly Lazy<DatabaseModel> Shared = new(() => Model(Apiary));

    /// <summary>The model of a script.</summary>
    /// <param name="sql">The script.</param>
    public static DatabaseModel Model(string sql)
    {
        using var dir = new TempDirectory();
        dir.File("schema.sql", sql);
        return SqlScriptFolder.Read(dir.Path).Model;
    }

    /// <summary>The statements of a script, as a body has them.</summary>
    /// <param name="sql">The script.</param>
    public static StatementList Body(string sql)
    {
        var parsed = new TSql170Parser(initialQuotedIdentifiers: true).Parse(new StringReader(sql), out var errors);
        Assert.True(errors.Count == 0, $"{sql}: {string.Join("; ", errors.Select(e => e.Message))}");
        var list = new StatementList();
        foreach (var statement in ((TSqlScript)parsed).Batches.SelectMany(b => b.Statements))
            list.Statements.Add(statement);
        return list;
    }

    /// <summary>What a script's names are, a line for each.</summary>
    /// <param name="sql">The script.</param>
    /// <param name="module">The schema of the module it is in; null for a script of the caller's.</param>
    /// <param name="inTrigger">Whether it is a DML trigger's own text.</param>
    /// <param name="model">The project; the shared one where it is null.</param>
    /// <param name="rows">The closed list; the real one where it is null.</param>
    public static IReadOnlyList<string> Read(string sql, string? module = "apiary", bool inTrigger = false, DatabaseModel? model = null, IReadOnlyDictionary<Type, AccessRow>? rows = null)
    {
        model ??= Shared.Value;
        var found = Found(sql, module, inTrigger, model, rows);
        return [.. found.Names.Select(Line), .. found.Unfollowed.Select(u => $"! {u.Reason} {u.What}")];
    }

    /// <summary>What a script's names are.</summary>
    /// <param name="sql">The script.</param>
    /// <param name="module">The schema of the module it is in; null for a script of the caller's.</param>
    /// <param name="inTrigger">Whether it is a DML trigger's own text.</param>
    /// <param name="model">The project; the shared one where it is null.</param>
    /// <param name="rows">The closed list; the real one where it is null.</param>
    public static WrittenNames Found(string sql, string? module = "apiary", bool inTrigger = false, DatabaseModel? model = null, IReadOnlyDictionary<Type, AccessRow>? rows = null)
    {
        model ??= Shared.Value;
        var place = new NamePlace(new SourceSpan("body.sql", 1, 1, 1000, 1), module is null ? SchemaSearch.Caller : SchemaSearch.Within(module), inTrigger);
        return WrittenNames.In(Body(sql), new NameResolver(model), model, place, rows ?? StatementAccess.All);
    }

    private static string Line(WrittenName name)
    {
        var meaning = name.Meaning;
        var use = name.Use == NameUse.Writes ? $"writes ({name.Operations})" : name.Use.ToString().ToLowerInvariant();
        var objects = string.Join(", ", meaning.Objects.Select(o => o.Name.ToString()).Order(StringComparer.Ordinal));
        var what = meaning.Kind switch
        {
            MeaningKind.Defined => (meaning.OneParts.Count > 0 ? string.Join(", ", meaning.OneParts.Select(o => o.Name)) : objects) + (meaning.IsSure ? "" : "?") + (meaning.Wanted.Count > 0 ? $" or {Wanted(meaning)}" : ""),
            MeaningKind.Missing or MeaningKind.KindNotHeld => $"{name.Text}: {(meaning.Kind == MeaningKind.Missing ? "missing" : "kind not held")}, wants {Wanted(meaning)}",
            MeaningKind.Elsewhere => $"{name.Text}: elsewhere{(objects.Length > 0 ? $", or {objects}" : "")}{(meaning.Wanted.Count > 0 ? $", or {Wanted(meaning)}" : "")}",
            MeaningKind.WholeSchema => $"{name.Text}: whole schema, {objects}",
            MeaningKind.TemporaryTable or MeaningKind.TemporaryProcedure or MeaningKind.Cursor =>
                $"{name.Text}: {(meaning.IsOwn ? "own" : "caller's")} {meaning.Kind}{(meaning.Kind == MeaningKind.Cursor ? $" {meaning.Cursor}" : "")}",
            _ => $"{name.Text}: {meaning.Kind}",
        };
        return $"{use} {what}{(name.AllColumns ? " *" : "")}{(name.Makes ? " made" : "")}{(name.How is { } how ? $" by {how}" : "")}{(meaning.MayBeAny ? " or any" : "")}{(name.IsDynamic ? " dynamic" : "")}{(name.IsString ? " in string" : "")}";
    }

    private static string Wanted(NameMeaning meaning) => string.Join(", ", meaning.Wanted.Select(w => $"{w.Schema ?? "any"}.{w.Name ?? "any"}{(w.Set == WantedSet.Objects ? "" : $" of {w.Set}")}"));
}
