using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server refuses a module for because a <c>CAST</c>, <c>CONVERT</c>, <c>TRY_CAST</c> or <c>TRY_CONVERT</c> is between types that
/// don't convert (529; every pair in every form observed: <c>CastGridTests</c>). Nothing is said where the value's type isn't known exactly,
/// nor at a level it wasn't observed at (docs/decisions/0235).
/// </summary>
/// <param name="types">The types of expressions.</param>
/// <param name="level">The database's compatibility level, or null where it isn't known.</param>
internal sealed class CastRefusals(OperandTypes types, int? level) : ICreateCheck
{
    private readonly bool observed = ModuleRefusal.ObservedAt(level);

    /// <inheritdoc/>
    public void Check(TSqlFragment node, CreateScope scope, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(found);
        (ScalarExpression Value, DataTypeReference Target)? cast = node switch
        {
            CastCall call => (call.Parameter, call.DataType),
            ConvertCall call => (call.Parameter, call.DataType),
            TryCastCall call => (call.Parameter, call.DataType),
            TryConvertCall call => (call.Parameter, call.DataType),
            _ => null,
        };
        if (!observed || cast is not var (value, target) || scope.TypeOf(value) is not { Type: { } from } given || types.OfTarget(target) is not { Type.Type: var to } taken)
            return;
        if (ImplicitConversion.KindOf(from, to) == ConversionKind.Refused)
        {
            found.Add(new PlacedRefusal(node, node.StartOffset + node.FragmentLength, new ModuleRefusal(
                $"{FragmentText.OneLine(node)} converts {given.Text} to {taken.Text}, which SQL Server refuses (error 529)",
                $"give it a value of a type that converts to {taken.Text}")));
        }
    }
}
