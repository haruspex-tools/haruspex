using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.Tests.Cli;

/// <summary>
/// Every way out haruspex prints is one it takes (decision 0250). For each reason a value may be unknown or null, at each kind of
/// place a value can be, a project is generated, the advice is read from what was printed (the generated comments and
/// <c>haruspex explain</c>), followed as written, and the project generated again: the run must succeed and the reason be gone.
/// The reasons are the enums' own, so one added without a case here fails.
/// </summary>
public partial class AdviceTests
{
    /// <summary>The kinds of place a value can be, each of which the config file treats in its own way.</summary>
    public enum Place
    {
        /// <summary>A field of a procedure's row.</summary>
        Field,

        /// <summary>A field of JSON nested in a procedure's row.</summary>
        Nested,

        /// <summary>A field of the second of two result sets.</summary>
        SecondSet,

        /// <summary>A field of one of the types a value may have.</summary>
        OneOfSeveralTypes,

        /// <summary>A field of a recursive function's type.</summary>
        RecursiveType,

        /// <summary>A field of a query file's row.</summary>
        QueryFile,
    }

    private const string Tables = """
        CREATE SCHEMA kit;
        GO
        CREATE TABLE kit.part (id int NOT NULL PRIMARY KEY, parent int NULL, label nvarchar(40) NULL, spec nvarchar(max) NULL, price decimal(9,2) NOT NULL);
        GO

        """;

    /// <summary>An expression over <c>kit.part AS p</c> that gives a reason, and what the change to the SQL its advice asks for makes of it.</summary>
    /// <param name="Sql">The expression.</param>
    /// <param name="Changed">The expression after the change; null when the advice asks for none, or for one to the source.</param>
    /// <param name="Source">What else the source holds.</param>
    /// <param name="SourceChanged">The same after the change.</param>
    private sealed record Value(string Sql, string? Changed = null, string Source = "", string? SourceChanged = null)
    {
        /// <summary>The value after the change its advice asks for, or null when no change is written here.</summary>
        public Value? Followed => Changed is null && SourceChanged is null ? null : new Value(Changed ?? Sql, null, SourceChanged ?? Source);
    }

    /// <summary>
    /// Each unknown reason a value inside a row can have. None may be text written raw into JSON, which would make the document that holds
    /// it unknown and not the value (decision 0249): <c>+ 0</c> makes a number of one that may.
    /// </summary>
    private static readonly Dictionary<IrUnknownReason, Value> Unknowns = new()
    {
        [IrUnknownReason.UnsupportedExpression] = new("CAST(p.id AS sql_variant)", "p.id"),
        [IrUnknownReason.UnsupportedSource] = new("(SELECT MAX(a.event_time) FROM sys.fn_get_audit_file(N'x', NULL, NULL) AS a) + 0", "p.id"),
        [IrUnknownReason.UnsupportedQuery] = new("(SELECT MAX(w.id) FROM kit.star AS w) + 0", null,
            "CREATE TABLE kit.node (id int NOT NULL) AS NODE;\nGO\nCREATE VIEW kit.star AS SELECT * FROM kit.node AS n;\nGO\n",
            "CREATE TABLE kit.node (id int NOT NULL) AS NODE;\nGO\nCREATE VIEW kit.star AS SELECT n.id FROM kit.node AS n;\nGO\n"),
        [IrUnknownReason.UnsupportedSqlType] = new("(SELECT TOP (1) o.x FROM kit.odd AS o)", null, "CREATE TABLE kit.odd (x sql_variant NOT NULL);\nGO\n", "CREATE TABLE kit.odd (x int NOT NULL);\nGO\n"),
        [IrUnknownReason.UnresolvedTable] = new("(SELECT MAX(g.id) FROM kit.gone AS g) + 0", null, "", "CREATE TABLE kit.gone (id int NOT NULL);\nGO\n"),
        [IrUnknownReason.UnresolvedColumn] = new("p.name + 0", "p.id + 0"),
        [IrUnknownReason.Redefined] = new("(SELECT MAX(c.id) FROM kit.changed AS c) + 0", null,
            "CREATE TABLE kit.changed (id int NOT NULL);\nGO\nALTER TABLE kit.changed ALTER COLUMN id bigint NOT NULL;\nGO\n",
            "CREATE TABLE kit.changed (id bigint NOT NULL);\nGO\n"),
        [IrUnknownReason.JsonShapeUnknown] = new("JSON_QUERY(p.spec)"),
        [IrUnknownReason.SqlcmdVariable] = new("N'$(label)'", "N'left'"),
        [IrUnknownReason.CallerTempTable] = new("(SELECT MAX(t.id) FROM #given AS t) + 0"),
        [IrUnknownReason.Refused] = new("(SELECT MAX(w.id) FROM kit.pair AS w) + 0", null,
            "CREATE VIEW kit.pair AS SELECT q.id AS id, q.id AS id FROM kit.part AS q;\nGO\n",
            "CREATE VIEW kit.pair AS SELECT q.id AS id, q.id AS other FROM kit.part AS q;\nGO\n"),
    };

