using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A compound assignment, <c>@v op= e</c>, typed as the server runs it: <c>@v = @v op (e)</c>, then converted to the variable's
/// declared type as SET converts (observed: the differential tests' CompoundAssignmentObservationTests; decision 0224). So the
/// written-out form is the measure: under every session the two give the same type, the same reasons to be null, and the same
/// unknown. A compound assignment to a column is not modelled and stays unknown; a variable set beside a column is its own file's
/// (CompoundAssignmentTests.Columns.cs).
/// </summary>
public partial class CompoundAssignmentTests
{
    private const string Tables = """
        CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, n int NOT NULL, maybe int NULL, name nvarchar(10) NOT NULL, label nvarchar(10) NULL);
        GO
        """;

    /// <summary>The sessions each pair is inferred under: one known for each option that changes a rule the pairs read.</summary>
    private static readonly Dictionary<string, SessionOptions> Sessions = new(StringComparer.Ordinal)
    {
        ["nothing known"] = SessionOptions.NotKnown,
        ["ANSI_WARNINGS on"] = new(AnsiWarnings: true),
        ["ANSI_WARNINGS and ARITHABORT off"] = new(AnsiWarnings: false, ArithAbort: false),
        ["NUMERIC_ROUNDABORT on, the others off"] = new(AnsiWarnings: false, ArithAbort: false, NumericRoundAbort: true),
        ["CONCAT_NULL_YIELDS_NULL off"] = new(ConcatNullYieldsNull: false),
        ["CONCAT_NULL_YIELDS_NULL on"] = new(ConcatNullYieldsNull: true),
    };

    /// <summary>
    /// Each pair: the variable's declaration, the operator and the right side. Each operator has a case that tells it from the
    /// others: a string for + (- of two strings is not modelled), a product that may overflow for * where / by 2 cannot, a float for
    /// % (refused), a value rounded by / but not by the literal alone, ||'s NULL whatever CONCAT_NULL_YIELDS_NULL says, and a pair
    /// the server refuses, whose unknown names the operator, for &amp;, | and ^.
    /// </summary>
    private static readonly (string Name, string Declared, string Operator, string Right)[] Pairs =
    [
        ("int += decimal", "int = 1", "+", "1.5"),
        ("int -= decimal", "int = 1", "-", "1.7"),
        ("int *= decimal", "int = 3", "*", "1.5"),
        ("int *= int", "int = 3", "*", "2"),
        ("int /= int", "int = 3", "/", "2"),
        ("int %= int", "int = 3", "%", "2"),
        ("int /= zero", "int = 3", "/", "0"),
        ("tinyint += int", "tinyint = 250", "+", "10"),
        ("tinyint -= int", "tinyint = 1", "-", "2"),
        ("decimal *= decimal", "decimal(5,2) = 1.25", "*", "1.333"),
        ("decimal /= int", "decimal(10,1) = 1", "/", "3"),
        ("decimal %= int", "decimal(5,2) = 5.5", "%", "2"),
        ("money /= int", "money = 1", "/", "3"),
        ("money %= int", "money = 5", "%", "2"),
        ("float %= int", "float = 5", "%", "2"),
        ("float /= int", "float = 5", "/", "2"),
        ("datetime += int", "datetime = '2020-01-01'", "+", "1"),
        ("datetime -= int", "datetime = '2020-01-01'", "-", "1"),
        ("date += int", "date = '2020-01-01'", "+", "1"),
        ("int += a nullable column", "int = 0", "+", "(SELECT maybe FROM dbo.t WHERE id = 1)"),
        ("int += an operation with a nullable operand", "int = 0", "+", "1 + (SELECT maybe FROM dbo.t WHERE id = 1)"),
        ("int -= an operation", "int = 10", "-", "1 - 1"),
        ("int += NULL", "int = 1", "+", "NULL"),
        ("int never assigned += 1", "int", "+", "1"),
        ("int += a string", "int = 1", "+", "'2'"),
        ("varchar += varchar", "varchar(5) = 'bread'", "+", "'s'"),
        ("varchar -= varchar", "varchar(5) = 'abc'", "-", "'d'"),
        ("varchar += a nullable column", "varchar(5) = 'abc'", "+", "(SELECT label FROM dbo.t WHERE id = 1)"),
        ("varchar never assigned += varchar", "varchar(5)", "+", "'a'"),
        ("char += char", "char(5) = 'ab'", "+", "'c'"),
        ("varchar += nvarchar", "varchar(10) = 'a'", "+", "N'b'"),
        ("nvarchar(max) += nvarchar", "nvarchar(max) = N'a'", "+", "N'b'"),
        ("varchar += NULL", "varchar(5) = 'abc'", "+", "NULL"),
        ("varchar ||= varchar", "varchar(5) = 'cake'", "||", "'shop'"),
        ("varchar ||= a nullable column", "varchar(5) = 'ab'", "||", "(SELECT label FROM dbo.t WHERE id = 1)"),
        ("int ||= int", "int = 1", "||", "2"),
        ("varbinary += varbinary", "varbinary(3) = 0x01", "+", "0x0203"),
        ("varbinary ||= varbinary", "varbinary(3) = 0x01", "||", "0x0203"),
        ("bit |= int", "bit = 0", "|", "2"),
        ("bit &= int", "bit = 1", "&", "2"),
        ("bit ^= int", "bit = 1", "^", "1"),
        ("bit += int", "bit = 1", "+", "1"),
        ("tinyint |= int", "tinyint = 255", "|", "256"),
        ("tinyint ^= a nullable column", "tinyint = 1", "^", "(SELECT maybe FROM dbo.t WHERE id = 1)"),
        ("bigint ^= int", "bigint = 1", "^", "-1"),
        ("int |= bigint", "int = 1", "|", "CAST(4294967296 AS bigint)"),
        ("int &= varchar", "int = 3", "&", "'1'"),
        ("int &= varbinary", "int = 3", "&", "0x01"),
        ("varchar |= int", "varchar(5) = '1'", "|", "1"),
        ("binary &= int", "binary(1) = 0x0F", "&", "3"),
        ("float &= int", "float = 1", "&", "1"),
        ("float |= int", "float = 1", "|", "1"),
        ("float ^= int", "float = 1", "^", "1"),
        ("decimal |= int", "decimal(5,0) = 1", "|", "1"),
        ("int &= decimal", "int = 3", "&", "1.0"),
        ("bit ^= NULL", "bit = 1", "^", "NULL"),
    ];

