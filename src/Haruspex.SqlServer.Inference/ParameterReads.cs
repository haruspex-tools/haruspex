using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What a procedure's parameter holds as JSON, inferred from how the body reads it (0.49): a value is refused only where a read
/// certain to run fails on it, or where no read keeps it. A parameter passed whole to a procedure or function of the project takes
/// what that callee reads of it (<c>ParameterReads.Callees.cs</c>). Why, and each rule's observation:
/// docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md.
/// </summary>
/// <remarks>
/// <para>
/// A parameter is inferred only when every use the body makes of it is one this reads: <c>OPENJSON(@p[, path])</c> with or without
/// <c>WITH</c> as a source, <c>JSON_VALUE(@p, path)</c>, <c>JSON_QUERY(@p[, path])</c>, and <c>@p IS [NOT] NULL</c>, each path a
/// literal of keys alone. Any other use (an assignment, a call, a comparison, <c>ISJSON</c>, dynamic SQL) may keep keys no read
/// names, or handle text that isn't JSON, so the parameter stays a string, with the use that stops it.
/// </para>
/// <para>
/// A read is certain to run when its statement is in the body's own list (through <c>BEGIN</c> and <c>END</c>, but not inside
/// <c>IF</c>, <c>WHILE</c> or <c>TRY</c>), with nothing before it that may end the call without an error, and the read itself is
/// either <c>OPENJSON</c> as the only source of the statement's own query, with no <c>WHERE</c>, <c>HAVING</c>, <c>TOP</c> or <c>OFFSET</c>, or
/// the whole value of a <c>SET</c>, a <c>DECLARE</c>'s initial value, or a select list with no <c>FROM</c> or <c>WHERE</c>.
/// Observed in <c>ParameterReadObservationTests</c>: a strict read that doesn't run doesn't fail.
/// </para>
/// </remarks>
internal static partial class ParameterReads
{
    /// <summary>What is inferred of one parameter: its content, or why there is none; neither when the body reads it as no JSON.</summary>
    internal sealed record Inferred(Shape? Content, IrContentNotInferred? NotInferred);

    /// <summary>The kinds of JSON value a read keeps, or fails the call on.</summary>
    [Flags]
    internal enum Kinds
    {
        None = 0,
        String = 1,
        Number = 2,
        Boolean = 4,
        Null = 8,
        Object = 16,
        Array = 32,

        /// <summary>The key isn't there.</summary>
        Missing = 64,

        Scalars = String | Number | Boolean,
    }

    /// <summary>What a body comes to for one candidate: the reads of it, or the first use that stops it.</summary>
    internal sealed class Outcome
    {
        /// <summary>What every read keeps and fails on, when nothing stops it; never changed once read, since callers copy it.</summary>
        public Node? Root { get; init; }

        public IrContentNotInferred? Stop { get; init; }

        /// <summary>Whether the body reads it as JSON at all: by a read, or in a way that isn't followed, or through a callee.</summary>
        public bool ReadAsJson { get; init; }
    }

    /// <summary>How a routine's body runs, which decides where a read is certain to run.</summary>
    private enum Form
    {
        /// <summary>A procedure's or a multi-statement table function's: statement by statement (observed: an unused read runs).</summary>
        Statements,

        /// <summary>
        /// A scalar function's: an inlined one may skip a statement whose value its <c>RETURN</c> doesn't need, depending on how it is
        /// called (observed), so only the value of a last <c>RETURN</c> is certain.
        /// </summary>
        Scalar,

        /// <summary>An inline table function's query: a select-list column the caller doesn't read is skipped (observed).</summary>
        Inline,
    }

    /// <summary>What <paramref name="routine"/>'s body reads of each of <paramref name="names"/>, in the form it runs.</summary>
    private static Dictionary<LocalName, Outcome> ReadBody(Contents contents, Module routine, IReadOnlyList<Parameter> parameters, HashSet<LocalName> names, Form form, IList<TSqlStatement> statements)
    {
        var uses = new Uses(contents, routine, parameters, names, form);
        List<TSqlStatement> flat = form == Form.Inline ? [.. statements] : [.. Flattened(statements)];
        var blocked = false;
        for (var i = 0; i < flat.Count; i++)
        {
            var statement = flat[i];
            var certain = form switch
            {
                // A scalar function's RETURN is certain only as its last statement, with no branch, loop or earlier end before it.
                Form.Scalar => !blocked && i == flat.Count - 1 && statement is ReturnStatement,
                Form.Inline => true,
                _ => !blocked,
            };
            uses.Read(statement, certain);
            blocked |= MayEndQuietly(statement) || (form == Form.Scalar && statement is IfStatement or WhileStatement or TryCatchStatement);
        }

        var results = new Dictionary<LocalName, Outcome>();
        foreach (var name in names)
        {
            var reads = uses.Reads.GetValueOrDefault(name) ?? [];
            var readAsJson = reads.Count > 0 || uses.ReadAsJson.Contains(name);
            if (uses.Stopped.TryGetValue(name, out var stop))
            {
                results[name] = new Outcome { Stop = stop, ReadAsJson = readAsJson || stop.Because == IrNotInferredBecause.PathNotRead };
                continue;
            }

            if (reads.Count == 0)
                continue;
            var root = new Node();
            foreach (var read in reads)
                read.Apply(root);
            results[name] = new Outcome { Root = root, ReadAsJson = true };
        }

        return results;
    }

    /// <summary>What is inferred of each outcome: a note where the body reads it as JSON and something stops it, else its content.</summary>
    private static Dictionary<LocalName, Inferred> Inferences(Dictionary<LocalName, Outcome> outcomes)
    {
        var results = new Dictionary<LocalName, Inferred>();
        foreach (var (name, outcome) in outcomes)
        {
            if (outcome.Stop is { } stop)
            {
                if (outcome.ReadAsJson)
                    results[name] = new Inferred(null, stop);
            }
            else if (outcome.Root is { } root && Root(root) is { } content)
            {
                results[name] = new Inferred(content, null);
            }
        }

        return results;
    }

    // ---- where a read is certain to run ---------------------------------------------------------------------------------

