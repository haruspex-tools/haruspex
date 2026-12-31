using Haruspex.Collections;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What a table-valued parameter takes: its table type's definition as the IR carries it (<see cref="IrTableType"/>), and the
/// shape of what a client may send, an array of the type's rows, each with every column the type declares.
/// </summary>
/// <remarks>
/// <para>
/// What the server does with a row was observed through the mssql driver (<c>ParameterObservationTests</c>): the columns are
/// matched by place, not name, so every column is sent and in the type's order; a column can't be left out, even one with a
/// default, which a row sent never takes (error 500 for a missing column, 515 for NULL in a <c>NOT NULL</c> column with a
/// default); and a type with an identity, computed or <c>rowversion</c> column can't be sent at all, not even with no rows
/// (1077, 271, 273), only left out. So such a parameter is unknown, with that reason, rather than an array no call could send.
/// </para>
/// <para>
/// A column's type carries the facts its declaration and the type's CHECK constraints prove, as a scalar parameter's carries
/// its declared type's (<c>docs/decisions/0054-a-parameter-is-checked-against-its-declared-type.md</c>): the server refuses a
/// row that breaks a CHECK (547) and converts a value as it converts a scalar parameter's. Why each choice:
/// <c>docs/decisions/0076-a-table-valued-parameter-is-an-array-of-strict-rows-of-its-type.md</c>.
/// </para>
/// </remarks>
internal static class TableTypes
{
    /// <summary>The parameter's shape and its type's definition, for a table-valued parameter whose type the model defines; null otherwise.</summary>
    public static ParameterShape? Parameter(DatabaseModel model, Parameter parameter)
    {
        if (!parameter.IsReadOnly || SchemaRules.ResolveTableType(model, parameter.Type) is not { } type)
            return null;
        var (definition, userTypes) = Definition(model, type);
        return new ParameterShape(parameter.Name, Rows(model, type, definition, parameter.At), HasDefault: true, IsOutput: false)
        {
            TableType = (type.Name.ToString(), definition),
            UserTypes = userTypes,
        };
    }

    /// <summary>
    /// The type's definition as the IR carries it, and the definitions of the <c>xml</c> schema collections and CLR types its columns
    /// are declared with, where the IR can define them (<see cref="UserTypeDefinitions"/>).
    /// </summary>
    public static (IrTableType Definition, UserTypeDefinitions UserTypes) Definition(DatabaseModel model, TableType type)
    {
        var userTypes = UserTypeDefinitions.None;
        var columns = new List<IrTableColumn>();
        foreach (var c in type.Columns)
        {
            var xml = c.IsComputed ? null : UserTypeDefinitions.XmlSchemaCollection(model, c.Type);
            var clr = c.IsComputed ? null : UserTypeDefinitions.ClrType(model, c.Type);
            userTypes = userTypes.With(xml?.Held ?? UserTypeDefinitions.None).With(clr?.Held ?? UserTypeDefinitions.None);
            columns.Add(new IrTableColumn(c.Name, Spelt(model, c), !SchemaRules.IsNeverNull(model, type, c))
            {
                Type = c.IsComputed ? null : ColumnType(model, type, c),
                XmlSchemaCollection = xml?.Key,
                ClrType = clr?.Key,
                Generated = Generation(c),
                Collation = SchemaRules.ResolveType(model, c.Type)?.Scalar is { IsString: true } ? SchemaRules.EffectiveCollation(model, type, c) : null,
            });
        }

        return (new IrTableType(type.Name.Schema, type.Name.Name, [.. columns], type.Span.Start.ToString())
        {
            Keys = [.. SchemaRules.EnforcedKeys(type).Select(k => new IrTableKey(k.Columns) { IgnoresDuplicates = k.IgnoresDuplicates })],
            Checks = [.. type.Checks.Select(c => FragmentText.Normalised(c.Expression))],
        }, userTypes);
    }

