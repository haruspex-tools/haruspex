using Haruspex.Collections;
using Haruspex.Emit.TypeScript;
using Haruspex.Emit.TypeScript.Planning;
using Haruspex.Ir;

namespace Haruspex.Emit.Valibot.Model;

/// <summary>A whole generated module, before it is written as text.</summary>
/// <param name="Header">Lines for the top of the file, each written as a line comment.</param>
/// <param name="Imports">The schemas imported from the application's modules, after Valibot's own import.</param>
/// <param name="JsonTextHelper">Whether the module defines the helper that <see cref="ValibotExpression.JsonText"/> calls.</param>
/// <param name="Declarations">The exported schemas, in the order written: each after the ones it refers to, but within a cycle.</param>
/// <param name="Folds">
/// The folds <see cref="ValibotExpression.Canonical"/> sets name, by name, or null for none; when there are any, the module defines them and the helper
/// that maps a value by one.
/// </param>
/// <param name="MultipleOfHelper">Whether the module defines the helper that <see cref="ValibotExpression.MultipleOfStep"/> calls.</param>
/// <param name="JsonTypeHelper">
/// Whether the module defines the helper that <see cref="ValibotExpression.JsonTypeKeeps"/> and <see cref="ValibotExpression.JsonTypeChange"/> call.
/// </param>
/// <param name="JsonTypeRefusalHelper">
/// Whether the module defines the helper that <see cref="ValibotExpression.JsonTypeRefusesNothing"/> and <see cref="ValibotExpression.JsonTypeRefusal"/> call,
/// and <see cref="ValibotExpression.JsonTypeKeeps"/> and <see cref="ValibotExpression.JsonTypeChange"/> of text that may pass a limit.
/// </param>
/// <param name="EscapedJsonHelper">Whether the module defines the helper that an escaped <see cref="ValibotExpression.JsonSent"/> calls.</param>
/// <param name="JsonValue">
/// The name the module binds its schema of any JSON value and that value's type to, or null when it needs none: Valibot has no
/// schema of its own for what <c>JSON.parse</c> gives, as Zod's <c>z.json()</c> is. <see cref="JsonValueName"/>, unless a type or a
/// binding of the module takes it (<c>ValibotLowering.JsonValueNameOf</c>).
/// </param>
/// <param name="NoArrayHelper">Whether the module defines the helper that <see cref="ValibotExpression.ObjectSchema.RefusesArrays"/> calls.</param>
/// <param name="PlainRecordHelper">Whether the module defines the helper that <see cref="ValibotExpression.PlainRecord"/> and its schema of any JSON value call, and the check that a value is a plain object.</param>
/// <param name="SentJsonHelper">Whether the module defines the helper that every <see cref="ValibotExpression.JsonSent"/> calls.</param>
/// <param name="OpenObjectHelper">Whether the module defines the helper that a loose <see cref="ValibotExpression.ObjectSchema"/> calls.</param>
internal sealed record ValibotModule(
    EquatableArray<string> Header,
    EquatableArray<TypeScriptImport> Imports,
    bool JsonTextHelper,
    EquatableArray<ValibotDeclaration> Declarations,
    EquatableMap<string, IrFold>? Folds = null,
    bool MultipleOfHelper = false,
    bool JsonTypeHelper = false,
    bool JsonTypeRefusalHelper = false,
    bool EscapedJsonHelper = false,
    string? JsonValue = null,
    bool NoArrayHelper = false,
    bool PlainRecordHelper = false,
    bool SentJsonHelper = false,
    bool OpenObjectHelper = false)
{
    /// <summary>
    /// The name of the schema of any JSON value and its type, where a module needs one and nothing else in it has the name. A type
    /// and a value may share a name, so it is one name.
    /// </summary>
    public const string JsonValueName = "jsonValue";

    /// <summary>
    /// The unexported object of a recursive type's other properties (<see cref="ValibotDeclaration.Recursive"/>):
    /// <c>NodeFields</c> for <c>Node</c>.
    /// </summary>
    public static string FieldsOf(string name) => name + "Fields";

    /// <inheritdoc cref="TypeScriptModuleNames.JsonTypeHelperName"/>
    public const string JsonTypeHelperName = TypeScriptModuleNames.JsonTypeHelperName;

    /// <inheritdoc cref="TypeScriptModuleNames.JsonTypeRefusalHelperName"/>
    public const string JsonTypeRefusalHelperName = TypeScriptModuleNames.JsonTypeRefusalHelperName;

    /// <inheritdoc cref="TypeScriptModuleNames.EscapedJsonHelperName"/>
    public const string EscapedJsonHelperName = TypeScriptModuleNames.EscapedJsonHelperName;

    /// <inheritdoc cref="TypeScriptModuleNames.SentJsonHelperName"/>
    public const string SentJsonHelperName = TypeScriptModuleNames.SentJsonHelperName;

    /// <inheritdoc cref="TypeScriptModuleNames.NoArrayHelperName"/>
    public const string NoArrayHelperName = TypeScriptModuleNames.NoArrayHelperName;

    /// <inheritdoc cref="TypeScriptModuleNames.PlainObjectHelperName"/>
    public const string PlainObjectHelperName = TypeScriptModuleNames.PlainObjectHelperName;

    /// <inheritdoc cref="TypeScriptModuleNames.PlainRecordHelperName"/>
    public const string PlainRecordHelperName = TypeScriptModuleNames.PlainRecordHelperName;

    /// <inheritdoc cref="TypeScriptModuleNames.OpenObjectHelperName"/>
    public const string OpenObjectHelperName = TypeScriptModuleNames.OpenObjectHelperName;

    /// <inheritdoc cref="TypeScriptModuleNames.OwnKeyHelperName"/>
    public const string OwnKeyHelperName = TypeScriptModuleNames.OwnKeyHelperName;

    /// <inheritdoc cref="TypeScriptModuleNames.MultipleOfHelperName"/>
    public const string MultipleOfHelperName = TypeScriptModuleNames.MultipleOfHelperName;

    /// <inheritdoc cref="TypeScriptModuleNames.CanonicalNames"/>
    public static IReadOnlyList<string> CanonicalNames => TypeScriptModuleNames.CanonicalNames;

    /// <inheritdoc cref="TypeScriptModuleNames.JsonTextHelperName"/>
    public const string JsonTextHelperName = TypeScriptModuleNames.JsonTextHelperName;

    /// <summary>The name Valibot is imported under, <c>import * as v from 'valibot'</c>, which no imported name may take.</summary>
    public const string ValibotName = "v";

    /// <inheritdoc cref="TypeScriptModuleNames.SchemaOf"/>
    public static string SchemaOf(string name) => TypeScriptModuleNames.SchemaOf(name);

    /// <inheritdoc cref="TypeScriptModuleNames.ParametersOf"/>
    public static string ParametersOf(string name) => TypeScriptModuleNames.ParametersOf(name);

    /// <inheritdoc cref="TypeScriptModuleNames.OutputOf"/>
    public static string OutputOf(string name) => TypeScriptModuleNames.OutputOf(name);
}
