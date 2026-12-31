using System.Collections.Immutable;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// What the relations and variables a query reads hold: a CTE (a recursive one by its fixed point), a derived table, the
// body's own tables as declared, a variable as the state holds it, and a literal integer. README.md in this folder ("The
// state", "CTEs") gives the rules and the observations they rest on (StatementFlowObservationTests).
internal sealed partial class Typer
{
    internal static EquatableArray<IrNullReason> Because(IrNullRule rule, LocalName name, Shape shape) =>
        shape is UnknownShape unknown ? [new IrNullReason(rule, name.Text), new IrNullReason(IrNullRule.Unknown, unknown.At.ToString())] : [new IrNullReason(rule, name.Text)];

    /// <summary>The type a variable or parameter is declared with, as <see cref="DeclaredShape(SqlType, SourceLocation, LocalName, out bool)"/> gives it; null for one undeclared.</summary>
    internal Shape? DeclaredShape(VariableResolution resolved) => resolved switch
    {
        ParameterVariable parameter => DeclaredShape(parameter.Parameter.Type, parameter.Parameter.At, resolved.Name, out _),
        LocalVariable local => DeclaredShape(local.Type, local.At, local.Name, out _),
        UndeclaredVariable or CaseVariantVariable => null,
    };

    /// <summary>What a table variable holds as declared; JSON written to it is in the state (<see cref="Holding"/>).</summary>
    /// <remarks>
    /// <para>
    /// Its keys are its declaration's: one of a table type, a table-valued parameter among them, has the type's, which SQL Server
    /// enforces on every row sent or written (observed: <c>A_table_valued_parameter_s_key_refuses_a_duplicate_row</c>), and one
    /// declared with its own columns has the primary key, unique constraints and unfiltered unique indexes it declares
    /// (<c>A_table_variable_enforces_the_keys_it_declares</c>). So a query that fixes one reads at most one row, as of a table. No
    /// statement can add or remove one.
    /// </para>
    /// <para>
    /// Its columns are the type's, so a value read from one names the type's column, as a table's does (<c>sales.line_list.note</c>),
    /// both in its reasons and as where it came from (<see cref="LocalRelationValues.From"/>), which <c>haruspex explain</c> starts a
    /// derivation at.
    /// </para>
    /// </remarks>
    internal LocalRelationValues TableVariableValues(DeclaredTable definition)
    {
        var named = definition.Type?.Name.ToString() ?? definition.Name;
        return new([.. definition.Columns.Select(c => c.Name)], [.. definition.Columns.Select(c => DeclaredValue(definition, c, named, temporary: false))], null)
        {
            Keys = [.. TableKeys(definition)],
            Widths = [.. definition.Columns.Select(c => DeclaredWidths(c, DatabaseWidths))],
            From = definition.Type is { } type ? [.. type.Columns.Select(c => (EquatableArray<IrSourceColumn>)[TypeColumn(type, c)])] : null,
        };
    }

    /// <summary>A table type's column as a source of a value, named as a table's column is (<c>sales.line_list.note</c>).</summary>
    internal IrSourceColumn TypeColumn(TableType type, Column column) =>
        new($"{type.Name}.{column.Name}", column.IsComputed ? null : (ColumnShape(type, type.Name.ToString(), column) as ScalarShape)?.Type.Sql, column.At.ToString());

    /// <summary>A body's table's enforced keys, by its columns' places, each typed for comparing it with a value in its own type.</summary>
    internal IEnumerable<RelationKey> TableKeys(DeclaredTable table)
    {
        foreach (var key in SchemaRules.EnforcedKeys(table))
        {
            var ordinals = key.Columns.Select(c => table.Columns.ToList().FindIndex(d => NameComparison.Folds(d.Name, c))).ToList();
            var types = key.Columns.Select(c => SchemaRules.ResolveType(model, table.Column(c)?.Type)?.Type).ToList();
            if (ordinals.All(o => o >= 0) && types.All(t => t is not null))
                yield return new RelationKey([.. ordinals], [.. types.OfType<BuiltInType>()]);
        }
    }

