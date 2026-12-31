using System.Globalization;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server refuses a module for because of how a call of an <c>xml</c> value's method is written, or where it stands (observed: <c>RefusedXmlMethodObservationTests</c>;
/// docs/decisions/0234).
/// </summary>
/// <remarks>
/// <para>
/// The server looks at what the instance and the arguments hold, then in this order at the instance's type (258), the name (227, or 8137 for <c>modify()</c>), the number of arguments (174), whether
/// each is a literal (8172), the type <c>value()</c> names (9500) and the path (2389, 2396). A path of any form <see cref="UntypedXmlPath"/> doesn't read may have an error of its own, so nothing is
/// said of it. A <c>nodes()</c> in <c>FROM</c> is looked at for its number of arguments (174) and its instance (9506) before what its argument holds.
/// </para>
/// <para>
/// The server doesn't come to the path where the call reads a column that its grouped query has in no group: that is refused instead (8120, 8121, 8127; <see cref="GroupRefusals"/>).
/// </para>
/// <para>
/// A call written <c>g.x.value(…)</c> may be a function's in a database <c>g</c>. Over an <c>xml</c> column <c>value</c>, <c>exist</c> and <c>query</c> are refused even so, whatever their
/// arguments (327), so their errors are said and hedged. Any other name, and any other column, reaches that function, so nothing is said of those.
/// </para>
/// </remarks>
/// <param name="reads">What finds the calls the server takes.</param>
/// <param name="level">The database's compatibility level, or null where it isn't known.</param>
internal sealed class XmlMethodRefusals(XmlMethodReads reads, int? level)
{
    /// <summary>The types with methods of their own.</summary>
    private static readonly BuiltInType[] WithMethods = [BuiltInType.Xml, BuiltInType.Json, BuiltInType.Vector, BuiltInType.Geography, BuiltInType.Geometry, BuiltInType.HierarchyId];

    /// <summary>The types <c>value()</c> never gives, but for one with a length or precision out of its range.</summary>
    private static readonly BuiltInType[] NeverGiven =
        [BuiltInType.Xml, BuiltInType.Text, BuiltInType.NText, BuiltInType.Image, BuiltInType.SqlVariant, BuiltInType.Geography, BuiltInType.Geometry, BuiltInType.HierarchyId];

    private readonly bool observed = ModuleRefusal.ObservedAt(level);
    private readonly HashSet<FunctionCall> grouped = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ModuleRefusal, FunctionCall> paths = new(ReferenceEqualityComparer.Instance);

    /// <summary>What was found of a call's path (2389, 2396), and the call.</summary>
    public IReadOnlyDictionary<ModuleRefusal, FunctionCall> Paths => paths;

    /// <summary>
    /// Notes the calls in a <c>GROUP BY</c>, in which the server takes none, however deep (4148). One in a subquery there is left out, since the subquery is refused first (144).
    /// </summary>
    /// <param name="clause">The clause, before it is gone through, or null for none.</param>
    public void Grouped(GroupByClause? clause)
    {
        var calls = new Calls();
        clause?.Accept(calls);
        grouped.UnionWith(calls.Found);
        foreach (var call in calls.InSubqueries)
            reads.Leave(call);
    }

    /// <summary>Adds what a <c>PRINT</c> is refused for, in which the server takes no method, after what its expression is refused for (2722).</summary>
    /// <param name="print">The statement, once its expression has been gone through.</param>
    /// <param name="scope">What its expression is read in.</param>
    /// <param name="found">What is found so far.</param>
    public void Printed(PrintStatement print, CreateScope scope, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(print);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(found);
        var calls = new Calls();
        print.Accept(calls);
        if (!calls.Found.Exists(c => reads.IsTaken(c, scope.Bound)))
            return;

        // A value that doesn't become text by itself is refused for that first (257, 206).
        if (scope.TypeOf(print.Expression) is not { } given || (given.Type is { } type && ConversionChart.Of(type.Type, BuiltInType.NVarChar) != ConversionKind.Implicit))
            found.Add(PlacedRefusal.MayBe(print, End(print) - 1));
        found.Add(new PlacedRefusal(print, End(print), Why($"{FragmentText.OneLine(print.Expression)} in a PRINT calls a method of xml", "2722", "set a variable to it first, and print that")));
    }

