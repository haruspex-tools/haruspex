using Haruspex.Ir;

namespace Haruspex.Emit.TypeScript;

/// <summary>
/// What every TypeScript module says above an <c>OUTPUT</c> parameter: that a caller may leave it out, and what becomes of the value it holds
/// when the procedure ends. One with a default isn't sent when it is left out, so that the default applies, and a parameter that isn't sent has nothing to come back. The modules are written for any driver, so it says only what holds of them all.
/// </summary>
internal static class OutputParameterNotes
{
    private const string MayBeLeftOut = "An OUTPUT parameter: it may be left out";

    /// <summary>
    /// The sentence for <paramref name="parameter"/>, whose value comes back <paramref name="how"/>, as said after "with the results"; or that
    /// it comes back only where the driver can receive it, for <c>xml</c>, <c>json</c> and a type that isn't known. The mssql driver fails a call that gives one of most
    /// of them (<c>MssqlDriverObservationTests.An_xml_output_parameter_fails_the_call_whatever_it_is_bound_as</c>, and those after it).
    /// </summary>
    public static string Of(IrParameter parameter, string how = "") =>
        parameter.IsJsonType || parameter.Type is IrUnknownType or IrScalar { Kind: IrScalarKind.Xml }
            ? MayBeLeftOut + ". What it holds when the procedure ends comes back only through a driver that can receive a value of its type, which not every driver can."
            : parameter.MayBeLeftOut
            ? MayBeLeftOut + ", and its default then applies. What it holds when the procedure ends comes back only when it is given a value, with the results" + how + "."
            : MayBeLeftOut + ", and what it holds when the procedure ends comes back with the results" + how + ".";
}