    /// <summary>The body's own statements, with each <c>BEGIN … END</c> block's opened in its place, since a block runs whole.</summary>
    private static IEnumerable<TSqlStatement> Flattened(IEnumerable<TSqlStatement> statements)
    {
        foreach (var statement in statements)
        {
            if (statement is BeginEndBlockStatement block)
            {
                foreach (var inner in Flattened(block.StatementList?.Statements ?? []))
                    yield return inner;
            }
            else
            {
                yield return statement;
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="statement"/> holds anything that may end the call, or skip what follows, without an error:
    /// <c>RETURN</c>, <c>GOTO</c>, <c>BREAK</c>, <c>CONTINUE</c>, <c>WAITFOR</c>, <c>SET ROWCOUNT</c>, or <c>SET NOEXEC</c> or <c>FMTONLY</c>. A
    /// statement that fails ends the call with an error, which a refusal only moves, so it is no reason.
    /// </summary>
    private static bool MayEndQuietly(TSqlStatement statement)
    {
        var finder = new QuietEnds();
        statement.Accept(finder);
        return finder.Found;
    }

    private sealed class QuietEnds : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(ReturnStatement node) => Found = true;

        public override void Visit(GoToStatement node) => Found = true;

        public override void Visit(BreakStatement node) => Found = true;

        public override void Visit(ContinueStatement node) => Found = true;

        public override void Visit(WaitForStatement node) => Found = true;

        // SET ROWCOUNT stops a query after n rows, so a strict read of a later item never runs (observed in
        // Set_rowcount_stops_openjson_before_a_later_item_fails); a value from a variable is the same.
        public override void Visit(SetRowCountStatement node) => Found = true;

        public override void Visit(PredicateSetStatement node) =>
            Found |= node.IsOn && (node.Options & (SetOptions.NoExec | SetOptions.FmtOnly)) != 0;
    }

    /// <summary>
    /// Whether <paramref name="reference"/> is the only source of <paramref name="statement"/>'s own query, which reads every row
    /// (observed: a strict column the query never selects fails the call): a <c>SELECT</c>, <c>SELECT … INTO</c> or
    /// <c>INSERT … SELECT</c> with no CTE, <c>WHERE</c>, <c>HAVING</c>, <c>TOP</c> or <c>OFFSET</c>. A <c>HAVING</c> that keeps no group
    /// stops the read as a <c>WHERE</c> does (observed in <c>A_having_that_keeps_no_group_stops_a_strict_read</c>).
    /// </summary>
    private static bool OnlySource(TSqlStatement statement, TableReference reference, Form form)
    {
        var own = statement switch
        {
            SelectStatement { WithCtesAndXmlNamespaces: null, QueryExpression: QuerySpecification query } => query,
            InsertStatement { WithCtesAndXmlNamespaces: null, InsertSpecification: { TopRowFilter: null, InsertSource: SelectInsertSource { Select: QuerySpecification query } } } => query,

            // A scalar function's RETURN (SELECT … FROM OPENJSON(@p) WITH (…)) reads every row where its value is needed (observed:
            // RETURN (SELECT COUNT(*) …) fails on a missing strict key).
            ReturnStatement { Expression: var value } when form == Form.Scalar && Strip(value) is ScalarSubquery { QueryExpression: QuerySpecification query } => query,
            _ => null,
        };
        return own is { WhereClause: null, HavingClause: null, TopRowFilter: null, OffsetClause: null, FromClause.TableReferences: [var only] } && ReferenceEquals(only, reference);
    }

    /// <summary>
    /// Whether <paramref name="call"/> is the whole value of <paramref name="statement"/>, evaluated once: a <c>SET</c>'s, a
    /// <c>DECLARE</c>'s initial value, or a select list's with no <c>FROM</c>, <c>WHERE</c> or <c>TOP</c>.
    /// </summary>
    private static bool WholeValue(TSqlStatement statement, FunctionCall call, Form form)
    {
        bool Is(ScalarExpression? e) => e is ParenthesisExpression p ? Is(p.Expression) : ReferenceEquals(e, call);

        // An inline function's select list is never certain: a column the caller doesn't read is skipped (observed). In a scalar
        // function only RETURN's value is, as Read decides which statement.
        if (form == Form.Inline)
            return false;
        if (form == Form.Scalar)
            return statement is ReturnStatement { Expression: var value } && Is(value);
        return statement switch
        {
            SetVariableStatement set => Is(set.Expression),
            DeclareVariableStatement declare => declare.Declarations.Any(d => Is(d.Value)),
            SelectStatement { WithCtesAndXmlNamespaces: null, QueryExpression: QuerySpecification { FromClause: null, WhereClause: null, HavingClause: null, TopRowFilter: null, OffsetClause: null } query } =>
                query.SelectElements.Any(e => e switch
                {
                    SelectSetVariable variable => Is(variable.Expression),
                    SelectScalarExpression scalar => Is(scalar.Expression),
                    _ => false,
                }),
            _ => false,
        };
    }

    private static ScalarExpression? Strip(ScalarExpression? expression) =>
        expression is ParenthesisExpression parenthesis ? Strip(parenthesis.Expression) : expression;

    // ---- the uses of each parameter --------------------------------------------------------------------------------------

    /// <summary>
    /// Every use of the candidates in the body, read statement by statement: the reads understood, and the first use that stops a
    /// parameter's inference. A reference a read takes is marked, so that every other reference is a use of another kind.
    /// </summary>
    private sealed partial class Uses(Contents contents, Module routine, IReadOnlyList<Parameter> parameters, HashSet<LocalName> candidates, Form form) : TSqlFragmentVisitor
    {
        private readonly DatabaseModel model = contents.Model;
        private readonly Binder binder = new(contents.Model, routine.Span, SchemaSearch.Within(routine));
        private readonly HashSet<VariableReference> taken = new(ReferenceEqualityComparer.Instance);

        /// <summary>The calls a statement tests for NULL and no more, which return nothing of what they read.</summary>
        private readonly HashSet<FunctionCall> onlyTested = new(ReferenceEqualityComparer.Instance);
        private TSqlStatement? statement;

        /// <summary>The statement being read: set by <c>Read</c> before any use is visited.</summary>
        private TSqlStatement Current() => statement ?? throw new InvalidOperationException("A use is visited only inside Read.");
        private bool certain;

        public Dictionary<LocalName, List<IReading>> Reads { get; } = [];

        public Dictionary<LocalName, IrContentNotInferred> Stopped { get; } = [];

        /// <summary>
        /// The candidates the body reads as JSON in a way this doesn't follow: inside the document argument of a JSON function or
        /// <c>OPENJSON</c>, but not as the whole of it (<c>JSON_VALUE(@p + N'', …)</c>, <c>ISJSON(@p)</c>), so that why each stays a
        /// string is said.
        /// </summary>
        public HashSet<LocalName> ReadAsJson { get; } = [];

        private static readonly HashSet<BuiltInFunction> JsonFunctions = [ScalarFunctions.JsonValue, ScalarFunctions.JsonQuery, ScalarFunctions.JsonModify, ScalarFunctions.IsJson, ScalarFunctions.JsonPathExists];

        /// <summary>Notes each candidate <paramref name="document"/> names as read as JSON.</summary>
        private void Touched(TSqlFragment? document)
        {
            if (document is null)
                return;
            var found = new References();
            document.Accept(found);
            foreach (var reference in found.Found.Where(candidates.Contains))
                ReadAsJson.Add(reference);
        }

        private sealed class References : TSqlFragmentVisitor
        {
            public List<LocalName> Found { get; } = [];

            public override void Visit(VariableReference node) => Found.Add(new LocalName(node.Name));
        }

        public void Read(TSqlStatement own, bool certain)
        {
            (statement, this.certain) = (own, certain);
            own.Accept(this);
        }

        private SourceLocation At(TSqlFragment fragment) => routine.Span.At(fragment);

        private LocalName? Candidate(ScalarExpression? expression) =>
            expression is VariableReference v && candidates.Contains(new LocalName(v.Name)) ? new LocalName(v.Name) : null;

        /// <summary>Whether the parameter <paramref name="name"/> is of type <c>json</c>.</summary>
        private bool FromJson(LocalName name) =>
            parameters.Any(p => new LocalName(p.Name) == name && SchemaRules.ResolveType(model, p.Type)?.Type?.Family == TypeFamily.Json);

        private void Stop(LocalName name, IrNotInferredBecause because, string detail, TSqlFragment at) =>
            Stopped.TryAdd(name, new IrContentNotInferred(because, detail, At(at).ToString()));

        private void Add(LocalName name, IReading read) =>
            (Reads.TryGetValue(name, out var list) ? list : Reads[name] = []).Add(read);

        public override void Visit(VariableReference node)
        {
            // Only the first use is kept, so the text of the statement is made for no other.
            if (!taken.Contains(node) && candidates.Contains(new LocalName(node.Name)) && !Stopped.ContainsKey(new LocalName(node.Name)))
                Stop(new LocalName(node.Name), IrNotInferredBecause.OtherUse, $"{node.Name} is used here other than by a JSON read: {FragmentText.OneLine(Current())}", node);
            foreach (var other in candidates.Where(c => c != new LocalName(node.Name) && !Stopped.ContainsKey(c) && NameComparison.Server.May(c.Text, node.Name)).ToList())
                Stop(other, IrNotInferredBecause.OtherUse, $"{node.Name}, which may be {other} by another spelling, is used here: {FragmentText.OneLine(Current())}", node);
        }

        /// <summary>
        /// An argument of <c>EXEC</c>: only its value is a use. The name before it (<c>@json</c> in <c>@json = @results OUTPUT</c>) is
        /// the callee's parameter, never the caller's variable, though it may be spelt as one of the caller's parameters is.
        /// </summary>
        public override void ExplicitVisit(ExecuteParameter node) => node.ParameterValue?.Accept(this);

        public override void Visit(BooleanIsNullExpression node)
        {
            // Testing for NULL keeps nothing of the value and fails on none.
            if (Candidate(node.Expression) is not null)
                taken.Add((VariableReference)node.Expression);
            else if (Strip(node.Expression) is FunctionCall call)
                onlyTested.Add(call);
        }

        public override void Visit(OpenJsonTableReference node)
        {
            Touched(node.Variable);
            if (Candidate(node.Variable) is not { } name)
                return;
            taken.Add((VariableReference)node.Variable);
            var text = FragmentText.OneLine(node);
            if (node.RowPattern is not (null or StringLiteral))
            {
                Stop(name, IrNotInferredBecause.PathNotRead, $"The path in {text} is not a literal.", node.RowPattern);
                return;
            }

            if (IsOther(node.RowPattern, name) || Path((node.RowPattern as StringLiteral)?.Value ?? "$", name, node) is not { } path)
                return;

            var read = new RowsetColumnsRead(Current(), node);
            List<Column>? columns = null;
            if (node.SchemaDeclarationItems.Count > 0)
            {
                columns = [];
                foreach (var item in node.SchemaDeclarationItems)
                {
                    var column = item.ColumnDefinition;
                    var mapping = item.Mapping is StringLiteral literal ? literal.Value : $"$.\"{column.ColumnIdentifier.Value.Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
                    if (Path(mapping, name, item) is not { } at)
                        return;
                    columns.Add(new Column(at, item.AsJson, SyntaxReader.Type(column.DataType, routine.Name.Schema), Own(column.Collation?.Value), read.May(column.ColumnIdentifier.Value)));
                }
            }

            Add(name, new OpenJsonRead(path, certain && OnlySource(Current(), node, form), At(node), text, columns is null ? null : [.. columns], model, FromJson(name))
            {
                Values = columns is null && read.May("value"),
                Names = columns is null && read.May("key"),
            });
        }

        public override void Visit(FunctionCall node)
        {
            if (FunctionSummaries.Callee(node) is { } callee)
            {
                Called(node, callee);
                return;
            }

            var function = BuiltInFunctions.Named(node.FunctionName.Value, FunctionForm.Scalar);
            // ISJSON lets a procedure handle text that isn't JSON (decision 0181): said as its own reason, where it is the first use.
            if (node.CallTarget is null && function == ScalarFunctions.IsJson && node.Parameters.Count > 0 && Candidate(node.Parameters[0]) is { } tested)
                Stop(tested, IrNotInferredBecause.IsJsonTest, $"ISJSON tests {tested} here, so the procedure may handle text that isn't JSON, which a function taking a JSON value can't send: {FragmentText.OneLine(Current())}", node.Parameters[0]);
            if (node.CallTarget is null && function is not null && JsonFunctions.Contains(function) && node.Parameters.Count > 0)
                Touched(node.Parameters[0]);
            var value = function == ScalarFunctions.JsonValue;
            if ((!value && function != ScalarFunctions.JsonQuery)
                || node.CallTarget is not null || node.ReturnType is { Count: > 0 } || node.WithArrayWrapper
                || node.Parameters.Count is 0 or > 2 || (value && node.Parameters.Count != 2)
                || Candidate(node.Parameters[0]) is not { } name)
            {
                return;
            }

            taken.Add((VariableReference)node.Parameters[0]);
            var pattern = node.Parameters.Count == 1 ? "$" : node.Parameters[1] is StringLiteral literal ? literal.Value : null;
            if (pattern is null)
            {
                Stop(name, IrNotInferredBecause.PathNotRead, $"The path in {FragmentText.OneLine(node)} is not a literal.", node.Parameters[1]);
                return;
            }

            if (IsOther(node.Parameters.ElementAtOrDefault(1), name) || Path(pattern, name, node) is not { } path)
                return;
            var whole = certain && WholeValue(Current(), node, form);
            Add(name, value ? new ValueRead(path, whole, At(node), FragmentText.OneLine(node)) : new QueryRead(path, whole, At(node), FragmentText.OneLine(node), !onlyTested.Contains(node)));
        }

        /// <summary>Whether a path may not be read as written (<see cref="Typer.OtherText"/>), with the parameter then stopped.</summary>
        private bool IsOther(ScalarExpression? path, LocalName name)
        {
            if (path is not StringLiteral literal || Typer.OtherText(model, literal) is not { } why)
                return false;
            Stop(name, IrNotInferredBecause.PathNotRead, $"The path may not be the one written: {why}.", literal);
            return true;
        }

        /// <summary>A path of keys alone, read as SQL Server reads it; null, with the parameter stopped, for any other.</summary>
        private JsonPath? Path(string text, LocalName name, TSqlFragment at)
        {
            var path = JsonPath.Parse(text, out var why);
            if (path is null)
                Stop(name, IrNotInferredBecause.PathNotRead, $"The path '…' isn't read: {why}", at);
            else if (path.Steps.Any(s => s is not JsonPath.Key))
                Stop(name, IrNotInferredBecause.PathNotRead, $"The path '{text}' has an array index, which a path of keys alone doesn't.", at);
            else
                return path;
            return null;
        }
    }

    // ---- what each read keeps, and fails on ------------------------------------------------------------------------------

    /// <summary>A WITH column: its path, whether it is <c>AS JSON</c>, its declared type, and whether the statement may read it.</summary>
    private sealed record Column(JsonPath Path, bool AsJson, SqlType? Type, string? Collation, bool Read);

    /// <summary>
    /// The collation a column written <c>COLLATE</c> <paramref name="written"/> has of its own, as SQL Server spells it, so that two spellings are one;
    /// null for <c>DATABASE_DEFAULT</c>, which is what a column that writes none has.
    /// </summary>
    private static string? Own(string? written) =>
        written is null || string.Equals(written, CatalogCollations.DatabaseDefault, StringComparison.OrdinalIgnoreCase)
            ? null
            : CollationCatalogue.Names.FirstOrDefault(n => string.Equals(n, written, StringComparison.OrdinalIgnoreCase)) ?? written;

    /// <summary>
    /// The read a failure is put down to: where it is, and how it is written. A callee's read is put down to the call, which is where
    /// the caller can see it, written with the callee's read after it.
    /// </summary>
    internal sealed record Cause(SourceLocation At, string Text)
    {
        /// <summary><paramref name="inner"/>, a read of the callee this call runs, as the caller sees it.</summary>
        public Cause Through(Cause inner) => this with { Text = $"{Text}, whose {inner.Text}" };
    }

    /// <summary>
    /// A <c>WITH</c> column certain to run that converts the value at a node: its type, and the read it is in. <paramref name="Lenient"/> where an
    /// element of a <c>json</c> parameter's array is read itself, which <c>int</c>, <c>smallint</c>, <c>tinyint</c> and <c>bit</c> give NULL for where they
    /// fail on a key's value (observed in <c>A_column_at_the_element_itself_of_a_json_parameter_loses_what_one_at_a_key_fails_on</c>).
    /// </summary>
    internal sealed record Conversion(ResolvedType Type, Cause By, bool Lenient = false);

    /// <summary>
    /// One use of the parameter that keeps and may fail: a read in the body, or a callee's reads of it. An interface, not a base
    /// record, since a callee's reads hold its tree, a working class that nothing compares.
    /// </summary>
    private interface IReading
    {
        /// <summary>What it keeps and fails on, added to the tree from <paramref name="root"/>.</summary>
        void Apply(Node root);
    }

    /// <summary>One read of the parameter, at its path: whether it is certain to run, where it is and how it is written.</summary>
    private abstract record Read(JsonPath Path, bool Certain, SourceLocation At, string Text) : IReading
    {
        /// <summary>Why a value it reads may be null: JSON <c>null</c>, which it reads as NULL, as it does a missing key.</summary>
        protected IrNullReason Because => new(IrNullRule.Parameter, At.ToString()) { Detail = $"{Text} reads JSON null as NULL." };

        /// <summary>It, as the read a failure is put down to.</summary>
        protected Cause Cause => new(At, Text);

        /// <summary>
        /// Notes that the parameter's whole value fails it where it is a scalar or <c>null</c>: every read of the parameter's text fails
        /// on text that is neither an object nor an array (observed: 13609), which a read certain to run makes a failure of the call.
        /// The schema's root is only ever an object or an array already, so this changes nothing inferred.
        /// </summary>
        protected void FailsOnScalarRoot(Node root)
        {
            if (Certain)
                root.Fail(Kinds.Scalars | Kinds.Null, Cause);
        }

        /// <inheritdoc/>
        public abstract void Apply(Node root);

        /// <summary>
        /// Notes what a strict path fails on at <paramref name="node"/>: a failure of the call where the read is certain to run, and
        /// otherwise only what it may fail on, which a key's presence doesn't count but its <see cref="IrField.MayBeRequired"/> says.
        /// </summary>
        protected void Strictly(Node node, Kinds kinds)
        {
            if (Certain)
                node.Fail(kinds, Cause);
            else
                node.MayFail |= kinds;
        }

        /// <summary>
        /// The node at <paramref name="path"/> from <paramref name="from"/>, each node on the way an object that keeps its key; under
        /// a strict path certain to run, each must be there and an object (observed: below a missing, scalar, null or array parent,
        /// a strict path fails), and so must <paramref name="from"/> unless it is the root, which is only ever an object or array.
        /// </summary>
        protected Node Follow(Node from, JsonPath path, bool fromRoot)
        {
            var node = from;
            for (var i = 0; i < path.Steps.Count; i++)
            {
                if (path.Strict)
                    Strictly(node, i == 0 && fromRoot ? Kinds.Array : Kinds.Missing | Kinds.Scalars | Kinds.Null | Kinds.Array);
                node.KeepsObject = true;
                var key = ((JsonPath.Key)path.Steps[i]).Name;
                if (!node.Fields.TryGetValue(key, out var next))
                    node.Fields[key] = next = new Node();
                next.NullBecause ??= Because;
                next.Keep(Kinds.Null);
                node = next;
            }

            return node;
        }
    }

    /// <summary><c>JSON_VALUE</c>: a scalar, a string of at most 4,000 UTF-16 units (observed: 4,001 is NULL under lax).</summary>
    private sealed record ValueRead(JsonPath Path, bool Certain, SourceLocation At, string Text) : Read(Path, Certain, At, Text)
    {
        public override void Apply(Node root)
        {
            var node = Follow(root, Path, fromRoot: true);
            if (Path.Steps.Count == 0)
                return;
            FailsOnScalarRoot(root);
            node.Keep(Kinds.String | Kinds.Number | Kinds.Boolean | Kinds.Null);
            node.Strings.Add(Text4000);
            node.Numbers.Add(AnyNumber);
            node.ReadAs(new IrKeyRead(IrKeyReadBy.JsonValue, Text4000 with { Sql = "nvarchar(4000)" }) { Certain = Certain });
            if (Path.Strict)
                Strictly(node, Kinds.Missing | Kinds.Object | Kinds.Array);
        }
    }

    /// <summary><c>JSON_QUERY</c>: an object or array, kept whole unless only tested for NULL (<paramref name="Returned"/>).</summary>
    private sealed record QueryRead(JsonPath Path, bool Certain, SourceLocation At, string Text, bool Returned) : Read(Path, Certain, At, Text)
    {
        public override void Apply(Node root)
        {
            var node = Follow(root, Path, fromRoot: true);
            FailsOnScalarRoot(root);
            node.NullBecause ??= Because;
            node.KeepWhole(Certain, Returned);
            if (Path.Steps.Count > 0)
            {
                node.Keep(Kinds.Null);
                if (Path.Strict)
                    Strictly(node, Kinds.Missing | Kinds.Scalars);
            }
        }
    }

    /// <summary>
    /// <c>OPENJSON</c> at its path: without <c>WITH</c>, an object or array kept whole; with it, an object, or an array of objects,
    /// each of which its columns read (observed: an item that isn't an object is a row of NULLs under lax paths), or any object or
    /// array where a column reads the items themselves.
    /// </summary>
    private sealed record OpenJsonRead(JsonPath Path, bool Certain, SourceLocation At, string Text, EquatableArray<Column>? Columns, DatabaseModel Model, bool FromJson)
        : Read(Path, Certain, At, Text)
    {
        /// <summary>Whether the statement may read <c>value</c>, where there is no <c>WITH</c>: each element whole.</summary>
        public bool Values { get; init; }

        /// <summary>Whether it may read <c>key</c>, where there is no <c>WITH</c>: the name of each key of an object.</summary>
        public bool Names { get; init; }

        public override void Apply(Node root)
        {
            var node = Follow(root, Path, fromRoot: true);
            FailsOnScalarRoot(root);
            if (Path.Steps.Count > 0)
            {
                node.Keep(Kinds.Null);
                // A strict row path fails where it finds nothing, null or a scalar (observed: 13611).
                if (Path.Strict)
                    Strictly(node, Kinds.Missing | Kinds.Scalars | Kinds.Null);
            }

            if (Columns is null)
            {
                node.NullBecause ??= Because;
                node.KeepWhole(Certain, Values);
                node.KeepsNames |= Names;
                return;
            }

            // An object in the array's place is a row too. A column at '$' returns it whole only as JSON of a json parameter, and any other
            // gives NULL for it (observed in A_column_at_an_object_itself_returns_it_only_as_json_of_a_json_parameter).
            node.KeepsObject = node.KeepsArray = true;
            if (FromJson && Columns.Any(c => c.Path.Steps.Count == 0 && c.AsJson && c.Read))
            {
                node.NullBecause ??= Because;
                node.ReturnObject(Certain);
            }

            foreach (var column in Columns)
                Read(node.Row ??= new Node { NullBecause = Because }, column);
        }

        /// <summary>
        /// Whether <paramref name="column"/>, which reads each element itself, fails on one that is null: under strict, where the parameter is of type
        /// <c>json</c> and the column is <c>AS JSON</c> or of that type. Every other gives a row of NULL (observed in
        /// <c>A_null_element_read_itself_fails_only_as_json_of_a_json_parameter</c>).
        /// </summary>
        private bool FailsOnNull(Column column) =>
            FromJson && (column.AsJson || SchemaRules.ResolveType(Model, column.Type)?.Type?.Family == TypeFamily.Json);

        /// <summary>
        /// One column's read of a row: of a key of it, or at <c>'$'</c> of the element itself, 1 of <c>[1,2]</c>, which is then the row's own
        /// value (observed in <c>A_column_at_the_element_itself_reads_an_array_s_plain_values</c>).
        /// </summary>
        private void Read(Node row, Column column)
        {
            var strict = column.Path.Strict;
            var own = column.Path.Steps.Count == 0;
            if (strict && (!own || FailsOnNull(column)))
                Strictly(row, Kinds.Null); // observed: a null item is 13608 under a strict column of a key
            var node = Follow(row, column.Path, fromRoot: false);

            // A key that holds null fails every strict column of a json parameter, and none of a string (observed in
            // A_null_key_read_by_a_strict_column_fails_from_a_json_parameter_and_not_from_a_string).
            if (strict && !own && FromJson)
                Strictly(node, Kinds.Null);
            var family = SchemaRules.ResolveType(Model, column.Type)?.Type?.Family;

            // A binary column gives bytes for an element of a json parameter's array whatever it is, and fails on none.
            var bytes = own && FromJson && family == TypeFamily.Binary;
            if (column.AsJson || bytes)
            {
                // At '$' an item the statement never reads is described by the other columns, as it is without this one.
                if (column.Read || !own)
                    node.KeepWhole(Certain, column.Read);
                else
                    node.KeepsObject = node.KeepsArray = true;
                node.Keep(bytes ? Kinds.Null | Kinds.Scalars : Kinds.Null);
                if (strict && !bytes)
                    Strictly(node, Kinds.Missing | Kinds.Scalars);
                return;
            }

            if (IsVector(column.Type) && VectorOf(column.Type) is null)
            {
                // Any value may be kept, and only what fails every strict column is known to fail.
                node.KeepWhole(certain: false, column.Read);
                node.Keep(Kinds.Null | Kinds.Scalars);
                if (strict && !own)
                    Strictly(node, Kinds.Missing);
                return;
            }

            node.Keep(Kinds.Null);
            var (keeps, fails) = Converted(column.Type, column.Collation, node);
            if (own)
                (keeps, fails) = OfElement(SchemaRules.ResolveType(Model, column.Type)?.Type, keeps, fails);
            node.Keep(keeps);
            if (Certain)
            {
                node.Fail(fails, Cause);

                // Which column converts it, for what fails on some values of a kind rather than all (a string that isn't a number,
                // a number with a fraction at an integer type): the schema doesn't refuse those, but a warning may name one.
                if (SchemaRules.ResolveType(Model, column.Type) is { } resolved)
                    node.Converts.Add(new Conversion(resolved, Cause, Lenient: own && FromJson));
            }

            // A vector is an array, which a strict path to one finds as a lax one does.
            if (strict)
                Strictly(node, IsVector(column.Type) ? Kinds.Missing : Kinds.Missing | Kinds.Object | Kinds.Array);
        }

        private static bool IsVector(SqlType? type) => type is { Kind: SqlTypeKind.BuiltIn, Name: "vector" };

        /// <summary>
        /// The array a column of <c>vector(n)</c> takes from a string parameter: exactly n numbers, in <c>real</c>'s range (observed in
        /// <c>A_vector_column_takes_an_array_of_its_dimensions_or_a_string_that_holds_one</c>). Null for any other type, for a base type that isn't modelled,
        /// <c>float16</c>, and for a <c>json</c> parameter. From one SQL Server 2025 fails on the array it should take (observed in
        /// <c>A_vector_column_of_a_json_parameter_fails_on_the_array_it_should_take</c>), and for another value may give an empty array, or one of
        /// another length, or fail, so nothing is claimed of what it keeps.
        /// </summary>
        private ArrayShape? VectorOf(SqlType? type) =>
            !FromJson && IsVector(type) && Typer.VectorParameterShape(SchemaRules.ResolveType(Model, type)?.Scalar, Model.CompatibilityLevel, At) is JsonTextShape { Content: ArrayShape array }
                ? array
                : null;

        /// <summary>
        /// What a column of <paramref name="type"/> at <c>'$'</c> keeps and fails on, where that differs from the same column at a key: an integer
        /// type under <c>bigint</c> loses a boolean of a <c>json</c> parameter's array rather than fail on it, and a <c>json</c> column keeps only the
        /// JSON a string holds (observed in <c>A_column_at_the_element_itself_of_a_json_parameter_loses_what_one_at_a_key_fails_on</c> and
        /// <c>A_json_column_at_the_element_itself_keeps_no_plain_value_but_text_that_is_json</c>). A vector's failure on an object is left unsaid
        /// (observed in <c>A_vector_column_at_the_element_itself_fails_on_an_object_in_the_array_and_not_in_its_place</c>).
        /// </summary>
        private (Kinds Keeps, Kinds Fails) OfElement(BuiltInType? type, Kinds keeps, Kinds fails) => type?.Family switch
        {
            TypeFamily.Json => (Kinds.String, Kinds.None),

            // It fails on an object in the array, and gives NULL for one in the array's place, whose keys other columns may read.
            TypeFamily.Vector => (keeps, fails & ~Kinds.Object),
            TypeFamily.Integer when FromJson && type != BuiltInType.BigInt => (keeps, Kinds.None),
            _ => (keeps, fails),
        };

        /// <summary>
        /// What a column of <paramref name="declared"/> keeps of the JSON value converted from its text, and the kinds every value of
        /// fails the call (observed in <c>A_with_column_converts_a_value_from_its_json_text</c>). A string where only some strings
        /// convert is kept, with no pattern for which, as a kind only some of whose values fail is never refused.
        /// </summary>
        private (Kinds Keeps, Kinds Fails) Converted(SqlType? declared, string? collation, Node node)
        {
            var type = SchemaRules.ResolveType(Model, declared);
            var scalar = SqlTypes.ToParameterShape(Model, declared, At) is ScalarShape { Type: var s } ? s : null;

            // An alias reads as the type it is an alias of, so the read is given as that type's, whichever is written.
            var read = SqlTypes.ToParameterShape(Model, type?.BuiltIn ?? declared, At, collation) is ScalarShape { Type: var plain } ? plain : null;
            node.ReadAs(new IrKeyRead(IrKeyReadBy.WithColumn, read) { Collation = collation, Certain = Certain });
            switch (type?.Type?.Family)
            {
                case TypeFamily.Integer or TypeFamily.Decimal or TypeFamily.Money when scalar is not null:
                    node.Numbers.Add(scalar);
                    node.Strings.Add(AnyString);
                    return (Kinds.Number | Kinds.String, Kinds.Boolean);
                case TypeFamily.Approximate:
                    node.Numbers.Add(scalar ?? AnyNumber);
                    node.Strings.Add(AnyString);
                    return (Kinds.Number | Kinds.String, Kinds.Boolean);
                case TypeFamily.Bit:
                    node.Numbers.Add(AnyNumber);
                    node.Strings.Add(AnyString);
                    return (Kinds.Scalars, Kinds.None);
                case TypeFamily.DateAndTime:
                    // A number whose text is a date converts (2024, 20240131); a boolean never does.
                    node.Numbers.Add(AnyNumber);
                    node.Strings.Add(AnyString);
                    return (Kinds.Number | Kinds.String, Kinds.Boolean);
                case TypeFamily.Uuid:
                    node.Strings.Add(AnyString);
                    return (Kinds.String, Kinds.Number | Kinds.Boolean);
                case TypeFamily.Vector when VectorOf(declared) is { } array:
                    node.Strings.Add(AnyString);
                    node.Vectors.Add((array, Certain));
                    return (Kinds.String | Kinds.Array, Kinds.Number | Kinds.Boolean | Kinds.Object);
                case TypeFamily.String:
                    // Every scalar converts as its text, cut to n without an error: a string longer is lost.
                    node.Strings.Add(StringOf(type));
                    node.Numbers.Add(AnyNumber);
                    return (Kinds.Scalars, Kinds.None);
                default:
                    // Binary, sql_variant, an alias or user type not resolved: any scalar may be kept, none is refused.
                    node.Strings.Add(AnyString);
                    node.Numbers.Add(AnyNumber);
                    return (Kinds.Scalars, Kinds.None);
            }
        }
    }

    // ---- the tree of what is kept and what fails -------------------------------------------------------------------------

    /// <summary>
    /// A place in the parameter's JSON: what the reads of it keep, and what the reads certain to run fail on. The allowed values
    /// are the kept less the failing; a key with <see cref="Kinds.Missing"/> among its failures is required.
    /// </summary>
    internal sealed class Node
    {
        public Dictionary<string, Node> Fields { get; } = new(StringComparer.Ordinal);

        /// <summary>The object each row of an <c>OPENJSON … WITH</c> here is read from: this node as an object, or each item of it as an array.</summary>
        public Node? Row { get; set; }

        public Kinds Keeps { get; private set; }

        public Kinds Fails { get; set; }

        /// <summary>What a strict read not certain to run fails on here: no failure of the call, but a key it would require may be.</summary>
        public Kinds MayFail { get; set; }

        public bool KeepsObject { get => (Keeps & Kinds.Object) != 0; set => Keeps = value ? Keeps | Kinds.Object : Keeps & ~Kinds.Object; }

        public bool KeepsArray { get => (Keeps & Kinds.Array) != 0; set => Keeps = value ? Keeps | Kinds.Array : Keeps & ~Kinds.Array; }

        /// <summary>Whether a read keeps it whole, any object or array, so an object here may hold keys no read names.</summary>
        public bool Whole { get; private set; }

        /// <summary>
        /// Whether a read takes any object or array here and returns none of it: a count, a test that there is one. It says nothing against what the
        /// other reads describe, and where none does, the place is any object or array.
        /// </summary>
        public bool Taken { get; private set; }

        /// <summary>Whether a read returns the names of an object's keys here, but not their values: a key no read names is then not all lost.</summary>
        public bool KeepsNames { get; set; }

        public List<IrScalar> Strings { get; } = [];

        public List<IrScalar> Numbers { get; } = [];

        /// <summary>The array each vector column here takes, and whether it is certain to run, which then fails on every other array.</summary>
        public List<(ArrayShape Array, bool Certain)> Vectors { get; } = [];

        public IrNullReason? NullBecause { get; set; }

        /// <summary>
        /// The types of the <c>WITH</c> columns certain to run that convert the value here. Only a warning reads them: what is
        /// inferred is decided by <see cref="Keeps"/> and <see cref="Fails"/> alone, so recording them changes no schema.
        /// </summary>
        public List<Conversion> Converts { get; } = [];

        /// <summary>The read each kind in <see cref="Fails"/> is put down to: the first to fail on it.</summary>
        public Dictionary<Kinds, Cause> Causes { get; } = [];

        /// <summary>
        /// Whether a read certain to run returns an object here whole, and so every key of it: null where none returns one at all. A column
        /// <c>AS JSON</c> at <c>'$'</c> of a <c>json</c> parameter does, though the place isn't <see cref="Whole"/>: what it returns of an element of
        /// an array here is the <see cref="Row"/>'s to say.
        /// </summary>
        public bool? ReturnsObject { get; private set; }

        /// <summary>Each way the value here is read as a scalar (<see cref="IrField.Reads"/>), no two alike.</summary>
        public List<IrKeyRead> Reads { get; } = [];

        /// <summary>Adds one way the value here is read, certain where it, or one alike already here, is.</summary>
        public void ReadAs(IrKeyRead read)
        {
            var at = Reads.FindIndex(read.Alike);
            if (at < 0)
                Reads.Add(read);
            else if (read.Certain)
                Reads[at] = read;
        }

        public void Keep(Kinds kinds) => Keeps |= kinds;

        /// <summary>Notes that <paramref name="kinds"/> fail the call here, each put down to <paramref name="cause"/> unless one already is.</summary>
        public void Fail(Kinds kinds, Cause cause)
        {
            Fails |= kinds;
            foreach (var kind in Single.Where(k => (kinds & k) != 0))
                Causes.TryAdd(kind, cause);
        }

        /// <summary>Each kind of one flag alone, in the order a warning names them.</summary>
        public static readonly Kinds[] Single = [Kinds.Missing, Kinds.Null, Kinds.Boolean, Kinds.Number, Kinds.String, Kinds.Object, Kinds.Array];

        /// <summary>
        /// Notes that a read, <paramref name="certain"/> to run or not, takes any object or array here, and returns it whole where
        /// <paramref name="returned"/>.
        /// </summary>
        public void KeepWhole(bool certain, bool returned)
        {
            if (returned)
            {
                Whole = true;
                ReturnObject(certain);
            }

            Taken = true;
            Keeps |= Kinds.Object | Kinds.Array;
        }

        /// <summary>Notes that an object here is returned whole, by a read that is <paramref name="certain"/> to run or not.</summary>
        public void ReturnObject(bool certain) => ReturnsObject = Either(ReturnsObject, certain);

        /// <summary>Two answers of <see cref="ReturnsObject"/> as one.</summary>
        public static bool? Either(bool? one, bool? other) => one is null ? other : other is null ? one : one.Value || other.Value;

        /// <summary>
        /// Adds what <paramref name="other"/> keeps, in a copy that shares none of its nodes, and what it fails on only where
        /// <paramref name="failures"/>: a callee's tree, taken where its call is certain to run, or kept alone where it may not be.
        /// Each failure taken is put down to <paramref name="call"/>, through the callee's own read. A read certain to run in the callee is
        /// certain only where the call is.
        /// </summary>
        public void Absorb(Node other, bool failures, Cause call)
        {
            Keeps |= other.Keeps;
            MayFail |= other.MayFail | (failures ? Kinds.None : other.Fails);
            if (failures)
            {
                Fails |= other.Fails;
                foreach (var (kind, cause) in other.Causes)
                    Causes.TryAdd(kind, call.Through(cause));
                Converts.AddRange(other.Converts.Select(c => c with { By = call.Through(c.By) }));
            }
            Whole |= other.Whole;
            Taken |= other.Taken;
            KeepsNames |= other.KeepsNames;
            ReturnsObject = Either(ReturnsObject, other.ReturnsObject is { } certain ? certain && failures : null);
            foreach (var read in other.Reads)
                ReadAs(read with { Certain = read.Certain && failures });
            NullBecause ??= other.NullBecause;
            Strings.AddRange(other.Strings);
            Numbers.AddRange(other.Numbers);
            Vectors.AddRange(other.Vectors.Select(v => (v.Array, v.Certain && failures)));
            if (other.Row is { } row)
                (Row ??= new Node()).Absorb(row, failures, call);
            foreach (var (key, node) in other.Fields)
            {
                if (!Fields.TryGetValue(key, out var mine))
                    Fields[key] = mine = new Node();
                mine.Absorb(node, failures, call);
            }
        }

        /// <summary>Two nodes read as one: an object read by its own paths and as an <c>OPENJSON … WITH</c> row.</summary>
        public static Node Merge(Node a, Node? b)
        {
            if (b is null)
                return a;
            var merged = new Node { Keeps = a.Keeps | b.Keeps, Fails = a.Fails | b.Fails, MayFail = a.MayFail | b.MayFail, Whole = a.Whole || b.Whole, Taken = a.Taken || b.Taken, KeepsNames = a.KeepsNames || b.KeepsNames, ReturnsObject = Either(a.ReturnsObject, b.ReturnsObject), NullBecause = a.NullBecause ?? b.NullBecause };
            merged.Strings.AddRange([.. a.Strings, .. b.Strings]);
            merged.Numbers.AddRange([.. a.Numbers, .. b.Numbers]);
            merged.Vectors.AddRange([.. a.Vectors, .. b.Vectors]);
            foreach (var read in a.Reads.Concat(b.Reads))
                merged.ReadAs(read);
            merged.Converts.AddRange([.. a.Converts, .. b.Converts]);
            foreach (var (kind, cause) in a.Causes.Concat(b.Causes))
                merged.Causes.TryAdd(kind, cause);
            merged.Row = a.Row is null ? b.Row : b.Row is null ? a.Row : Merge(a.Row, b.Row);
            foreach (var (key, node) in a.Fields)
                merged.Fields[key] = b.Fields.TryGetValue(key, out var other) ? Merge(node, other) : node;
            foreach (var (key, node) in b.Fields)
                merged.Fields.TryAdd(key, node);
            return merged;
        }
    }

    /// <summary>The parameter's whole value: an object or array, never a scalar or null (observed: 13609 at the root).</summary>
    private static Shape? Root(Node root)
    {
        var variants = Variants(root, root: true, kept: false, returned: null);
        return variants.Count switch
        {
            0 => null,
            1 => variants[0],
            _ => new UnionShape([.. variants]),
        };
    }

    /// <summary>
    /// The shapes a node allows, but null, which its field says: what it keeps less what fails. Where that leaves nothing, every
    /// kind kept is allowed: a contradiction claims nothing, and allowing more only moves a failure to the server.
    /// </summary>
    /// <param name="node">The place, whose own <see cref="Node.Keeps"/> says only what the reads of it keep, as the warnings need it.</param>
    /// <param name="root">Whether it is the parameter's whole value.</param>
    /// <param name="kept">
    /// Whether it is under an object a read keeps whole, which so keeps every value here, however this place's own reads cut it or lose it
    /// (observed in <c>A_key_of_an_object_kept_whole_keeps_any_value</c>): any JSON, less what fails.
    /// </param>
    /// <param name="returned">Whether a read that returns an object around it whole is certain to run; null where none returns one.</param>
    private static List<Shape> Variants(Node node, bool root, bool kept, bool? returned)
    {
        if (kept && !FailsAnywhere(node))
            return [new AnyJsonShape()];
        var keeps = kept ? Kinds.Scalars | Kinds.Object | Kinds.Array : node.Keeps & ~Kinds.Null;
        var allowed = keeps & ~node.Fails;
        if (root)
            allowed &= Kinds.Object | Kinds.Array;
        if (allowed == Kinds.None)
            allowed = root ? keeps & (Kinds.Object | Kinds.Array) : keeps;

        var variants = new List<Shape>();
        if ((allowed & Kinds.String) != 0)
            variants.Add(new ScalarShape(kept ? AnyString : Join(node.Strings, AnyString), null));
        if ((allowed & Kinds.Number) != 0)
            variants.Add(new ScalarShape(kept ? AnyNumber : Join(node.Numbers, AnyNumber), null));
        if ((allowed & Kinds.Boolean) != 0)
            variants.Add(new ScalarShape(new IrScalar(IrScalarKind.Boolean, null, null), null));

        // Where the elements are read themselves, or only counted, and nothing reads a key here, the place is any object or array, as OPENJSON
        // without WITH leaves it.
        var whole = kept || node.Whole;
        var bare = node.Fields.Count == 0 && node.Row is not { Fields.Count: > 0 };
        if (bare && (whole || node.Taken || node.Row is not null) && (allowed & (Kinds.Object | Kinds.Array)) == (Kinds.Object | Kinds.Array))
        {
            variants.Add(new AnyJsonShape(ObjectOrArray: true));
            return variants;
        }

        if ((allowed & Kinds.Object) != 0)
        {
            // A column that fails on an object fails on one in the array's place too, whatever its keys, but the empty one.
            var refused = node.Row is { } r && (r.Fails & Kinds.Object) != 0;
            var described = refused ? null : Object(Node.Merge(node, node.Row), open: whole || node.ReturnsObject is not null, Node.Either(returned, node.ReturnsObject));
            if (described is not null)
                variants.Add(described);

            // The empty object gives OPENJSON … WITH no row, so a key its rows require is never read there (observed in
            // An_empty_object_gives_openjson_with_no_row_and_its_strict_columns_never_fail). Unless a read of the object's own fails on
            // it, the empty object is allowed, as a variant of its own: one key or more still makes a row that must hold them.
            if ((refused || (described is not null && node.Row?.Fields.Values.Any(f => (f.Fails & Kinds.Missing) != 0) == true))
                && !node.Fields.Values.Any(f => (f.Fails & Kinds.Missing) != 0))
            {
                variants.Add(new ObjectShape([]) { Open = false });
            }
        }
        if ((allowed & Kinds.Array) != 0)
        {
            // A vector column certain to run takes one array alone, whatever another read keeps. Two of other lengths take none in common.
            if (node.Vectors.Where(v => v.Certain).Select(v => v.Array).Distinct().ToList() is [var vector])
            {
                variants.Add(vector);
                return variants;
            }

            if (whole || (node.Taken && node.Row is null))
            {
                variants.Add(new ArrayShape(new AnyJsonShape(), node.NullBecause is { } because ? [because] : []));
            }
            else
            {
                if (node.Row is { } row && Items(row) is { Count: > 0 } items)
                {
                    var item = items.Count == 1 ? items[0] : new UnionShape([.. items]);
                    var itemNull = (row.Fails & Kinds.Null) == 0 ? row.NullBecause : null;
                    variants.Add(new ArrayShape(item, itemNull is { } why ? [why] : []) { ItemsMayBeNonNull = itemNull is not null && (row.MayFail & Kinds.Null) != 0 });
                }

                variants.AddRange(node.Vectors.Select(v => v.Array).Distinct());
            }
        }

        return variants;
    }

    /// <summary>
    /// What an array's element may be, but null: what the columns keep of it, which is the object the keys describe and a plain value where a
    /// column reads the element itself. Where one returns it as JSON, that is any object or array, but no plain value, which it gives NULL for
    /// (observed in <c>An_element_read_itself_and_by_a_key_is_a_plain_value_or_the_object</c>), less what a column certain to run fails on: both,
    /// where a strict one reads the element itself, an array or an object without the key, where a strict one reads a key, and any value of a key its
    /// column can't convert.
    /// </summary>
    private static List<Shape> Items(Node row)
    {
        var items = Variants(row, root: false, kept: false, returned: null);
        if (!row.Whole)
            return items;
        var fails = (row.Fails & (Kinds.Object | Kinds.Array)) != 0 || row.Fields.Values.Any(FailsAnywhere);
        var returned = fails ? Variants(row, root: false, kept: true, returned: null).FindAll(v => v is not ScalarShape) : [new AnyJsonShape(ObjectOrArray: true)];
        return [.. items.OfType<ScalarShape>(), .. returned];
    }

    /// <summary>
    /// Whether a read certain to run fails on a value of <paramref name="node"/>, or of a key below it, in the object itself or as a row, or on every
    /// object read as a row beside its keys. What else fails on a whole row fails on a kind of element, which an array under an object kept whole
    /// doesn't say.
    /// </summary>
    private static bool FailsAnywhere(Node node) =>
        node.Fails != Kinds.None || node.Fields.Values.Any(FailsAnywhere) || (node.Row is { Fields.Count: > 0 } row && ((row.Fails & Kinds.Object) != 0 || row.Fields.Values.Any(FailsAnywhere)));

    /// <summary>
    /// The object a node is read as: each key a read names, required where a strict read certain to run is, and nullable where its
    /// value may be JSON null. Closed (decision 0009: a key no read names is lost) unless a read returns the names of its keys, or keeps it whole,
    /// which keeps what each key holds as well. Null when a key it requires allows nothing, so no object is.
    /// </summary>
    /// <param name="node">The object, with what its rows read of it.</param>
    /// <param name="open">Whether a read keeps it whole, by itself or in an object around it.</param>
    /// <param name="returned">Whether a read that returns it whole, by itself or in an object around it, is certain to run; null where none does.</param>
    private static ObjectShape? Object(Node node, bool open, bool? returned)
    {
        var fields = new List<FieldShape>();
        foreach (var (key, child) in node.Fields)
        {
            var required = (child.Fails & Kinds.Missing) != 0;
            var mayBeRequired = !required && (child.MayFail & Kinds.Missing) != 0;
            var because = (child.Keeps & Kinds.Null) != 0 && (child.Fails & Kinds.Null) == 0 ? child.NullBecause : null;
            var nullable = because is not null;
            var variants = Variants(child, root: false, kept: open, returned);
            if (variants.Count == 0 && !nullable)
            {
                if (required)
                    return null;
                continue;
            }

            var type = variants.Count switch
            {
                0 => new AnyJsonShape(),
                1 => variants[0],
                _ => new UnionShape([.. variants]),
            };
            fields.Add(new FieldShape(key, type, required ? IrPresence.Always : IrPresence.Optional, because is { } reason ? [reason] : [])
            {
                MayBeRequired = mayBeRequired,
                Reads = Reads(child, returned),
            });
        }

        return new ObjectShape([.. fields]) { Open = open || node.KeepsNames };
    }

    /// <summary>
    /// How the value at <paramref name="node"/> is read, sorted by how, then by SQL type and then by collation, so that the order of the body's statements says
    /// nothing: its own reads, and as part of an object around it a read returns whole.
    /// </summary>
    private static EquatableArray<IrKeyRead> Reads(Node node, bool? returned)
    {
        IEnumerable<IrKeyRead> whole = returned is { } certain ? [new IrKeyRead(IrKeyReadBy.Object, null) { Certain = certain }] : [];
        return [.. node.Reads.Concat(whole).OrderBy(r => r.By).ThenBy(r => r.Type?.Sql ?? "", StringComparer.Ordinal).ThenBy(r => r.Collation ?? "", StringComparer.Ordinal)];
    }

    /// <summary>Scalars of one kind as one: the one they all are, else the widest, else <paramref name="any"/>.</summary>
    private static IrScalar Join(List<IrScalar> scalars, IrScalar any)
    {
        var distinct = scalars.Distinct().ToList();
        if (distinct.Count == 1)
            return distinct[0];
        if (distinct.Count == 0 || distinct.Any(s => s.Facets?.Length is null))
            return any;

        // Strings of lengths alone: the longest keeps every one the others do.
        return distinct.MaxBy(s => s.Facets?.Length?.Value ?? 0) ?? any;
    }

    /// <summary>Any string: what a column that converts it, and may fail on some, keeps.</summary>
    private static readonly IrScalar AnyString = new(IrScalarKind.String, null, null);

    /// <summary>Any number.</summary>
    private static readonly IrScalar AnyNumber = new(IrScalarKind.Number, null, null);

    /// <summary><c>JSON_VALUE</c>'s string: at most 4,000 UTF-16 units, past which it is NULL under lax.</summary>
    private static readonly IrScalar Text4000 = new(IrScalarKind.String, null, null, new IrFacets(Length: new IrLength(4000, IsFixed: false, IrLengthUnit.Utf16, IrByteEncoding.Unknown, new IrFactSource(IrFactSourceKind.Engine, "JSON_VALUE"))));

    /// <summary>
    /// A string column's: at most n UTF-16 units, longer being cut, or any string for <c>max</c> and <c>text</c>. One written with no length has
    /// 1 (observed in <c>A_with_column_converts_a_value_from_its_json_text</c>). n counts bytes for <c>char</c> and <c>varchar</c>, and a character
    /// the column keeps is at least one byte for each UTF-16 unit, so n units never refuse a string the column keeps; it accepts some the column
    /// cuts, which moves the loss to the server.
    /// </summary>
    private static IrScalar StringOf(ResolvedType type)
    {
        if (type.Scalar is not { Length: > 0 and var n })
            return AnyString;
        var declared = type.BuiltIn.ToString();
        return new IrScalar(IrScalarKind.String, null, declared, new IrFacets(Length: new IrLength(n, IsFixed: false, IrLengthUnit.Utf16, IrByteEncoding.Unknown, new IrFactSource(IrFactSourceKind.Type, declared))));
    }
}
