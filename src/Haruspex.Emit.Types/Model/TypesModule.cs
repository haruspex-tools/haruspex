using Haruspex.Collections;
using Haruspex.Emit.TypeScript.Planning;

namespace Haruspex.Emit.Types.Model;

/// <summary>A whole generated module, before it is written as text.</summary>
/// <param name="Header">Lines for the top of the file, each written as a line comment.</param>
/// <param name="Imports">The types imported from the application's modules, and from the shared file.</param>
/// <param name="Declarations">The types declared, in the order written.</param>
/// <param name="JsonValue">The name the module's type of any JSON value is declared under, when a declaration uses one.</param>
internal sealed record TypesModule(
    EquatableArray<string> Header,
    EquatableArray<TypeScriptImport> Imports,
    EquatableArray<TypeDeclaration> Declarations,
    string JsonValue)
{
    /// <summary>The name of the type of any JSON value, where nothing else in the document takes it.</summary>
    public const string JsonValueName = "JsonValue";

    /// <summary>Every name the module binds: a global type of one of these names must be named through <c>globalThis</c>.</summary>
    public IReadOnlySet<string> Bound => Declarations.Select(d => d.Name).Concat(Imports.SelectMany(i => i.Names)).Append(JsonValue).ToHashSet(StringComparer.Ordinal);

    /// <summary>Whether a declaration holds any JSON value, so that the module defines the type.</summary>
    public bool UsesJsonValue => Declarations.Any(d => d.Type.Within().Any(t => t is TypeExpression.JsonValue));
}
