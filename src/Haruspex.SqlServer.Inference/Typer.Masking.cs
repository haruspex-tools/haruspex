using System.Text.RegularExpressions;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// Masked columns: what a caller without UNMASK reads of a masked column, and of any value computed from one. README.md in this
// folder ("Masked columns") gives the rules; the observations they rest on are MaskingObservationTests in the differential tests,
// and the decision is docs/decisions/0118-a-masked-column-claims-only-its-type-nullability-and-greatest-length.md.
internal sealed partial class Typer
{
    /// <summary>The masked values this typer's expressions have given (<see cref="MaskedIfFrom"/>).</summary>
    private readonly MaskTally masked = new();

    /// <summary>
    /// The value an expression gives, masked when it is computed from a masked value. The server masks the result of an expression
    /// whose value comes from a masked column, as a whole: <c>rating + 1</c> is <c>0</c>, <c>'[' + code + ']'</c> is <c>'xxx'</c>,
    /// <c>COUNT(rating)</c> is <c>0</c>, and so is a <c>CASE</c> that may give one (observed:
    /// <c>An_expression_computed_from_a_masked_column_is_masked_as_a_whole</c>). So instead of asking each rule to pass the fact on,
    /// every expression counts the masked values its operands gave, and is masked when any did. A column a condition reads makes
    /// no value of it: <c>CASE WHEN rating = 4 THEN 'a' ELSE 'b' END</c> gives <c>'a'</c> or <c>'b'</c> (observed:
    /// <c>A_condition_on_a_masked_column_leaves_the_value_it_chooses_unmasked</c>), and conditions are read as proofs, not typed as
    /// values. A rule that types a condition's operands would mask more than the server does, which only claims less.
    /// </summary>
    /// <param name="value">What the expression gives, as its rule typed it.</param>
    /// <param name="before">How many masked values had been given before the expression was typed.</param>
    /// <param name="expression">The expression.</param>
    private Value MaskedIfFrom(Value value, int before, ScalarExpression expression)
    {
        if (value.MaskedBy is { } by)
        {
            masked.Add(by);
            return value.Masked(by, At(expression));
        }

        if (masked.Count == before || masked.Last is not { } from)
            return value;
        masked.Add(from);
        return value.Masked(from, At(expression));
    }

    /// <summary>
    /// The masked column an operand of <paramref name="expression"/> comes from that its rule didn't read, since what the expression
    /// gives doesn't depend on it: <c>COUNT(rating)</c> is an <c>int</c> whatever it counts, and <c>ISNULL</c> of JSON never NULL is that
    /// JSON. The server masks the result for a mask on any argument, whether or not the result depends on its value (observed:
    /// <c>A_call_is_masked_by_any_argument</c>), so each such operand is read for its mask alone. Null when none is masked.
    /// </summary>
    /// <remarks>
    /// Nothing else comes of the reading: the typer that does it is one of its own that records nothing, and only the column's name is
    /// taken from it. It enters no view's or function's body, which may hold warnings of its own, but tells by name whether one may
    /// read a masked column (<see cref="MaskedReaders"/>). Each operand is read once, by its rule or by this, so nesting multiplies
    /// nothing. It may find a mask where the server gives none, as for a function inlined from level 150 whose value doesn't depend on
    /// the argument, which only claims less.
    /// </remarks>
    /// <param name="expression">The expression.</param>
    /// <param name="read">What its rule read.</param>
    /// <param name="scope">The scope it is read in.</param>
    private string? UnreadMask(ScalarExpression expression, IReadOnlyList<ScalarExpression> read, ReadScope scope) =>
        !summaries.AnyMask ? null
        : MaskingOperands(expression, scope)
            .Where(o => !read.Any(r => ReferenceEquals(Strip(r), Strip(o))))
            .Select(o => MaskAlone(o, scope))
            .FirstOrDefault(by => by is not null)
            ?? HiddenFunction(expression, scope)
            ?? (PathOf(expression) is { } path && UnreadPath(path) ? Taken("a column that an XQuery path names in a way that isn't read") : null);

