using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;

namespace Haruspex.Config;

/// <summary>
/// Checks each column declared to hold JSON against the project: it must be a table's column, not computed, of a string type
/// (<c>char</c>, <c>varchar</c>, <c>nchar</c>, <c>nvarchar</c> or <c>json</c>, directly or through an alias type), or a CLR table
/// function's <c>nvarchar</c> column. A view's or a T-SQL table function's column holds what it reads, so it gets a declaration
/// from the table column it reads, and declaring it is an error that names that column
/// (docs/decisions/0093-a-column-s-json-is-part-of-its-type-completed-by-the-config.md). A CLR function's column reads nothing in
/// the project, so only a declaration can say what it holds
/// (docs/decisions/0151-json-a-clr-function-returns-may-be-declared.md).
/// </summary>
public static class ColumnDeclarationCheck
{
    private static readonly HashSet<string> Strings = new(StringComparer.OrdinalIgnoreCase) { "char", "varchar", "nchar", "nvarchar", "json", "sysname" };

    /// <summary>A problem for each declaration the project can't hold; none when all can.</summary>
    /// <param name="columns">The declarations.</param>
    /// <param name="model">The project.</param>
    /// <param name="viewSources">The table columns a view's column reads, as <c>schema.table.column</c>, from the inference.</param>
    public static IReadOnlyList<Diagnostic> Check(IEnumerable<ColumnDeclaration> columns, DatabaseModel model, Func<ObjectName, string, IReadOnlyList<string>> viewSources)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(viewSources);
        var problems = new List<Diagnostic>();
        foreach (var declared in columns)
        {
            if (Problem(declared.Table, declared.Column, model, viewSources) is { } problem)
                problems.Add(ConfigCodes.ColumnNotDeclarable.At(declared.At, problem));
        }

        return problems;
    }

    /// <summary>
    /// Why the project can't hold a declaration of <paramref name="column"/> of the table <paramref name="name"/>, as a clause; null when it
    /// can. A declaration in the config file and one in the SQL (<see cref="JsonSchemaAnnotations"/>) are held to the same rules.
    /// </summary>
    internal static string? Problem(ObjectName name, string column, DatabaseModel model, Func<ObjectName, string, IReadOnlyList<string>> viewSources)
    {
        var declared = (Table: name, Column: column);
        if (model.FindTable(declared.Table) is null && model.FindFunction(declared.Table) is { } function)
            return FunctionProblem(function, column, model);
        switch ((SchemaObject?)model.FindTable(declared.Table) ?? model.FindReadable(declared.Table))
        {
            case View view:
                var sources = viewSources(view.Name, declared.Column);
                return sources.Count == 0
                    ? $"{declared.Table} is a view, whose column holds what it reads: declare the table column it reads instead, and the view's gets the declaration from it."
                    : $"{declared.Table} is a view, whose column holds what it reads: declare {string.Join(" and ", sources)} instead, and the view's gets the declaration from it.";
            case Table table when table.Column(declared.Column) is null:
                return $"the table {declared.Table} has no column {declared.Column}.";
            case Table table when table.Column(declared.Column) is { IsComputed: true }:
                return $"{declared.Table}.{declared.Column} is a computed column, which holds what its expression gives: declare the column it reads instead.";
            case Table table when table.Column(declared.Column)?.Type is { } type && !IsString(type, model):
                return $"{declared.Table}.{declared.Column} is of the type {type}, which can't hold JSON text: only a string type (char, varchar, nchar, nvarchar) or json can.";
            case Table:
                return null;
            default:
                return $"there is no table {declared.Table} in the project.";
        }
    }

    /// <summary>
    /// The column a declaration names, of a table or of a CLR table function, as the model holds it; null when there is none. A
    /// declaration in the config file and one in the SQL are matched by it, so that their spelling doesn't matter.
    /// </summary>
    internal static Column? Find(ObjectName owner, string column, DatabaseModel model) =>
        model.FindTable(owner)?.Column(column)
        ?? (model.FindTable(owner) is null && model.FindFunction(owner) is TableFunction { Body: ClrBody } clr
            ? clr.Returns.Columns.FirstOrDefault(c => c.Name.Equals(column, StringComparison.OrdinalIgnoreCase))
            : null);

    /// <summary>
    /// Why a function's column can't hold a declaration, as a clause; null when it can. A CLR table function's column can, of
    /// <c>nvarchar</c>, the one string type a CLR function returns that was observed under the JSON functions (a CLR function
    /// can't return <c>varchar</c> or <c>json</c>, 6551). A T-SQL table function's column holds what its query returns, and a
    /// scalar function has no column.
    /// </summary>
    private static string? FunctionProblem(Function function, string column, DatabaseModel model) => function switch
    {
        TableFunction { Body: ClrBody } clr when clr.Returns.Columns.FirstOrDefault(c => c.Name.Equals(column, StringComparison.OrdinalIgnoreCase)) is null =>
            $"the function {function.Name} has no column {column}.",
        TableFunction { Body: ClrBody } clr when clr.Returns.Columns.First(c => c.Name.Equals(column, StringComparison.OrdinalIgnoreCase)) is var found && !IsNvarchar(found.Type, model) =>
            $"{function.Name}.{found.Name} is of the type {found.Type?.ToString() ?? "unknown"}: a CLR function's JSON can be declared only in nvarchar, the string type a CLR function returns.",
        TableFunction { Body: ClrBody } => null,
        TableFunction or InlineFunction =>
            $"{function.Name} is a table function, whose column holds what its query returns: declare the table column it reads instead, and the function's gets the declaration from it.",
        _ => $"{function.Name} is a scalar function, which has no column: declare its value under \"functions\", if it is a CLR function.",
    };

    /// <summary>Whether a type is <c>nvarchar</c>, of a length or <c>max</c>, directly or through an alias type.</summary>
    internal static bool IsNvarchar(SqlType? type, DatabaseModel model) => type switch
    {
        { Kind: SqlTypeKind.BuiltIn } => type.Name.Equals("nvarchar", StringComparison.OrdinalIgnoreCase),
        { Kind: SqlTypeKind.Named } => model.FindUserType(new ObjectName(type.Schema ?? "dbo", type.Name)) is AliasType alias && IsNvarchar(alias.BaseType, model),
        _ => false,
    };

    /// <summary>Whether a type holds text: a string type or json, or an alias type of one.</summary>
    internal static bool IsString(SqlType type, DatabaseModel model) => type.Kind switch
    {
        SqlTypeKind.Named when Strings.Contains(type.Name) && type.Schema is null => true,
        SqlTypeKind.Named => model.FindUserType(new ObjectName(type.Schema ?? "dbo", type.Name)) is AliasType alias && IsString(alias.BaseType, model),
        _ => Strings.Contains(type.Name),
    };
}
