using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A variable (137) or table variable (1087) a module reads or sets without declaring it before, which SQL Server refuses as it parses the text, reached or not and over a missing table too
/// (observed: <c>UndeclaredVariableObservationTests</c>).
/// </summary>
/// <remarks>
/// A name is declared from the end of its <c>DECLARE</c>, so <c>DECLARE @a int, @b int = @a</c> is refused, and for the rest of the text, whatever block it is in and though a
/// <c>GOTO</c> skips it. Names compare by the server's collation, which no project records, so one that may be a declared one's is taken for it: the server creates a procedure that
/// declares <c>@ａ</c>, in full width, and reads <c>@a</c>.
/// </remarks>
public static class UndeclaredName
{
    /// <summary>The first in a module and where it starts; null where there is none.</summary>
    /// <param name="definition">A module's statements, or the one query of a view or inline function.</param>
    /// <param name="parameters">Its parameters' names.</param>
    /// <param name="returned">The table a function returns, which its body fills by its name and whose constraints may read a variable; null for any other module.</param>
    public static (ModuleRefusal Why, int Offset)? First(TSqlFragment definition, IEnumerable<string> parameters, DeclaredTable? returned)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(parameters);
        var finder = new Finder();
        definition.Accept(finder);
        List<TSqlFragment?> constraints = [.. (returned?.Columns ?? []).SelectMany(c => new[] { c.ComputedExpression, c.Default }), .. (returned?.Checks ?? []).Select(c => c.Expression)];
        foreach (var held in constraints)
            held?.Accept(finder);
        List<string> before = [.. parameters, .. returned is null ? [] : new[] { returned.Name }];
        foreach (var (name, at, isTable) in finder.Used.OrderBy(u => u.At))
        {
            if (!before.Concat(finder.Declared.Where(d => d.From <= at).Select(d => d.Name)).Any(d => NameComparison.Server.May(d, name)))
                return (ModuleRefusal.UndeclaredName(name, isTable, isLater: finder.Declared.Any(d => NameComparison.Server.May(d.Name, name))), at);
        }

        return null;
    }

    private sealed class Finder : TSqlFragmentVisitor
    {
        public List<(string Name, int From)> Declared { get; } = [];

        public List<(string Name, int At, bool IsTable)> Used { get; } = [];

        public override void Visit(DeclareVariableStatement node) => Declared.AddRange(node.Declarations.Select(d => (d.VariableName.Value, node.StartOffset + node.FragmentLength)));

        public override void Visit(DeclareTableVariableStatement node) => Declared.Add((node.Body.VariableName.Value, node.StartOffset + node.FragmentLength));

        public override void Visit(VariableReference node) => Used.Add((node.Name, node.StartOffset, false));

        public override void ExplicitVisit(VariableTableReference node) => Used.Add((node.Variable.Name, node.StartOffset, true));

        /// <summary>Only the value passed: the name before it is the callee's parameter.</summary>
        public override void ExplicitVisit(ExecuteParameter node) => node.ParameterValue?.Accept(this);

        /// <summary>A <c>KILL</c> takes no variable, declared or not (102).</summary>
        public override void ExplicitVisit(KillStatement node)
        {
        }
    }
}