    /// <summary>
    /// What a call may read that names a function where a column in scope has the schema's name (or, in a name of three parts, a source the database's and its
    /// column the schema's), whichever rule typed it: SQL Server calls the function where the column's type hasn't that method (observed:
    /// <c>A_column_whose_type_has_no_methods_does_not_hide_a_function</c>, <c>A_column_whose_type_has_no_methods_does_not_hide_a_function_of_another_database</c>). Null for a method, and for a function that reads no mask.
    /// </summary>
    private string? HiddenFunction(ScalarExpression expression, ReadScope scope)
    {
        if (expression is not FunctionCall { CallTarget: MultiPartIdentifierCallTarget { MultiPartIdentifier: { Count: 1 or 2 } parts } } call || AsColumn(parts) is not { } column)
            return null;
        var hides = binder.Resolve(column, scope.Bound) switch
        {
            Unresolved => false,
            var named when !DefinitionReads.IsSurely(named, column, model) => true,
            RelationColumn { Relation: XmlNodesCall } => !Has(TypeMethods.Xml),
            TableColumn { Column.Type: { } type } => !Has(TypeMethods.Of(type)),

            // With two parts it would be a function of the database that has the source's name, whatever the source is.
            _ => !Has(TypeWithMethods(Column(column, scope))),
        };
        if (!hides)
            return null;
        return FunctionSummaries.Callee(call) is { } callee && model.FindFunction(callee) is { } function
            ? summaries.ReadsMasked(function)
            : Taken($"{Text(call)}, a call of a function that isn't found,");

        bool Has(string? type) => TypeMethods.Has(type, call.FunctionName.Value, call.Parameters.Count);
    }

    /// <summary>
    /// The type a column's value surely is whose methods are known, as <see cref="TypeMethods.Of"/> gives it; null for any other. One of a type that isn't modelled is so only as the column gives it (an <see cref="OpaqueShape"/>): what an
    /// expression makes of it has its reason and may be of another type.
    /// </summary>
    private static string? TypeWithMethods(Value column) =>
        TypeOf(column)?.Type == BuiltInType.Xml ? TypeMethods.Xml : column.Shape is OpaqueShape { Why.ClrType: { } type } ? type : null;

    /// <summary>The masked column <paramref name="operand"/> comes from, read for that alone (<see cref="UnreadMask"/>); null when none.</summary>
    private string? MaskAlone(ScalarExpression operand, ReadScope scope)
    {
        if (!summaries.AnyMask || Strip(operand) is Literal or DefaultLiteral)
            return null;
        var reader = new Typer(model, source, search, summaries, parameters, ansiNullsOff, BodyReadUncommitted, uses: null, inComputedColumn, masksOnly: true);
        reader.Selected(operand, scope);
        return reader.masked.Last;
    }

