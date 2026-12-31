using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Finds the calls of an <c>xml</c> value's methods that SQL Server surely takes, as <see cref="ExpressionsAtCreate"/> goes through a module's text, so that none counts
/// as a name that may be missing (docs/decisions/0232).
/// </summary>
/// <remarks>
/// <para>
/// The instance is surely <c>xml</c> without a schema collection, whose errors are its own: a variable or parameter so declared, a conversion to it, what <c>query()</c> gives, or a column so
/// declared, or a node of <c>nodes()</c> over one of these, written with the name of its source. The nearest source of that name decides, and must have the column.
/// </para>
/// <para>
/// A column written alone, <c>x.value(…)</c>, may be a function in the schema <c>x</c>. In brackets, <c>(x).value(…)</c>, no column is a function's. Over a column that isn't <c>xml</c>, or for a name in another case, a function <c>x.value</c> in a
/// database named like the source is what the server calls (observed: <c>XmlMethodCallObservationTests</c>). None of those is found here.
/// </para>
/// </remarks>
/// <param name="model">The project, for its collation.</param>
/// <param name="binder">The binder of the module.</param>
internal sealed class XmlMethodReads(DatabaseModel model, Binder binder)
{
    private readonly HashSet<TSqlFragment> there = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TSqlFragment> refused = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TSqlFragment> known = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ScalarExpression> instances = new(ReferenceEqualityComparer.Instance);
    private readonly bool observed = ModuleRefusal.ObservedAt(model.CompatibilityLevel);

    /// <summary>The calls found so far: each a <see cref="FunctionCall"/>, or a <c>nodes()</c> in <c>FROM</c>.</summary>
    public IReadOnlySet<TSqlFragment> Found => there;

