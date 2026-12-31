using Haruspex.Diagnostics;
using Haruspex.SqlServer.Inference.Lattice;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The warnings a run of inference gives, once each. A solver that reads a text again until what it assumes holds
/// (<see cref="FixedPoint"/>) gives only those of the reading that settled: an earlier one read it from too little, so what it
/// never found may be there (docs/decisions/0282-a-warning-comes-only-from-the-reading-that-settled.md).
/// </summary>
/// <remarks>
/// A result kept for later, such as a procedure's from one context, may first be worked out in a reading that is then left out, and
/// not again in the one that settles. So whatever keeps one keeps its warnings too (<see cref="Recording"/>) and gives them again
/// each time it is asked for (<see cref="Again"/>), or, where the result rests on nothing its reader holds, gives them at
/// once (<see cref="Apart"/>).
/// </remarks>
/// <param name="given">Where the warnings are added.</param>
internal sealed class WarningLog(List<Diagnostic> given)
{
    private readonly HashSet<Diagnostic> once = [];

    /// <summary>What was said of one call at least, by what is said where every call is meant, which takes its place if it is given later.</summary>
    private readonly Dictionary<Diagnostic, Diagnostic> saidOfACall = [];

    /// <summary>The warnings of the reading a solver is taking; null outside every solver.</summary>
    private List<Held>? holding;

    /// <summary>A warning, held until its reading settles.</summary>
    /// <param name="Warning">The warning.</param>
    /// <param name="OfNone">Whether it says what no value or no path does, which a later reading may find one to do.</param>
    public readonly record struct Held(Diagnostic Warning, bool OfNone)
    {
        /// <summary>The same said of one call at least, for a warning that may rest on what one caller gives; null where it holds for every call.</summary>
        public Diagnostic? OfACall { get; init; }

        /// <summary>Whether it rests on what one caller gives, so that <see cref="OfACall"/> is what is said.</summary>
        public bool RestsOnCaller { get; init; }
    }

    /// <summary>Gives a warning, or holds it while a solver reads.</summary>
    /// <param name="warning">The warning.</param>
    /// <param name="ofNone">
    /// Whether it says what no value or no path does. One that says what some value may do stays true however much more a
    /// later reading finds, so it is given even where the solver never settles.
    /// </param>
    public void Give(Diagnostic warning, bool ofNone) => Give(new Held(warning, ofNone));

    /// <inheritdoc cref="Give(Diagnostic, bool)"/>
    public void Give(Held warning)
    {
        if (holding is not null)
        {
            holding.Add(warning);
        }
        else if (warning is { RestsOnCaller: true, OfACall: { } ofACall })
        {
            if (!once.Contains(warning.Warning) && saidOfACall.TryAdd(warning.Warning, ofACall))
                given.Add(ofACall);
        }
        else if (once.Add(warning.Warning))
        {
            if (saidOfACall.TryGetValue(warning.Warning, out var said))
                given[given.IndexOf(said)] = warning.Warning;
            else
                given.Add(warning.Warning);
        }
    }

    /// <summary>
    /// The warnings of a body read with what one caller gives it, each said of that call alone but where the body gives it for every caller
    /// (docs/decisions/0304-a-claim-covers-only-the-strings-calls-and-names-that-meet.md).
    /// </summary>
    /// <param name="warnings">What the reading gave.</param>
    /// <param name="ofEveryCall">What the body gives read with nothing known of its caller, asked for only where one of them may rest on that; null where it isn't at hand.</param>
    public static IReadOnlyList<Held> OfOneCaller(IReadOnlyList<Held> warnings, Func<IReadOnlySet<Diagnostic>>? ofEveryCall)
    {
        if (!warnings.Any(IsOpen))
            return warnings;
        var every = ofEveryCall?.Invoke();
        return [.. warnings.Select(w => !IsOpen(w) ? w : every?.Contains(w.Warning) == true ? w with { OfACall = null } : w with { RestsOnCaller = true })];

        static bool IsOpen(Held warning) => warning is { OfACall: not null, RestsOnCaller: false };
    }

    /// <summary>Gives the warnings of a result kept from before.</summary>
    /// <param name="warnings">What <see cref="Recording"/> gave with it.</param>
    public void Again(IEnumerable<Held> warnings)
    {
        foreach (var held in warnings)
            Give(held);
    }

    /// <summary>Works out a result that is kept, with the warnings to give each time it is used (<see cref="Again"/>).</summary>
    public (T Result, IReadOnlyList<Held> Warnings) Recording<T>(Func<T> work)
    {
        var (result, warnings) = Holding(work);
        Again(warnings);
        return (result, warnings);
    }

    /// <summary>Works out a result that rests on nothing its reader holds, such as a view's, so that its warnings are true whether or not that reader settles.</summary>
    public T Apart<T>(Func<T> work)
    {
        var outer = holding;
        holding = null;
        try
        {
            return work();
        }
        finally
        {
            holding = outer;
        }
    }

    /// <summary><see cref="FixedPoint.Iterate"/>, giving the warnings of the last pass alone, and of one that didn't settle only those that stay true.</summary>
    /// <param name="start">Where the iteration starts.</param>
    /// <param name="step">One pass.</param>
    /// <param name="widen">The solver's widening.</param>
    /// <param name="settles">Whether a pass that stopped the iteration is an answer all the same: a body read whole that assumed nothing.</param>
    public Iteration<T> Settle<T>(T start, Func<T, Pass<T>> step, Func<T, T, T>? widen = null, Func<bool>? settles = null)
    {
        IReadOnlyList<Held> last = [];
        var iteration = FixedPoint.Iterate(
            start,
            current =>
            {
                (var pass, last) = Holding(() => step(current));
                return pass;
            },
            widen);
        var settled = iteration.End == IterationEnd.Settled || (iteration.End == IterationEnd.Stopped && settles?.Invoke() == true);
        Again(last.Where(w => settled || !w.OfNone));
        return iteration;
    }

    /// <summary>Reads a text once that may run again from what this reading doesn't know, giving only the warnings that stay true.</summary>
    public T Once<T>(Func<T> work)
    {
        var (result, warnings) = Holding(work);
        Again(warnings.Where(w => !w.OfNone));
        return result;
    }

    /// <summary>Works out a result that is kept, with its warnings and without giving them, since what is given each time may name other places than the work did (<see cref="Summaries.Recorded"/>).</summary>
    public (T Result, IReadOnlyList<Held> Warnings) Holding<T>(Func<T> work)
    {
        var outer = holding;
        var mine = holding = [];
        try
        {
            return (work(), mine);
        }
        finally
        {
            holding = outer;
        }
    }
}