    /// <summary>
    /// A column's type: a scalar with the facts its declaration and the type's CHECK constraints prove; for a column of <c>json</c>
    /// or <c>vector(n)</c>, the JSON text a parameter of that type is (<see cref="SqlTypes.ToParameterShape"/>), a vector's items held
    /// to the range the server keeps; null for a type not modelled.
    /// </summary>
    /// <remarks>
    /// The server takes such a column's rows as text and parses each as it parses a parameter of the type, with that parameter's
    /// errors then 8061, before the procedure runs (observed: <c>TableTypeJsonObservationTests</c>). Why:
    /// docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md.
    /// </remarks>
    private static IrType? ColumnType(DatabaseModel model, TableType type, Column column) =>
        SqlTypes.ToSentShape(model, SchemaRules.ColumnFacts(model, type, column), column.Type, column.At) is ScalarShape scalar ? scalar.Type
        : JsonByAlias(model, column) is not null ? null
        : SqlTypes.ToParameterShape(model, column.Type, column.At) switch
        {
            JsonTextShape { Content: null } => new IrJsonText(),
            JsonTextShape { Content: ArrayShape { Items: ScalarShape item } array } => new IrJsonText(new IrArray(item.Type)
            {
                ItemsNullableBecause = array.ItemsNullableBecause,
                MinItems = array.MinItems,
                MaxItems = array.MaxItems,
            }),
            _ => null,
        };

    /// <summary>
    /// The alias type a column of <c>json</c> or <c>vector(n)</c> is declared with, or null for a column declared otherwise. SQL Server
    /// refuses to create an alias of either (13657 and 42212 on 2025, 222 or 102 on 2022, observed: <c>TableTypeJsonObservationTests</c> and
    /// <c>VectorParameterObservationTests</c>), so a column of one is in no database, and is left unknown rather than typed.
    /// </summary>
    private static string? JsonByAlias(DatabaseModel model, Column column) =>
        column is { IsComputed: false, Type.Kind: not SqlTypeKind.BuiltIn } && SchemaRules.ResolveType(model, column.Type) is { Alias: { } alias } resolved
        && (resolved.Type == BuiltInType.Json || resolved.Type == BuiltInType.Vector)
            ? alias
            : null;

    /// <summary>The errors of the alias <see cref="JsonByAlias"/> gives, in parentheses, or nothing for a <c>vector</c> of a length or a base type the server refuses for itself.</summary>
    private static string ErrorsOfAlias(DatabaseModel model, Column column) => SchemaRules.ResolveType(model, column.Type) switch
    {
        { } type when type.Type == BuiltInType.Json => $" (error {ModuleRefusal.ByVersion("222", 13657)})",
        { Scalar: { } scalar } when SurelyCreatedTable.HasValidArguments(scalar) => $" (error {RefusedType.AliasOfVector})",
        _ => "",
    };

