using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Whether SQL Server accepts a variable set beside a column, <c>UPDATE … SET @v = c = e</c> or <c>SET @v = c op= e</c>: only where
/// the variable's type holds every value of the column's, so the value the column stores reaches the variable unchanged (observed:
/// A_procedure_setting_a_variable_with_a_column_it_can_not_hold_is_not_created; decision 0227). Another base type is refused (425:
/// <c>numeric</c> for <c>decimal</c>, <c>float</c> for <c>real</c>, <c>varchar</c> for <c>char</c>, and <c>json</c>, <c>vector</c>, <c>xml</c>, <c>sql_variant</c> or a CLR type for
/// any other), a vector of another number of dimensions (42204), a shorter string or binary type
/// (426), fewer integer digits, places or fractional seconds (4187), and a string column of a collation other than the variable's,
/// the database's (549). An alias type is its base type.
/// </summary>
internal static class ReceivingVariable
{
    /// <summary>What the server does with one such pair.</summary>
    internal abstract record Held;

    /// <summary>The server accepts it.</summary>
    internal sealed record Accepted : Held;

    /// <summary>The server refuses it, with <paramref name="Error"/>: <paramref name="Why"/> names the variable, the column and why.</summary>
    internal sealed record Refused(int Error, string Why) : Held;

    /// <summary>What decides it is not known here, as <paramref name="Why"/> says.</summary>
    internal sealed record Undecided(string Why) : Held;

    /// <summary>A column's collation as far as it is known: <paramref name="Known"/>, and its name, null for the database's.</summary>
    internal readonly record struct Collated(bool Known, string? Name)
    {
        /// <summary>The database's, as a column of a permanent table or a table variable declared without COLLATE has.</summary>
        public static Collated Database { get; } = new(true, null);

        /// <summary>
        /// A declared column's: its COLLATE, <c>DATABASE_DEFAULT</c> being the database's, or <paramref name="otherwise"/> when it
        /// has none.
        /// </summary>
        public static Collated Declared(string? collate, Collated otherwise) =>
            collate is null ? otherwise
            : string.Equals(collate, "DATABASE_DEFAULT", StringComparison.OrdinalIgnoreCase) ? Database
            : new(true, collate);
    }

    /// <summary>Whether the server accepts a variable of <paramref name="variable"/> set beside a column of <paramref name="column"/>.</summary>
    /// <param name="variable">The variable's type.</param>
    /// <param name="variableName">Its name, for the reason.</param>
    /// <param name="column">The column's type.</param>
    /// <param name="columnName">Its name, for the reason.</param>
    /// <param name="collation">The column's collation.</param>
    /// <param name="database">The database's collation, the variable's; null when the project doesn't say it.</param>
    public static Held Check(ScalarType variable, string variableName, ScalarType column, string columnName, Collated collation, string? database)
    {
        ArgumentNullException.ThrowIfNull(variable);
        ArgumentNullException.ThrowIfNull(column);
        var of = $"{variableName} ({variable.Text}) with the column {columnName} ({column.Text})";
        if (variable.Type != column.Type)
            return new Refused(425, $"{of}, of another type");

        var type = column.Type;
        if (type.Arguments == TypeArgumentKind.Length && variable.Length != -1 && (column.Length == -1 || variable.Length < column.Length))
            return new Refused(426, $"{of}, shorter than the column");
        if (type.Arguments == TypeArgumentKind.PrecisionAndScale && (variable.Precision - variable.Scale < column.Precision - column.Scale || variable.Scale < column.Scale))
            return new Refused(4187, $"{of}, which can't hold every value of the column's type");
        if (type.Arguments == TypeArgumentKind.FractionalSeconds && variable.Precision < column.Precision)
            return new Refused(4187, $"{of}, which can't hold every value of the column's type");

        if (type.Arguments == TypeArgumentKind.Dimensions && variable.Precision != column.Precision)
            return new Refused(42204, $"{of}, of another number of dimensions");

        if (type.Family != TypeFamily.String)
            return new Accepted();
        if (!collation.Known)
            return new Undecided($"whether SQL Server accepts {of} depends on the column's collation, tempdb's or its query's, which the project doesn't give");
        if (collation.Name is null)
            return new Accepted();
        if (database is null)
            return new Undecided($"whether SQL Server accepts {of} depends on whether its collation, {collation.Name}, is the database's, which the project doesn't give");
        return string.Equals(collation.Name, database, StringComparison.OrdinalIgnoreCase)
            ? new Accepted()
            : new Refused(549, $"{of}, whose collation, {collation.Name}, is not the variable's, the database's {database}");
    }
}
