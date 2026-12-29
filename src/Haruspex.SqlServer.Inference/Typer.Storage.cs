using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// Which partition a value is in, the pointers of the old text types, and the column IDENTITY() makes. docs/built-in-functions.md
// ("Partitions and text pointers") and README.md in this folder ("A temporary table's columns") give the rules, observed in
// FunctionObservationTests.ServerAndStorage.cs.
internal sealed partial class Typer
{
    /// <summary>
    /// <c>$PARTITION.f(x)</c>: an int, never null. A NULL is in a partition as any value is, and one too large for the function's
    /// type is an error or, with ANSI_WARNINGS and ARITHABORT off, in the first, so the argument adds no reason (observed:
    /// Partition_is_an_int_never_null_for_a_null_argument_or_one_that_overflows). The project doesn't keep its partition functions,
    /// so one it doesn't define isn't reported; the server refuses the call (208).
    /// </summary>
    private Value Partition(PartitionFunctionCall call, ReadScope scope) =>
        Arguments(call.Parameters, scope).Unknown ?? Typed(ScalarType.Of(BuiltInType.Int), [], call);

    /// <summary>
    /// <c>TEXTPTR(c)</c> of a table's own <c>text</c>, <c>ntext</c> or <c>image</c> column: a varbinary(16), always
    /// <c>out-of-range</c>, beside the column's reasons. A value that was NULL when its row was inserted has no pointer, and neither
    /// has one read from another server, whatever the column's declaration; but a value changed to NULL keeps its own, so the pointer
    /// proves nothing of the column (observed:
    /// Textptr_is_a_varbinary_16_null_for_a_value_never_written_and_not_for_one_changed_to_null,
    /// Textptr_of_a_not_null_column_of_a_linked_server_is_null). Any other argument is refused (280, 8116).
    /// </summary>
    private Value TextPointer(FunctionCall call, ReadScope scope)
    {
        // A text or ntext column has no scalar shape here (its type is unsupported), so a table's is read from its declaration; its
        // value still holds its own reasons to be null.
        var value = Expression(call.Parameters[0], scope);
        if (value.Shape is UnknownShape { Reason: not IrUnknownReason.UnsupportedSqlType })
            return value;
        var bound = Strip(call.Parameters[0]) is ColumnReferenceExpression column ? binder.Resolve(column, scope.Bound) : null;
        var type = bound switch
        {
            TableColumn { Column: { IsComputed: false, Type: var declared } } => SchemaRules.ResolveType(model, declared)?.Scalar?.Type,
            RelationColumn { Relation: TemporaryTable or TableVariable } => TypeOf(value)?.Type,
            _ => null,
        };
        if (type is null || !type.IsAnyOf(BuiltInType.Text, BuiltInType.NText, BuiltInType.Image))
            return value.Shape is UnknownShape ? value : NotModelled(call, "TEXTPTR is modelled only of a table's own text, ntext or image column: the server refuses most others (280, 8116).");
        return Typed(
            new ScalarType(BuiltInType.VarBinary, 16),
            NullReasons.Join([.. value.NullableBecause.Where(r => r.Rule != IrNullRule.Unknown)], [OutOfRangeWhen(call, "NULL where the column has no text pointer: a value never written, or a column on another server")]),
            call);
    }

    /// <summary>
    /// <c>TEXTVALID(name, pointer)</c>: an int of 0 or 1, never null, though the server describes it as nullable: a NULL name or
    /// pointer gives 0, as does a column that isn't there (observed:
    /// Textvalid_is_an_int_of_0_or_1_never_null_for_a_null_name_or_pointer). The name converts to varchar and the pointer to varbinary,
    /// and the server refuses one that doesn't implicitly, a string pointer among them (257, observed:
    /// Textvalid_takes_a_name_and_a_pointer_of_the_types_that_convert_implicitly).
    /// </summary>
    private Value TextValid(FunctionCall call, ReadScope scope)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        bool Converts(int i, BuiltInType to) => IsNullLiteral(call.Parameters[i])
            || (TypeOf(values[i]) is { } type && ConversionChart.Of(type.Type, to) == ConversionKind.Implicit);
        return Converts(0, BuiltInType.VarChar) && Converts(1, BuiltInType.VarBinary)
            ? Within(Typed(ScalarType.Of(BuiltInType.Int), [], call), 0, 1, "TEXTVALID")
            : NotModelled(call, "SQL Server takes only a name that converts to varchar implicitly, and a pointer that converts to varbinary (206, 257, 260).");
    }

    /// <summary>
    /// The column <c>IDENTITY(type, seed, increment)</c> makes in <c>SELECT … INTO</c>, the one place the server takes it (177): of the
    /// type written, 18 digits where a decimal gives none, and never null, as any identity column (observed:
    /// The_identity_function_makes_a_column_of_the_type_it_names_never_null). Unknown for a type an identity column can't have, which the
    /// server refuses (2749), and for an alias type, which it takes, making a column of the type underneath, but which isn't followed.
    /// </summary>
    internal Value IdentityColumn(IdentityFunctionCall call)
    {
        if (SyntaxReader.Type(call.DataType) is not { Kind: SqlTypeKind.BuiltIn } type)
            return NotModelled(call, "IDENTITY() of an alias type is not modelled.");
        return SchemaRules.ResolveType(model, type)?.Scalar is { } scalar
            && (scalar.Type == BuiltInType.TinyInt || scalar.Type == BuiltInType.SmallInt || scalar.Type == BuiltInType.Int || scalar.Type == BuiltInType.BigInt
                || ((scalar.Type == BuiltInType.Decimal || scalar.Type == BuiltInType.Numeric) && scalar.Scale == 0))
            ? Typed(scalar, [], call)
            : NotModelled(call, "SQL Server makes an identity column only of a tinyint, smallint, int, bigint, or a decimal or numeric of scale 0 (2749).");
    }
}