    /// <summary>Why no field has the reason alone, for each unknown reason without an entry in <see cref="Unknowns"/>.</summary>
    private static readonly Dictionary<IrUnknownReason, string> NoField = new()
    {
        [IrUnknownReason.UnsupportedStatement] = "A statement makes a procedure's results unknown, or a variable or a temporary table whose fields Procedures holds.",
        [IrUnknownReason.ExternalCode] = "What outside code makes unknown is a procedure's results; a CLR function's value has its declared type.",
        [IrUnknownReason.UnnamedColumn] = "A name is the SQL's to give, so no entry is offered: Nothing_is_offered_that_no_entry_can_give holds it.",
        [IrUnknownReason.DuplicateColumn] = "A name is the SQL's to give, so no entry is offered: Nothing_is_offered_that_no_entry_can_give holds it.",
        [IrUnknownReason.UnresolvedRecursion] = "It is a set of functions or procedures that reached no fixed point, which Procedures holds.",
        [IrUnknownReason.VaryingResults] = "It is of a procedure's result sets.",
        [IrUnknownReason.DynamicSql] = "It is of a call's results; a temporary table it fills is Procedures'.",
        [IrUnknownReason.ProcedureVariable] = "It is of a call's results.",
        [IrUnknownReason.SystemProcedure] = "It is of a call's results.",
        [IrUnknownReason.MissingProcedure] = "It is of a call's results.",
        [IrUnknownReason.AmbiguousProcedure] = "It is of a call's results.",
        [IrUnknownReason.TriggerResults] = "It is of a statement's result sets.",
        [IrUnknownReason.HiddenColumn] = "It is of a statement's result sets.",
        [IrUnknownReason.EncryptedDefinition] = "It is of a module whose text a package lacks, which no script can show.",
        [IrUnknownReason.UndecidedParameter] = "It is of a query file's parameter: A_parameter_s_type_declared_in_its_query_file_decides_it holds it.",
    };

    /// <summary>The unknown reasons a place can't show, and why.</summary>
    private static readonly Dictionary<(Place, IrUnknownReason), string> NotThere = new()
    {
        [(Place.RecursiveType, IrUnknownReason.CallerTempTable)] = "A function can't read a temporary table.",
    };

    /// <summary>What a null's advice asks for, by the words of each alternative, as a change to the expression.</summary>
    private static readonly Dictionary<string, Func<Value, string>> NullChanges = new()
    {
        ["use COUNT_BIG"] = v => v.Changed!,
        ["give the CASE an ELSE"] = v => v.Changed!,
        ["give LAG or LEAD a default"] = v => v.Changed!,
        ["wrap it in COALESCE or ISNULL"] = v => $"COALESCE({v.Sql}, 0)",
    };

    /// <summary>Each null rule whose advice a run prints, over a value that has it and no other.</summary>
    private static readonly Dictionary<IrNullRule, Value> Nulls = new()
    {
        [IrNullRule.NullableColumn] = new("p.label"),
        [IrNullRule.UnmatchedRow] = new("(SELECT TOP (1) r.id FROM (SELECT 1 AS one) AS o LEFT JOIN kit.part AS r ON r.id = p.id ORDER BY o.one)"),
        [IrNullRule.UnmatchedLateralRow] = new("(SELECT TOP (1) r.id FROM (SELECT 1 AS one) AS o OUTER APPLY (SELECT q.id FROM kit.part AS q WHERE q.id = p.id) AS r ORDER BY o.one)"),
        [IrNullRule.EmptySubquery] = new("(SELECT q.id FROM kit.part AS q WHERE q.id = p.id)"),
        [IrNullRule.EmptyAggregate] = new("(SELECT MAX(q.id) FROM kit.part AS q)"),
        [IrNullRule.FunctionResult] = new("kit.worth(p.id)", null, "CREATE FUNCTION kit.worth (@id int) RETURNS int WITH ENCRYPTION AS BEGIN DECLARE @n int; SELECT @n = q.id FROM kit.part AS q WHERE q.id = @id; RETURN @n; END;\nGO\n"),
        [IrNullRule.CountOverflow] = new("(SELECT COUNT(*) FROM kit.part AS q)", "(SELECT COUNT_BIG(*) FROM kit.part AS q)"),
        [IrNullRule.ArithmeticOverflow] = new("p.id + 1"),
        [IrNullRule.DomainError] = new("SQRT(p.price)"),
        [IrNullRule.PrecisionLoss] = new("CAST(p.price AS decimal(9,1))"),
        [IrNullRule.NoBranchMatched] = new("CASE WHEN p.id > 3 THEN 1 END", "CASE WHEN p.id > 3 THEN 1 ELSE 0 END"),
        [IrNullRule.WindowEdge] = new("LAG(p.id) OVER (ORDER BY p.id)", "LAG(p.id, 1, 0) OVER (ORDER BY p.id)"),
    };

    /// <summary>Null rules that need another form than an expression in every place, and where they are held.</summary>
    private static readonly Dictionary<IrNullRule, string> NoNullValue = new()
    {
        [IrNullRule.Variable] = "It is a variable's, which only a body has: A_variable_s_null_is_declared_away holds it.",
    };