    /// <summary>
    /// Why a table type's <c>vector</c> column inference didn't type is in no database, or isn't modelled, as SQL Server says of its
    /// definition (observed in <c>TableTypeJsonObservationTests</c>): a base type of float16 needs the preview features (195), any
    /// other but float32 is unknown to it (195), and dimensions of 0 (1001) or past 1998 (2717) are refused.
    /// </summary>
    private static string VectorRefused(string sql)
    {
        var arguments = sql["vector(".Length..].TrimEnd(')').Split(',', StringSplitOptions.TrimEntries);
        if (arguments is [_, var baseType] && !string.Equals(baseType, "float32", StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(baseType, "float16", StringComparison.OrdinalIgnoreCase)
                ? "whose base type SQL Server refuses in a table type (195) unless its preview features are on, and which haruspex doesn't model"
                : "whose base type SQL Server doesn't know (195), so no database holds it";
        }

        return int.TryParse(arguments[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var dimensions) switch
        {
            true when dimensions == 0 => "whose dimensions SQL Server refuses (1001 for none), so no database holds it",
            true when dimensions > 1998 => "whose dimensions SQL Server refuses (2717 past 1998), so no database holds it",
            _ => "which is not modelled yet, so a row of it isn't typed",
        };
    }

    /// <summary>
    /// What a client may send: an array of rows, or unknown, saying why, when some column is one a row can't give, or of a type
    /// a client can't be told how to send.
    /// </summary>
    private static Shape Rows(DatabaseModel model, TableType type, IrTableType definition, Diagnostics.SourceLocation at)
    {
        var fields = new List<FieldShape>();
        foreach (var (column, declared) in definition.Columns.Zip(type.Columns))
        {
            var why = column.Generated switch
            {
                IrColumnGeneration.Identity => $"an identity column, {column.Name}, so no row can be sent in it (error 1077, even for none); the parameter can only be left out",
                IrColumnGeneration.Computed => $"a computed column, {column.Name}, so no row can be sent in it (error 271, even for none); the parameter can only be left out",
                IrColumnGeneration.Rowversion => $"a rowversion column, {column.Name}, so no row can be sent in it (error 273, even for none); the parameter can only be left out",
                null when column.Type is null && SqlTypes.OwnNamesake(model, declared.Type) is { } own => $"its column {column.Name}, of the type {declared.Type}. {own.TrimEnd('.')}",
                null when column.Type is null && JsonByAlias(model, declared) is { } alias =>
                    $"its column {column.Name}, of the alias type {alias} of {column.Sql}, which SQL Server refuses to create{ErrorsOfAlias(model, declared)}, so no database holds it",
                null when column.Type is null && column.Sql is { } sql && sql.StartsWith("vector(", StringComparison.OrdinalIgnoreCase) =>
                    $"its column {column.Name}, of the type {sql}, {VectorRefused(sql)}",
                null when column.Type is null => $"its column {column.Name}, of the type {column.Sql ?? "(none)"}, which is not modelled yet, so a row of it isn't typed",
                null => null,
            };
            if (why is not null || column.Type is not { } typed)
                return new UnknownShape(IrUnknownReason.UnsupportedSqlType, $"The table type {type.Name} has {why}.", at);

            // Every column is sent, so every key is there; a nullable column is sent as NULL, never left to its default.
            EquatableArray<IrNullReason> nullable = column.Nullable ? [new IrNullReason(IrNullRule.NullableColumn, $"{type.Name}.{column.Name}")] : [];
            // Each field is its column, which haruspex explain starts its derivation at (decision 0078).
            fields.Add(new FieldShape(column.Name, IrShapes.ToShape(typed, NoTypes, $"The table type {type.Name}", declared.At), IrPresence.Always, nullable)
            {
                From = [new IrSourceColumn($"{type.Name}.{column.Name}", column.Sql, declared.At.ToString())],
            });
        }

        return new ArrayShape(new TableRowShape(type.Name, new ObjectShape([.. fields])), []);
    }

    /// <summary>A column's type names no object type: it is a scalar or JSON text of an array of scalars.</summary>
    private static readonly Dictionary<string, IrObjectType> NoTypes = [];

    /// <summary>A column's type as the database spells it, its defaults written out (<c>decimal(18,0)</c>); null for a computed column.</summary>
    private static string? Spelt(DatabaseModel model, Column column) =>
        column.IsComputed ? null : SchemaRules.ResolveType(model, column.Type)?.Spelt ?? column.Type?.ToString();

    /// <summary>How the server fills a column a row can't give, or null.</summary>
    private static IrColumnGeneration? Generation(Column column) =>
        column.IsComputed ? IrColumnGeneration.Computed
        : column.IsIdentity ? IrColumnGeneration.Identity
        : column.Type is { Kind: SqlTypeKind.BuiltIn, Name: "rowversion" or "timestamp" } ? IrColumnGeneration.Rowversion
        : null;
}
