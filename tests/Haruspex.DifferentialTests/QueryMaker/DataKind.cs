namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>The kinds of data set a batch runs every procedure against.</summary>
internal enum DataKind
{
    /// <summary>Every table empty: aggregates over no rows, outer joins with nothing to match, results with no row.</summary>
    Empty,

    /// <summary>NULL wherever allowed, and the edges of every type: empty and full-length strings, extreme numbers and dates.</summary>
    Edges,

    /// <summary>Few values, repeated: many children to one parent, rows alike but for their key, and a table left empty.</summary>
    Duplicates,

    /// <summary>Ordinary values, with some NULLs and edges.</summary>
    Random,
}