    public static TheoryData<Place, IrUnknownReason> EveryUnknown { get; } =
        [.. Enum.GetValues<Place>().SelectMany(p => Enum.GetValues<IrUnknownReason>().Where(Unknowns.ContainsKey).Where(r => !NotThere.ContainsKey((p, r))).Select(r => (p, r)))];

    public static TheoryData<Place, IrNullRule> EveryNull { get; } =
        [.. Enum.GetValues<Place>().SelectMany(p => Enum.GetValues<IrNullRule>().Where(Nulls.ContainsKey).Select(r => (p, r)))];

    [Fact]
    public void Every_reason_has_a_value_that_shows_it_or_says_why_none_does()
    {
        Assert.All(Enum.GetValues<IrUnknownReason>(), r => Assert.True(Unknowns.ContainsKey(r) ^ NoField.ContainsKey(r), $"{r} needs a value in Unknowns, or a line in NoField."));
        Assert.All(Enum.GetValues<IrUnknownReason>(), r => Assert.True(Procedures.ContainsKey(r) ^ NoResults.ContainsKey(r), $"{r} needs a body in Procedures, or a line in NoResults."));

        // A null rule prints advice where its page has the section, and then it is followed here.
        var advised = Enum.GetValues<IrNullRule>().Where(r => File.ReadAllText(Page(IrWireNames.Of(r))).Contains("\nTo change it, ", StringComparison.Ordinal));
        Assert.Equal(advised.Order(), Nulls.Keys.Concat(NoNullValue.Keys).Order());
    }

    [Theory]
    [MemberData(nameof(EveryUnknown))]
    public void Each_way_out_of_an_unknown_value_is_taken_where_it_is_printed(Place place, IrUnknownReason reason)
    {
        var value = Unknowns[reason];
        using var folder = new TempDirectory();
        Write(folder, place, value);
        var target = Generated(folder, f => f.Type is IrUnknownType u && u.Reason == reason);
        Assert.Equal(At(place), target.Path);
        var ways = Printed(folder, target);

        // The change to the SQL is advised wherever there is one, and an entry wherever the config file can name the value or what holds it.
        Assert.Equal(value.Followed is not null || reason == IrUnknownReason.CallerTempTable, ways.Any(w => w.Entry is null));
        Assert.Equal(place != Place.QueryFile && reason != IrUnknownReason.Refused, ways.Any(w => w.Entry is not null));
        foreach (var way in ways)
        {
            if (way.Entry is { } entry)
            {
                Write(folder, place, value, Entry(entry, """ "type": "Known", "import": "./known" """));
            }
            else
            {
                Assert.True(value.Followed is not null || reason == IrUnknownReason.CallerTempTable, $"Nothing here follows the advice: {way.Text}");
                Write(folder, place, value.Followed ?? value, before: value.Followed is null ? "CREATE TABLE #given (id int NOT NULL);\n" : "");
            }

            var after = Rerun(folder, way.Text);
            Assert.DoesNotContain(after.Unknowns, u => u.Reason == reason);
            Write(folder, place, value);
        }
    }

    [Theory]
    [MemberData(nameof(EveryNull))]
    public void Each_way_out_of_a_null_is_taken_where_it_is_printed(Place place, IrNullRule rule)
    {
        var value = Nulls[rule];
        using var folder = new TempDirectory();
        Write(folder, place, value);
        bool Has(IrField field) => field.Name == "v" && field.NullableBecause.Any(r => r.Rule == rule);
        var target = Generated(folder, Has);
        Assert.Equal(At(place), target.Path);

        var ways = Printed(folder, target);

        foreach (var way in ways)
        {
            foreach (var (settings, changed) in Alternatives(way, value))
            {
                Write(folder, place, changed is null ? value : value with { Sql = changed }, settings);
                var after = Rerun(folder, way.Text);
                Assert.DoesNotContain(after.Types.Values.SelectMany(t => t.Fields), Has);
                Write(folder, place, value);
            }
        }

        // Only the first three places take the claim that a value is never null.
        Assert.Equal(place is Place.Field or Place.Nested or Place.SecondSet || !DataDecides(rule), ways.Count > 0);
    }

    private static bool DataDecides(IrNullRule rule) => rule is IrNullRule.NullableColumn or IrNullRule.UnmatchedRow or IrNullRule.UnmatchedLateralRow
        or IrNullRule.EmptySubquery or IrNullRule.EmptyAggregate or IrNullRule.FunctionResult;

    /// <summary>Each alternative of a null's way out: the settings it writes, or the expression it makes.</summary>
    private static IEnumerable<(string Settings, string? Changed)> Alternatives(Way way, Value value)
    {
        if (way.Entry is { } entry)
        {
            yield return (Entry(entry, """ "nullable": false """), null);
            yield break;
        }

        foreach (var part in way.Text.Split(", or "))
        {
            if (Session().Match(part) is { Success: true } session)
            {
                foreach (var option in session.Groups["options"].Value.Split(" or "))
                {
                    var setting = option switch { "ANSI_WARNINGS" => "ansiWarnings", "ARITHABORT" => "arithAbort", "NUMERIC_ROUNDABORT" => "numericRoundAbort", _ => throw new Xunit.Sdk.XunitException($"No setting is known for {option}.") };
                    yield return ($$""", "session": { "{{setting}}": {{(session.Groups["on"].Value == "on" ? "true" : "false")}} }""", null);
                }
            }
            else
            {
                Assert.True(NullChanges.TryGetValue(part, out var change), $"Nothing here follows the advice: {part}");
                yield return ("", change(value));
            }
        }
    }

