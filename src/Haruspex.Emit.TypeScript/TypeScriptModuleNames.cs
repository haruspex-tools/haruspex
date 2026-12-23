namespace Haruspex.Emit.TypeScript;

/// <summary>
/// The names a TypeScript schema module binds, whichever validator it is written for: each type's schema, a procedure's parameters'
/// and <c>OUTPUT</c> parameters' types, and the helpers a module defines once. Both validators' modules declare the same names, so
/// the mssql module's functions import either (<c>SchemaModuleNames</c>, which states the same contract for the functions), and the
/// plan refuses an imported name that would take one (<see cref="Planning.TypeScriptPlanner"/>).
/// </summary>
internal static class TypeScriptModuleNames
{
    /// <summary>
    /// The name the <c>json</c> type's helper binds in the module, which no imported name may take. It binds no type. It takes any JSON
    /// text, so a check of other JSON the type holds may call it too.
    /// </summary>
    public const string JsonTypeHelperName = "jsonTypeChanges";

    /// <summary>
    /// The name of the helper that says what the <c>json</c> type would refuse in text a caller writes, which no imported name may take.
    /// It binds no type.
    /// </summary>
    public const string JsonTypeRefusalHelperName = "jsonTypeRefuses";

    /// <summary>
    /// The name of the helper that writes JSON text for a <c>char</c> or <c>varchar</c> parameter, which no imported name may take. It
    /// binds no type.
    /// </summary>
    public const string EscapedJsonHelperName = "escapedJson";

    /// <summary>
    /// The name of the helper that writes the JSON text a parameter's value is sent as, or says why it can't be sent, which no imported
    /// name may take. It binds no type.
    /// </summary>
    public const string SentJsonHelperName = "sentJson";

    /// <summary>
    /// The name of the Valibot module's helper that keeps an array from being taken for an object, which no imported name may take. It
    /// binds no type.
    /// </summary>
    public const string NoArrayHelperName = "noArray";

    /// <summary>The name of the Valibot module's check that a value is a plain object, which no imported name may take. It binds no type.</summary>
    public const string PlainObjectHelperName = "isPlainObject";

    /// <summary>
    /// The name of the Valibot module's helper that keeps any other object from being taken for a record, which no imported name may
    /// take. It binds no type.
    /// </summary>
    public const string PlainRecordHelperName = "plainRecord";

    /// <summary>
    /// The name of the Valibot module's helper that keeps every key an object doesn't list, which no imported name may take. It binds no type.
    /// </summary>
    public const string OpenObjectHelperName = "openObject";

    /// <summary>The name of the Valibot module's check that an object has a key of its own, which no imported name may take. It binds no type.</summary>
    public const string OwnKeyHelperName = "hasOwnKey";

    /// <summary>The name the step helper binds in the module, which no imported name may take. It binds no type.</summary>
    public const string MultipleOfHelperName = "isMultipleOf";

    /// <summary>
    /// The names the canonical value sets' helper and its folds bind in the module, which no imported name may take. Both are values:
    /// the helper binds no type, so no declaration's type can clash with it.
    /// </summary>
    public static IReadOnlyList<string> CanonicalNames { get; } = ["canonicalOf", "folds"];

    /// <summary>The name the JSON text helper binds in the module, which no imported name may take.</summary>
    public const string JsonTextHelperName = "jsonText";

    /// <summary>What follows a type's name in the name of its schema: <c>Order</c> and <c>OrderSchema</c>.</summary>
    public const string SchemaSuffix = "Schema";

    /// <summary>The name of the schema of the type <paramref name="name"/>.</summary>
    public static string SchemaOf(string name) => name + SchemaSuffix;

    /// <summary>
    /// What follows a procedure's name in the name of its parameters' type: <c>GetOrder</c> and <c>GetOrderParams</c>, whose
    /// schema is <c>GetOrderParamsSchema</c>.
    /// </summary>
    public const string ParametersSuffix = "Params";

    /// <summary>The name of the type of the parameters of the procedure named <paramref name="name"/>.</summary>
    public static string ParametersOf(string name) => name + ParametersSuffix;

    /// <summary>
    /// What follows a procedure's name in the name of the type of what its <c>OUTPUT</c> parameters hold when it ends:
    /// <c>RingUp</c> and <c>RingUpOutput</c>.
    /// </summary>
    public const string OutputSuffix = "Output";

    /// <summary>The name of the type of what the <c>OUTPUT</c> parameters of the procedure named <paramref name="name"/> hold.</summary>
    public static string OutputOf(string name) => name + OutputSuffix;

    /// <summary>A parameter's key: its name without the <c>@</c> that every T-SQL parameter's name starts with.</summary>
    public static string Key(Ir.IrParameter parameter) => parameter.Name.StartsWith('@') ? parameter.Name[1..] : parameter.Name;
}