    /// <summary>Adds what the server refuses <paramref name="call"/> for, or notes it as one it surely takes.</summary>
    /// <param name="call">A call.</param>
    /// <param name="scope">Where it stands.</param>
    /// <param name="found">What is found so far.</param>
    public void Check(FunctionCall call, CreateScope scope, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(found);
        if (scope.IsClrMethod(call))
        {
            // Which columns an aggregate takes isn't followed, so nothing is said of a module with one.
            if (!ClrMethodReads.IsAggregate(call))
                reads.Know(call);
            if (call.CallTarget is MultiPartIdentifierCallTarget)
                found.Add(PlacedRefusal.MayBe(call, call.StartOffset));
            return;
        }

        var refusal = Refusal(call, scope);
        if (refusal is not null)
            reads.Know(call);

        // One that may be a function's is refused in its place where there is such a function, before any other refusal there (327).
        if (reads.Read(call, scope.Bound) || (refusal is not null && (call.CallTarget is MultiPartIdentifierCallTarget || HoldsAnother(call))))
            found.Add(PlacedRefusal.MayBe(call, call.StartOffset));
        if (refusal is not var (why, ofPath))
            return;
        if (call.Parameters.Any(HoldsAFunction))
            found.Add(PlacedRefusal.MayBe(call, End(call)));
        found.Add(new PlacedRefusal(call, End(call), why));
        if (ofPath)
            paths.Add(why, call);
    }

    /// <summary>Adds what the server refuses a <c>nodes()</c> in <c>FROM</c> for. Its column list tells it from a function's, so it is no function's.</summary>
    /// <param name="call">The source.</param>
    /// <param name="scope">What its instance is read in.</param>
    /// <param name="found">What is found so far.</param>
    /// <returns>Whether the server surely comes to what its argument holds.</returns>
    public bool Check(XmlNodesCall call, CreateScope scope, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(found);
        if (!observed || Listed(call.Syntax) is not (> 0 and var columns) || HasUndeclared(call.Syntax, scope))
            return false;
        var shown = FragmentText.OneLine(call.Syntax);
        var type = WithoutMethods(call.Target, scope);
        var untyped = reads.IsUntyped(call.Target, scope.Bound);
        if (type is null && !untyped)
            return false;

        // The first two are refused before what the argument holds is.
        var early = Count(shown, "nodes", call.Path.Count, 1) ?? (type is null ? null : Why($"{shown} calls nodes() on {type}", "9506", "call it on an `xml` value, such as a variable set to the text"));
        if (early is not null)
        {
            if (call.Path.Any(HoldsAFunction))
                found.Add(PlacedRefusal.MayBe(call.Syntax, call.Syntax.StartOffset));
            Refused(call.Syntax.StartOffset, early);
            return false;
        }

        if (HoldsAnother(call.Path[0]))
            found.Add(PlacedRefusal.MayBe(call.Syntax, call.Syntax.StartOffset));
        var late = NoLiteral(shown, "nodes", [.. call.Path])
            ?? (columns > 1 && call.Path is [StringLiteral path] && reads.Nodes(path) != XmlPathNodes.Unread
                ? Why(string.Create(CultureInfo.InvariantCulture, $"{shown} names {columns} columns, and nodes() gives one"), "8159", "name one column, and read each value from it with value()")
                : null);
        if (late is not null)
            Refused(End(call.Syntax), late);
        return true;

        void Refused(int offset, ModuleRefusal why)
        {
            reads.Know(call.Syntax);
            found.Add(new PlacedRefusal(call.Syntax, offset, why));
        }
    }

    // ---- one call ----------------------------------------------------------------------------------------------------------

