using System.Numerics;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Whether SQL Server surely creates an alias type or a sequence of the project, by what its definition says, as
/// <see cref="SurelyCreatedTable"/> says it of a table or table type (observed: <c>RefusedTypeObservationTests</c>).
/// </summary>
public static class SurelyCreatedType
{
    /// <summary>The built-in types no alias type may be of (222, 15226, 13657, 42212).</summary>
    private static readonly TypeFamily[] NoAlias = [TypeFamily.Xml, TypeFamily.Json, TypeFamily.Vector, TypeFamily.Clr, TypeFamily.RowVersion];

    /// <summary>Why the server may not create <paramref name="type"/>, in a few words; null where it surely does.</summary>
    /// <param name="type">An alias type.</param>
    public static string? Doubt(AliasType type)
    {
        ArgumentNullException.ThrowIfNull(type);

        // A string or binary type without a length, which a column takes as 1, is refused here (2724), and so is a system type's name (219).
        return type.BaseType is { Kind: SqlTypeKind.BuiltIn } written && ScalarType.Of(written) is { } scalar && !NoAlias.Contains(scalar.Family) && SurelyCreatedTable.HasValidArguments(scalar)
            && (!(scalar.IsString || scalar.IsBinary) || written.Arguments.Count > 0) && HasAName(type)
            ? null
            : "its base type";
    }

    /// <summary>Why the server may not create <paramref name="sequence"/>, in a few words; null where it surely does.</summary>
    /// <param name="model">The project's model.</param>
    /// <param name="sequence">One of its sequences.</param>
    /// <param name="created">Whether SQL Server surely creates the alias type it is of, before it.</param>
    public static string? Doubt(DatabaseModel model, Sequence sequence, Func<SchemaObject, bool> created)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(sequence);
        ArgumentNullException.ThrowIfNull(created);
        if (sequence.Creation is not { } creation)
            return SurelyCreatedTable.NoSource;
        if (creation.NotRead is { } clause)
            return clause;
        if (sequence.Type is not { } written || (written.Kind == SqlTypeKind.Named && (SchemaRules.FindUserType(model, written) is not { } alias || !created(alias))))
            return "its type";
        if (SchemaRules.ResolveType(model, written)?.Scalar is not { } type || !SurelyCreatedTable.HasValidArguments(type) || Range(type) is not var (least, greatest))
            return "its type";

        // A start, bound or step past the type's range is refused (11708), as are bounds that hold no start (11703, 11705), no step (11700) or none that fits (11701).
        var from = creation.Least is { } low ? new BigInteger(low) : least;
        var to = creation.Greatest is { } high ? new BigInteger(high) : greatest;
        var step = new BigInteger(creation.Increment ?? 1);
        var start = creation.Start is { } said ? new BigInteger(said) : step.Sign < 0 ? to : from;
        if (from < least || to > greatest || from >= to || start < from || start > to || step.IsZero || step < least || step > greatest || BigInteger.Abs(step) > to - from)
            return "its numbers";
        return SurelyCreatedTable.IsFree(model, sequence.Name, sequence) ? null : "a name something else has";
    }

    /// <summary>Whether a type's name is none a system type has, whatever its schema.</summary>
    /// <param name="type">An alias type or table type.</param>
    public static bool HasAName(UserType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return BuiltInType.Named(type.Name.Name) is null && !type.Name.Name.Equals("sysname", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The numbers a sequence of a type may give; null for a type none is of (11702).</summary>
    private static (BigInteger Least, BigInteger Greatest)? Range(ScalarType type)
    {
        if (type.IsDecimal && type.Scale == 0)
            return (1 - BigInteger.Pow(10, type.Precision), BigInteger.Pow(10, type.Precision) - 1);
        if (!type.IsInteger)
            return null;
        var bits = type.Type == BuiltInType.SmallInt ? 15 : type.Type == BuiltInType.Int ? 31 : 63;
        return type.Type == BuiltInType.TinyInt ? (0, byte.MaxValue) : (-BigInteger.Pow(2, bits), BigInteger.Pow(2, bits) - 1);
    }
}
