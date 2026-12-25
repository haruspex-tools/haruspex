using System.Collections.Frozen;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// A graph table's ids: $node_id, $edge_id, $from_id and $to_id, and what an expression over one gives. Why an id is JSON text
// holding its object, and why json_object and json_array over one are unknown:
// docs/decisions/0186-a-graph-id-is-json-text-holding-its-object.md. The observations are in the differential tests'
// GraphTableObservationTests.
internal sealed partial class Typer
{
    /// <summary>How many ids each expression being typed was given by its own operands (<see cref="GraphGuarded"/>).</summary>
    private readonly GraphIdTally graphIds = new();

    /// <summary>
    /// What a graph table's pseudo-column holds: the id the server computes from hidden columns, <c>nvarchar(1000)</c> in the
    /// database's collation, as the object <c>{"type":…,"schema":…,"table":…,"id":…}</c> (<see cref="GraphIdShape"/>), live JSON,
    /// so a rowset carries it as JSON text holding the object, and <c>FOR JSON</c> nests the object (observed:
    /// An_id_is_json_text_holding_its_object_in_a_rowset_and_the_object_under_for_json).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>$node_id</c> and <c>$edge_id</c> are never NULL in a row of their table. <c>$from_id</c> and <c>$to_id</c> are NULL once
    /// the node table an edge points to is dropped (observed: An_edges_from_and_to_id_are_null_once_its_node_table_is_dropped), so
    /// they are as nullable as a column.
    /// </para>
    /// <para>
    /// On the optional side of an outer join any of them is NULL where nothing matches, though <c>sp_describe_first_result_set</c>
    /// and the driver's metadata both call the column NOT NULL (observed:
    /// An_id_on_the_optional_side_of_an_outer_join_is_null_though_the_metadata_says_not_null). The value is what a client
    /// receives, so the type goes by it, not by the metadata.
    /// </para>
    /// </remarks>
    private static Value GraphValue(GraphColumn bound, ReadScope scope, SourceLocation at)
    {
        var (source, table, column) = bound;

        // A MERGE's inserted and deleted have no row for some of its actions, which was not observed for an id.
        if (source.Target is RelationTarget && scope.Output?.Actions is not null)
            return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"A MERGE's {column.Text()} in OUTPUT is not modelled.", at));
        var because = new List<IrNullReason>();
        if (column is GraphPseudoColumn.FromId or GraphPseudoColumn.ToId)
            because.Add(new IrNullReason(IrNullRule.NullableColumn, $"{table.Name}.{column.Text()}"));
        if (source.Optional is { } optional && !scope.Facts.Matched(source))
            because.Add(new IrNullReason(optional.IsApplied ? IrNullRule.UnmatchedLateralRow : IrNullRule.UnmatchedRow, optional.At.ToString()));
        if (Rolled(source, scope) is { } rolled)
            because.Add(rolled);
        if (Unmatched(source, scope) is { } unmatched)
            because.Add(unmatched);
        var kind = column is GraphPseudoColumn.NodeId or GraphPseudoColumn.FromId or GraphPseudoColumn.ToId ? "node" : "edge";
        return new Value(GraphIdShape(kind, at), [.. because], IsLiveJson: true) { IsGraphId = true, IsTypeJson = false };
    }

    /// <summary>
    /// The object an id of <paramref name="kind"/> (<c>node</c> or <c>edge</c>) holds, its keys in this order, each always there
    /// and never null: <c>type</c>, the kind (<c>$from_id</c> and <c>$to_id</c> are always a node's, observed:
    /// An_edges_from_id_is_always_a_nodes_and_an_edges_id_there_is_refused); <c>schema</c> and <c>table</c>, the table's names
    /// as they are now, after any <c>sp_rename</c> (observed: An_ids_names_follow_sp_rename), each at most 128 characters once its
    /// escapes are decoded; <c>id</c>, a <c>bigint</c>, written in full, which the bigint rule types as it types a bigint column
    /// in <c>FOR JSON</c>: the text is exact past 2^53 (observed: An_ids_bigint_is_written_in_full_past_two_to_the_fifty_third),
    /// and a client that parses it as a JavaScript number is exact only up to 2^53, as the emitters say of any bigint. A name is
    /// JSON-escaped, a control character as <c>\u0001</c>; past 1000 characters of text the server ends the batch rather than
    /// send a value cut short (observed: An_id_longer_than_1000_characters_ends_the_batch_with_no_value), so a value that arrives
    /// is the whole object.
    /// </summary>
    internal static ObjectShape GraphIdShape(string kind, SourceLocation at)
    {
        var name = new ScalarShape(new IrScalar(IrScalarKind.String, null, null, new IrFacets(Length: new IrLength(128, IsFixed: false, IrLengthUnit.Utf16, IrByteEncoding.Unknown, new IrFactSource(IrFactSourceKind.Engine, "sysname")))), null);
        var type = new ScalarShape(
            new IrScalar(IrScalarKind.String, null, null, new IrFacets(Values: new IrValueSet([new IrValue(kind, IsString: true)], IrValueMatch.Exact, [new IrFactSource(IrFactSourceKind.Engine, "graph id")]))),
            null);
        return new ObjectShape(
        [
            new FieldShape("type", type, IrPresence.Always, []),
            new FieldShape("schema", name, IrPresence.Always, []),
            new FieldShape("table", name, IrPresence.Always, []),
            new FieldShape("id", SqlTypes.ToConvertedShape(ScalarType.Of(BuiltInType.BigInt), at), IrPresence.Always, []),
        ])
        { Writers = KeyWriters.SqlServer };
    }

    /// <summary>
    /// What an expression gives when an expression it typed directly gave an id (<paramref name="ids"/> of them): its own value
    /// where its rule was observed over an id, and unknown anywhere else. The JSON rules beside it were observed over JSON built
    /// here, which is <c>nvarchar(max)</c> or <c>json</c>; an id is <c>nvarchar(1000)</c> that only <c>FOR JSON</c> and the
    /// constructors read as JSON, and differs from both. A condition's operands count too, so a <c>CASE</c> that tests an id
    /// claims less than it might.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>A parenthesis and a scalar subquery give the id they hold, and so does <c>CAST</c> to <c>json</c> (observed:
    /// An_id_nests_as_its_object_or_as_escaped_text_as_observed_in_each_place).</item>
    /// <item><c>CASE</c>, <c>IIF</c>, <c>COALESCE</c> and <c>ISNULL</c> whose every result is an id nest as the object; a string
    /// beside one is written into <c>FOR JSON</c> as it is, unquoted (<c>COALESCE($from_id, N'x')</c> writes <c>x</c>), so
    /// any other result makes them unknown, and so does a condition that reads an id.</item>
    /// <item><c>CAST</c> and <c>CONVERT</c> to a string type give text, which nests escaped: the conversion's own rule
    /// (<see cref="FromLiveJson"/>) gives that.</item>
    /// <item>The functions that read an id's parts read it as text (<see cref="GraphIdReaders"/>).</item>
    /// <item>Everything else is unknown: <c>json_object</c> and <c>json_array</c> nest an id as the object beside some arguments
    /// and as escaped text beside others, as the plan decides (observed:
    /// Json_object_and_json_array_nest_an_id_as_its_object_or_as_escaped_text_as_the_plan_decides), and the rest were not
    /// observed, or not modelled.</item>
    /// </list>
    /// </remarks>
    private Value GraphGuarded(Value value, int ids, ScalarExpression expression)
    {
        if (ids == 0 || value.Shape is UnknownShape)
            return value;
        return expression switch
        {
            ParenthesisExpression or ScalarSubquery => Id(value),

            // The last step's id, which FOR JSON nests as its object (observed: A_graph_path_aggregate_of_an_id_is_the_id_only_in_last_value).
            FunctionCall path when IsGraphPathAggregate(path) && BuiltInFunctions.Named(path.FunctionName.Value, FunctionForm.Window) == WindowFunctions.LastValue => Id(value),
            CastCall or ConvertCall or TryCastCall or TryConvertCall => Id(value),
            SearchedCaseExpression or SimpleCaseExpression or IIfCall or CoalesceExpression => Chosen(value),
            _ when TypingOf(expression)?.Function == ScalarFunctions.IsNull => Chosen(value),
            _ when TypingOf(expression)?.Function is { } function && GraphIdReaders.Contains(function) => value,
            _ => NotModelled(expression, "an expression over a graph table's id is not modelled here, since an id is JSON only where FOR JSON or a constructor reads it, and the constructors read it as JSON or as text as the plan decides."),
        };

        Value Id(Value v) => v.IsLiveJson ? v with { IsGraphId = true, Digits = v.Digits, Pieces = v.Pieces } : v;

        // A branch's id stays the object only beside other ids, which make an object. A result that is not live JSON is a branch
        // converted to text, which FOR JSON writes unquoted, or a value chosen by a condition over an id, which isn't told apart
        // from it here.
        Value Chosen(Value v) => v is { IsLiveJson: true, Shape: ObjectShape }
            ? Id(v)
            : NotModelled(expression, "a CASE, IIF, COALESCE or ISNULL over a graph table's id is modelled only where every value it may give is an id, since FOR JSON writes a string beside an id unquoted.");
    }

    /// <summary>The functions that read an id's parts from its text.</summary>
    private static readonly FrozenSet<BuiltInFunction> GraphIdReaders =
        new[] { ScalarFunctions.ObjectIdFromNodeId, ScalarFunctions.ObjectIdFromEdgeId, ScalarFunctions.GraphIdFromNodeId, ScalarFunctions.GraphIdFromEdgeId }.ToFrozenSet();

    /// <summary>
    /// <c>OBJECT_ID_FROM_NODE_ID</c> and <c>OBJECT_ID_FROM_EDGE_ID</c> (<c>int</c>), <c>GRAPH_ID_FROM_NODE_ID</c> and
    /// <c>GRAPH_ID_FROM_EDGE_ID</c> (<c>bigint</c>, any value, a negative one too): the table's object id, or the id inside, of an
    /// id or of text holding one. NULL for a NULL argument, and <c>out-of-range</c> for text that isn't an id of a table of the
    /// function's kind that exists, keys in another order and an id past bigint among it; an id of a row that doesn't exist
    /// still gives its number, and the names are matched in the database's collation (observed:
    /// The_functions_that_read_an_id_are_null_for_text_that_is_no_id_of_an_existing_table_of_their_kind). An argument of
    /// <c>varchar</c> or <c>nvarchar</c> is read, a max one refused (536), and an integer refused (8116); any other is not
    /// modelled (observed: The_functions_that_read_an_id_refuse_an_integer_and_a_max_string).
    /// </summary>
    private Value GraphIdPart(FunctionCall call, ReadScope scope, ScalarType type)
    {
        var argument = call.Parameters[0];
        if (Strip(argument) is NullLiteral)
            return Typed(type, [new IrNullReason(IrNullRule.NullLiteral, At(argument).ToString())], call);
        // A json value's shape may be unknown, but its type is known, and it is no id or string.
        var value = Expression(argument, scope);
        if (value is { Shape: UnknownShape, IsLiveJson: false })
            return value;
        var text = !value.IsGraphId && StringOf(value) is { } s && (s.Type == BuiltInType.VarChar || s.Type == BuiltInType.NVarChar) && !s.IsMax;
        if (!value.IsGraphId && !text)
            return NotModelled(call, "an argument that is not an id, or a varchar or nvarchar shorter than max, is not modelled.");
        return Typed(type, NullReasons.Join(value.NullableBecause, [OutOfRangeAt(call)]), call);
    }

    /// <summary>
    /// <c>NODE_ID_FROM_PARTS</c> and <c>EDGE_ID_FROM_PARTS</c>: the id (<see cref="GraphIdShape"/>) of the row numbered by the second
    /// argument, any bigint, negative too, in the table whose object id is the first, as <c>$node_id</c> or <c>$edge_id</c> would
    /// read it. NULL for a NULL argument, and <c>out-of-range</c> for an object that is not a table of its kind, that is missing,
    /// or a negative one (observed: The_functions_that_build_an_id_are_null_for_an_object_that_is_no_table_of_their_kind).
    /// Each argument is an <c>int</c>, a <c>bigint</c> or a <c>smallint</c>; a decimal, a string and a <c>sql_variant</c> are
    /// refused (8116), and any other type is not modelled (observed: The_functions_that_build_an_id_take_integers_only).
    /// </summary>
    private Value GraphIdFromParts(FunctionCall call, ReadScope scope, string kind)
    {
        EquatableArray<IrNullReason> because = [];
        foreach (var argument in call.Parameters)
        {
            if (Strip(argument) is NullLiteral)
            {
                because = NullReasons.Join(because, [new IrNullReason(IrNullRule.NullLiteral, At(argument).ToString())]);
                continue;
            }

            var value = Expression(argument, scope);
            if (value is { Shape: UnknownShape, IsLiveJson: false })
                return value;
            if (IntegerOf(value) is not { } integer || !(integer.Type == BuiltInType.Int || integer.Type == BuiltInType.BigInt || integer.Type == BuiltInType.SmallInt))
                return NotModelled(call, "an argument that is not an int, a bigint or a smallint is not modelled.");
            because = NullReasons.Join(because, value.NullableBecause);
        }

        return new Value(GraphIdShape(kind, At(call)), NullReasons.Join(because, [OutOfRangeAt(call)]), IsLiveJson: true) { IsGraphId = true, IsTypeJson = false };
    }
}
