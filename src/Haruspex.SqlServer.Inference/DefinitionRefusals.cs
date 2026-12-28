using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The first refusal of a table's whole definition (<see cref="RefusedTable"/>): a table or table type of the project, a table variable or the
/// table a function returns.
/// </summary>
/// <remarks>
/// The server makes a table variable, and the table a function returns, before it resolves anything the module names, so it refuses the module for one over a
/// missing table too (observed). A table variable's names are compared by the server's collation, and those of the table a function returns by that and the
/// database's: two that either takes for one are refused (observed: <c>NameCollationObservationTests</c>).
/// </remarks>
/// <param name="types">The types of expressions.</param>
/// <param name="binder">The binder of the text the definition is in.</param>
/// <param name="model">The project's model.</param>
/// <param name="created">Whether SQL Server surely creates a type or table the definition names, before what holds it.</param>
internal sealed class DefinitionRefusals(OperandTypes types, Binder binder, DatabaseModel model, Func<SchemaObject, bool> created)
{
    /// <summary>The first refusal of <paramref name="table"/>, or null.</summary>
    /// <param name="table">The table.</param>
    /// <param name="isVariable">Whether a statement declares it, rather than a function's <c>RETURNS</c>.</param>
    /// <param name="expression">The first refusal of its expressions, or null.</param>
    /// <param name="ofComputed">Whether that is a computed column's.</param>
    /// <param name="refused">Where every refusal of its expressions starts: what else isn't surely accepted may have one that haruspex doesn't check.</param>
    public ModuleRefusal? First(ITable table, bool isVariable, PlacedRefusal? expression, bool ofComputed, IReadOnlyList<int> refused)
    {
        var (shown, names) = table switch
        {
            DeclaredTable variable when isVariable => ($"the table variable {variable.Name}", NameComparison.Server),
            DeclaredTable returned => ($"the table {returned.Name} it returns", model.Names),
            _ => ("it", model.Names),
        };
        var why = RefusedTable.Of(model, names, table, shown, expression, ofComputed, MayHoldAnother, created);
        return table is not DeclaredTable ? why : why is null ? null : why with { OverMissingNames = true };

        bool MayHoldAnother() => new AcceptedDefinitions(types, model, binder, table).Doubts(alone: true)
            .Any(d => d.Expression is not { } doubted || !refused.Any(r => r >= doubted.StartOffset && r < doubted.StartOffset + doubted.FragmentLength));
    }
}
