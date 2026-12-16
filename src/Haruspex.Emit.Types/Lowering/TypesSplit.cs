using Haruspex.Collections;
using Haruspex.Emit.Types.Model;
using Haruspex.Emit.TypeScript.Planning;
using Haruspex.Ir;

namespace Haruspex.Emit.Types.Lowering;

/// <summary>
/// The second stage for a module split into files (<see cref="IrModules"/>): the whole module's declarations, lowered once, each
/// put in the file of the one module that reaches it, or else in the shared file
/// (<c>docs/decisions/0075-what-several-modules-share-is-written-once-in-a-shared-file.md</c>). A module's file refers only to its
/// own declarations and the shared file's, and the shared file only to its own.
/// </summary>
internal static class TypesSplit
{
    /// <summary>Each module's file, by module, with <see cref="IrModules.Shared"/>'s when anything is shared.</summary>
    /// <param name="plan">The whole module's plan.</param>
    /// <param name="modules">The document split into modules.</param>
    /// <param name="sharedModule">The specifier a module imports the shared file by.</param>
    public static EquatableMap<string, TypesModule> Lower(TypeScriptPlan<TypesOptions> plan, IrModules modules, string sharedModule)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(modules);
        var placed = TypesLowering.Placed(plan)
            .Select(p => (p.Declaration, p.Types, Home: p.Object is { } obj ? modules.Of(obj) : modules.HomeOf(p.Types)))
            .ToList();
        var declaredIn = placed.ToDictionary(p => p.Declaration.Name, p => p.Home, StringComparer.Ordinal);
        var jsonValue = TypesLowering.JsonValueName(plan);
        return placed.Select(p => p.Home).Distinct(StringComparer.Ordinal).ToEquatableMap(file => file, file =>
        {
            var isShared = file == IrModules.Shared;
            List<TypeDeclaration> declarations =
            [
                .. placed.Where(p => p.Home == file).Select(p => isShared && !p.Declaration.Exported ? p.Declaration with { Internal = true } : p.Declaration),
            ];
            var names = declarations.SelectMany(d => d.Type.Within()).OfType<TypeExpression.Reference>().Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
            var elsewhere = names.Where(n => declaredIn.TryGetValue(n, out var home) && home != file).Order(StringComparer.Ordinal).ToList();
            if (elsewhere.FirstOrDefault(n => isShared || declaredIn[n] != IrModules.Shared) is { } stray)
                throw new InvalidOperationException($"The file of {file} refers to {stray}, which the file of {declaredIn[stray]} declares; a module may import only the shared file.");

            var imports = plan.Imports
                .Select(i => new TypeScriptImport(i.From, [.. i.Names.Where(names.Contains)]))
                .Where(i => i.Names.Count > 0)
                .ToList();
            if (elsewhere.Count > 0)
                imports.Add(new TypeScriptImport(sharedModule, [.. elsewhere]));
            var header = TypesLowering.Header(plan.Document, modules.ObjectsOf(file), TypesLowering.LeavesOutNullKeys(plan.Document, placed.Where(p => p.Home == file).SelectMany(p => p.Types))).ToList();
            if (isShared)
                header.Insert(1, "The definitions two or more modules of this config share, each written once; the modules import them from here.");
            return new TypesModule([.. header], [.. imports], [.. declarations], jsonValue);
        });
    }
}
