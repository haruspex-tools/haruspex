namespace Haruspex.Ir;

/// <summary>
/// Every value equals one of the items under the database's string comparison, which may ignore case, accents and trailing spaces:
/// <c>'Open '</c> can pass a check for <c>'open'</c>. True of the database, but not an exact set, so an emitter must not treat it as
/// one.
/// </summary>
public sealed record IrCollationMatch : IrValueMatch;