    /// <summary>
    /// The operands whose mask the server gives the result of <paramref name="expression"/>: every argument of a call, whether or not
    /// haruspex knows the function, and every operand of a conversion or an operator. Not one that only chooses or compares, whose mask
    /// the result doesn't take: a <c>CASE</c>'s, <c>IIF</c>'s or <c>NULLIF</c>'s, <c>CHOOSE</c>'s index, what <c>OVER</c> and <c>WITHIN GROUP</c> order and
    /// partition by, and <c>GROUPING</c>'s column (observed: <c>What_only_chooses_or_orders_does_not_mask_the_result</c>). <c>CHOOSE</c>'s
    /// own rule types its index, so its mask counts all the same, which only claims less.
    /// <para>
    /// A method or a property is read from a value, which is an operand too, and so is a column an XML method's path names (observed:
    /// <c>A_method_or_property_is_masked_by_the_value_it_is_read_from_and_by_its_arguments</c>,
    /// <c>A_column_an_xml_method_s_path_names_masks_what_it_gives</c>). Any kind of expression not named here has every expression beneath
    /// it for operands, so one this doesn't know may be taken to be masked where it isn't, never the reverse.
    /// </para>
    /// </summary>
    private IEnumerable<ScalarExpression> MaskingOperands(ScalarExpression expression, ReadScope scope)
    {
        // COUNT(*)'s star is parsed as a column, and reads none.
        return Operands().OfType<ScalarExpression>().Where(o => o is not ColumnReferenceExpression { ColumnType: ColumnType.Wildcard });

        IEnumerable<ScalarExpression?> Operands() => expression switch
        {
            FunctionCall { CallTarget: null } call when Named(call) is { } name => name.ToUpperInvariant() switch
            {
                "GROUPING" or "GROUPING_ID" => [],
                "CHOOSE" => call.Parameters.Skip(1),
                _ => Arguments(call, BuiltInFunctions.Named(name)?.KeywordArgument),
            },
            FunctionCall call => [FunctionSummaries.Callee(call) is { } callee && model.FindFunction(callee) is not null ? null : Target(call.CallTarget), .. Arguments(call, null), .. PathOf(call) is { } path ? ColumnsInPath(path) : []],
            UserDefinedTypePropertyAccess property => [Target(property.CallTarget)],

            // A column's property is parsed as a column with a part too many: r.place.Lat.
            ColumnReferenceExpression column => [binder.ColumnOfProperty(column, scope.Bound)],
            LeftFunctionCall left => left.Parameters,
            RightFunctionCall right => right.Parameters,
            PartitionFunctionCall partition => partition.Parameters,

            // The interval (SQL_TSI_DAY) is parsed as a column, and is a word of ODBC's.
            OdbcFunctionCall { Name.Value: var name } odbc when Is(name, "TIMESTAMPADD") || Is(name, "TIMESTAMPDIFF") => odbc.Parameters.Skip(1),
            OdbcFunctionCall odbc => odbc.Parameters,
            AIGenerateEmbeddingsFunctionCall ai => [ai.Input, ai.OptionalParameters],
            AtTimeZoneCall zone => [zone.DateValue, zone.TimeZone],
            CastCall cast => [cast.Parameter],
            TryCastCall cast => [cast.Parameter],
            ConvertCall convert => [convert.Parameter, convert.Style],
            TryConvertCall convert => [convert.Parameter, convert.Style],
            ParseCall parse => [parse.StringValue, parse.Culture],
            TryParseCall parse => [parse.StringValue, parse.Culture],
            CoalesceExpression coalesce => coalesce.Expressions,
            BinaryExpression binary => [binary.FirstExpression, binary.SecondExpression],
            UnaryExpression unary => [unary.Expression],
            ParenthesisExpression parenthesis => [parenthesis.Expression],

            // What only chooses, compares or orders; a CASE's and an IIF's results are read by their own rules, but for one the server never reaches.
            CaseExpression or IIfCall or NullIfExpression or NextValueForExpression => [],

            // Its query's column carries its mask.
            ScalarSubquery => [],
            _ => ScalarsBeneath.Of(expression),
        };

        // The column a method or a property is read from; a user's function has its schema there, which is no column.
        static ScalarExpression? Target(TSqlFragment? target) => target switch
        {
            ExpressionCallTarget on => on.Expression,
            MultiPartIdentifierCallTarget { MultiPartIdentifier: var parts } => AsColumn(parts),
            _ => null,
        };

        static bool Is(string? name, string function) => string.Equals(name, function, StringComparison.OrdinalIgnoreCase);

        static string? Named(FunctionCall call) => call.FunctionName?.Value;

        static IEnumerable<ScalarExpression?> Arguments(FunctionCall call, int? keyword) =>
            call.Parameters.Where((_, i) => i != keyword).Concat(call.JsonParameters.SelectMany(p => (ScalarExpression?[])[p.JsonKeyName, p.JsonValue]));
    }

    /// <summary>The path of XML's <c>value()</c> or <c>query()</c>, which may give a column's value; null for any other call, <c>exist()</c> too, whose path is only compared.</summary>
    private static StringLiteral? PathOf(ScalarExpression expression) =>
        expression is FunctionCall { CallTarget: not null, Parameters: [StringLiteral path, ..] } call && XmlMethods.Named(call.FunctionName.Value) is XmlMethod.Value or XmlMethod.Query ? path : null;

