using System.Collections;
using System.Reflection;
using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A table-valued function read once for calls whose arguments differ only in the places they name (<see cref="PlaceNames"/>) gives each call what a reading made for it alone does, with its own places, in what the call
/// returns and in the warnings and unknowns its reading records.
/// </summary>
public class SharedReadingTests
{
    private const string Plant = "CREATE TABLE dbo.plant (id int NOT NULL PRIMARY KEY, height int NULL, name nvarchar(40) NULL);\nGO\n";

    /// <summary>What haruspex infers of a script, every call of a function read both ways and held to be the same.</summary>
    private static (IrDocument Document, IReadOnlyList<Diagnostic> Warnings, int Calls) Read(string sql, string include = "*.*")
    {
        var calls = 0;
        Summaries.Twice.Value = both =>
        {
            calls++;
            Same(both);
        };
        try
        {
            var inferred = InferProcedure.Inferred(include, ("a.sql", sql));
            return (inferred.Expected(), inferred.Diagnostics, calls);
        }
        finally
        {
            Summaries.Twice.Value = null;
        }
    }

    internal static void Same(Summaries.ReadTwice both)
    {
        Assert.Equal(both.Alone.Rows, both.Shared.Rows);
        Assert.Equal(Fields(both.Alone.Rows), Fields(both.Shared.Rows));
        Assert.Equal(both.Alone.Records.Warnings, both.Shared.Records.Warnings);
        Assert.Equal(both.Alone.Records.Assigned, both.Shared.Records.Assigned);
    }

    private static List<FieldFacts> Fields(LocalRelationValues rows)
    {
        var found = new List<FieldFacts>();
        Places.AsTheyAre(f => found.Add(FieldFacts.Of(f))).Of(rows);
        return found;
    }

    [Theory]
    [MemberData(nameof(FixtureNames))]
    public void Every_call_in_a_fixture_reads_the_same_shared_and_alone(string fixture)
    {
        Summaries.Twice.Value = Same;
        try
        {
            var project = SqlProject.Load(Fixture.Named(fixture).Database);
            Assert.NotNull(project.Infer(project.Procedures, new HaruspexConfig { File = "haruspex.json", Directory = "/work" }));
        }
        finally
        {
            Summaries.Twice.Value = null;
        }
    }

    public static TheoryData<string> FixtureNames { get; } = [.. Fixture.All.Select(f => f.Name)];

    [Theory]
    [InlineData("h1")]
    [InlineData("h2")]
    public void An_argument_from_another_functions_body_is_compared_with_what_the_body_reads_there(string given)
    {
        // f may read the same text from h1 as its argument holds, which is one text only where the argument came from h1 as well.
        const string Text = "SELECT N'\"a\":' + CAST(p.id AS nvarchar(max)) AS a FROM dbo.plant AS p WHERE p.id = 1;\nGO\n";
        var (_, _, calls) = Read($$"""
            {{Plant}}CREATE FUNCTION dbo.h1() RETURNS TABLE AS RETURN {{Text}}CREATE FUNCTION dbo.h2() RETURNS TABLE AS RETURN {{Text}}CREATE FUNCTION dbo.f(@j nvarchar(max)) RETURNS @r TABLE (c nvarchar(max) NULL) AS BEGIN
              DECLARE @v nvarchar(max) = @j;
              IF DATEPART(hour, GETDATE()) = 1 SELECT @v = x.a FROM dbo.h1() AS x;
              INSERT @r (c) VALUES (N'{' + @v + N'}');
              RETURN;
            END;
            GO
            CREATE PROCEDURE dbo.p AS SELECT JSON_QUERY(y.c) AS doc FROM dbo.{{given}}() AS x CROSS APPLY dbo.f(x.a) AS y FOR JSON PATH;
            """);

        Assert.True(calls > 1);
    }

    [Fact]
    public void A_table_made_in_the_calling_body_is_named_by_what_the_function_reads()
    {
        var (_, _, calls) = Read($"""
            {Plant}CREATE FUNCTION dbo.f(@a int) RETURNS TABLE AS RETURN SELECT p.height, COALESCE(NULLIF(@a, 1), p.height) AS either FROM dbo.plant AS p;
            GO
            CREATE PROCEDURE dbo.p AS
            BEGIN
              CREATE TABLE dbo.plant (id int NOT NULL, height int NULL);
              SELECT y.height, y.either FROM dbo.plant AS x CROSS APPLY dbo.f(x.height) AS y;
            END;
            """);

        Assert.True(calls > 0);
    }

