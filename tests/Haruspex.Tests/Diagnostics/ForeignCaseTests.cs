using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Haruspex.Collections;
using Haruspex.Diagnostics;

namespace Haruspex.Tests.Diagnostics;

/// <summary>
/// What <c>Haruspex.Diagnostics</c>, a package, does with a case of its closed hierarchies that another assembly derives through a
/// record's copy constructor. HX0004 refuses such a case in haruspex's own projects, but an assembly built elsewhere against the
/// package runs no haruspex analyser, so the package's own code meets it: each switch over the hierarchy fails loudly rather
/// than taking it into an arm (decision 0031, its addendum of 2 Dec 2026).
/// </summary>
public class ForeignCaseTests
{
    private static readonly Diagnostic Error = new(new DiagnosticCode(9001, DiagnosticSeverity.Error, "Broken"), "broken", null);

    /// <summary>A third kind of outcome, as a consumer of the package could write one, copied from an outcome of the two.</summary>
    [SuppressMessage("Correctness", "HX0004:A type outside a closed hierarchy's assembly derives from it",
        Justification = "A case derived outside the package on purpose, to observe what the package's code does with one.")]
    private sealed record Partial : Outcome<int>
    {
        public Partial(Outcome<int> like)
            : base(like)
        {
        }
    }

    /// <summary>A fourth kind of place, as a consumer of the package could write one.</summary>
    [SuppressMessage("Correctness", "HX0004:A type outside a closed hierarchy's assembly derives from it",
        Justification = "A case derived outside the package on purpose, to observe what the package's code does with one.")]
    private sealed record Elsewhere : DiagnosticLocation
    {
        public Elsewhere()
            : base(new FileLocation("a.sql"))
        {
        }
    }

    [Fact]
    public void A_foreign_outcome_stops_a_step_that_reads_its_value()
    {
        var partial = new Partial(new Succeeded<int>(1, []));

        Assert.Throws<SwitchExpressionException>(() => partial.Then(v => Outcome.Of(v, [])));
        Assert.Throws<SwitchExpressionException>(() => partial.Select(v => v + 1));
    }

    [Fact]
    public void A_foreign_outcome_joined_with_others_is_a_failure_only_when_it_holds_an_error()
    {
        var success = new Partial(new Succeeded<int>(1, []));
        var failure = new Partial(new Failed<int>([Error]));

        Assert.Throws<ArgumentException>(() => Outcome.Combine(success, new Succeeded<int>(2, [])));
        Assert.Throws<ArgumentException>(() => Outcome.All([success]));
        Assert.IsType<Failed<(int, int)>>(Outcome.Combine(failure, new Succeeded<int>(2, [])));
        Assert.IsType<Failed<EquatableArray<int>>>(Outcome.All([failure]));
    }

    [Fact]
    public void A_foreign_place_stops_the_formatter() =>
        Assert.Throws<SwitchExpressionException>(() => DiagnosticFormatter.Format(new Diagnostic(Error.Code, "broken", new Elsewhere())));
}
