using Haruspex.Collections;
using Haruspex.Emit.TypeScript;
using Haruspex.Emit.TypeScript.Planning;
using Haruspex.Ir;

namespace Haruspex.Emit.Zod.Model;

/// <summary>A whole generated module, before it is written as text.</summary>
/// <param name="Header">Lines for the top of the file, each written as a line comment.</param>
/// <param name="Imports">The schemas imported from the application's modules, after Zod's own import.</param>
/// <param name="JsonTextHelper">Whether the module defines the helper that <see cref="ZodExpression.JsonText"/> calls.</param>
/// <param name="Declarations">The exported schemas, in the order written: each after the ones it refers to, but within a cycle.</param>
/// <param name="Folds">
/// The folds <see cref="ZodExpression.Canonical"/> sets name, by name, or null for none; when there are any, the module defines them and the helper
/// that maps a value by one.
/// </param>
/// <param name="MultipleOfHelper">Whether the module defines the helper that <see cref="ZodExpression.MultipleOfStep"/> calls.</param>
/// <param name="JsonTypeHelper">
/// Whether the module defines the helper that <see cref="ZodExpression.JsonTypeKeeps"/> and <see cref="ZodExpression.JsonTypeChange"/> call.
/// </param>
/// <param name="JsonTypeRefusalHelper">
/// Whether the module defines the helper that <see cref="ZodExpression.JsonTypeRefusesNothing"/> and <see cref="ZodExpression.JsonTypeRefusal"/> call,
/// and <see cref="ZodExpression.JsonTypeKeeps"/> and <see cref="ZodExpression.JsonTypeChange"/> of text that may pass a limit.
/// </param>
/// <param name="EscapedJsonHelper">Whether the module defines the helper that an escaped <see cref="ZodExpression.JsonSent"/> calls.</param>
/// <param name="SentJsonHelper">Whether the module defines the helper that every <see cref="ZodExpression.JsonSent"/> calls.</param>
internal sealed record ZodModule(
    EquatableArray<string> Header,
    EquatableArray<TypeScriptImport> Imports,
    bool JsonTextHelper,
    EquatableArray<ZodDeclaration> Declarations,
    EquatableMap<string, IrFold>? Folds = null,
    bool MultipleOfHelper = false,
    bool JsonTypeHelper = false,
    bool JsonTypeRefusalHelper = false,
    bool EscapedJsonHelper = false,
    bool SentJsonHelper = false)
{
    /// <inheritdoc cref="TypeScriptModuleNames.JsonTypeHelperName"/>
    public const string JsonTypeHelperName = TypeScriptModuleNames.JsonTypeHelperName;

    /// <inheritdoc cref="TypeScriptModuleNames.JsonTypeRefusalHelperName"/>
    public const string JsonTypeRefusalHelperName = TypeScriptModuleNames.JsonTypeRefusalHelperName;

    /// <inheritdoc cref="TypeScriptModuleNames.EscapedJsonHelperName"/>
    public const string EscapedJsonHelperName = TypeScriptModuleNames.EscapedJsonHelperName;

    /// <inheritdoc cref="TypeScriptModuleNames.SentJsonHelperName"/>
    public const string SentJsonHelperName = TypeScriptModuleNames.SentJsonHelperName;

    /// <inheritdoc cref="TypeScriptModuleNames.MultipleOfHelperName"/>
    public const string MultipleOfHelperName = TypeScriptModuleNames.MultipleOfHelperName;

    /// <inheritdoc cref="TypeScriptModuleNames.CanonicalNames"/>
    public static IReadOnlyList<string> CanonicalNames => TypeScriptModuleNames.CanonicalNames;

    /// <inheritdoc cref="TypeScriptModuleNames.JsonTextHelperName"/>
    public const string JsonTextHelperName = TypeScriptModuleNames.JsonTextHelperName;

    /// <summary>The name Zod is imported under, which no imported name may take.</summary>
    public const string ZodName = "z";

    /// <inheritdoc cref="TypeScriptModuleNames.SchemaOf"/>
    public static string SchemaOf(string name) => TypeScriptModuleNames.SchemaOf(name);

    /// <inheritdoc cref="TypeScriptModuleNames.ParametersOf"/>
    public static string ParametersOf(string name) => TypeScriptModuleNames.ParametersOf(name);

    /// <inheritdoc cref="TypeScriptModuleNames.OutputOf"/>
    public static string OutputOf(string name) => TypeScriptModuleNames.OutputOf(name);
}
