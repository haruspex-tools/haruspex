using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using static Haruspex.SqlServer.Inference.Typer;

namespace Haruspex.SqlServer.Inference;

// A permanent table's vector(n) column is n numbers wherever it is read, as an assumption the project's README states: nothing follows
// what a write stored to a later read. An OUTPUT gives back what its own statement stored, so there the value is followed (decision 0184).
internal sealed partial class Walker
{
    /// <summary>
    /// What <c>inserted</c> holds in the <c>OUTPUT</c> of a write to a permanent table, <paramref name="inserted"/>, but for each <c>vector(n)</c>
    /// column the statement may give a vector that isn't known to hold n (<see cref="Unchecked(Shape, Value)"/>): that value's unknown. A
    /// computed column holds no vector that is claimed. A temporary table or table variable already holds what was written to it
    /// (<see cref="Value.Held"/>).
    /// </summary>
    /// <param name="inserted">What the table's columns declare.</param>
    /// <param name="spec">The write.</param>
    /// <param name="with">Its WITH.</param>
    /// <param name="columns">The columns of the table written, by the names the target gives them, one for each value of <paramref name="inserted"/>.</param>
    /// <param name="before">The state the write reads.</param>
    /// <param name="at">The statement.</param>
    private LocalRelationValues GivenBack(LocalRelationValues inserted, DataModificationSpecification spec, WithCtesAndXmlNamespaces? with, EquatableArray<WrittenColumn> columns, FlowState before, SourceLocation at)
    {
        if (inserted.Values is not { } values || !values.Any(v => IsVector(v.Shape)))
            return inserted;

        var written = typer.WithCtes(with, Reading(before), scope => VectorsWritten(spec, columns, scope, at).ToList(), why => [(null, Value.Unknown(why))]);

        // Two of a CTE's names may be of one column of the table, so what is written by either is given back by both.
        bool Gives(WrittenColumn column, string? name) => name is null
            || columns.Any(c => ReferenceEquals(c.Column, column.Column) && model.Names.Compare(c.Name, name) != NameMatch.Different);
        Value After(Value declared, WrittenColumn column) => IsVector(declared.Shape)
            && written.Where(w => Gives(column, w.Column)).Select(w => Unchecked(declared.Shape, w.Value)).FirstOrDefault(why => why is not null) is { } passed
            ? Value.Unknown(passed)
            : declared;
        return inserted with { Values = [.. values.Select((v, i) => After(v, columns[i]))] };
    }

    /// <summary>
    /// Each value the statement writes, by the name of its column, or null for one that may go to any column. <c>DEFAULT</c> writes what the
    /// table's own declaration does, which is no value of the statement's.
    /// </summary>
    private IEnumerable<(string? Column, Value Value)> VectorsWritten(DataModificationSpecification spec, EquatableArray<WrittenColumn> columns, ReadScope scope, SourceLocation at)
    {
        switch (spec)
        {
            case InsertSpecification insert:
                return Row(insert.InsertSource, insert.Columns, scope);
            case UpdateSpecification update:
                return Assigned(update.SetClauses, typer.Attach(scope.In(binder.BindUpdate(update, scope.Names).Scope)), Binder.WrittenSource(update.Target, null, alone: update.FromClause is null));
            case MergeSpecification merge:
                var joined = typer.Attach(scope.In(binder.BindMerge(merge, scope.Names).Scope));
                return merge.ActionClauses.SelectMany(clause => clause.Action switch
                {
                    UpdateMergeAction update => Assigned(update.SetClauses, joined, Binder.WrittenSource(merge.Target, merge.TableAlias, alone: false)),
                    InsertMergeAction insert => Row(insert.Source, insert.Columns, joined),
                    _ => [],
                });
            default:
                return [];
        }

        IEnumerable<(string?, Value)> Row(InsertSource source, IList<ColumnReferenceExpression> listed, ReadScope reading)
        {
            if (source is ValuesInsertSource { IsDefaultValues: true })
                return [];
            var names = listed.Count == 0
                ? [.. columns.Where(c => c.Column is not ({ IsIdentity: true } or { IsComputed: true })).Select(c => c.Name)]
                : listed.Select(c => Binder.IsNamed(c) ? Binder.WrittenColumn(c) : null).ToList();
            if (InsertedRows(source, names.Count, at, reading).Values is not { } rows)
                return [(null, Value.Unknown(Unsupported(IrUnknownReason.UnsupportedStatement, $"Which values the statement at {at} writes in each column of {Text(spec.Target)} is not known.", at)))];
            var defaults = source is ValuesInsertSource { RowValues: var given } && given.Count == rows.Count ? given : null;
            return rows.SelectMany((row, n) => row.Select((value, i) => (names[i], value)).Where((_, i) => defaults?[n].ColumnValues[i] is not DefaultLiteral));
        }

        IEnumerable<(string?, Value)> Assigned(IEnumerable<SetClause> clauses, ReadScope reading, IList<Identifier>? source) =>
            clauses.OfType<AssignmentSetClause>()
                .Where(set => set.Column is not null && set.NewValue is not DefaultLiteral)
                .Select(set => (Binder.IsNamed(set.Column) ? Binder.WrittenColumn(set.Column) : null, typer.AssignedValue(set.AssignmentKind, set.Variable, set.Column, set.NewValue, reading, set, source).Value));
    }
}
