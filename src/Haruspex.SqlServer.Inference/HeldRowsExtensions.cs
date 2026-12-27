using Haruspex.Ir;

namespace Haruspex.SqlServer.Inference;

/// <summary>How <see cref="HeldRows"/> add and meet.</summary>
internal static class HeldRowsExtensions
{
    /// <summary>The rows after a statement adds <paramref name="added"/>: a second one that may add a row makes it any number.</summary>
    public static HeldRows Plus(this HeldRows held, HeldRows added) => held == HeldRows.None ? added : added == HeldRows.None ? held : HeldRows.Many;

    /// <summary>The rows after either of two paths: the greater.</summary>
    public static HeldRows Or(this HeldRows held, HeldRows other) => (held, other) switch
    {
        (HeldRows.Many, _) or (_, HeldRows.Many) => HeldRows.Many,
        (HeldRows.OneUnlessRepeated, _) or (_, HeldRows.OneUnlessRepeated) => HeldRows.OneUnlessRepeated,
        (HeldRows.AtMostOne, _) or (_, HeldRows.AtMostOne) => HeldRows.AtMostOne,
        _ => HeldRows.None,
    };

    /// <summary>The rows as a read of the table counts them were every row that filled it read committed, for the warning HAR2111 alone.</summary>
    public static IrCardinality AsCommitted(this HeldRows held) => held == HeldRows.Many ? IrCardinality.Many : IrCardinality.AtMostOne;

    /// <summary>The rows a query puts in a table.</summary>
    public static HeldRows AsHeld(this Row row) =>
        row.Rows != IrCardinality.Many ? HeldRows.AtMostOne : row.CommittedRows != IrCardinality.Many ? HeldRows.OneUnlessRepeated : HeldRows.Many;
}
