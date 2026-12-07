using Haruspex.Ir;

namespace Haruspex.Config;

/// <summary>
/// A declaration in the config file that a baseline read from its source can't take, left out of it, so that the baseline's own
/// inference stands where the declaration would have applied (<see cref="HaruspexConfig.AppliedToBaseline"/>).
/// </summary>
/// <param name="Entry">The entry as a message names it: <c>columns["shop.orders.meta"]</c>, <c>procedures["shop.get_order"].results</c>.</param>
/// <param name="Via">What a claim resting on the declaration names (<see cref="IrOverride.Via"/>), or for declared results the procedure.</param>
/// <param name="Setting">The setting of the claims that rest on it.</param>
/// <param name="Why">Why the baseline can't take it, as a clause.</param>
/// <param name="Present">
/// Whether the baseline has what the entry names. Where it hasn't (a column, parameter or function the release adds), nothing in it
/// reads what the declaration types, so leaving it out changes nothing the baseline infers.
/// </param>
public sealed record BaselineLeftOut(string Entry, string Via, IrOverrideSetting Setting, string Why, bool Present);