    /// <summary>What a call is refused for, and whether that is its path.</summary>
    private (ModuleRefusal Why, bool OfPath)? Refusal(FunctionCall call, CreateScope scope)
    {
        if (!observed || CallClauses.Of(call) != Clause.None || call.Parameters.Any(p => p is DefaultLiteral) || HasUndeclared(call, scope))
            return null;
        var (name, method) = (call.FunctionName.Value, XmlMethods.Named(call.FunctionName.Value));
        var shown = FragmentText.OneLine(call);
        var untyped = reads.IsOnUntyped(call, scope.Bound);
        if (call.CallTarget is ExpressionCallTarget { Expression: var instance })
        {
            if (WithoutMethods(instance, scope) is { } type)
                return (Why($"{shown} calls a method of {type}, a type with none", "258", "call it on an `xml` value, such as CAST(… AS xml)"), false);
            if (untyped && XmlMethods.IsModify(name))
                return (Why($"{shown} changes xml in an expression", "8137", "call modify() in the SET of an UPDATE or of a variable"), false);
            if (untyped && method == XmlMethod.Nodes)
                return (Why($"{shown} calls nodes() in an expression", "227", "call it in the FROM, with a name for its column"), false);
            if (untyped && method is null)
                return (Why($"{shown} calls {name}(), no method of xml", "227", "call `value`, `exist` or `query`, in lower case"), false);
        }

        if (!untyped)
            return null;
        return method switch
        {
            XmlMethod.Value => As(Arguments(shown, name, call.Parameters, 2) ?? Value(call, shown) ?? Grouping(call, shown, scope), Several(call, shown)),
            XmlMethod.Exist => As(Arguments(shown, name, call.Parameters, 1) ?? Grouping(call, shown, scope), null),
            XmlMethod.Query => As(Arguments(shown, name, call.Parameters, 1) ?? Grouping(call, shown, scope), Attribute(call, shown)),
            _ => null,
        };

        static (ModuleRefusal, bool)? As(ModuleRefusal? before, ModuleRefusal? ofPath) => (before ?? ofPath) is { } why ? (why, before is null) : null;
    }

    /// <summary>
    /// Whether a call or an argument holds what may be refused by an error of another kind, before the call is: a subquery of anything but one column (116, 205), or a function over a window, which not
    /// every clause may hold (4108, 5308, 8121).
    /// </summary>
    private static bool HoldsAnother(TSqlFragment part)
    {
        var parts = Parts.Of(part);
        return parts.HasWindow || parts.Subqueries.Exists(s => s.QueryExpression is not QuerySpecification { SelectElements: [SelectScalarExpression] });
    }

    /// <summary>Whether an argument holds a call of a function, whose wrong number of arguments or name the server refuses before anything around it (174, 189, 195).</summary>
    private static bool HoldsAFunction(ScalarExpression argument)
    {
        var functions = new Functions();
        argument.Accept(functions);
        return functions.Any;
    }

    /// <summary>Whether a call holds a variable that isn't declared, which is refused before the call is (137).</summary>
    private static bool HasUndeclared(TSqlFragment call, CreateScope scope)
    {
        var variables = new Variables();
        call.Accept(variables);
        return variables.Found.Exists(v => Binder.Resolve(v, scope.Bound.Names) is not (LocalVariable or ParameterVariable));
    }

    /// <summary>The type of an instance that surely has no methods, as a message names it; null for any other.</summary>
    private static string? WithoutMethods(ScalarExpression instance, CreateScope scope) =>
        scope.TypeOf(instance) is { Type: { } type } given && !WithMethods.Contains(type.Type) ? given.Text : null;

    /// <summary>What a method's arguments are refused for: how many there are, and the first that is surely no literal.</summary>
    private static ModuleRefusal? Arguments(string shown, string name, IList<ScalarExpression> arguments, int takes) =>
        Count(shown, name, arguments.Count, takes) ?? NoLiteral(shown, name, arguments);

    private static ModuleRefusal? Count(string shown, string name, int given, int takes) => given == takes
        ? null
        : Why(string.Create(CultureInfo.InvariantCulture, $"{shown} gives {name}() {given} argument{(given == 1 ? "" : "s")}"), "174", takes == 2 ? "give it a path and a type" : "give it one path");

    private static ModuleRefusal? NoLiteral(string shown, string name, IList<ScalarExpression> arguments) => arguments.FirstOrDefault(IsNoLiteral) is { } other
        ? Why($"{shown} gives {name}() {FragmentText.OneLine(other)}, no string literal", "8172", "write each argument as a literal, and read a variable in the path with sql:variable(\"@name\")")
        : null;

