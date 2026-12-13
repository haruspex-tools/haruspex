using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Emit.Types.Lowering;
using Haruspex.Emit.Types.Printing;
using Haruspex.Emit.TypeScript.Planning;
using Haruspex.Ir;

namespace Haruspex.Emit.Types;

/// <summary>
/// Emits one TypeScript module of types alone from an <see cref="IrDocument"/>: a type for every named object type, every
/// procedure's results and every procedure's parameters, each identical to the type the Zod module exports under that name. It
/// reads only the IR; it knows nothing about SQL.
/// </summary>
/// <remarks>
/// <para>
/// The stages are the other TypeScript emitters': <see cref="TypeScriptPlanner"/> decides what is declared, in what order and
/// under what names; <see cref="TypesLowering"/> turns each IR type into a small model of TypeScript types; and
/// <see cref="TypesPrinter"/> writes the model.
/// </para>
/// <para>
/// Nothing in the module checks a value: it has no code to run. Why it exists, where it differs from the Zod module's types and
/// why the mssql functions can't stand on it: <c>docs/decisions/0205-plain-types-for-teams-that-validate-elsewhere.md</c>.
/// </para>
/// </remarks>
public static class TypesEmitter
{
    /// <summary>
    /// The name the plan is told a validator is imported under. The module imports none; it is Zod's, so that the plan refuses
    /// exactly what it refuses for the Zod module, and a config that generates one module generates the other.
    /// </summary>
    private const string Library = "z";

    /// <summary>Emits the module with the default options.</summary>
    /// <returns>The module's text; or, when the document can't be written as TypeScript, every refusal (<see cref="TypeScript.TypeScriptCodes"/>).</returns>
    public static Outcome<string> Emit(IrDocument document) => Emit(document, new TypesOptions());

    /// <summary>Emits the module.</summary>
    /// <returns>The module's text; or, when the document can't be written as TypeScript, every refusal (<see cref="TypeScript.TypeScriptCodes"/>).</returns>
    public static Outcome<string> Emit(IrDocument document, TypesOptions options)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        return TypeScriptPlanner.Plan(document, options, Library).Select(plan => TypesPrinter.Print(TypesLowering.Lower(plan)));
    }

    /// <summary>
    /// Emits the module split into a file per module of <paramref name="modules"/>, with what two or more of them share in one
    /// more file, under <see cref="IrModules.Shared"/>, which each module imports from by <see cref="TypesOptions.SharedModule"/>
    /// (<c>docs/decisions/0075-what-several-modules-share-is-written-once-in-a-shared-file.md</c>).
    /// </summary>
    /// <returns>Each file's text by its module; or every refusal, as for one module.</returns>
    public static Outcome<EquatableMap<string, string>> Emit(IrDocument document, TypesOptions options, IrModules modules)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(modules);
        return TypeScriptPlanner.Plan(document, options, Library)
            .Select(plan => TypesSplit.Lower(plan, modules, options.SharedModule).ToEquatableMap(m => m.Key, m => TypesPrinter.Print(m.Value)));
    }
}