    [Fact]
    public void Two_calls_whose_arguments_change_places_keep_their_own()
    {
        var (document, _, _) = Read($"""
            {Plant}CREATE FUNCTION dbo.f(@a int, @b int) RETURNS TABLE AS RETURN SELECT @a AS a, @b AS b FROM dbo.plant AS p WHERE p.id = 1;
            GO
            CREATE PROCEDURE dbo.p @x int AS
            SELECT f.a, f.b, g.a AS c, g.b AS d
            FROM (SELECT NULLIF(@x, 1) AS m, NULLIF(@x, 2) AS n) AS s CROSS APPLY dbo.f(s.m, s.n) AS f CROSS APPLY dbo.f(s.n, s.m) AS g;
            """, "dbo.p");

        var fields = Assert.Single(document.Types).Value.Fields.ToDictionary(f => f.Name ?? "", StringComparer.Ordinal);
        Assert.Equal(fields["a"].NullableBecause, fields["d"].NullableBecause);
        Assert.Equal(fields["b"].NullableBecause, fields["c"].NullableBecause);
        Assert.NotEqual(fields["a"].NullableBecause, fields["b"].NullableBecause);
    }

    [Fact]
    public void A_null_a_set_operation_made_of_an_argument_is_told_of_at_each_calls_own_place()
    {
        // A declared NOT NULL lets through only what a set operation's conversion made NULL, told by its place.
        var (document, _, calls) = Read("""
            CREATE TABLE dbo.meter (id int NOT NULL PRIMARY KEY, fine decimal(20,10) NOT NULL, coarse decimal(38,5) NOT NULL);
            GO
            CREATE FUNCTION dbo.f(@v decimal(38,5)) RETURNS TABLE AS RETURN SELECT @v AS v FROM dbo.meter AS m WHERE m.id = 1;
            GO
            CREATE PROCEDURE dbo.q AS
            SELECT f.v AS a, g.v AS b
            FROM dbo.meter AS m CROSS APPLY (VALUES (m.fine), (m.coarse)) AS x(v) CROSS APPLY (VALUES (m.fine), (m.coarse)) AS y(v) CROSS APPLY dbo.f(x.v) AS f CROSS APPLY dbo.f(y.v) AS g;
            GO
            CREATE PROCEDURE dbo.p AS EXEC dbo.q WITH RESULT SETS ((a decimal(38,5) NOT NULL, b decimal(38,5) NOT NULL));
            """, "dbo.p");

        Assert.True(calls > 1);
        var fields = Assert.Single(document.Types).Value.Fields;
        Assert.All(fields, f => Assert.Contains(f.NullableBecause, r => r.Rule == IrNullRule.PrecisionLoss));
        Assert.NotEqual(fields[0].NullableBecause, fields[1].NullableBecause);
    }

    [Fact]
    public void Ten_arguments_or_more_keep_their_own_places()
    {
        var names = Enumerable.Range(1, 12).Select(i => $"a{i}").ToList();
        var (document, _, _) = Read($"""
            {Plant}CREATE FUNCTION dbo.f({string.Join(", ", names.Select(n => $"@{n} int"))}) RETURNS TABLE AS RETURN SELECT {string.Join(", ", names.Select(n => $"@{n} AS {n}"))} FROM dbo.plant AS p WHERE p.id = 1;
            GO
            CREATE PROCEDURE dbo.p @x int AS SELECT f.* FROM dbo.f({string.Join(", ", names.Select((_, i) => $"NULLIF(@x, {i})"))}) AS f;
            """, "dbo.p");

        var fields = Assert.Single(document.Types).Value.Fields;
        Assert.Equal(12, fields.Count);
        Assert.Equal(12, fields.Select(f => f.NullableBecause).Distinct().Count());
        Assert.All(fields.SelectMany(f => f.NullableBecause), r => Assert.Matches("^(a\\.sql:[0-9]+:[0-9]+|@x)$", r.At));
    }