    /// <summary>
    /// Whether an argument surely isn't what the server takes for a string literal. It takes one in parentheses, and what it works out to one as it parses, such as a <c>CASE</c> of literals, so only
    /// the kinds seen to be refused are listed.
    /// </summary>
    private static bool IsNoLiteral(ScalarExpression argument) => argument switch
    {
        ParenthesisExpression { Expression: var inner } => IsNoLiteral(inner),
        StringLiteral { Collation: var collation } => collation is not null,
        VariableReference or GlobalVariableExpression or ColumnReferenceExpression or IntegerLiteral or BinaryLiteral or NullLiteral or ScalarSubquery => true,
        BinaryExpression { BinaryExpressionType: BinaryExpressionType.Add } => true,
        _ => false,
    };

    /// <summary>The type <c>value()</c> names, where it is surely one it doesn't give.</summary>
    private static ModuleRefusal? Value(FunctionCall call, string shown) =>
        call.Parameters is [_, StringLiteral { Value: var written }] && Typer.WrittenXmlValueType(written) is { } type && (NeverGiven.Contains(type.Type) || !SurelyCreatedTable.HasValidArguments(type))
            ? Why($"{shown} asks value() for `{written.Trim()}`", "9500", "name a type it gives, such as `nvarchar(max)`, and call query() for `xml`")
            : null;

    private ModuleRefusal? Grouping(FunctionCall call, string shown, CreateScope scope) =>
        grouped.Contains(call) && (reads.IsTaken(call, scope.Bound) || Several(call, shown) is not null || Attribute(call, shown) is not null)
            ? Why($"{shown} is in a GROUP BY", "4148", "work it out in a derived table or an APPLY, and group by its column")
            : null;

    /// <summary>A <c>value()</c> whose path may find several nodes, of which it takes one.</summary>
    private ModuleRefusal? Several(FunctionCall call, string shown) =>
        XmlMethods.Named(call.FunctionName.Value) == XmlMethod.Value && call.Parameters is [StringLiteral path, StringLiteral type] && Typer.WrittenXmlValueType(type.Value) is not null
            && reads.Nodes(path) == XmlPathNodes.Several
                ? Why($"{shown} takes one node, and its path may find several", "2389", "put the path in parentheses with [1] after it, as in value('(/a/b)[1]', 'int')")
                : null;

    /// <summary>A <c>query()</c> whose path ends in an attribute, which XML can't hold by itself.</summary>
    private ModuleRefusal? Attribute(FunctionCall call, string shown) =>
        XmlMethods.Named(call.FunctionName.Value) == XmlMethod.Query && call.Parameters is [StringLiteral path] && reads.Nodes(path) == XmlPathNodes.One && UntypedXmlPath.HasAttribute(path.Value)
            ? Why($"{shown} gives an attribute by itself", "2396", "read it with value()")
            : null;

    // ---- text --------------------------------------------------------------------------------------------------------------

    /// <summary>How many columns the column list of a <c>nodes()</c> names.</summary>
    private static int Listed(TableReference syntax) => syntax is TableReferenceWithAliasAndColumns { Columns.Count: var count } ? count : 0;

    private static int End(TSqlFragment fragment) => fragment.StartOffset + fragment.FragmentLength;

    private static ModuleRefusal Why(string what, string error, string remedy) => new($"{what}, which SQL Server refuses (error {error})", remedy);

    private sealed class Functions : TSqlFragmentVisitor
    {
        public bool Any { get; private set; }

        public override void Visit(FunctionCall node) => Any |= node.CallTarget is null && !Typer.IsAggregate(node);

        public override void Visit(LeftFunctionCall node) => Any = true;

        public override void Visit(RightFunctionCall node) => Any = true;
    }

    private sealed class Variables : TSqlFragmentVisitor
    {
        public List<VariableReference> Found { get; } = [];

        public override void Visit(VariableReference node) => Found.Add(node);
    }

    /// <summary>The calls in a clause, those of its subqueries apart.</summary>
    private sealed class Calls : TSqlFragmentVisitor
    {
        private int subqueries;

        public List<FunctionCall> Found { get; } = [];

        public List<FunctionCall> InSubqueries { get; } = [];

        public override void Visit(FunctionCall node) => (subqueries > 0 ? InSubqueries : Found).Add(node);

        public override void ExplicitVisit(ScalarSubquery node)
        {
            subqueries++;
            base.ExplicitVisit(node);
            subqueries--;
        }
    }
}
