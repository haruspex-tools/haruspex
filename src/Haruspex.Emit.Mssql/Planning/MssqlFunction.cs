using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.Emit.Mssql.Planning;

/// <summary>One procedure's or query file's function, decided before anything is written: what it is named, sends and reads.</summary>
/// <param name="Name">The function's name: the object's settled name with a lower-case first word (<c>getOrder</c>).</param>
/// <param name="Procedure">The procedure or query file.</param>
/// <param name="Bindings">Its parameters, in declared order, but for those it leaves out (<see cref="LeftOut"/>).</param>
/// <param name="Results">How each result set is read, in order; null when its results can't be listed, and the function hands over every result set as it arrives.</param>
internal sealed record MssqlFunction(string Name, IrObject Procedure, EquatableArray<Binding> Bindings, EquatableArray<IrEncoding>? Results)
{
    /// <summary>
    /// For a query file, what <c>sp_executesql</c> is sent: the text to run, and the declaration of its parameters
    /// (<c>@order_id int, @note nvarchar(40)</c>), empty when it has none; null for a procedure, which is executed by its name.
    /// </summary>
    public (string Text, string Declaration)? Batch { get; init; }

    /// <summary>
    /// For a procedure, the name it is executed by, every part of its id bracketed (<see cref="ProcedureNames"/>); null for a query file,
    /// which runs through <c>sp_executesql</c>.
    /// </summary>
    public string? Executed { get; init; }

    /// <summary>Whether a call may end with a return code other than 0, which then comes back as <c>returnValue</c>.</summary>
    public bool ReturnsCode => Procedure.ReturnsCode;

    /// <summary>
    /// Whether the function returns its one result set itself, rather than an object naming it: when there is one (or the sets
    /// can't be listed, and come back as one value), unnamed, no <c>OUTPUT</c> parameter, and no return code worth handing back
    /// (<c>docs/decisions/0060-a-call-returns-its-one-result-itself.md</c>). A named set is always returned under its name
    /// (<c>docs/decisions/0070-a-procedure-s-result-sets-are-named-all-or-none.md</c>).
    /// </summary>
    public bool ReturnsResultAlone => Results is null or [_] && !NamesSets && !HasOutput && !ReturnsCode;

    /// <summary>Whether the procedure's result sets are named, each returned under its name.</summary>
    public bool NamesSets => Procedure.SetNames is not null;

    /// <summary>Whether the function returns nothing: no result set, no <c>OUTPUT</c> parameter, no return code worth handing back.</summary>
    public bool ReturnsNothing => Results is [] && !HasOutput && !ReturnsCode;

    /// <summary>
    /// How many result sets every call returns: those listed before the first that may be missing (<see cref="IrResult.MayBeMissing"/>).
    /// A set whose statement may not run, and every one after it, may be missing from what arrives (the IR's reader convention pads
    /// them); one before it can't be, so a call that returns fewer is a database out of step. A <c>FOR JSON</c> result that may be
    /// absent, because no rows matched, still arrives, as a set of one row of empty text (observed), so it counts. A declared
    /// absence, which doesn't say how, is missing, which stops the count and only checks less.
    /// </summary>
    public int SetsAlwaysReturned =>
        Procedure.Results is { } results ? results.TakeWhile(r => !r.MayBeMissing).Count() : 0;

    /// <summary>
    /// The keys the function returns beside the sets, its <c>OUTPUT</c> parameters' values and its return code, which no set may be
    /// named, since a set is returned under its own name beside them. The IR allows them, being any identifier: they are this
    /// emitter's keys, not the format's (<c>docs/decisions/0070-a-procedure-s-result-sets-are-named-all-or-none.md</c>).
    /// </summary>
    public static IReadOnlyList<string> KeysBesideSets { get; } = ["output", "returnValue"];

    /// <summary>
    /// The keys of the <c>OUTPUT</c> parameters with a default that the driver can't receive: the function refuses a value for one, binds nothing
    /// and hands nothing back, as if the procedure had none
    /// (<c>docs/decisions/0208-an-output-parameter-that-can-t-be-received-is-left-out-where-it-has-a-default.md</c>).
    /// </summary>
    public EquatableArray<string> LeftOut { get; init; } = [];

    /// <summary>Whether the function takes the parameters' object: where every parameter is left out too, so that a value given for one is refused.</summary>
    public bool TakesParameters => Bindings.Count > 0 || LeftOut.Count > 0;

    /// <summary>Whether the function hands back <c>OUTPUT</c> parameters' values.</summary>
    public bool HasOutput => Bindings.Any(b => b.IsOutput);

    /// <summary>
    /// What the function hands back, by name, in order: each result set, the <c>OUTPUT</c> parameters, and the return code when one
    /// other than 0 may come back. A named set is its name, however many there are; otherwise one result set (or results that
    /// can't be listed, which come back as one value) is <c>result</c>, several are <c>result1</c>, <c>result2</c> and so on;
    /// then <c>output</c>, then <c>returnValue</c>. A function with only an unnamed <c>result</c> returns it itself
    /// (<see cref="ReturnsResultAlone"/>), and one with none returns nothing.
    /// </summary>
    public EquatableArray<string> Returned =>
    [
        .. Results switch
        {
            not null when Procedure.SetNames is { } names => names,
            null or [_] => ["result"],
            var many => many.Select((_, i) => "result" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)),
        },
        .. HasOutput ? ["output"] : Array.Empty<string>(),
        .. ReturnsCode ? ["returnValue"] : Array.Empty<string>(),
    ];
}