    [Fact]
    public void A_warning_from_a_function_two_procedures_reach_is_given_once_and_from_the_first()
    {
        var (_, warnings, _) = Read($"""
            {Plant}CREATE FUNCTION dbo.f1(@j nvarchar(max)) RETURNS TABLE AS RETURN SELECT JSON_VALUE(@j, '$.b') AS b FROM dbo.plant AS p;
            GO
            CREATE FUNCTION dbo.f2(@j nvarchar(max)) RETURNS TABLE AS RETURN SELECT x.b FROM dbo.f1(@j) AS x;
            GO
            CREATE PROCEDURE dbo.p1 AS SELECT y.b FROM dbo.f2((SELECT 1 AS a FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)) AS y;
            GO
            CREATE PROCEDURE dbo.p2 AS SELECT y.b FROM dbo.f2((SELECT 1 AS a FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)) AS y;
            """);

        Assert.Single(warnings, w => w.Code == InferenceCodes.PathFindsNothing);
    }

    [Fact]
    public void Two_calls_at_each_of_forty_levels_are_read_once_each()
    {
        // Read again for each call, forty levels are 2^40 readings.
        var sql = Plant + "CREATE FUNCTION dbo.f0(@a int) RETURNS TABLE AS RETURN SELECT p.id, p.height, @a AS a FROM dbo.plant AS p WHERE p.id = @a;\nGO\n"
            + string.Concat(Enumerable.Range(1, 40).Select(i =>
                $"CREATE FUNCTION dbo.f{i}(@a int) RETURNS TABLE AS RETURN SELECT x.id, y.height, x.a FROM dbo.f{i - 1}(@a) AS x CROSS JOIN dbo.f{i - 1}(@a + 1) AS y;\nGO\n"))
            + "CREATE PROCEDURE dbo.p @a int AS SELECT f.a FROM dbo.f40(@a) AS f;\n";

        Assert.Single(InferProcedure.Infer("dbo.p", ("a.sql", sql)).Objects);
    }

    /// <summary>Every member that is a place or a string of the types a relation's values are made of, and whether it may name a place.</summary>
    private static readonly Dictionary<string, bool> Members = new(StringComparer.Ordinal)
    {
        ["ComputedAgain.At"] = true,
        ["ComputedAgain.Call"] = true,
        ["ComputedAgain.Reaches"] = true,
        ["Diagnostic.At"] = true,
        ["Diagnostic.Message"] = true,
        ["Diagnostic.Subject"] = false,
        ["FieldShape.Description"] = false,
        ["FieldShape.LeftOutBecause"] = true,
        ["FieldShape.Name"] = false,
        ["IrBound.Value"] = false,
        ["IrCanonicalMatch.FoldName"] = false,
        ["IrFactSource.Ref"] = true,
        ["IrFold.Ignored"] = false,
        ["IrKeyRead.Collation"] = false,
        ["IrNullReason.At"] = true,
        ["IrNullReason.Detail"] = true,
        ["IrScalar.Sql"] = false,
        ["IrSourceColumn.At"] = true,
        ["IrSourceColumn.Column"] = false,
        ["IrSourceColumn.Sql"] = false,
        ["IrStep.Value"] = false,
        ["IrValue.Text"] = false,
        ["LiteralPiece.At"] = true,
        ["LiteralPiece.Text"] = false,
        ["LocalRelationValues.MaskedBy"] = true,
        ["NeverShape.At"] = true,
        ["ObjectName.Database"] = false,
        ["ObjectName.Name"] = false,
        ["ObjectName.Schema"] = false,
        ["OpaquePiece.At"] = true,
        ["OpaquePiece.What"] = true,
        ["SafeTextPiece.At"] = true,
        ["SafeTextPiece.Unquoted"] = false,
        ["UnknownShape.At"] = true,
        ["UnknownShape.ClrType"] = false,
        ["UnknownShape.Detail"] = true,
        ["Value.MaskedBy"] = true,
    };