    /// <summary>A variable's or parameter's type: every value it holds has been converted to it, so the type's facets hold.</summary>
    internal Shape DeclaredShape(SqlType? type, SourceLocation at, LocalName name, out bool live)
    {
        // A vector is live JSON of its declared dimensions (Typer.Vectors.cs).
        if (VectorShape(SchemaRules.ResolveType(model, type)?.Scalar, at) is { } vector)
        {
            live = true;
            return vector;
        }

        // A json value nests as JSON (observed for variables and columns), and its shape is in the data.
        live = SchemaRules.ResolveType(model, type)?.Type == BuiltInType.Json;
        return live
            ? Unsupported(IrUnknownReason.JsonShapeUnknown, $"{name} is a json variable: its shape is in the data.", at)
            : SqlTypes.ToConvertedShape(model, type, at);
    }

    /// <summary>
    /// What a variable of <paramref name="declared"/> holds once given <paramref name="value"/>: of its type, padded where the value is of another type or length, or is padded
    /// already. A short <c>binary(n)</c> or <c>nchar(n)</c> of the variable's own type may stay short, and so may a value of a type not known.
    /// </summary>
    internal static Shape GivenItsOwnType(Value value, Shape declared) =>
        declared is ScalarShape { BuiltIn: { IsFixedLength: true } to } && (TypeOf(value) is not { } from || (from == to && MayBeShort(value)))
            ? SqlTypes.AtMostWherePassedShort(declared)
            : declared;