    // ---- what a procedure returns -------------------------------------------------------------------

    /// <summary>A procedure whose result sets can't be listed, for each reason.</summary>
    /// <param name="Body">Its body.</param>
    /// <param name="Changed">Its body after the change to the SQL the advice asks for.</param>
    /// <param name="Source">What else the source holds.</param>
    /// <param name="SourceChanged">The same after the change.</param>
    private sealed record Results(string Body, string? Changed = null, string Source = "", string? SourceChanged = null);

    private const string Log = "CREATE TABLE kit.log (id int NOT NULL);\nGO\n";

    private static string Returning(string value) => $"SELECT {value} AS v FROM kit.part AS p FOR JSON PATH;";

    /// <summary>A procedure that returns JSON of one value, and what the change its advice asks for makes of it.</summary>
    private static Results InJson(string value, string? changed, Value? source = null) =>
        new(Returning(value), changed is null ? null : Returning(changed), source?.Source ?? "", source?.SourceChanged);

    private static readonly Dictionary<IrUnknownReason, Results> Procedures = new()
    {
        [IrUnknownReason.UnsupportedStatement] = new("CREATE SEQUENCE kit.numbers; SELECT p.id FROM kit.part AS p;", "SELECT p.id FROM kit.part AS p;"),
        [IrUnknownReason.VaryingResults] = new("DECLARE @i int = 0; WHILE @i < 2 BEGIN SELECT @i AS i; SET @i += 1; END;", "SELECT 0 AS i; SELECT 1 AS i;"),
        [IrUnknownReason.DynamicSql] = new("DECLARE @s nvarchar(100) = N'SELECT 1 AS n'; EXEC (@s);"),
        [IrUnknownReason.ProcedureVariable] = new("DECLARE @p nvarchar(100) = N'kit.other'; EXEC @p;"),
        [IrUnknownReason.SystemProcedure] = new("EXEC sp_who;"),
        [IrUnknownReason.MissingProcedure] = new("EXEC kit.nowhere;"),
        [IrUnknownReason.TriggerResults] = new("INSERT INTO kit.log (id) VALUES (1);", null,
            Log + "CREATE TRIGGER kit.say ON kit.log AFTER INSERT AS SELECT i.id FROM inserted AS i;\nGO\n",
            Log + "CREATE TRIGGER kit.say ON kit.log AFTER INSERT AS RETURN;\nGO\n"),
        [IrUnknownReason.HiddenColumn] = new(
            "DECLARE c CURSOR LOCAL STATIC FOR SELECT p.id FROM kit.part AS p; OPEN c; FETCH NEXT FROM c;",
            "DECLARE @id int; DECLARE c CURSOR LOCAL STATIC FOR SELECT p.id FROM kit.part AS p; OPEN c; FETCH NEXT FROM c INTO @id; SELECT @id AS id;"),
        [IrUnknownReason.ExternalCode] = new("EXEC kit.outside;", null, "CREATE PROCEDURE kit.outside AS EXTERNAL NAME asm.[Kit.Code].Run;\nGO\n"),
        [IrUnknownReason.Redefined] = new("EXEC kit.other;", null,
            "CREATE PROCEDURE kit.other AS SELECT 1 AS n;\nGO\nIF @@SERVERNAME = N'x' DROP PROCEDURE kit.other;\nGO\nCREATE PROCEDURE kit.other AS SELECT 2 AS n;\nGO\n",
            "CREATE PROCEDURE kit.other AS SELECT 1 AS n;\nGO\n"),
        [IrUnknownReason.UnresolvedRecursion] = new("IF @@NESTLEVEL < 3 EXEC kit.probe; SELECT 1 AS n;", "SELECT 1 AS n;"),
        [IrUnknownReason.Refused] = new("SELECT (SELECT p.id + 0 FROM kit.part AS p FOR JSON PATH) AS j;", "SELECT (SELECT p.id + 0 AS n FROM kit.part AS p FOR JSON PATH) AS j;"),

        // One value that may be text written raw into the JSON a statement returns makes the whole result set unknown (decision 0249).
        [IrUnknownReason.UnsupportedExpression] = InJson("CAST(JSON_QUERY(p.spec) AS sql_variant)", "JSON_QUERY(p.spec)"),
        [IrUnknownReason.UnsupportedSource] = InJson("(SELECT MAX(a.event_time) FROM sys.fn_get_audit_file(N'x', NULL, NULL) AS a)", "p.id"),
        [IrUnknownReason.UnsupportedQuery] = InJson("(SELECT MAX(w.id) FROM kit.star AS w)", null, Unknowns[IrUnknownReason.UnsupportedQuery]),
        [IrUnknownReason.UnsupportedSqlType] = InJson("(SELECT TOP (1) CASE WHEN p.id = 1 THEN o.x ELSE JSON_QUERY(p.spec) END FROM kit.odd AS o)", null,
            new("", null, "CREATE TABLE kit.odd (x sql_variant NOT NULL);\nGO\n", "CREATE TABLE kit.odd (x json NOT NULL);\nGO\n")),
        [IrUnknownReason.UnresolvedTable] = InJson("(SELECT MAX(g.id) FROM kit.gone AS g)", null, Unknowns[IrUnknownReason.UnresolvedTable]),
        [IrUnknownReason.UnresolvedColumn] = InJson("p.name", "p.label"),
        [IrUnknownReason.DuplicateColumn] = InJson("ISNULL(JSON_OBJECT('a': 1, 'a': 2), 'abc')", "ISNULL(JSON_OBJECT('a': 1, 'b': 2), 'abc')"),
        [IrUnknownReason.JsonShapeUnknown] = InJson("ISNULL(JSON_QUERY(p.spec), 'abc')", null),
        [IrUnknownReason.CallerTempTable] = new(Returning("(SELECT MAX(t.id) FROM #given AS t)"), "CREATE TABLE #given (id int NOT NULL); " + Returning("(SELECT MAX(t.id) FROM #given AS t)")),
        [IrUnknownReason.SqlcmdVariable] = InJson("ISNULL(JSON_OBJECT('$(k)': 1), 'abc')", "ISNULL(JSON_OBJECT('k': 1), 'abc')"),
    };

