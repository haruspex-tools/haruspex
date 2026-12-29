using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.SqlServer.Inference;

/// <summary>What a field of a JSON object says of itself beside its type, which the equality of <see cref="FieldShape"/> leaves out: two readings that differ in it alone are two.</summary>
internal sealed record FieldFacts(EquatableArray<IrSourceColumn> From, string? Description, string? LeftOutBecause, SentType? Sent)
{
    /// <summary>What <paramref name="field"/> says.</summary>
    public static FieldFacts Of(FieldShape field) => new(field.From, field.Description, field.LeftOutBecause, field.Sent);
}
