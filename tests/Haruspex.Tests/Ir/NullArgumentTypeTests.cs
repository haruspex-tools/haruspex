using Haruspex.Ir;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What a parameter's NULL argument, one closed value (<see cref="IrNullArgument"/>) where three properties were, lets be built
/// (docs/decisions/0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md). The two states the IR's writer refused
/// at write time until then (decision 0164's table) don't compile: a refused parameter that says why NULL is accepted, and a
/// refused default on a parameter that isn't refused. A refusal or an acceptance with nothing to say is refused as it is built.
/// The one state left, a refused default on a parameter with no default, crosses the parameter and its NULL argument, which a
/// <c>with</c> sets one at a time, so it can still be built and is refused when the file is written (decision 0165, choice 4;
/// <c>IrRecordRulesTests</c>). Only an input parameter holds a NULL argument (<see cref="IrPassedIn"/>), so an OUTPUT or
/// table-valued one that refuses NULL or says why it is accepted doesn't compile, nor does an OUTPUT table-valued one, which SQL
/// Server can't declare. A case added to either hierarchy from another assembly is HX0004's to refuse (<c>ExhaustiveSwitchTests</c>).
/// </summary>
public class NullArgumentTypeTests
{
    /// <summary>The assemblies the test runs with, so a snippet sees the IR's types as this test does.</summary>
    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p)),
        MetadataReference.CreateFromFile(typeof(IrParameter).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(Haruspex.Collections.EquatableArray<>).Assembly.Location),
    ];

    /// <summary>
    /// The snippets are compiled, not run: each is a way of building a state the types are meant to make impossible, and a test can
    /// only show that by asking the compiler, since code that doesn't compile can't be in a test. Each row expects its own error
    /// code, so a snippet that fails for another reason (a typo) fails the test instead of passing it. <c>p</c> is a parameter,
    /// <c>r</c> a refusal and <c>why</c> a reason of the rule <c>null-accepted</c>.
    /// </summary>
    public static TheoryData<string, string, string> RefusedByTheCompiler() => new()
    {
        // A refused parameter that says why NULL is accepted: the reasons and the refusals are each read from the one value.
        { "a refused parameter given reasons NULL is accepted", """p = p with { Passing = new IrPassedIn(new IrNullRefused([r], false)), AcceptedBecause = [why] };""", "CS0200" },
        { "an accepted parameter given refusals", """p = p with { Passing = new IrPassedIn(new IrNullAccepted([why])), RefusedBy = [r] };""", "CS0200" },
        { "a refusal that also says why NULL is accepted", """var n = new IrNullRefused([r], false) { Because = [why] };""", "CS0117" },

        // A refused default on a parameter that isn't refused: only a refusal has a default to refuse.
        { "a refused default set on the parameter", """p = p with { DefaultRefused = true };""", "CS0200" },
        { "a refused default on an accepted parameter", """var n = new IrNullAccepted([why]) { DefaultRefused = true };""", "CS0117" },
        { "a refused default on an untested parameter", """var n = new IrNullUntested { DefaultRefused = true };""", "CS0117" },

        // An OUTPUT or table-valued parameter's NULL argument, which inference never tests: only an input parameter holds one.
        { "an OUTPUT parameter that refuses NULL", """var n = new IrPassedOut { Null = new IrNullRefused([r], false) };""", "CS0117" },
        { "an OUTPUT parameter that says why NULL is accepted", """var n = new IrPassedOut { Null = new IrNullAccepted([why]) };""", "CS0117" },
        { "a table-valued parameter that refuses NULL", """var n = new IrPassedTable("s.lines") { Null = new IrNullRefused([r], false) };""", "CS0117" },
        { "a table-valued parameter that says why NULL is accepted", """var n = new IrPassedTable("s.lines") { Null = new IrNullAccepted([why]) };""", "CS0117" },
        { "a NULL argument set on an OUTPUT parameter", """p = p with { Passing = new IrPassedOut(), Null = new IrNullRefused([r], false) };""", "CS0200" },
        { "a NULL argument set on a table-valued parameter", """p = p with { Passing = new IrPassedTable("s.lines"), Null = new IrNullAccepted([why]) };""", "CS0200" },

        // An OUTPUT table-valued parameter, which SQL Server can't declare (error 352).
        { "a table-valued parameter made OUTPUT", """var n = new IrPassedTable("s.lines") { IsOutput = true };""", "CS0117" },
        { "an OUTPUT parameter given a table type", """var n = new IrPassedOut { TableType = "s.lines" };""", "CS0117" },
        { "a parameter made OUTPUT and given a table type", """p = p with { Passing = new IrPassedOut(), TableType = "s.lines" };""", "CS0200" },
    };

    [Fact]
    public void Each_case_built_from_its_parts_compiles() =>
        Assert.Empty(Errors("""
            p = p with { Passing = new IrPassedIn(new IrNullRefused([r], defaultRefused: true)) };
            p = p with { Passing = new IrPassedIn(new IrNullAccepted([why])) };
            p = p with { Passing = new IrPassedIn(new IrNullUntested()) };
            p = p with { Passing = new IrPassedIn() };
            p = p with { Passing = new IrPassedOut() };
            p = p with { Passing = new IrPassedTable("s.lines") };
            """));

    [Theory]
    [MemberData(nameof(RefusedByTheCompiler))]
    public void A_state_the_writer_used_to_refuse_fails_to_compile(string what, string code, string error)
    {
        var errors = Errors(code);
        Assert.True(errors.Any(e => e.Contains(error, StringComparison.Ordinal)), $"{what}: expected {error}, got\n{string.Join("\n", errors)}");
    }

    [Fact]
    public void A_refusal_with_nothing_refusing_is_refused_as_it_is_built()
    {
        var thrown = Assert.Throws<ArgumentException>(() => new IrNullRefused([], defaultRefused: false));

        Assert.StartsWith("IrNullRefused.By can't be empty: a refused parameter names what refuses it.", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_acceptance_with_no_reason_is_refused_as_it_is_built()
    {
        var thrown = Assert.Throws<ArgumentException>(() => new IrNullAccepted([]));

        Assert.StartsWith("IrNullAccepted.Because can't be empty: a parameter accepted for no reason given is IrNullUntested.", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_refusal_emptied_by_with_is_refused() =>
        Assert.Throws<ArgumentException>(() => new IrNullRefused([new IrRefusal("p.sql:1:1", "THROW 50001")], defaultRefused: false) with { By = [] });

    [Fact]
    public void A_parameter_is_untested_until_it_is_told_otherwise()
    {
        var parameter = new IrParameter("@id", new IrScalar(IrScalarKind.Number, null, "int"), HasDefault: true, Passing: new IrPassedIn());

        Assert.IsType<IrNullUntested>(parameter.Null);
        Assert.Throws<ArgumentNullException>(() => parameter with { Passing = new IrPassedIn(null!) });
        Assert.Throws<ArgumentNullException>(() => parameter with { Passing = null! });
        Assert.Throws<ArgumentNullException>(() => new IrParameter("@id", parameter.Type, HasDefault: false, Passing: null!));
        Assert.Throws<ArgumentNullException>(() => new IrPassedTable(null!));
        Assert.True(parameter.MayBeLeftOut);
    }

    /// <summary>The questions code that only reads a parameter asks of it, answered from the one value, for each case.</summary>
    [Fact]
    public void A_parameter_reads_each_case_as_its_flags_and_lists_say()
    {
        var parameter = new IrParameter("@id", new IrScalar(IrScalarKind.Number, null, "int"), HasDefault: true, Passing: new IrPassedIn());
        IrRefusal refusal = new("p.sql:2:1", "THROW 50001");
        IrNullReason reason = new(IrNullRule.NullAccepted, "p.sql:3:1");

        var refused = parameter with { Passing = new IrPassedIn(new IrNullRefused([refusal], defaultRefused: true)) };
        var accepted = parameter with { Passing = new IrPassedIn(new IrNullAccepted([reason])) };

        Assert.Equal(
            [(true, true, false, 1, 0), (false, false, true, 0, 1), (false, false, true, 0, 0)],
            new[] { refused, accepted, parameter }.Select(p => (p.RefusesNull, p.DefaultRefused, p.MayBeLeftOut, p.RefusedBy.Count, p.AcceptedBecause.Count)));
    }

    /// <summary>
    /// How a parameter is passed, as code that only reads it asks: an OUTPUT or table-valued parameter is untested, holding no NULL
    /// argument, and only a table-valued one names a table type.
    /// </summary>
    [Fact]
    public void A_parameter_reads_how_it_is_passed_as_its_flags_say()
    {
        var parameter = new IrParameter("@id", new IrScalar(IrScalarKind.Number, null, "int"), HasDefault: true, Passing: new IrPassedIn());

        var output = parameter with { Passing = new IrPassedOut() };
        var table = parameter with { Passing = new IrPassedTable("s.lines") };

        Assert.Equal(
            [(false, null, true), (true, null, true), (false, "s.lines", true)],
            new[] { parameter, output, table }.Select(p => (p.IsOutput, p.TableType, p.Null is IrNullUntested)));
    }

    [Fact]
    public void A_refused_default_on_a_parameter_with_no_default_can_still_be_built()
    {
        // Across the parameter and its NULL argument: left to the check when the file is written (IrRecordRulesTests).
        var parameter = new IrParameter(
            "@id",
            new IrScalar(IrScalarKind.Number, null, "int"),
            HasDefault: false,
            Passing: new IrPassedIn(new IrNullRefused([new IrRefusal("p.sql:1:1", "THROW 50001")], defaultRefused: true)));

        Assert.True(parameter.DefaultRefused && !parameter.HasDefault);
    }

    /// <summary>The errors compiling <paramref name="statements"/> gives, with a parameter, a refusal and a reason to build from.</summary>
    private static List<string> Errors(string statements)
    {
        var code = $$"""
            using Haruspex.Ir;

            internal static class Snippet
            {
                internal static void Run(IrParameter p, IrRefusal r, IrNullReason why)
                {
                    {{statements}}
                }
            }
            """;
        var compilation = CSharpCompilation.Create(
            typeof(NullArgumentTypeTests).Assembly.GetName().Name,
            [CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Latest))],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        return [.. compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString())];
    }
}