    private static readonly Dictionary<IrUnknownReason, string> NoResults = new()
    {
        [IrUnknownReason.UnnamedColumn] = "It is of a value.",
        [IrUnknownReason.AmbiguousProcedure] = "A procedure's unqualified call is its own schema's or dbo's; a query file's, which takes no declaration, may be any's.",
        [IrUnknownReason.EncryptedDefinition] = "Only a package shows it, which no script here is; it takes the declaration each other takes.",
        [IrUnknownReason.UndecidedParameter] = "It is of a query file's parameter.",
    };

    public static TheoryData<IrUnknownReason> EveryResults { get; } = [.. Procedures.Keys];

    [Theory]
    [MemberData(nameof(EveryResults))]
    public void Each_way_out_of_a_procedure_s_unknown_results_is_taken(IrUnknownReason reason)
    {
        var results = Procedures[reason];
        using var folder = new TempDirectory();
        WriteProcedure(folder, results.Body, results.Source);
        var before = Rerun(folder, "nothing changed");
        Assert.Contains(before.Unknowns, u => u is { Object: "kit.probe", Path: "results" } && u.Reason == reason);

        var ways = Printed(folder, ("kit.probe", null));

        Assert.NotEmpty(ways);
        Assert.Equal(reason is not (IrUnknownReason.VaryingResults or IrUnknownReason.Refused), ways.Any(w => w.Entry is not null));
        foreach (var way in ways)
        {
            if (way.Entry is { } entry)
            {
                WriteProcedure(folder, results.Body, results.Source, Entry(entry, "\"none\""));
            }
            else
            {
                Assert.True(results.Changed is not null || results.SourceChanged is not null, $"Nothing here follows the advice: {way.Text}");
                WriteProcedure(folder, results.Changed ?? results.Body, results.SourceChanged ?? results.Source);
            }

            var after = Rerun(folder, way.Text);
            Assert.DoesNotContain(after.Unknowns, u => u is { Object: "kit.probe", Path: "results" });
        }
    }

    // ---- the reasons that need a form of their own --------------------------------------------------

    [Fact]
    public void A_variable_s_null_is_declared_away()
    {
        using var folder = new TempDirectory();
        const string Body = "DECLARE @a int; SELECT @a = p.id FROM kit.part AS p WHERE p.id = 1; SELECT @a AS v;";
        WriteProcedure(folder, Body, "");
        static bool Has(IrField field) => field.NullableBecause.Any(r => r.Rule == IrNullRule.Variable);
        var way = Assert.Single(Printed(folder, Generated(folder, Has)));

        WriteProcedure(folder, Body, "", Entry(way.Entry!, """ "nullable": false """));

        Assert.DoesNotContain(Rerun(folder, way.Text).Types.Values.SelectMany(t => t.Fields), Has);
    }

    [Fact]
    public void A_parameter_s_type_declared_in_its_query_file_decides_it()
    {
        using var folder = new TempDirectory();
        WriteQuery(folder, "SELECT @x AS v;");
        var way = Assert.Single(Printed(folder, Generated(folder, f => f.Type is IrUnknownType { Reason: IrUnknownReason.UndecidedParameter })));
        Assert.Equal("declare the parameter's type in the query file (-- @param)", way.Text);

        WriteQuery(folder, "-- @param @x int\nSELECT @x AS v;");

        Assert.Empty(Rerun(folder, way.Text).Unknowns);
    }