    private Value Variable(VariableReference variable, ReadScope scope)
    {
        // What the walk says a variable or a parameter holds, which it keeps under the declared name (the state is joined, and passed to a callee, by
        // name). An inline function's body, and a scalar function's, isn't walked, and nothing there assigns a parameter: it holds its argument.
        var resolved = Binder.Resolve(variable, scope.Names);
        if (resolved is ParameterVariable && !scope.State.Variables.ContainsKey(resolved.Name) && parameters.TryGetValue(resolved.Name, out var argument))
            return argument;
        var name = resolved.Name;
        if (resolved is CaseVariantVariable variants)
            return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, variants.Why, At(variable)));
        if (resolved is UndeclaredVariable || !scope.State.Variables.TryGetValue(name, out var value))
            return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"The variable {name} is not declared.", At(variable)));

        // A cursor's query takes its variables as they were when its DECLARE ran (observed:
        // A_cursors_query_takes_its_variables_as_they_are_when_it_is_declared), not where the FETCH reads it: any value of
        // the variable's declared type, which every assignment converts to, or null.
        // A vector there may be one that was never checked against its type (Unchecked).
        if (scope.Fetched && DeclaredShape(resolved) is { } declared)
        {
            if (IsVector(declared))
                return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"a cursor's query takes {name} as it was when the cursor was declared, which is not followed, so it may be a vector of another length than its type's.", At(variable)));

            return Value.Computed(SqlTypes.AtMostWherePassedShort(declared), Because(IrNullRule.Variable, name, declared), value.IsLiveJson) with { IsLongJson = value.IsLongJson };
        }

        // A variable holding JSON built here holds it as text.
        return scope.State.Json.TryGetValue(new VariableSlot(name), out var slot) ? slot.Read(value) : value;
    }

    /// <summary>
    /// The value an assignment writes, and the expression it is read from: the expression assigned, or for a compound assignment
    /// <c>x op= e</c> the operation <c>x op (e)</c> it runs (<see cref="Compound"/>), which the caller converts to the variable's or
    /// the column's type as for <c>=</c> (observed: CompoundAssignmentObservationTests and ColumnCompoundAssignmentObservationTests;
    /// decisions 0224 and 0227). In <c>SET @v = c op= e</c>, which ScriptDom gives as one clause with both, the operator is the
    /// column's. The column is the target's, even where another source of the statement has one of its name (observed:
    /// The_column_read_is_the_target_s_and_every_clause_reads_the_row_before_the_update), so it is read through
    /// <paramref name="target"/>. A CASE or COALESCE over JSON assigned is the same text whether or not the server folds it
    /// (<see cref="ReadScope.FoldingMoot"/>).
    /// </summary>
    /// <param name="kind">The operator: <c>=</c>, <c>+=</c> and the rest.</param>
    /// <param name="variable">The variable assigned, when there is one.</param>
    /// <param name="column">The column assigned, when there is one: an UPDATE's or a MERGE's.</param>
    /// <param name="expression">The expression on the right.</param>
    /// <param name="scope">The scope it is read in.</param>
    /// <param name="at">The assignment, where a compound one's operation is placed.</param>
    /// <param name="target">
    /// The name of the source written, as the statement's scope knows it, by which a column written without one is read; null
    /// where the column is read by its own name, the statement having no other source.
    /// </param>
    internal (Value Value, ScalarExpression? Assigned) AssignedValue(
        AssignmentKind kind, VariableReference? variable, ColumnReferenceExpression? column, ScalarExpression expression, ReadScope scope, TSqlFragment at, IList<Identifier>? target = null)
    {
        if (kind == AssignmentKind.Equals)
            return (Expression(expression, scope.FoldingMootAt(Strip(expression))), expression);
        ScalarExpression? assigned = column is not null ? Binder.TargetsColumn(column, target) : variable;
        if (assigned is null || Compound(kind, assigned, expression, at) is not { } operation)
            return (Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"The compound assignment {Text(at)} is not modelled yet.", At(at))), null);

        return (Expression(operation, scope.FoldingMootAt(operation)), operation);
    }

    /// <summary>
    /// The operation <c>x op= e</c> runs, <c>x op (e)</c>: the right side is one operand (observed: <c>SET @i -= 1 - 1</c> leaves
    /// 10 at 10). Placed where the assignment is, so that it is located as written; built afresh at each read, as a function of
    /// the assignment alone, so the typer keeps no state. Null for an operator not listed.
    /// </summary>
    internal static BinaryExpression? Compound(AssignmentKind kind, ScalarExpression assigned, ScalarExpression expression, TSqlFragment at)
    {
        BinaryExpressionType? type = kind switch
        {
            AssignmentKind.AddEquals => BinaryExpressionType.Add,
            AssignmentKind.SubtractEquals => BinaryExpressionType.Subtract,
            AssignmentKind.MultiplyEquals => BinaryExpressionType.Multiply,
            AssignmentKind.DivideEquals => BinaryExpressionType.Divide,
            AssignmentKind.ModEquals => BinaryExpressionType.Modulo,
            AssignmentKind.BitwiseAndEquals => BinaryExpressionType.BitwiseAnd,
            AssignmentKind.BitwiseOrEquals => BinaryExpressionType.BitwiseOr,
            AssignmentKind.BitwiseXorEquals => BinaryExpressionType.BitwiseXor,
            AssignmentKind.ConcatEquals => BinaryExpressionType.Concat,
            _ => null,
        };
        return type is { } of
            ? new BinaryExpression
            {
                BinaryExpressionType = of,
                FirstExpression = assigned,
                SecondExpression = expression,
                FirstTokenIndex = at.FirstTokenIndex,
                LastTokenIndex = at.LastTokenIndex,
                ScriptTokenStream = at.ScriptTokenStream,
            }
            : null;
    }

    /// <summary>
    /// What a declared column of a temporary table or table variable holds: its type, with the facts its CHECK constraints
    /// prove, and null unless its declaration (NOT NULL, the primary key, IDENTITY) rules it out.
    /// </summary>
    internal Value DeclaredValue(DeclaredTable table, Column column, string name, bool temporary)
    {
        var where = $"{name}.{column.Name}";
        EquatableArray<IrNullReason> because = SchemaRules.IsNeverNull(model, table, column) ? [] : [new IrNullReason(IrNullRule.NullableColumn, where)];

        // A #table is created in tempdb, which does not have the database's alias types (observed: 2715), so a name there
        // does not mean this project's type. sysname is the system's own, which tempdb has, and so are the CLR types whose methods are
        // known (observed: What_a_method_on_a_temporary_table_s_column_gives_is_written_by_its_type). A table variable takes them from
        // the database (observed).
        if (temporary && column.Type is { Kind: SqlTypeKind.Named } named
            && BuiltInType.SystemAlias(named) is null && TypeMethods.Of(named) is null)
        {
            return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedSqlType, $"{where} is of the alias type {named}, which tempdb has only if it was created there.", column.At));
        }

        if (!column.IsComputed && SchemaRules.ResolveType(model, column.Type)?.Type == BuiltInType.Json)
            return new Value(Unsupported(IrUnknownReason.JsonShapeUnknown, $"{where} is a json column: its shape is in the data.", column.At), because, IsLiveJson: true) { IsLongJson = true, IsTypeJson = true };
        if (!column.IsComputed && VectorShape(SchemaRules.ResolveType(model, column.Type)?.Scalar, column.At) is { } vector)
            return new Value(vector, because, IsLiveJson: true) { IsTypeJson = false };

        var shape = ColumnShape(table, table.Name, column);
        return shape is UnknownShape { ClrType: null } unknown ? Value.Unknown(unknown) : Value.Computed(shape, because);
    }

    // ---- CTEs -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Runs <paramref name="body"/> with the CTEs of <paramref name="with"/> in scope, as binding binds them, each with what it
    /// holds attached in order, so that each may read the ones before it. A CTE is part of its statement's query, so its values
    /// pass through unchanged, live JSON included (observed).
    /// </summary>
    /// <param name="with">The statement's WITH, or null.</param>
    /// <param name="at">The statement's scope.</param>
    /// <param name="body">What reads the statement, in its scope with the CTEs.</param>
    /// <param name="failed">What a WITH that is not modelled gives.</param>
    /// <param name="warned">
    /// The statement, where its JSON may be several objects (<see cref="SeveralObjects"/>). Its rows are counted under <c>WITH XMLNAMESPACES</c>
    /// too, whose prefixes only XML reads, so <paramref name="body"/> runs for the warning alone and what it gives is dropped.
    /// </param>
    internal T WithCtes<T>(WithCtesAndXmlNamespaces? with, ReadScope at, Func<ReadScope, T> body, Func<UnknownShape, T> failed, TSqlFragment? warned = null)
    {
        if (with is null)
            return body(at);
        if (with.XmlNamespaces is not null)
        {
            if (!masksOnly && uses is null && warned is not null && SeveralObjects.IsIn(warned) && CommonTables.Repeated(with, model.Names) is null)
                _ = body(CommonTablesOf(with, at));
            return failed(Unsupported(IrUnknownReason.UnsupportedQuery, "WITH XMLNAMESPACES is not modelled yet.", At(with)));
        }

        // No reader reaches this with a repeated name today: the walker blocks such a statement first (Walker.Blocked), and a view
        // or function gives its own reason first (NotCreated). It stays, so that a new reader can't let the later CTE win.
        if (CommonTables.Repeated(with, model.Names) is var (repeated, why))
            return failed(Unsupported(IrUnknownReason.Refused, $"This query is not typed: {why}.", At(repeated)));

        return body(CommonTablesOf(with, at));
    }

    /// <summary>The scope <paramref name="at"/> with the CTEs of <paramref name="with"/>, each with what it holds attached.</summary>
    private ReadScope CommonTablesOf(WithCtesAndXmlNamespaces with, ReadScope at)
    {
        var bound = binder.BindWith(with, at.Names);
        var scope = at.In(QueryScope.Empty(null, bound.Names));
        foreach (var cte in bound.Ctes)
        {
            // Read here without a hint, and again for a hint on its name where a source has one (NamedRelation).
            var before = scope;
            var relation = new NamedRelation(hint => Hinted(cte, before, hint));
            _ = relation.Values;
            scope = scope.Naming(cte.Symbol, relation);
        }

        return scope;
    }

    /// <summary>
    /// What a CTE holds where its name has a hint. One that is scanned keeps the count of rows it would have if every key were
    /// sought, which no scan changes, so that HAR2112 can say what the scan costs: an inline function in it is read under a scan
    /// as one read uncommitted is, which takes that count away too.
    /// </summary>
    private LocalRelationValues Hinted(BoundCommonTable cte, ReadScope before, NameHint hint)
    {
        var holds = Cte(cte, before.Under(hint));
        return hint.Scans ? holds with { SoughtRows = Cte(cte, before.Under(hint with { Scans = false })).SoughtRows } : holds;
    }

    /// <param name="bound">The CTE, bound.</param>
    /// <param name="scope">The statement's scope, with the CTEs before it attached.</param>
    private LocalRelationValues Cte(BoundCommonTable bound, ReadScope scope)
    {
        var symbol = bound.Symbol;
        var name = symbol.Name;
        var at = At(symbol.Definition);
        LocalRelationValues Fails(IrUnknownReason reason, string detail) => LocalRelationValues.Unknown(Unsupported(reason, $"{name}: {detail}", at));

        if (!symbol.IsRecursive)
        {
            var row = Query(bound.Query, scope);
            return ForXmlRelation(symbol, symbol.Definition.QueryExpression, symbol.Definition.Columns, row) ?? (Holds(symbol, row) is { } relation
                ? WithPlain(row, r => relation with { Rows = r.Rows, CommittedRows = r.CommittedRows, GivesNoRow = r.GivesNoRow, CommittedKeys = r.CommittedKeys, SoughtRows = r.SoughtRows, KeylessRows = r.KeylessRows, KeylessRowsForEachRow = r.KeylessRowsForEachRow, LookedUp = r.LookedUp, LookedUpInTest = r.LookedUpInTest, AtLeastOne = r.AtLeastOne })
                : Unlisted(name, row, at));
        }

        // A recursive CTE is an anchor member, then recursive members, each joined by UNION ALL; SQL Server refuses any
        // other form. Several anchors (themselves a UNION) are not modelled yet.
        var members = new List<BoundQuery>();
        var operators = new List<BinaryQueryExpression>();
        Flatten(bound.Query, members, operators);
        var recursive = members.Select(m => m.Reads(symbol)).ToList();
        if (recursive[0] || recursive.Skip(1).Contains(false) || members.Any(m => m is not BoundSpecification)
            || operators.Any(o => o.BinaryQueryExpressionType != BinaryQueryExpressionType.Union || !o.All))
        {
            return Fails(IrUnknownReason.UnsupportedQuery, "only a recursive CTE of one anchor member and recursive members, joined by UNION ALL, is modelled.");
        }

        // The column types are the anchor's exactly (SQL Server refuses a recursive member of any other, error 240,
        // observed), so only nullability, the facets the members share and whether a column is a constant need a fixed
        // point: the recursive members are read with the CTE as it stands, joined in, and read again until the values,
        // compared whole, don't change. Each pass only joins upwards. A recursive member's value is never a constant
        // (observed: A_recursive_ctes_column_is_not_a_constant_even_when_every_member_is_one_literal), and the join drops
        // the anchor's digits (Value.Digits), so even a member that gives the anchor's literal again takes one more pass.
        // The members are bound once (Binder.BindWith); each pass attaches the CTE's values as they stand.
        var anchorRow = Query((BoundSpecification)members[0], scope);
        if (Holds(symbol, anchorRow) is not { Names: { } columns, Values: { } anchor } current)
            return Unlisted(name, anchorRow, at);
        LocalRelationValues? failed = null;

        // A recursive member's row is a value of the CTE too, so a column keeps a description only where every member's gives the same.
        var described = current.Descriptions?.ToList() ?? [];

        // The server refuses a member's string of another collation than the anchor's, as it does one of another type, so the
        // widths are the anchor's.
        var iteration = summaries.Warnings.Settle(
            anchor,
            values =>
            {
                var pass = scope.Naming(symbol, new NamedRelation(current with { Values = values }));
                var next = values.ToList();
                foreach (var member in members.Skip(1).Cast<BoundSpecification>())
                {
                    var row = Query(member, pass);
                    if (row.Unlisted is not null || row.Columns.Count != next.Count)
                    {
                        failed = Fails(IrUnknownReason.UnsupportedQuery, "a recursive member's columns cannot be listed against the anchor's.");
                        return Pass<EquatableArray<Value>>.Stop();
                    }

                    for (var i = 0; i < next.Count; i++)
                    {
                        next[i] = Value.JoinConverted(next[i], row.Columns[i].Value, row.Columns[i].At, $"{name}.{columns[i]}", summaries.Assigned);
                        if (i < described.Count)
                            described[i] = CommonDescriptions.Same(described[i], row.Columns[i].Description);
                    }
                }

                return Pass<EquatableArray<Value>>.To([.. next]);
            });

        return iteration.End switch
        {
            IterationEnd.Settled => current with { Values = iteration.Last, LookedUp = cardinality.LookedUp(bound.Query, scope, isRelation: true), LookedUpInTest = cardinality.LookedUp(bound.Query, scope, isTest: true, isRelation: true), Descriptions = current.Descriptions is null ? null : [.. described] },
            IterationEnd.Stopped => failed!, // Never null: the step stops only after setting it.
            _ => Fails(IrUnknownReason.UnresolvedRecursion, $"its columns reached no fixed point in {FixedPoint.MostPasses} passes."),
        };
    }

    /// <summary>What a relation is by its query's row, and by the row as a plain lookup reads it where that differs (<see cref="Row.AsPlain"/>).</summary>
    private static LocalRelationValues WithPlain(Row row, Func<Row, LocalRelationValues> by) =>
        row.AsPlain is { } plain ? by(row) with { AsPlain = by(plain) } : by(row);

    /// <summary>
    /// What a relation over a query holds: the query's values under the names binding gave the relation (its column list, or
    /// its query's); null when binding could not list them.
    /// </summary>
    private static LocalRelationValues? Holds(RelationSymbol relation, Row row) => Holds(relation.Columns, row);

    /// <summary>
    /// What a relation over a query holds, under the names binding listed for it; null when it listed none, or when the query's
    /// row is unknown as a whole (<see cref="GroupedByAll"/>), which the caller reads as <see cref="Unlisted"/>.
    /// </summary>
    private static LocalRelationValues? Holds(EquatableArray<string>? names, Row row)
    {
        if (names is null || (row.Unlisted is not null && row.Columns.Count == 0))
            return null;
        if (row.Unlisted is not null || row.Columns.Count != names.Count)
            throw new InvalidOperationException($"Binding listed {names.Count} columns where the query reads {row.Columns.Count}.");
        return new LocalRelationValues([.. names], [.. row.Columns.Select(c => c.Value)], null)
        {
            From = [.. row.Columns.Select(c => c.From)],
            Descriptions = [.. row.Columns.Select(c => c.Description)],
            Widths = [.. row.Columns.Select(c => c.Widths)],
            Untyped = [.. row.Columns.Select(c => c.IsUntyped)],
            NullLiterals = [.. row.Columns.Select(c => c.IsNullLiteral)],
        };
    }

    /// <summary>A chain of set operations' queries in order, and the operators between them; parentheses group a query of their own.</summary>
    private static void Flatten(BoundQuery query, List<BoundQuery> members, List<BinaryQueryExpression> operators)
    {
        if (query is BoundSetOperation operation)
        {
            Flatten(operation.First, members, operators);
            operators.Add(operation.Operation);
            Flatten(operation.Second, members, operators);
        }
        else
        {
            members.Add(query);
        }
    }

    // ---- reading the body's own relations and expressions it needs ----------------------------------------------------

    /// <summary>
    /// A column of a relation (a CTE, a derived table, a temporary table, a table variable, a view and the rest): what it
    /// holds, never null where a filter proves it (Typer.Refinement.cs), and null too on an outer join's optional side unless a
    /// filter proves the row matched.
    /// </summary>
    /// <param name="source">The source it is read through.</param>
    /// <param name="ordinal">Its position among the relation's columns; -1 when binding could not list them.</param>
    /// <param name="scope">The scope it is read in, which holds what the source's relation holds.</param>
    /// <param name="at">Where it is read.</param>
    private static Value FromLocal(BoundSource source, int ordinal, ReadScope scope, SourceLocation at)
    {
        var values = scope.Of(source);

        // Reported where it is read, as a binding problem is; the detail names the statement that caused it.
        var value = values.Why is { } why
            ? values.MaskedBy is { } by ? Value.Unknown(why with { At = at }).Masked(by, at) : Value.Unknown(why with { At = at })
            : ordinal >= 0 && values.Values is { } all ? all[ordinal]
            : throw new InvalidOperationException($"Binding could not list the columns of {Text(source.Syntax)}, whose values are known.");
        if (value.Shape is not UnknownShape && ordinal >= 0 && scope.Facts.Proved(source, new RelationColumnKey(ordinal)) != Facts.Proof.None)
            value = value.WithNullableBecause(Proved(value.NullableBecause, value.ComputedAgain));
        if (source.Optional is { } optional && !scope.Facts.Matched(source) && !AlwaysApplied(source, scope))
            value = value.WithNullableBecause(NullReasons.Join(value.NullableBecause, [new IrNullReason(optional.IsApplied ? IrNullRule.UnmatchedLateralRow : IrNullRule.UnmatchedRow, optional.At.ToString())]));
        if (Unmatched(source, scope) is { } unmatched && value.Shape is not UnknownShape)
            value = value.WithNullableBecause(NullReasons.Join(value.NullableBecause, [unmatched]));
        if (Rolled(source, ordinal < 0 ? null : new RelationColumnKey(ordinal), scope) is { } rolled && value.Shape is not UnknownShape)
            value = value.WithNullableBecause(NullReasons.Join(value.NullableBecause, [rolled]));

        // A CASE branch that tested this very value proves it, whatever made it nullable (Typer.Case.cs), unless the server may
        // compute it again after the test (Typer.ComputedAgain.cs).
        if (value.Shape is not UnknownShape && ordinal >= 0 && scope.Facts.Proved(source, new RelationColumnKey(ordinal)) == Facts.Proof.OfTheValue)
            value = value.WithNullableBecause(Proved(value.NullableBecause, value.ComputedAgain));

        // What the filters prove of its values (Typer.Refinement.cs), under the same proviso.
        return ordinal >= 0 ? Filtered(value, source, new RelationColumnKey(ordinal), scope) : value;
    }

    /// <summary>
    /// A derived table, <c>FROM (SELECT …) AS d (columns)</c>: read like a CTE of its own, so its values pass through
    /// unchanged and keep what its query proves of them. It may read the enclosing queries' columns, and an APPLY's left
    /// input's when it is (or is inside) the APPLY's right side, as its query was bound. Its row count is its query's
    /// (Cardinality.cs), where it is read: for an APPLY's right side, for each outer row.
    /// </summary>
    private LocalRelationValues Derived(DerivedTable derived, ReadScope scope)
    {
        var at = At(derived.Syntax);
        var name = derived.Name.Length > 0 ? derived.Name : "(derived table)";
        var row = Query(derived.Query, scope);
        if (ForXmlRelation(derived, derived.Syntax.QueryExpression, derived.Syntax.Columns, row) is { } built)
            return built;
        return Holds(derived, row) is { } relation
            ? WithPlain(row, r => relation with { Rows = r.Rows, CommittedRows = r.CommittedRows, GivesNoRow = r.GivesNoRow, CommittedKeys = r.CommittedKeys, SoughtRows = r.SoughtRows, KeylessRows = r.KeylessRows, KeylessRowsForEachRow = r.KeylessRowsForEachRow, LookedUp = r.LookedUp, LookedUpInTest = r.LookedUpInTest, AtLeastOne = r.AtLeastOne })
            : Unlisted(name, row, at);
    }

    /// <summary>
    /// An integer literal within int's range is an int, never null, counting the digits the server counts for it
    /// (<see cref="IntDigits.CountOf"/>), <paramref name="negative"/> when a sign before it negates it; a larger one is numeric
    /// of its own digits (observed: A_literals_type_is_its_own_digits_or_characters). The parser gives <c>-2147483648</c> as
    /// one literal, which is int's least value, an int (observed in the same test). Its own value, a one-item set (decision 0229).
    /// </summary>
    private Value Integer(IntegerLiteral literal, bool negative = false)
    {
        if (long.TryParse(literal.Value, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var n) && n is >= int.MinValue and <= int.MaxValue)
            return OwnValue(new Value(SqlTypes.ToConvertedShape(ScalarType.Of(BuiltInType.Int), At(literal)), []), NumberValue(literal.Value.TrimStart('+'), negative), literal) with { Digits = IntDigits.Literal(IntDigits.CountOf(literal.Value, negative)) };

        var digits = literal.Value.TrimStart('-', '+').TrimStart('0').Length;
        return digits <= 38
            ? OwnValue(new Value(SqlTypes.ToConvertedShape(new ScalarType(BuiltInType.Numeric, Precision: digits), At(literal)), []), NumberValue(literal.Value.TrimStart('+'), negative), literal)
            : Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"The literal {literal.Value} has more than 38 digits.", At(literal)));
    }
}
