using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Emit.TypeScript.Planning;

/// <summary>Where a procedure or a query file is defined, for a refusal that only its SQL can cure.</summary>
internal static class ProcedurePlace
{
    /// <summary>The place, or null when the IR's text for it is no place, as one another tool wrote may be.</summary>
    public static SourceLocation? Of(IrObject obj) => SourceLocation.TryParse(obj.At, out var place) ? place : null;
}