    [Theory]
    [InlineData("SELECT p.label COLLATE Latin1_General_BIN2 FROM kit.part AS p FOR JSON PATH;", IrUnknownReason.UnnamedColumn, "SELECT p.label COLLATE Latin1_General_BIN2 AS n FROM kit.part AS p FOR JSON PATH;")]
    [InlineData("SELECT p.id AS v, p.label AS v FROM kit.part AS p;", IrUnknownReason.DuplicateColumn, "SELECT p.id AS v, p.label AS w FROM kit.part AS p;")]
    public void Nothing_is_offered_that_no_entry_can_give(string body, IrUnknownReason reason, string changed)
    {
        using var folder = new TempDirectory();
        WriteProcedure(folder, body, "");
        Assert.Contains(Rerun(folder, "nothing changed").Unknowns, u => u.Reason == reason);

        Assert.All(Printed(folder, ("kit.probe", null)), way => Assert.Null(way.Entry));

        WriteProcedure(folder, changed, "");
        Assert.DoesNotContain(Rerun(folder, "the column named").Unknowns, u => u.Reason == reason);
    }

    [Theory]
    [InlineData("kit.probe", "kit.probe")]
    [InlineData("kit.pro*be", "kit.[pro*be]")]
    [InlineData("k?t.[a.*]]b].x", "[k?t].[a.*]]b].x")]
    [InlineData("[a.b].***", "[a.b].[***]")]
    [InlineData("[].x", "[].x")]
    [InlineData("[a]].b*].c?", "[a]].b*].[c?]")]
    public void A_name_a_pattern_could_be_read_in_is_in_brackets_in_its_entry(string procedure, string key) =>
        Assert.Equal(key, IrConfigEntry.Key(procedure));

    [Fact]
    public void An_unknown_of_a_query_file_that_is_no_field_is_told_of_no_entry()
    {
        using var folder = new TempDirectory();
        WriteQuery(folder, "SELECT JSON_ARRAY(JSON_QUERY(p.spec)) AS v FROM kit.part AS p;");
        var document = Rerun(folder, "nothing changed");
        Assert.Equal("results[0][].v<json>[]", Assert.Single(document.Unknowns).Path);

        Assert.All(Printed(folder, ("queries/probe.sql", null)), way => Assert.Null(way.Entry));
        Assert.All(IrWaysOut.Of(document, document.Unknowns[0]), way => Assert.Null(way.Entry));
    }

    /// <summary>A temporary table filled by a call that isn't followed, read inside one of several types.</summary>
    private const string InsideOneOfSeveralTypes = """
        DECLARE @s nvarchar(100) = N'SELECT q.id, q.label FROM kit.part AS q', @n nvarchar(40);
        CREATE TABLE #t (id int NOT NULL, label nvarchar(40) NOT NULL);
        INSERT INTO #t (id, label) EXEC (@s);
        SELECT @n = MAX(CAST(t.label AS nvarchar(40))) FROM #t AS t;
        SELECT CASE WHEN @@SPID = 1 THEN JSON_QUERY((SELECT {0} FOR JSON PATH)) ELSE JSON_QUERY((SELECT q.id FROM kit.part AS q FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)) END AS u;
        """;

    [Fact]
    public void A_value_a_call_leaves_unknown_inside_one_of_several_types_is_typed_by_the_whole_value_the_warning_names()
    {
        using var folder = new TempDirectory();
        var body = InsideOneOfSeveralTypes.Replace("{0}", "t.label + N'' AS label FROM #t AS t", StringComparison.Ordinal);
        WriteProcedure(folder, body, "");
        var (_, _, warning) = Run(folder, "generate");
        const string Said = "No path reaches inside a value of several types: to type it, override the whole value, \"[].u<json>\", under \"paths\" with \"type\" and \"import\".";
        Assert.Contains(Said, warning, StringComparison.Ordinal);

        WriteProcedure(folder, body, "", Entry("procedures[\"kit.probe\"].paths[\"[].u<json>\"]", """ "type": "Known", "import": "./known" """));

        Assert.DoesNotContain(Rerun(folder, Said).Unknowns, u => u.Path.StartsWith("results[0][].u", StringComparison.Ordinal));
    }

