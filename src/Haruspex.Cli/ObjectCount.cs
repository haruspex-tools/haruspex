using System.Globalization;
using Haruspex.Ir;

namespace Haruspex.Cli;

/// <summary>Objects counted by what they are, in the command line's messages: <c>1 procedure</c>, <c>2 procedures and 1 query file</c>.</summary>
internal static class ObjectCount
{
    /// <summary>The objects counted, as one phrase.</summary>
    public static string Of(IReadOnlyCollection<IrObject> objects) => EnglishList.Of(
    [
        .. objects.GroupBy(o => o.Kind).OrderBy(g => g.Key).Select(g =>
            string.Create(CultureInfo.InvariantCulture, $"{g.Count()} {(g.Key == IrObjectKind.Query ? "query file" : "procedure")}{(g.Count() == 1 ? "" : "s")}")),
    ]);
}