    public static TheoryData<string, string> EachPairUnderEachSession { get; } =
        [.. Pairs.SelectMany(p => Sessions.Keys.Select(s => (p.Name, s)))];

    private static IrDocument Procedure(SessionOptions session, string body) =>
        InferProcedure.Infer("dbo.p", session, ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p @p int AS\n{body}"));

    private static IrField Field(IrDocument doc, int result = 0)
    {
        var row = (IrRef)((IrArray)doc.Objects[0].Results![result].Type).Items;
        return Assert.Single(doc.Types[row.Name].Fields);
    }

    /// <summary>
    /// What a field claims, places left out: its type, the rules by which it may be null, and each unknown's reason and what the
    /// rule that gave it says, which follows the last colon, after the expression's text. Each rule once: the written-out form
    /// places the operation's overflow and the conversion's apart, where the compound one places both at the assignment.
    /// </summary>
    private static string Claim(IrDocument doc)
    {
        var field = Field(doc);
        var unknowns = doc.Unknowns.Select(u => $"{IrWireNames.Of(u.Reason)} {(u.Detail.LastIndexOf(": ", StringComparison.Ordinal) is var colon and >= 0 ? u.Detail[(colon + 2)..] : u.Detail)}");
        return $"{field.Type}\nnull: {string.Join(" ", field.NullableBecause.Select(r => IrWireNames.Of(r.Rule)).Distinct().Order(StringComparer.Ordinal))}\n{string.Join("\n", unknowns.Order(StringComparer.Ordinal))}";
    }

    [Theory]
    [MemberData(nameof(EachPairUnderEachSession))]
    public void A_compound_assignment_claims_what_its_written_out_form_claims(string pair, string session)
    {
        var (_, declared, op, right) = Pairs.Single(p => p.Name == pair);
        var compound = Procedure(Sessions[session], $"DECLARE @v {declared};\nSET @v {op}= {right};\nSELECT @v AS v;");
        var written = Procedure(Sessions[session], $"DECLARE @v {declared};\nSET @v = @v {op} ({right});\nSELECT @v AS v;");

        Assert.Equal(Claim(written), Claim(compound));
    }

    [Fact]
    public void A_compound_assignment_s_value_is_of_the_variable_s_declared_type()
    {
        // tinyint + int is int, and decimal(5,2) * decimal(4,3) decimal(10,5): each converted back.
        var tiny = Procedure(new(AnsiWarnings: true), "DECLARE @t tinyint = 1; SET @t += 1000; SELECT @t AS v;");
        var scaled = Procedure(new(AnsiWarnings: true), "DECLARE @d decimal(5,2) = 1; SET @d *= 1.333; SELECT @d AS v;");

        Assert.Equal("tinyint", Assert.IsType<IrScalar>(Field(tiny).Type).Sql);
        Assert.Equal("decimal(5,2)", Assert.IsType<IrScalar>(Field(scaled).Type).Sql);
        Assert.Empty(tiny.Unknowns);
    }

    [Fact]
    public void A_compound_assignment_is_null_when_its_operand_or_the_value_before_may_be()
    {
        var known = Procedure(new(AnsiWarnings: true), "DECLARE @v int = 0; SET @v += 1; SELECT @v AS v;");
        var parameter = Procedure(new(AnsiWarnings: true), "DECLARE @v int = 0; SET @v += @p; SELECT @v AS v;");
        var before = Procedure(new(AnsiWarnings: true), "DECLARE @v int; SET @v += 1; SELECT @v AS v;");

        Assert.False(Field(known).Nullable);
        Assert.True(Field(parameter).Nullable);
        Assert.True(Field(before).Nullable);
        Assert.Empty(known.Unknowns);
        Assert.Empty(parameter.Unknowns);
        Assert.Empty(before.Unknowns);
    }

    [Fact]
    public void A_compound_assignment_s_conversion_may_overflow_where_its_operation_cannot()
    {
        // tinyint | int is int and never overflows; converting 100 | 200 back to tinyint can (observed: 220), so with ANSI_WARNINGS
        // and ARITHABORT off the value may be NULL, and with either on it is an error, which no call that succeeds meets.
        const string body = "DECLARE @t tinyint = 200; SET @t |= 100; SELECT @t AS v;";

        Assert.Contains(Field(Procedure(new(AnsiWarnings: false, ArithAbort: false), body)).NullableBecause, r => r.Rule == IrNullRule.ArithmeticOverflow);
        Assert.False(Field(Procedure(new(AnsiWarnings: true), body)).Nullable);
    }

    [Fact]
    public void A_merge_s_compound_assignment_to_a_variable_is_typed_as_its_written_out_form()
    {
        const string merge = "MERGE dbo.t AS t USING (VALUES (1, 2)) AS s (id, n) ON t.id = s.id WHEN MATCHED THEN UPDATE SET {0};";
        var compound = Procedure(new(AnsiWarnings: true), "DECLARE @v tinyint = 0;\n" + string.Format(System.Globalization.CultureInfo.InvariantCulture, merge, "@v += s.n") + "\nSELECT @v AS v;");
        var written = Procedure(new(AnsiWarnings: true), "DECLARE @v tinyint = 0;\n" + string.Format(System.Globalization.CultureInfo.InvariantCulture, merge, "@v = @v + (s.n)") + "\nSELECT @v AS v;");

        Assert.Empty(compound.Unknowns);
        Assert.Equal("tinyint", Assert.IsType<IrScalar>(Field(compound).Type).Sql);
        Assert.Equal(Claim(written), Claim(compound));
    }

    [Theory]
    [InlineData("&")]
    [InlineData("|")]
    [InlineData("^")]
    public void A_bitwise_compound_assignment_the_server_refuses_is_unknown_naming_its_operator(string op)
    {
        var doc = Procedure(SessionOptions.NotKnown, $"DECLARE @f float = 1; SET @f {op}= 1; SELECT @f AS v;");

        var unknown = Assert.Single(doc.Unknowns);
        Assert.Equal(IrUnknownReason.UnsupportedExpression, unknown.Reason);
        Assert.EndsWith($"SQL Server refuses float {op} int.", unknown.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SELECT @s += name FROM dbo.t;")]
    [InlineData("UPDATE dbo.t SET @s += name;")]
    public void Over_no_rows_a_compound_assignment_leaves_the_value_before(string statement)
    {
        // Whatever order the rows come in, and whether any do, the value is one the variable held: NULL before, so null after,
        // though every name is NOT NULL; N'' before, never null.
        var fromNull = Procedure(new(AnsiWarnings: true, ConcatNullYieldsNull: true), $"DECLARE @s nvarchar(10) = NULL;\n{statement}\nSELECT @s AS v;");
        var fromEmpty = Procedure(new(AnsiWarnings: true, ConcatNullYieldsNull: true), $"DECLARE @s nvarchar(10) = N'';\n{statement}\nSELECT @s AS v;");

        Assert.True(Field(fromNull).Nullable);
        Assert.False(Field(fromEmpty).Nullable);
        Assert.Empty(fromNull.Unknowns);
        Assert.Empty(fromEmpty.Unknowns);
    }

    [Fact]
    public void A_compound_assignment_over_rows_is_null_when_any_row_s_operand_may_be()
    {
        var doc = Procedure(new(AnsiWarnings: true), "DECLARE @a int = 0; SELECT @a += maybe FROM dbo.t; SELECT @a AS v;");

        Assert.True(Field(doc).Nullable);
        Assert.Empty(doc.Unknowns);
    }

    [Theory]
    [InlineData("DECLARE @v int = 0; UPDATE #t SET @v = n += 1; SELECT @v AS v;")]
    [InlineData("DECLARE @v int = 0; UPDATE #t SET @v = n -= 1; SELECT @v AS v;")]
    public void A_variable_set_from_a_column_s_compound_assignment_is_unknown(string body)
    {
        // ScriptDom gives SET @v = n += 1 as one clause whose operator is the column's: @v takes the column's new value, not @v + 1.
        var doc = Procedure(new(AnsiWarnings: true), $"CREATE TABLE #t (n int NOT NULL); INSERT INTO #t VALUES (1);\n{body}");

        var unknown = Assert.Single(doc.Unknowns);
        Assert.Equal(IrUnknownReason.UnsupportedExpression, unknown.Reason);
        Assert.Contains("compound assignment to a column", unknown.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_column_set_by_a_compound_assignment_rests_on_an_unknown()
    {
        // Its type is the column's, which SELECT … INTO fixed; what it holds after the update is not followed.
        var doc = Procedure(new(AnsiWarnings: true), "SELECT n INTO #t FROM dbo.t; UPDATE #t SET n += 1; SELECT n AS v FROM #t;");

        Assert.Contains(Field(doc).NullableBecause, r => r.Rule == IrNullRule.Unknown);
    }

    // Where AR8 meets the refusal of a WITH that names a CTE twice (error 239): the compound form claims what its written-out form
    // claims there too.
    private const string TwiceView = "CREATE VIEW dbo.twice AS WITH a AS (SELECT n FROM dbo.t), a AS (SELECT id AS n FROM dbo.t) SELECT n FROM a;\nGO\n";

    [Theory]
    [InlineData("SET @v += (SELECT TOP (1) n FROM dbo.twice);")]
    [InlineData("SELECT @v += n FROM dbo.twice;")]
    public void A_compound_assignment_reading_a_view_whose_with_names_a_cte_twice_is_unknown_naming_the_view(string statement)
    {
        static IrDocument Infer(string assign) => InferProcedure.Infer("dbo.p", new SessionOptions(AnsiWarnings: true), ("tables.sql", Tables), ("twice.sql", TwiceView), ("p.sql", $"CREATE PROCEDURE dbo.p AS\nDECLARE @v int = 0;\n{assign}\nSELECT @v AS v;"));
        var compound = Infer(statement);
        var written = Infer(statement.Replace("@v += ", "@v = @v + ", StringComparison.Ordinal));

        Assert.Equal(Claim(written), Claim(compound));
        Assert.Contains(compound.Unknowns, u => u.Detail.Contains("dbo.twice: its WITH names the CTE a twice", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("WITH a AS (SELECT n FROM dbo.t), a AS (SELECT id AS n FROM dbo.t) SELECT @v += n FROM a;\nSELECT @v AS v;")]
    [InlineData("SET @v += 1;\nSELECT @v AS v;\nRETURN;\nWITH a AS (SELECT n FROM dbo.t), a AS (SELECT id AS n FROM dbo.t) SELECT n FROM a;")]
    public void A_procedure_with_a_compound_assignment_and_a_with_that_names_a_cte_twice_lists_no_result_set(string body)
    {
        var doc = Procedure(new(AnsiWarnings: true), $"DECLARE @v int = 0;\n{body}");

        Assert.Null(doc.Objects[0].Results);
        var results = Assert.Single(doc.Unknowns, u => u.Path == "results");
        Assert.Contains("names the CTE a twice, which SQL Server refuses (error 239)", results.Detail, StringComparison.Ordinal);
    }
}