    [Fact]
    public void A_null_a_call_leaves_inside_one_of_several_types_is_told_of_no_path()
    {
        using var folder = new TempDirectory();
        WriteProcedure(folder, InsideOneOfSeveralTypes.Replace("{0}", "@n AS n, q.id FROM kit.part AS q", StringComparison.Ordinal), "");

        var (_, _, warning) = Run(folder, "generate");

        Assert.Contains("HAR4205: kit.probe: results[0][].u<json>[].n: Its type is known", warning, StringComparison.Ordinal);
        Assert.Contains("which no path reaches, so only a change to the SQL settles it.", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("\"nullable\"", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_in_a_recursive_function_s_type_is_counted_until_every_value_that_holds_it_is_typed()
    {
        using var folder = new TempDirectory();
        const string Source = "CREATE FUNCTION kit.tree (@parent int) RETURNS nvarchar(max) AS BEGIN RETURN (SELECT p.id, JSON_QUERY(p.spec) AS v, JSON_QUERY(kit.tree(p.id)) AS kids FROM kit.part AS p WHERE p.parent = @parent FOR JSON PATH); END;\nGO\n";
        const string Body = "SELECT JSON_QUERY(kit.tree(1)) AS a, JSON_QUERY(kit.tree(2)) AS b;";
        static string Typed(params string[] paths) =>
            $$""", "procedures": { "kit.probe": { "paths": { {{string.Join(", ", paths.Select(p => $$""" "{{p}}": { "type": "Known", "import": "./known" } """))}} } } }""";

        WriteProcedure(folder, Body, Source, Typed("[].a"));
        Assert.Equal("<kit.tree>.v", Assert.Single(Rerun(folder, "one typed").Unknowns).Path);

        WriteProcedure(folder, Body, Source, Typed("[].a", "[].b"));
        Assert.Empty(Rerun(folder, "both typed").Unknowns);
    }

    [Fact]
    public void A_procedure_whose_results_are_declared_is_told_of_no_path()
    {
        // "paths" can't be used with "results" (HAR3014).
        using var folder = new TempDirectory();
        WriteProcedure(folder, Procedures[IrUnknownReason.DynamicSql].Body, "", """, "procedures": { "kit.probe": { "results": { "rowset": { "type": "object", "properties": { "n": { "type": ["integer", "null"] } }, "required": ["n"] } }, "why": "read" } }""");

        var document = Rerun(folder, "declared");

        Assert.All(document.Types, t => Assert.All(t.Value.Fields, f => Assert.All(IrWaysOut.Of(document, t.Key, f), way => Assert.Null(way.Entry))));
    }

    // ---- every fixture ------------------------------------------------------------------------------

    [Fact]
    public void Each_reason_s_page_and_its_diagnostic_s_page_give_the_change_haruspex_prints()
    {
        foreach (var reason in Enum.GetValues<IrUnknownReason>().Where(r => IrWaysOut.SqlChange(r) is not null))
        {
            var change = IrWaysOut.SqlChange(reason);
            Assert.Contains("To change it, " + change, File.ReadAllText(Page(IrWireNames.Of(reason))).Replace("`", "", StringComparison.Ordinal), StringComparison.Ordinal);
        }

        foreach (var reason in Procedures.Keys.Where(r => !IrWaysOut.NotDeclared(r)))
            Assert.Contains("declare the results", File.ReadAllText(Page(IrWireNames.Of(reason))), StringComparison.Ordinal);

        foreach (var reason in Enum.GetValues<IrUnknownReason>().Where(IrWaysOut.NotDeclared))
            Assert.DoesNotContain("declare the results", File.ReadAllText(Page(IrWireNames.Of(reason))), StringComparison.Ordinal);
    }

    private static string Page(string code) => Path.Combine(RepositoryPaths.Root, "docs", "reasons", code + ".md");

    // ---- following ----------------------------------------------------------------------------------

    /// <summary>One way out as it was printed: its words, and the config file's entry under it.</summary>
    private sealed record Way(string Text, string? Entry);

    /// <summary>What <c>explain</c> calls the value in each place, which shows that the place is the one meant.</summary>
    private static string At(Place place) => place switch
    {
        Place.Nested => "j<json>[].v",
        Place.SecondSet => "#2.v",
        Place.OneOfSeveralTypes => "u<json>[].v",
        _ => "v",
    };

    /// <summary>The project with the value in the place, and what else the config file says.</summary>
    private static void Write(TempDirectory folder, Place place, Value value, string settings = "", string before = "")
    {
        var row = $"SELECT p.id, {value.Sql} AS v FROM kit.part AS p";
        if (place == Place.QueryFile)
        {
            WriteQuery(folder, before + row + ";", value.Source, settings);
            return;
        }

        var (body, source) = place switch
        {
            Place.Field => (row + ";", ""),
            Place.Nested => ($"SELECT ({row} FOR JSON PATH) AS j;", ""),
            Place.SecondSet => ($"SELECT 1 AS n; {row};", ""),
            Place.OneOfSeveralTypes => ($"SELECT CASE WHEN @@SPID = 1 THEN JSON_QUERY(({row} FOR JSON PATH)) ELSE JSON_QUERY((SELECT q.id FROM kit.part AS q FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)) END AS u;", ""),
            Place.RecursiveType => ("SELECT JSON_QUERY(kit.tree(1)) AS t;",
                $"CREATE FUNCTION kit.tree (@parent int) RETURNS nvarchar(max) AS BEGIN RETURN (SELECT p.id, {value.Sql} AS v, JSON_QUERY(kit.tree(p.id)) AS kids FROM kit.part AS p WHERE p.parent = @parent FOR JSON PATH); END;\nGO\n"),
            _ => throw new ArgumentOutOfRangeException(nameof(place), place, null),
        };
        WriteProcedure(folder, before + body, value.Source + source, settings);
    }

    private static void WriteProcedure(TempDirectory folder, string body, string source, string settings = "")
    {
        folder.File("db/schema.sql", Tables + source);
        folder.File("db/probe.sql", $"CREATE PROCEDURE kit.probe AS\nBEGIN\n{body}\nEND;\n");
        folder.File("haruspex.json", $$"""{ "source": "db", "out": "out", "schemas": { "kit": { "include": ["probe"] } }{{settings}} }""");
    }

    private static void WriteQuery(TempDirectory folder, string text, string source = "", string settings = "")
    {
        folder.File("db/schema.sql", Tables + source);
        folder.File("queries/probe.sql", text + "\n");
        folder.File("haruspex.json", $$"""{ "source": "db", "out": "out", "queries": ["queries/*.sql"]{{settings}} }""");
    }

    /// <summary>The config file's entry at a printed place, with what the advice says to write there.</summary>
    private static string Entry(string place, string setting)
    {
        var at = Printing().Match(place);
        Assert.True(at.Success, $"The entry's place can't be read: {place}");
        return at.Groups["path"].Success
            ? $$""", "procedures": { {{at.Groups["procedure"].Value}}: { "paths": { {{at.Groups["path"].Value}}: { {{setting}}, "why": "the data says so" } } } }"""
            : $$""", "procedures": { {{at.Groups["procedure"].Value}}: { "results": {{setting}}, "why": "it returns none" } }""";
    }

    /// <summary>The field the project was written to show, as <c>explain</c> names it.</summary>
    private static (string Target, string? Path) Generated(TempDirectory folder, Func<IrField, bool> shows)
    {
        var document = Rerun(folder, "nothing changed");
        var (type, field) = document.Types.SelectMany(t => t.Value.Fields.Select(f => (t.Key, f))).FirstOrDefault(p => shows(p.f));
        Assert.True(field is not null, "The value doesn't show its reason in this place: " + string.Join("; ", document.Unknowns.Select(u => $"{u.Path} {u.Reason}: {u.Detail}")));
        return IrFieldPlaces.Of(document, type, field);
    }

    /// <summary>The project generated, without an error and without a warning of an entry that does nothing or is refused.</summary>
    private static IrDocument Rerun(TempDirectory folder, string followed)
    {
        var (exitCode, _, error) = Run(folder, "generate");
        Assert.True(exitCode == 0, $"After following \"{followed}\": {error}");
        Assert.DoesNotMatch("HAR41[0-9][0-9]|HAR420[123]", error);
        return IrJsonReader.Read(File.ReadAllText(Path.Combine(folder.Path, "out", HaruspexCli.IrFileName)));
    }

    /// <summary>
    /// What <c>explain</c> prints as ways out of a field or of an object's results, with the comments' own: every line of advice in the
    /// generated module about it must be made of the same ones.
    /// </summary>
    private static List<Way> Printed(TempDirectory folder, (string Target, string? Path) target)
    {
        var (exitCode, output, error) = Run(folder, target.Path is null ? ["explain", target.Target] : ["explain", target.Target, target.Path]);
        Assert.True(exitCode == 0, error);
        var ways = new List<Way>();
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r').Trim()).ToList();
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].StartsWith("to change it: ", StringComparison.Ordinal))
                ways.Add(new Way(lines[i]["to change it: ".Length..], lines[i + 1].StartsWith("in haruspex.json: ", StringComparison.Ordinal) ? lines[i + 1]["in haruspex.json: ".Length..] : null));
        }

        var explained = target.Path is null ? $"Why: haruspex explain {target.Target}" : $"Why: haruspex explain {IrFieldPlaces.ShellWord(target.Target)} {IrFieldPlaces.ShellWord(target.Path)}";
        foreach (var module in Directory.GetFiles(Path.Combine(folder.Path, "out"), "*.ts"))
        {
            foreach (var comment in Comments().Matches(File.ReadAllText(module)).Select(m => m.Value.Replace("\\@", "@", StringComparison.Ordinal)).Where(c => c.Split('\n').Any(l => l.TrimStart(' ', '*') == explained)))
            {
                var advised = comment.Split('\n').Where(l => l.Contains("To change it: ", StringComparison.Ordinal))
                    .SelectMany(l => l[(l.IndexOf("To change it: ", StringComparison.Ordinal) + "To change it: ".Length)..].TrimEnd('.').Split(". Or "));
                Assert.Equal(ways.Select(w => w.Text).Order(StringComparer.Ordinal), advised.Order(StringComparer.Ordinal));
            }
        }

        return ways;
    }

    private static (int ExitCode, string Output, string Error) Run(TempDirectory folder, params string[] args)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exitCode = HaruspexCli.Run(args, output, error, folder.Path);
        return (exitCode, output.ToString(), error.ToString());
    }

    [GeneratedRegex("""^procedures\[(?<procedure>"(?:[^"\\]|\\.)*")\](?:\.results|\.paths\[(?<path>"(?:[^"\\]|\\.)*")\])$""")]
    private static partial Regex Printing();

    [GeneratedRegex("""^declare the callers' (?<options>.+) (?<on>on|off) in the config file's "session"$""")]
    private static partial Regex Session();

    [GeneratedRegex(@"/\*\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comments();
}
