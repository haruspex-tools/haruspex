using Haruspex.Ir;

namespace Haruspex.SqlServer.Inference;

/// <summary>How <see cref="HeldRows"/> add and meet.</summary>
internal static class HeldRowsExtensions
{
    /// <summary>The rows after a statement adds <paramref name="added"/>: a second one that may add a row makes it any number.</summary>
    public static HeldRows Plus(this HeldRows held, HeldRows added) => held == HeldRows.None ? added : added == HeldRows.None ? held : HeldRows.Many;

    /// <summary>The rows after either of two paths: the greater.</summary>
    public static HeldRows Or(this HeldRows held, HeldRows other) =>
        held == other ? held : held == HeldRows.Many || other == HeldRows.Many ? HeldRows.Many : HeldRows.AtMostOne;

    /// <summary>The rows as a read of the table counts them.</summary>
    public static IrCardinality AsRead(this HeldRows held) => held == HeldRows.Many ? IrCardinality.Many : IrCardinality.AtMostOne;

    /// <summary>The rows a query puts in a table, were every row it reads committed (<see cref="Row.CommittedRows"/>).</summary>
    public static HeldRows AsHeld(this IrCardinality rows) => rows == IrCardinality.Many ? HeldRows.Many : HeldRows.AtMostOne;
}