    /// <summary>
    /// The columns an XML method's path names by <c>sql:column("r.price")</c>, wherever they stand in it. One in a predicate only
    /// chooses a node, and the server masks nothing for it (observed: <c>A_column_an_xml_method_s_path_names_masks_what_it_gives</c>), so
    /// counting it claims less. A variable's value (<c>sql:variable</c>) is never masked. Only the plain way to write it is read. XQuery has others (a
    /// comment, a quoted name, a prefix of its own for the function's namespace), so a path that says <c>column</c> in any other way names
    /// one that isn't known (<see cref="UnreadPath"/>).
    /// </summary>
    private static IEnumerable<ColumnReferenceExpression?> ColumnsInPath(StringLiteral path) =>
        SqlColumn().Matches(path.Value).Select(m => Placed(
            [.. NamePart().Matches(m.Groups["name"].Value).Select(p => new Identifier { Value = p.Value.StartsWith('[') ? p.Value[1..^1].Replace("]]", "]", StringComparison.Ordinal) : p.Value.Trim() })],
            path));

    /// <summary>A column of the name <paramref name="identifiers"/> spell, placed at <paramref name="at"/>; null for a name no column has.</summary>
    private static ColumnReferenceExpression? Placed(IReadOnlyList<Identifier> identifiers, TSqlFragment at)
    {
        var parts = new MultiPartIdentifier { FirstTokenIndex = at.FirstTokenIndex, LastTokenIndex = at.LastTokenIndex, ScriptTokenStream = at.ScriptTokenStream };
        foreach (var identifier in identifiers)
            parts.Identifiers.Add(identifier);
        return AsColumn(parts);
    }

    /// <summary>
    /// Whether an XML method's path may name a column that <see cref="ColumnsInPath"/> doesn't give: it says <c>column</c>, whatever for, other than in
    /// the way that reads, or holds a SQLCMD variable, whose text isn't known. The name can't be written without the word, since XQuery has no escape in a name.
    /// </summary>
    private static bool UnreadPath(StringLiteral path) =>
        SqlcmdVariableReference.IsIn(path) || ColumnWord().Count(path.Value) > SqlColumn().Count(path.Value);

    [GeneratedRegex("""\bsql:column\s*\(\s*(?:"(?<name>[^"&]*)"|'(?<name>[^'"&]*)')\s*\)""", RegexOptions.CultureInvariant)]
    private static partial Regex SqlColumn();