    /// <summary>
    /// Takes <paramref name="call"/> for one of them where it surely is, and tells whether it is written as a column's, <c>g.x.value(…)</c>. In a server with a database <c>g</c> that has a function
    /// <c>x.value</c>, that call is refused as ambiguous (327) in its place among the other refusals, so one after it isn't surely the first (observed: <c>XmlMethodCallObservationTests</c>).
    /// </summary>
    /// <param name="call">A call.</param>
    /// <param name="scope">The scope it stands in.</param>
    public bool Read(FunctionCall call, QueryScope scope)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(scope);
        if (call.CallTarget is ExpressionCallTarget { Expression: var instance } && XmlMethods.Named(call.FunctionName.Value) is not null)
            instances.Add(Bare(instance));
        return !refused.Contains(call) && IsTaken(call, scope) && there.Add(call) && call.CallTarget is MultiPartIdentifierCallTarget;
    }

    /// <summary>Takes a call the server surely refuses, by its own error, for one that names nothing that may be missing.</summary>
    /// <param name="call">A <see cref="FunctionCall"/>, or a <c>nodes()</c> in <c>FROM</c>.</param>
    public void Know(TSqlFragment call)
    {
        known.Add(call);
        there.Add(call);
    }

    /// <summary>Leaves a call out, since the server may refuse it for what isn't worked out.</summary>
    /// <param name="call">A call.</param>
    public void Leave(FunctionCall call) => refused.Add(call);

    /// <summary>
    /// Leaves out a <c>nodes()</c> whose column is read by anything but a method: the server refuses that (493, or 525 in a conversion), but for <c>IS NULL</c>.
    /// </summary>
    /// <param name="column">A column, once the call it is the instance of has been gone through.</param>
    /// <param name="scope">The scope it stands in.</param>
    public void Read(ColumnReferenceExpression column, QueryScope scope)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (!instances.Contains(column) && binder.Resolve(column, scope) is RelationColumn { Relation: XmlNodesCall nodes })
            Leave(nodes);
    }

    /// <summary>
    /// Leaves out each <c>nodes()</c> whose column a star reads: with a name before it, one of that name in the query or in one around it, and otherwise the query's own (observed:
    /// <c>XmlMethodCallObservationTests</c>).
    /// </summary>
    /// <param name="star">The star.</param>
    /// <param name="scope">The scope of the query that selects it.</param>
    public void Read(SelectStarExpression star, QueryScope scope)
    {
        ArgumentNullException.ThrowIfNull(star);
        ArgumentNullException.ThrowIfNull(scope);
        var named = star.Qualifier?.Identifiers[^1].Value;
        for (var around = scope; around is not null; around = named is null ? null : around.Parent)
        {
            foreach (var nodes in around.Sources.Select(s => (s.Target as RelationTarget)?.Relation).OfType<XmlNodesCall>())
            {
                if (named is null || model.Names.Compare(nodes.Name, named) != NameMatch.Different)
                    Leave(nodes);
            }
        }
    }

    /// <summary>The type of a call the server surely takes, or refuses only for its path, as an operand: what <c>value()</c> names, a <c>bit</c> or an <c>xml</c>. Null for any other.</summary>
    /// <param name="call">A call.</param>
    /// <param name="scope">The scope it stands in.</param>
    public ScalarType? TypeOf(FunctionCall call, QueryScope scope)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(scope);
        return !IsTaken(call, scope, refusedPath: true) ? null : (XmlMethods.Named(call.FunctionName.Value), call.Parameters) switch
        {
            (XmlMethod.Value, [_, StringLiteral type]) => Typer.XmlValueType(type.Value),
            (XmlMethod.Exist, _) => ScalarType.Of(BuiltInType.Bit),
            (XmlMethod.Query, _) => ScalarType.Of(BuiltInType.Xml),
            _ => null,
        };
    }

    /// <summary>Takes a <c>nodes()</c> in <c>FROM</c> for one of them where it surely is. It has a column list, which a function can't have, so it is no function's.</summary>
    /// <param name="call">The source.</param>
    public void Read(XmlNodesCall call)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (!refused.Contains(call.Syntax) && IsTaken(call))
            there.Add(call.Syntax);
    }

    private void Leave(XmlNodesCall nodes)
    {
        if (known.Contains(nodes.Syntax))
            return;
        refused.Add(nodes.Syntax);
        there.Remove(nodes.Syntax);
    }

    private static ScalarExpression Bare(ScalarExpression expression) => expression is ParenthesisExpression { Expression: var inner } ? Bare(inner) : expression;

    private bool IsTaken(XmlNodesCall call) =>
        observed && call is { Columns.Count: 1, Path: [StringLiteral path] } && Nodes(path) != XmlPathNodes.Unread && IsUntyped(call.Target, call.Arguments);

    /// <summary>Whether the server surely takes <paramref name="call"/>, but for where it stands.</summary>
    /// <param name="call">A call.</param>
    /// <param name="scope">The scope it stands in.</param>
    /// <param name="refusedPath">Whether one that is refused for its path counts too (2389, 2396).</param>
    public bool IsTaken(FunctionCall call, QueryScope scope, bool refusedPath = false)
    {
        if (!observed || CallClauses.Of(call) != Clause.None)
            return false;
        var takes = (XmlMethods.Named(call.FunctionName.Value), call.Parameters) switch
        {
            (XmlMethod.Value, [StringLiteral path, StringLiteral type]) => (Nodes(path) == XmlPathNodes.One || (refusedPath && Nodes(path) == XmlPathNodes.Several)) && Typer.XmlValueType(type.Value) is { } given && !given.Type.IsAnyOf(BuiltInType.Text, BuiltInType.NText, BuiltInType.Image) && SurelyCreatedTable.HasValidArguments(given),
            (XmlMethod.Exist, [StringLiteral path]) => Nodes(path) != XmlPathNodes.Unread,
            (XmlMethod.Query, [StringLiteral path]) => Nodes(path) != XmlPathNodes.Unread && (refusedPath || !UntypedXmlPath.HasAttribute(path.Value)),
            _ => false,
        };
        return takes && IsOnUntyped(call, scope);
    }

    /// <summary>Whether <paramref name="call"/> is of an instance that is surely <c>xml</c> without a schema collection.</summary>
    /// <param name="call">A call.</param>
    /// <param name="scope">The scope it stands in.</param>
    public bool IsOnUntyped(FunctionCall call, QueryScope scope)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(scope);
        return call.CallTarget switch
        {
            ExpressionCallTarget { Expression: var instance } => IsUntyped(instance, scope),
            MultiPartIdentifierCallTarget { MultiPartIdentifier: { Count: 2 } parts } => Typer.AsColumn(parts) is { } column && IsUntyped(column, scope),
            _ => false,
        };
    }

    /// <summary>Whether an instance is surely <c>xml</c> without a schema collection.</summary>
    /// <param name="instance">What a method is called on.</param>
    /// <param name="scope">The scope it stands in.</param>
    public bool IsUntyped(ScalarExpression instance, QueryScope scope) => instance switch
    {
        ParenthesisExpression { Expression: var inner } => IsUntyped(inner, scope),
        VariableReference variable => Binder.Resolve(variable, scope.Names) switch
        {
            LocalVariable { Type: var type } => IsUntyped(type),
            ParameterVariable { Parameter.Type: var type } => IsUntyped(type),
            _ => false,
        },
        CastCall { DataType: XmlDataTypeReference { XmlSchemaCollection: null } } => true,
        ConvertCall { DataType: XmlDataTypeReference { XmlSchemaCollection: null } } => true,
        FunctionCall call => XmlMethods.Named(call.FunctionName.Value) == XmlMethod.Query && IsTaken(call, scope),
        ColumnReferenceExpression column => binder.Resolve(column, scope) switch
        {
            TableColumn { Column: { Type: var type, ComputedExpression: null } } => IsUntyped(type),
            RelationColumn { Relation: XmlNodesCall nodes } => known.Contains(nodes.Syntax) || IsTaken(nodes),
            _ => false,
        },
        _ => false,
    };

    private static bool IsUntyped(SqlType? type) => type is { Kind: SqlTypeKind.Xml, Collection: null };

    /// <summary>What a path finds, where the server reads it as it is written: in the database's code page, and without a namespace that a <c>WITH XMLNAMESPACES</c> gives it.</summary>
    /// <param name="path">A method's path.</param>
    public XmlPathNodes Nodes(StringLiteral path) =>
        path.Collation is null && Typer.OtherText(model, path) is null && !Typer.UsesXmlNamespaces(path) ? UntypedXmlPath.Nodes(path.Value) : XmlPathNodes.Unread;
}