    /// <summary>Every member that holds a type a place may be in, each of which <see cref="Places"/> changes.</summary>
    private static readonly string[] Holders =
    [
        "ArrayShape.Items",
        "ArrayShape.ItemsNullableBecause",
        "CutPiece.Pieces",
        "EitherPiece.Alternatives",
        "ElementShape.NullableBecause",
        "ElementShape.Type",
        "FieldShape.From",
        "FieldShape.LetThrough",
        "FieldShape.NullableBecause",
        "FieldShape.Reads",
        "FieldShape.Type",
        "IrBound.From",
        "IrDigits.From",
        "IrFacets.Digits",
        "IrFacets.Length",
        "IrFacets.Max",
        "IrFacets.Min",
        "IrFacets.MinLength",
        "IrFacets.Step",
        "IrFacets.Values",
        "IrFacets.Whole",
        "IrKeyRead.Type",
        "IrLength.From",
        "IrMinLength.From",
        "IrScalar.Facets",
        "IrStep.From",
        "IrValueSet.From",
        "IrWhole.From",
        "Item.AbsentBecause",
        "Item.Pieces",
        "JoinedPiece.Items",
        "JoinedPiece.Separator",
        "JsonPiece.Content",
        "JsonTextShape.Content",
        "JsonTextShape.Text",
        "ListPiece.Item",
        "ListPiece.Separator",
        "LocalRelationValues.AsPlain",
        "LocalRelationValues.From",
        "LocalRelationValues.Values",
        "LocalRelationValues.Why",
        "NumberPiece.Number",
        "NumberPiece.Text",
        "ObjectShape.Fields",
        "OpaqueShape.Why",
        "RecordShape.Values",
        "RecordShape.ValuesNullableBecause",
        "SafeTextPiece.String",
        "ScalarShape.Type",
        "TableRowShape.Row",
        "TupleShape.Items",
        "UnionShape.Variants",
        "Value.ComputedAgain",
        "Value.Copied",
        "Value.Differs",
        "Value.JsonWhy",
        "Value.ListConverted",
        "Value.NullableBecause",
        "Value.Pieces",
        "Value.Shape",
    ];

    [Fact]
    public void Every_place_or_text_a_relation_holds_is_known_to_name_places_or_not()
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var members = new List<(string Name, Type In, Type Of)>();
        var seen = new HashSet<Type>();
        var pending = new Stack<Type>([typeof(LocalRelationValues), typeof(Diagnostic)]);
        while (pending.TryPop(out var type))
        {
            if (!seen.Add(type) || type.IsEnum || type.IsPrimitive)
                continue;
            if (type.Assembly.GetName().Name is { } name && !name.StartsWith("Haruspex", StringComparison.Ordinal))
            {
                foreach (var argument in type.GetGenericArguments())
                    pending.Push(argument);
                continue;
            }

            if (typeof(IEnumerable).IsAssignableFrom(type))
            {
                foreach (var argument in type.GetGenericArguments())
                    pending.Push(argument);
                continue;
            }

            foreach (var derived in type.Assembly.GetTypes().Concat(typeof(LocalRelationValues).Assembly.GetTypes()).Where(t => t.BaseType == type))
            {
                members.Add(("", type, derived));
                pending.Push(derived);
            }

            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Where(p => p.Name != "EqualityContract" && p.CanWrite))
            {
                if (property.PropertyType == typeof(string) || property.PropertyType == typeof(SourceLocation) || property.PropertyType == typeof(DiagnosticLocation))
                {
                    found.Add($"{type.Name}.{property.Name}");
                }
                else
                {
                    members.Add(($"{type.Name}.{property.Name}", type, property.PropertyType));
                    pending.Push(property.PropertyType);
                }
            }
        }

        var unknown = found.Except(Members.Keys, StringComparer.Ordinal).Concat(Members.Keys.Except(found, StringComparer.Ordinal)).ToList();
        Assert.True(unknown.Count == 0, "Say in Places, and here, whether each names a place, or remove it:\n" + string.Join("\n", unknown));

        // A member of a type known above is new all the same, as another list of reasons is.
        var placed = seen.Where(t => Members.Any(m => m.Value && m.Key.StartsWith(t.Name + ".", StringComparison.Ordinal))).ToHashSet();
        for (var before = -1; before != placed.Count;)
        {
            before = placed.Count;
            placed.UnionWith(members.Where(m => Parts(m.Of).Any(placed.Contains)).Select(m => m.In));
        }

        var holders = members.Where(m => m.Name.Length > 0 && Parts(m.Of).Any(placed.Contains)).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        var undecided = holders.Except(Holders, StringComparer.Ordinal).Concat(Holders.Except(holders, StringComparer.Ordinal)).Order(StringComparer.Ordinal).ToList();
        Assert.True(undecided.Count == 0, "Have Places change what each holds, and list it here, or remove it:\n" + string.Join("\n", undecided));

        static IEnumerable<Type> Parts(Type type) => type.IsGenericType ? type.GetGenericArguments().SelectMany(Parts).Append(type) : [type];
    }
}
