using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// A statement that assigns a variable it also reads: SELECT @a = …, @b = @a, and an UPDATE's or a MERGE's SET list. README.md in
// this folder ("A statement that assigns a variable it reads") gives the model, and
// docs/decisions/0219-a-statement-that-assigns-a-variable-it-reads-assumes-no-order.md why it assumes no order; the observations
// are StatementFlowObservationTests.Assignments in the differential tests.
internal sealed partial class Walker
{
    /// <summary>
    /// The state a statement that assigns variables reads them in: the least fixed point of joining the state before it with
    /// what one pass of its assignments leaves, read in that state. Each row may read what an earlier assignment of the same row
    /// or of an earlier row gave, and the order within a row differs from one statement to another (observed: left to right in a
    /// SELECT and an UPDATE's variables, an UPDATE's columns after all its variables, a MERGE's in no order of the text), so no
    /// order is assumed: every value any assignment gives, from any value it may read, is in the state returned, and so is every
    /// value the statement can read, by induction on its reads. A statement that reads none of the variables it assigns is read
    /// in <paramref name="state"/> unchanged, where one pass is exact.
    /// </summary>
    /// <param name="statement">The statement: a SELECT that assigns, an UPDATE or a MERGE.</param>
    /// <param name="state">The state before it.</param>
    /// <param name="pass">What one pass of its assignments leaves, read in the state given.</param>
    /// <param name="reads">
    /// Whether it may read what it assigns: <see cref="ReadsWhatItAssigns"/>, or for a SELECT of exactly one row
    /// <see cref="ReadsAnotherAssignment"/>.
    /// </param>
    private FlowState Settled(TSqlStatement statement, FlowState state, Func<FlowState, FlowState> pass, bool reads)
    {
        if (!reads)
            return state;

        var at = At(statement);
        var iteration = summaries.Warnings.Settle(
            state,
            head =>
            {
                var next = pass(head);
                return blocker is null ? Pass<FlowState>.To(FlowState.Join(state, next, at)) : Pass<FlowState>.Stop();
            },

            // JSON built from itself row after row (SELECT @j = JSON_QUERY(@j, '$.a') FROM …) grows at every pass, as in a loop.
            widen: (head, next) => Widened(head, next, at, "from row to row in the statement"));

        if (iteration.End == IterationEnd.Unsettled)
            blocker ??= new UnknownShape(IrUnknownReason.UnsupportedStatement, $"What the statement assigns to the variables it reads reached no fixed point in {FixedPoint.MostPasses} passes.", at);
        return iteration.Last;
    }

    /// <summary>
    /// Whether <paramref name="statement"/> reads a variable it assigns: anywhere in it, its filter and OUTPUT included, or by a
    /// compound assignment such as <c>@t += …</c>, which reads the variable it sets. A compound assignment that reads nothing else gives only
    /// its type's facts, which a second pass finds again, so counting it is a caution: no input is known that needs it.
    /// </summary>
    private bool ReadsWhatItAssigns(TSqlStatement statement)
    {
        var found = new AssignedAndRead();
        statement.Accept(found);
        var assigned = found.Targets.Select(t => Resolved(t).Name).ToHashSet();
        return found.Compound || found.Reads.Any(r => !found.Targets.Contains(r) && assigned.Contains(Resolved(r).Name));
    }

    /// <summary>
    /// Whether a SELECT of exactly one row may read what it assigns: where an assignment reads a variable another assignment of
    /// its list sets, which it may run before. Its filter is read before the row is there to assign, and an assignment's own
    /// expression before it assigns, so on one row a variable read only there holds the value from before the statement:
    /// <c>SELECT @j = (SELECT JSON_QUERY(@j) AS c FOR JSON PATH)</c> nests it once.
    /// </summary>
    private bool ReadsAnotherAssignment(QuerySpecification query)
    {
        var assignments = query.SelectElements.Cast<SelectSetVariable>().ToList();
        var names = assignments.Select(a => Resolved(a.Variable).Name).ToList();
        for (var i = 0; i < assignments.Count; i++)
        {
            var found = new AssignedAndRead();
            assignments[i].Expression.Accept(found);
            var others = names.Where((_, j) => j != i).ToHashSet();
            if (found.Reads.Any(r => others.Contains(Resolved(r).Name)))
                return true;
        }

        return false;
    }

    /// <summary>The variables a statement assigns, every variable reference in it, and whether any assignment is compound.</summary>
    private sealed class AssignedAndRead : TSqlFragmentVisitor
    {
        public HashSet<VariableReference> Targets { get; } = new(ReferenceEqualityComparer.Instance);

        public List<VariableReference> Reads { get; } = [];

        public bool Compound { get; private set; }

        public override void Visit(SelectSetVariable node) => Assigns(node.Variable, node.AssignmentKind);

        public override void Visit(AssignmentSetClause node)
        {
            if (node.Variable is { } variable)
                Assigns(variable, node.AssignmentKind);
        }

        public override void Visit(VariableReference node) => Reads.Add(node);

        private void Assigns(VariableReference variable, AssignmentKind kind)
        {
            Targets.Add(variable);
            Compound |= kind != AssignmentKind.Equals;
        }
    }
}
