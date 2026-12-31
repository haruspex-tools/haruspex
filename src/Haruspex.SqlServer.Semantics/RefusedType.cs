using System.Globalization;
using System.Numerics;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Why SQL Server surely refuses an alias type or a sequence of the project, by what its definition says, as <see cref="RefusedTable"/> says
/// it of a table (observed: <c>RefusedTypeObservationTests</c>). What isn't sure is left unsaid: a type's length or number of digits
/// of 0, a base type the project doesn't have, and a name something else has.
/// </summary>
public static class RefusedType
{
    private const int MostBytes = 8000;
    private const int MostDecimalDigits = 38;

    /// <summary>
    /// The errors of an alias of <c>vector</c> of a length it can have. 2022 gives 102 where the source writes <c>vector(3, float32)</c> and 222 where it writes <c>vector(3)</c>, which are one type to the model
    /// (observed: An_alias_of_vector_is_refused_with_the_error_of_each_version).
    /// </summary>
    public static string AliasOfVector { get; } = ModuleRefusal.ByVersion("102 or 222", 42212);

    /// <summary>The first refusal of <paramref name="type"/>, or null.</summary>
    /// <param name="model">The project's model.</param>
    /// <param name="type">An alias type.</param>
    public static ModuleRefusal? Of(DatabaseModel model, AliasType type)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(type);

        // What the type is named doesn't matter: a name of the system's (219) is refused after what it is of. Its schema is looked for before (2760), but for the few that are found first.
        var isInASchema = SurelyCreatedTable.IsInASchemaThatIsThere(model, type, null);
        if (!ModuleRefusal.ObservedAt(model.CompatibilityLevel) || type.BaseType is not { } written || BuiltInType.Of(written) is not { } builtIn || SchemaRules.OwnNamesake(model, written) is not null)
            return null;
        if (builtIn.Family switch { TypeFamily.Xml => 15226, TypeFamily.Json => 13657, TypeFamily.RowVersion or TypeFamily.Clr => 222, _ => 0 } is > 0 and var error)
        {
            // 2022 has no type json, and gives of the name what it gives of a type none may be of (222).
            return written.Schema is not null || !isInASchema ? null : NoAlias(builtIn.Family == TypeFamily.Json ? ModuleRefusal.ByVersion("222", error) : error.ToString(CultureInfo.InvariantCulture));
        }

        if (builtIn == BuiltInType.Float && RefusedTable.IsPastItsPrecision(written))
            return !isInASchema ? null : Refused($"it is of {written}, whose precision is past the greatest", 2750, "give it at most 53");
        if (ScalarType.Of(written) is not { } scalar)
            return null;
        if (scalar.Family == TypeFamily.Vector)
            return isInASchema && SurelyCreatedTable.HasValidArguments(scalar) ? NoAlias(AliasOfVector) : null;
        if (!(scalar.IsString || scalar.IsBinary || scalar.IsDecimal) || scalar.IsMax)
            return null;
        if (scalar.IsDecimal)
        {
            return (isInASchema || written.Arguments.Count > 1) && (RefusedTable.IsPastItsPrecision(written) || scalar.Precision is > MostDecimalDigits and <= RefusedTable.MostObservedPrecision)
                ? Refused($"it is of {written}, whose precision is past the greatest", written.Arguments.Count > 1 ? 2717 : 2750, "give it at most 38 digits")
                : null;
        }

        if (written.Arguments.Count == 0)
            return !isInASchema ? null : Refused($"it is of {written} without a length", 2724, "give it one");
        return scalar.Length <= builtIn.MostLength || (!isInASchema && scalar.Length <= MostBytes) ? null
            : Refused($"it is of {written}, whose length is past the greatest", scalar.Length > MostBytes ? 131 : 2717, string.Create(CultureInfo.InvariantCulture, $"give it at most {builtIn.MostLength}, or max"));

        ModuleRefusal NoAlias(string number) => Refused($"it is of {written}, which no alias type may be of", number, $"use {written} itself");
    }

    /// <summary>The first refusal of <paramref name="sequence"/>, or null. Its schema is looked for before anything it says (2760).</summary>
    /// <param name="model">The project's model.</param>
    /// <param name="sequence">One of its sequences.</param>
    /// <param name="created">Whether SQL Server surely creates the alias type it is of, before it.</param>
    public static ModuleRefusal? Of(DatabaseModel model, Sequence sequence, Func<SchemaObject, bool> created) =>
        SurelyCreatedTable.IsInASchemaThatIsThere(model, sequence, null) ? OfWhatItSays(model, sequence, created) : null;

    /// <summary>The first refusal of what <paramref name="sequence"/> says, wherever it is, or null.</summary>
    /// <param name="model">The project's model.</param>
    /// <param name="sequence">One of its sequences.</param>
    /// <param name="created">Whether SQL Server surely creates the alias type it is of, before it.</param>
    internal static ModuleRefusal? OfWhatItSays(DatabaseModel model, Sequence sequence, Func<SchemaObject, bool> created)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(sequence);
        ArgumentNullException.ThrowIfNull(created);
        if (!ModuleRefusal.ObservedAt(model.CompatibilityLevel) || sequence.Creation is not { NotRead: null } creation
            || SurelyCreatedType.TypeOf(model, sequence, created) is not { } type)
        {
            return null;
        }

        if (SurelyCreatedType.Range(type) is not var (least, greatest))
            return Refused($"it is of {sequence.Type}", 11702, "make it an integer, or a decimal without a fraction");
        var from = creation.Least is { } low ? new BigInteger(low) : least;
        var to = creation.Greatest is { } high ? new BigInteger(high) : greatest;
        var step = new BigInteger(creation.Increment ?? 1);
        if (step.IsZero)
            return Refused("its INCREMENT BY is 0", 11700, "give it a step");
        if ((PastItsType("INCREMENT BY", creation.Increment) ?? PastItsType("MINVALUE", creation.Least) ?? PastItsType("MAXVALUE", creation.Greatest)) is { } past)
            return past;
        if (from >= to)
            return Refused("its MINVALUE is not below its MAXVALUE", 11705, "put its MINVALUE below its MAXVALUE");
        if (BigInteger.Abs(step) > to - from)
            return Refused("its INCREMENT BY is more than there is between its MINVALUE and its MAXVALUE", 11701, "give it a smaller step");
        if (PastItsType("START WITH", creation.Start) is { } late)
            return late;
        return creation.Start is { } said && new BigInteger(said) is var start && (start < from || start > to) ? Refused("its START WITH is outside its MINVALUE and MAXVALUE", 11703, "start it between them") : null;

        ModuleRefusal? PastItsType(string clause, decimal? number) =>
            number is { } value && (new BigInteger(value) < least || new BigInteger(value) > greatest)
                ? Refused(string.Create(CultureInfo.InvariantCulture, $"its {clause} is {value}, which {sequence.Type} doesn't hold"), 11708, "give it a number of its type")
                : null;
    }

    private static ModuleRefusal Refused(string what, int error, string remedy) => Refused(what, error.ToString(CultureInfo.InvariantCulture), remedy);

    private static ModuleRefusal Refused(string what, string error, string remedy) => new($"{what}, which SQL Server refuses (error {error})", remedy);
}