    [GeneratedRegex("column", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ColumnWord();

    [GeneratedRegex(@"\[(?:[^\]]|\]\])+\]|[^.\[\]]+", RegexOptions.CultureInvariant)]
    private static partial Regex NamePart();

    /// <summary>The outermost scalar expressions beneath one, in order: its operands, whatever kind of node each hangs from.</summary>
    private sealed class ScalarsBeneath : TSqlFragmentVisitor
    {
        private readonly TSqlFragment root;
        private readonly List<ScalarExpression> found = [];

        private ScalarsBeneath(TSqlFragment root)
        {
            this.root = root;
        }

        public static List<ScalarExpression> Of(ScalarExpression expression)
        {
            var beneath = new ScalarsBeneath(expression);
            expression.Accept(beneath);
            return beneath.found;
        }

        // A node is met before what is beneath it, so one that ends inside the last found is part of it.
        public override void Visit(TSqlFragment node)
        {
            if (node is ScalarExpression scalar && !ReferenceEquals(node, root) && !(found is [.., var last] && scalar.LastTokenIndex <= last.LastTokenIndex))
                found.Add(scalar);
        }
    }

    /// <summary>What a scalar function gives where only masks are read: nothing known, counting a mask when its body may read one by name.</summary>
    private Value ByNameAlone(Function? function, ObjectName callee, SourceLocation at)
    {
        var unknown = Value.Unknown(MaskOnly(at));
        if (function is null)
            return TakenAsMasked(unknown, $"{callee}, which isn't found", at);
        return summaries.ReadsMasked(function) is { } by ? unknown.Masked(by, at) : unknown;
    }

    /// <summary>
    /// What can't be read, which may read a masked column, as masked where any column may be: the server masks what is computed from it, and nothing
    /// here says that it isn't (observed: <c>What_is_not_read_may_be_masked</c>). Taking it to be only claims less. Where the source holds no masked
    /// column, it is taken to hold none that it lacks either (decision 0118).
    /// </summary>
    /// <param name="value">The value, unknown.</param>
    /// <param name="what">What isn't read and why, for a message: <c>g.secret, which isn't found</c>.</param>
    /// <param name="at">Where it is.</param>
    private Value TakenAsMasked(Value value, string what, SourceLocation at) =>
        summaries.AnyMask ? value.Masked(Taken(what), at) : value;

    /// <summary>What <see cref="Value.MaskedBy"/> says of something that isn't read.</summary>
    internal static string Taken(string what) => $"{what} and is taken to be masked";

    /// <summary>
    /// Whether a call written as one of a schema's function, which the project doesn't have, calls a method of a column in scope: <c>place.STAsText()</c>.
    /// The column is read for its mask as an operand is (<see cref="MaskingOperands"/>). Where its type has no methods, the call is
    /// the function's, whose mask <see cref="HiddenFunction"/> counts.
    /// </summary>
    private bool IsColumnsMethod(FunctionCall call, ReadScope scope) =>
        FunctionSummaries.Callee(call) is { } callee && model.FindFunction(callee) is null
        && call.CallTarget is MultiPartIdentifierCallTarget { MultiPartIdentifier: var parts } && AsColumn(parts) is { } column
        && binder.Resolve(column, scope.Bound) is not Unresolved;

    private const string UnreadSubquery = "a subquery that isn't modelled";

    /// <summary>
    /// <paramref name="holds"/>, and, where its columns aren't known, the masked column one of them may be: what a view or a function may read by name
    /// (<see cref="MaskedReaders"/>), what a rowset function's arguments give (<see cref="MaskedByArguments"/>), and for a query's rows or a function that
    /// isn't found, whatever they read. A temporary table's and a table variable's are masked only as what was written to them, which isn't JSON computed
    /// here, and a document's opened by <c>sp_xml_preparedocument</c> come from a variable.
    /// </summary>
    private LocalRelationValues MaskedWhereUnknown(RelationSymbol relation, LocalRelationValues holds)
    {
        if (holds.MaskedBy is not null || !summaries.AnyMask)
            return holds;

        // The columns of a system's rowset are known, but the call may be of the project's function where it is only maybe the system's.
        if (relation is SystemRowsetCall { Syntax: var called } && !SystemRowsetCall.IsSurelySystems(called.SchemaObject, model.Names))
            return AllMasked(holds, Taken($"{Text(called)}, which may be a call of the project's own function,"), At(called));
        if (holds.Why is null)
            return holds;
        return holds with
        {
            MaskedBy = relation switch
            {
                TemporaryTable or TableVariable or OpenXmlCall or OpenJsonCall or SeriesCall or ChunksCall or XmlNodesCall or SplitCall or RegexpTableCall or SystemRowsetCall => null,
                ViewRelation { View: var view } => summaries.ReadsMasked(view),
                TableFunctionCall { Callee: KnownCallee { Function: var function } } => summaries.ReadsMasked(function),
                _ => Taken($"{(relation.Name.Length > 0 ? relation.Name : "a derived table")}, whose columns aren't known,"),
            },
        };
    }

    /// <summary>
    /// What a table-valued function gives where only masks are read: nothing known, counting an argument's mask. Its body's is its columns', by name
    /// (<see cref="MaskedWhereUnknown"/>).
    /// </summary>
    private LocalRelationValues ByNameAlone(TableFunctionCall call, ReadScope scope)
    {
        foreach (var argument in call.Syntax.Parameters.Where(p => p is not DefaultLiteral))
            Selected(argument, scope);
        return LocalRelationValues.Unknown(MaskOnly(At(call.Syntax)));
    }

    /// <summary>The unknown a typer that reads masks alone gives for what it doesn't enter, which nothing outside it sees.</summary>
    private static UnknownShape MaskOnly(SourceLocation at) => new(IrUnknownReason.UnsupportedExpression, "read for its mask alone.", at);

    /// <summary>
    /// The masked column <paramref name="bound"/> is, as a message names it, when a caller reads its mask: a table's column
    /// declared masked, unless the callers are declared to hold <c>UNMASK</c> (<see cref="Summaries.MasksApply"/>). Only a table of
    /// the schema is bound to a <see cref="TableColumn"/>. A body's own temporary table is not masked to the session that made it,
    /// which owns it (observed: <c>A_masked_column_of_a_temporary_table_is_not_masked_to_the_session_that_made_it</c>), so its
    /// values are masked only as what was written to it was; a view's column is masked by what its query reads.
    /// </summary>
    private string? MaskOf(TableColumn bound) =>
        summaries.MasksApply && bound.Column.IsMasked ? $"the masked column {bound.Table.Name}.{bound.Column.Name}" : null;

    /// <summary>
    /// Why a top-level <c>FOR JSON</c> query's text is not JSON for a caller without <c>UNMASK</c>: one of its values is JSON computed
    /// from a masked column (a nested <c>FOR JSON</c>, a constructor, <c>json_query</c>), which the server writes into the text as its
    /// mask without quotes, <c>{"kids":xxxx}</c> (observed: <c>Json_computed_from_a_masked_column_is_its_mask_and_not_json</c>).
    /// No reader can parse it, so the procedure's results can't be listed. A masked value of unknown shape may be such JSON
    /// (<c>json_query</c> of a masked string whose JSON isn't known is one: observed,
    /// <c>Json_query_of_a_masked_column_in_a_for_json_is_its_mask_unquoted</c>), so it is read the same. Null when every masked
    /// value is a string or a number, which the text holds quoted or as a number. A json column's own mask is JSON
    /// (<c>{"masked":true}</c>), but a value is not told apart from one computed from it, so it is read the same, which claims less.
    /// </summary>
    private static UnknownShape? MaskedJson(Row row, SourceLocation at) =>
        row.Columns.Select(c => c.Value).FirstOrDefault(v => v is { IsMasked: true } && (v.IsLiveJson || v.Why is not null)) is { MaskedBy: { } by }
            ? new UnknownShape(
                IrUnknownReason.JsonShapeUnknown,
                $"This FOR JSON nests JSON computed from {by}, which SQL Server writes as its mask without quotes for a caller without UNMASK, so its text is not JSON and the procedure's result sets cannot be listed. Declare \"unmask\": true in the config file's session if the callers hold UNMASK.",
                at)
            : null;

    /// <summary>
    /// What a call of a rowset function gives, built-in (<c>STRING_SPLIT</c>, <c>OPENJSON</c>, <c>GENERATE_SERIES</c>) or
    /// multi-statement, with every column of every row masked when one of its arguments is computed from a masked column: the server
    /// then returns each value as its mask, a literal of the body's and <c>STRING_SPLIT</c>'s ordinal included (observed:
    /// <c>A_rowset_function_given_a_masked_argument_returns_every_column_as_its_mask</c>). An inline function is not read here: the
    /// server inlines it, so only what its query computes from the argument is masked, which the parameter's value carries.
    /// </summary>
    /// <param name="arguments">The call's arguments.</param>
    /// <param name="scope">The scope they are read in.</param>
    /// <param name="rows">What the call gives, unmasked.</param>
    /// <param name="call">The call.</param>
    private LocalRelationValues MaskedByArguments(IEnumerable<ScalarExpression?> arguments, ReadScope scope, LocalRelationValues rows, TSqlFragment call)
    {
        if (!summaries.MasksApply)
            return rows;
        var by = arguments.OfType<ScalarExpression>().Select(a => Expression(a, scope).MaskedBy).FirstOrDefault(b => b is not null);
        return by is null ? rows with { MaskedBy = null } : AllMasked(rows, by, At(call));
    }

    /// <summary>What a relation holds, every column of it masked, whether or not its columns are known.</summary>
    private static LocalRelationValues AllMasked(LocalRelationValues rows, string by, SourceLocation at) =>
        rows.Values is { } values ? rows with { Values = [.. values.Select(v => v.Masked(by, at))] } : rows with { MaskedBy = by };

    /// <summary>
    /// What a call of a scalar function gives, masked when the function's body reads a masked column (<see cref="Summaries.ReadsMasked(Function)"/>).
    /// The server masks such a call's result whatever the body does with the value, even through a variable and with inlining off
    /// (observed: <c>A_scalar_function_that_reads_a_masked_column_returns_its_mask</c>).
    /// </summary>
    private Value MaskedCall(Value value, Function function, TSqlFragment call) =>
        summaries.MasksApply && summaries.ReadsMasked(function) is { } by ? value.Masked(by, At(call)) : value;
}
