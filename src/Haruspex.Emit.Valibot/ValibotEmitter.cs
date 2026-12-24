using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Emit.TypeScript.Planning;
using Haruspex.Emit.Valibot.Lowering;
using Haruspex.Emit.Valibot.Model;
using Haruspex.Emit.Valibot.Printing;
using Haruspex.Ir;

namespace Haruspex.Emit.Valibot;

/// <summary>
/// Emits one TypeScript module from an <see cref="IrDocument"/>: a Valibot schema and an inferred type for every named object
/// type and every procedure. It reads only the IR; it knows nothing about SQL.
/// </summary>
/// <remarks>
/// <para>
/// Three stages, each with one job: <see cref="TypeScriptPlanner"/>, which the Zod emitter shares, decides what is declared, in
/// what order and under what names; <see cref="ValibotLowering"/> turns each IR type into a small model of Valibot expressions;
/// <see cref="ValibotPrinter"/> writes the model as TypeScript, and is the only stage that knows its syntax. The guide argues for
/// the split: <c>docs/internals/11-emitting-code.md</c>. The module declares what the Zod module declares, under the same names,
/// so the mssql module's functions take either (<c>docs/decisions/0197-a-valibot-module-beside-the-zod-one.md</c>).
/// </para>
/// <para>
/// Targets Valibot 1 (<c>v.pipe</c>, <c>v.strictTuple</c>, <c>v.InferOutput</c>). The output is deterministic, with LF line
/// endings, so it can be committed and checked in CI.
/// </para>
/// </remarks>
public static class ValibotEmitter
{
    /// <summary>
    /// The least Valibot the module is sound on, and the release every check of what Valibot accepts was observed on: the emit
    /// check's pinned <c>valibot</c>. The npm package's peer range and the README state it, and <c>NamedVersionsTests</c> holds them
    /// to this one.
    /// </summary>
    public const string LeastValibot = "1.6.0";

    /// <summary>Emits the module with the default options.</summary>
    /// <returns>The module's text; or, when the document can't be written as TypeScript, every refusal (<see cref="TypeScript.TypeScriptCodes"/>).</returns>
    public static Outcome<string> Emit(IrDocument document) => Emit(document, new ValibotOptions());

    /// <summary>Emits the module.</summary>
    /// <returns>
    /// The module's text; or, when the document can't be written as TypeScript (a name that is not an identifier, an import
    /// that clashes), every refusal (<see cref="TypeScript.TypeScriptCodes"/>). The plan refuses before anything is built.
    /// </returns>
    public static Outcome<string> Emit(IrDocument document, ValibotOptions options)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        return TypeScriptPlanner.Plan(document, options, ValibotModule.ValibotName, namespaceImport: true, ValibotModule.FieldsOf).Select(plan => ValibotPrinter.Print(ValibotLowering.Lower(plan)));
    }

    /// <summary>
    /// Emits the module split into a file per module of <paramref name="modules"/>, with what two or more of them share in one
    /// more file, under <see cref="IrModules.Shared"/>, which each module imports from by <see cref="ValibotOptions.SharedModule"/>.
    /// Every name is the one the unsplit module gives
    /// (<c>docs/decisions/0075-what-several-modules-share-is-written-once-in-a-shared-file.md</c>).
    /// </summary>
    /// <returns>Each file's text by its module; or every refusal, as for one module.</returns>
    public static Outcome<EquatableMap<string, string>> Emit(IrDocument document, ValibotOptions options, IrModules modules)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(modules);
        return TypeScriptPlanner.Plan(document, options, ValibotModule.ValibotName, namespaceImport: true, ValibotModule.FieldsOf)
            .Select(plan => ValibotSplit.Lower(plan, modules, options.SharedModule).ToEquatableMap(m => m.Key, m => ValibotPrinter.Print(m.Value)));
    }
}
