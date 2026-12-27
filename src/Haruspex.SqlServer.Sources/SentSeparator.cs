namespace Haruspex.SqlServer.Sources;

/// <summary>A <c>GO</c> followed by <c>;</c>, which a client doesn't read as a separator (<see cref="JoinedBatches"/>).</summary>
/// <param name="Start">The offset of its <c>GO</c>.</param>
/// <param name="End">Where what stands on its line ends.</param>
/// <param name="Line">The line of its <c>;</c>.</param>
/// <param name="Column">The column of its <c>;</c>.</param>
/// <param name="IsText">Whether the client sends the line on, as it does <c>GO;</c>; otherwise it drops the line, as one does <c>GO ;</c>.</param>
internal readonly record struct SentSeparator(int Start, int End, int Line, int Column, bool IsText);
