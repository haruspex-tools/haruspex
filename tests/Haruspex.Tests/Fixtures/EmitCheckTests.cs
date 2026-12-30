using System.Text;
using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Emit.Mssql;
using Haruspex.Emit.Types;
using Haruspex.Emit.TypeScript;
using Haruspex.Emit.TypeScript.Printing;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;
using Haruspex.Tests.Emit.Types;
using Haruspex.Tests.Emit.TypeScript;
using Haruspex.Tests.Emit.Valibot;

namespace Haruspex.Tests.Fixtures;

/// <summary>
/// Compiles the Zod generated from every procedure of every fixture, and the functions that use it, with <c>tsc --noEmit</c>
/// (strict, see its <c>tsconfig.json</c>), against the zod, mssql and TypeScript versions pinned in
/// <c>tests/emit-check/package-lock.json</c>, and lints them with the rules pinned in <c>tests/emit-lint</c>. <c>src/usage.ts</c> and
/// <c>src/checks-usage.ts</c> there also check the inferred types: that an omitted key is optional, a kept null is
/// nullable, and a value set is a union of literals; <c>src/shop-usage.ts</c> checks what the shop fixture's config file
/// changes, and <c>src/mapping-usage.ts</c> that the mapping helper accepts a mapper that accounts for every key of a fixture's
/// row and refuses one that doesn't. A module combined with a baseline (<see cref="Combined"/>) is compiled and checked by the linter beside them.
/// </summary>
public class EmitCheckTests
{
    [Fact]
    public void Generated_zod_compiles_with_tsc()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the generated Zod was not type-checked");
        WriteGenerated(RepositoryPaths.EmitCheck);
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        Assert.True(
            EmitCheckPackage.TryRun("node", [Path.Combine("node_modules", "typescript", "bin", "tsc"), "--noEmit", "-p", "."], RepositoryPaths.EmitCheck, out var tscOutput, out var tscWhy),
            $"tsc rejected the generated Zod ({tscWhy}):\n{tscOutput}");

        // And as a Node project of ECMAScript modules compiles them, where an import must name its file.
        Assert.True(
            EmitCheckPackage.TryRun("node", [Path.Combine("node_modules", "typescript", "bin", "tsc"), "--noEmit", "-p", "tsconfig.nodenext.json"], RepositoryPaths.EmitCheck, out var nodeOutput, out var nodeWhy),
            $"tsc rejected the generated modules under nodenext ({nodeWhy}):\n{nodeOutput}");
    }

    /// <summary>
    /// A plant: the part of a recursive type the Valibot module writes out by hand, wider than its schema. TypeScript can't infer a
    /// recursive schema's type, so the module writes that part (<c>ValibotPrinter</c>), and nothing ties it to the schema: an
    /// annotation of a wider type compiles. The parity file (<see cref="Parity"/>) compares it with Zod's inferred type, and fails.
    /// </summary>
    [Fact]
    public void A_recursive_type_written_wider_than_its_schema_fails_the_parity_check()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the recursive type's plant was not compiled");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);
        var document = Fixture.All.Single(f => f.Name == "trees").Ir;
        var module = ValibotEmitter.Emit(document).Expected();
        const string Written = "  components?: ComponentsNode[] | undefined\n";
        Assert.Contains(Written, module, StringComparison.Ordinal);
        var planted = module.Replace(Written, "  components?: ComponentsNode[] | string | undefined\n", StringComparison.Ordinal);

        // Under accept/, which git ignores, so that the modules' imports resolve to the package's own; compiled as the generated
        // modules are, by a config that extends theirs.
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "trees.valibot.ts"), planted);
            File.WriteAllText(Path.Combine(folder, "trees.zod.ts"), ZodEmitter.Emit(document).Expected());
            File.WriteAllText(Path.Combine(folder, "trees.parity.ts"), Parity("trees", module));
            File.WriteAllText(Path.Combine(folder, "tsconfig.json"), """{ "extends": "../../tsconfig.nodenext.json", "include": ["*.ts"] }""");
            var tsc = Path.Combine(RepositoryPaths.EmitCheck, "node_modules", "typescript", "bin", "tsc");
            Assert.False(EmitCheckPackage.TryRun("node", [tsc, "--noEmit", "-p", "."], folder, out var output, out _), "tsc accepted a recursive type wider than its schema.");
            Assert.Contains("trees.parity.ts", output, StringComparison.Ordinal);
            Assert.Contains("ComponentsNodeAgrees", output.Split('\n').First(l => l.Contains("trees.parity.ts", StringComparison.Ordinal)) + File.ReadAllLines(Path.Combine(folder, "trees.parity.ts"))[LineOf(output)], StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The 0-based line of the parity file tsc reports first, from its <c>trees.parity.ts(line,column)</c>.</summary>
    private static int LineOf(string output)
    {
        var at = output.IndexOf("trees.parity.ts(", StringComparison.Ordinal) + "trees.parity.ts(".Length;
        return int.Parse(output[at..output.IndexOf(',', at)], System.Globalization.CultureInfo.InvariantCulture) - 1;
    }

    /// <summary>
    /// Lints the same modules with ESLint's recommended rules, typescript-eslint's strict and stylistic sets, and the two rules
    /// a team's own config commonly adds (<c>method-signature-style</c>, <c>explicit-function-return-type</c>), any warning
    /// failing, as a team that lints its own code would lint the files it commits (decision 0062). A separate package (<c>tests/emit-lint</c>), because
    /// typescript-eslint reads TypeScript through the compiler's JavaScript API, which the TypeScript the emit check compiles
    /// with no longer has.
    /// </summary>
    [Fact]
    public void Generated_modules_pass_typescript_eslint_s_strict_and_stylistic_rules()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitLint, "the generated Zod was not checked by the linter");
        WriteGenerated(RepositoryPaths.EmitLint);
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitLint);

        Assert.True(
            EmitCheckPackage.TryRun("node", [Path.Combine("node_modules", "eslint", "bin", "eslint.js"), "--max-warnings", "0", "generated"], RepositoryPaths.EmitLint, out var output, out var why),
            $"ESLint reported the generated Zod ({why}):\n{output}");

        // And the two sets that need types, which the emit check's packages give (tests/emit-lint/tsconfig.json).
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);
        Assert.True(
            EmitCheckPackage.TryRun("node", [Path.Combine("node_modules", "eslint", "bin", "eslint.js"), "--config", "eslint.typed.config.mjs", "--max-warnings", "0", "generated"], RepositoryPaths.EmitLint, out output, out why),
            $"ESLint's sets with types reported the generated Zod ({why}):\n{output}");
    }

    /// <summary>
    /// What the guide says of a module with a binary value in a rowset or a parameter: it names Node's <c>Buffer</c>, so it compiles only with Node's
    /// types and loads only where there is a <c>Buffer</c>. A module without one needs neither.
    /// </summary>
    [Fact]
    public void Only_a_module_with_a_binary_value_outside_json_needs_node_s_buffer()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the schemas were not compiled and loaded without Node's types");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", "without-node");
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var (name, column) in new[] { ("binary", "SELECT CAST(1 AS binary(4)) AS mark;"), ("json", "SELECT CAST(1 AS binary(4)) AS mark FOR JSON PATH;"), ("plain", "SELECT 1 AS mark;") })
            {
                var document = InferProcedure.Infer("outlet.*", ("schema.sql", "CREATE SCHEMA outlet;"), ("p.sql", $"CREATE PROCEDURE outlet.get_mark AS {column}"));
                File.WriteAllText(Path.Combine(folder, $"{name}.zod.ts"), ZodEmitter.Emit(document).Expected());
                File.WriteAllText(Path.Combine(folder, $"{name}.valibot.ts"), ValibotEmitter.Emit(document).Expected());
            }

            File.WriteAllText(Path.Combine(folder, "tsconfig.json"), """{ "extends": "../../tsconfig.json", "compilerOptions": { "lib": ["es2022", "dom"] }, "include": ["*.ts"] }""");
            File.WriteAllText(Path.Combine(folder, "load.mjs"), """
                delete globalThis.Buffer
                for (const name of ['binary.valibot', 'binary.zod', 'json.valibot', 'json.zod', 'plain.valibot', 'plain.zod'])
                  await import(`./${name}.ts`).then(() => console.log(`${name}: loaded`), (error) => console.log(`${name}: ${error.message}`))
                """);

            var tsc = Path.Combine(RepositoryPaths.EmitCheck, "node_modules", "typescript", "bin", "tsc");
            Assert.False(EmitCheckPackage.TryRun("node", [tsc, "--noEmit", "--pretty", "false", "-p", "."], folder, out var compiled, out _));
            var errors = compiled.Split('\n').Where(l => l.Contains("error TS", StringComparison.Ordinal)).ToList();
            Assert.All(errors, e => Assert.Contains("Cannot find name 'Buffer'", e, StringComparison.Ordinal));
            Assert.Equal(["binary.valibot.ts", "binary.zod.ts"], errors.Select(e => e[..e.IndexOf('(', StringComparison.Ordinal)]).Distinct().Order(StringComparer.Ordinal));

            Assert.True(EmitCheckPackage.TryRun("node", ["load.mjs"], folder, out var loaded, out var why), $"The modules were not loaded ({why}):\n{loaded}");
            Assert.Equal(
                ["binary.valibot: Buffer is not defined", "binary.zod: Buffer is not defined", "json.valibot: loaded", "json.zod: loaded", "plain.valibot: loaded", "plain.zod: loaded"],
                loaded.Split('\n').Select(l => l.Trim()).Where(l => l.Contains(": ", StringComparison.Ordinal) && !l.Contains("Warning", StringComparison.Ordinal)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// Runs a generated function against the test double <c>docs/database-module.md</c> shows (<c>src/test-double.ts</c>, which
    /// the compile above type-checks): its result and <c>OUTPUT</c> parameters come back from the double's <c>recordsets</c> and
    /// <c>output</c>, what it returns is checked by the schemas, and a double giving only <c>recordset</c> fails the call.
    /// </summary>
    [Fact]
    public void A_function_runs_against_a_double_that_returns_recordsets_output_and_return_value()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the functions were not run against a test double");
        WriteGenerated(RepositoryPaths.EmitCheck);
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        Assert.True(
            EmitCheckPackage.TryRun("node", [Path.Combine("src", "double.mjs")], RepositoryPaths.EmitCheck, out var output, out var why),
            $"A generated function did not run as documented against the test double ({why}):\n{output}");
    }

    /// <summary>
    /// Runs the functions of <see cref="Decimals"/> against a double that keeps what is bound: a decimal of more than 15 digits and a
    /// <c>money</c> are sent as text and bytes, and what an <c>OUTPUT</c> parameter comes back as is read as its number, or left for the
    /// schema to refuse (<c>src/decimals.mjs</c>).
    /// </summary>
    [Fact]
    public void A_wide_decimal_is_bound_as_its_text_and_read_back_as_its_number()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the functions were not run against a test double");
        WriteGenerated(RepositoryPaths.EmitCheck);
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        Assert.True(
            EmitCheckPackage.TryRun("node", [Path.Combine("src", "decimals.mjs")], RepositoryPaths.EmitCheck, out var output, out var why),
            $"A generated function bound or read a decimal wrongly ({why}):\n{output}");
    }

    /// <summary>
    /// Runs the function of <see cref="Dates"/> against a double that keeps what is bound: each date and time <c>OUTPUT</c> parameter is sent as
    /// a <c>Date</c> the driver writes as that clock time, in whatever zone and with <c>useUTC</c> on or off, or as one the driver refuses
    /// (<c>src/dates.mjs</c>).
    /// </summary>
    [Theory]
    [InlineData("America/New_York")]
    [InlineData("Asia/Kathmandu")]
    public void An_output_date_is_bound_as_its_clock_time_whatever_the_zone(string zone)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the functions were not run against a test double");
        WriteGenerated(RepositoryPaths.EmitCheck);
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        Assert.True(
            EmitCheckPackage.TryRun("node", [Path.Combine("src", "dates.mjs")], RepositoryPaths.EmitCheck, new Dictionary<string, string> { ["TZ"] = zone }, out var output, out var why),
            $"A generated function bound a date wrongly ({why}):\n{output}");
    }

    /// <summary>
    /// Runs the schemas and functions of <see cref="ValibotArrayTests.Document"/> (<c>src/arrays.mjs</c>): an array where the IR says an
    /// object is refused, and not sent as an object of its indexes, and no object is refused with it.
    /// </summary>
    [Fact]
    public void A_list_is_never_read_or_sent_as_an_object()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the schemas were not given arrays");
        WriteGenerated(RepositoryPaths.EmitCheck);
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        Assert.True(
            EmitCheckPackage.TryRun("node", [Path.Combine("src", "arrays.mjs")], RepositoryPaths.EmitCheck, out var output, out var why),
            $"A generated module took an array for an object, or refused an object ({why}):\n{output}");
    }

    /// <summary>
    /// Runs the functions of <see cref="LeftOut"/> against a double that keeps what is bound: a value for a parameter left out, NULL too, is a
    /// <c>ParameterError</c> before a request is made, whatever its type was to TypeScript, and <c>undefined</c> is leaving it out
    /// (<c>src/left-out.mjs</c>). <c>src/left-out-usage.ts</c> holds what TypeScript refuses.
    /// </summary>
    [Fact]
    public void A_value_for_a_parameter_the_function_leaves_out_is_refused_before_a_request_is_made()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the functions were not run against a test double");
        WriteGenerated(RepositoryPaths.EmitCheck);
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        Assert.True(
            EmitCheckPackage.TryRun("node", [Path.Combine("src", "left-out.mjs")], RepositoryPaths.EmitCheck, out var output, out var why),
            $"A generated function took a parameter it leaves out ({why}):\n{output}");

        // Without exactOptionalPropertyTypes too, which the package's own config has on.
        Assert.True(
            EmitCheckPackage.TryRun("node", [Path.Combine("node_modules", "typescript", "bin", "tsc"), "--noEmit", "-p", "tsconfig.optional.json"], RepositoryPaths.EmitCheck, out output, out why),
            $"tsc rejected the calls without exactOptionalPropertyTypes ({why}):\n{output}");
    }

    /// <summary>
    /// Every fixture's module in <c>generated</c> under <paramref name="package"/>, Zod's and Valibot's, each with the functions that
    /// import it; and, where the package compiles them, each fixture's parity file (<see cref="Parity"/>).
    /// </summary>
    private static void WriteGenerated(string package)
    {
        // Emptied first, so a module left by an earlier run, of a fixture since renamed or removed, can't pass for one.
        var generated = Path.Combine(package, "generated");
        if (Directory.Exists(generated))
            Directory.Delete(generated, recursive: true);
        Directory.CreateDirectory(generated);

        // Every fixture's procedures, as the snapshot tests and the differential tests infer them, in <name>.zod.ts, and their
        // functions, which import it, in <name>.mssql.ts.
        foreach (var fixture in Fixture.All.Where(f => !f.IsProject))
        {
            File.WriteAllText(Path.Combine(generated, $"{fixture.Name}.zod.ts"), ZodEmitter.Emit(fixture.Ir).Expected());
            var options = new MssqlOptions { SchemaModule = $"./{fixture.Name}.zod.js", IsReserved = TypeScriptNames.IsReserved };
            File.WriteAllText(Path.Combine(generated, $"{fixture.Name}.mssql.ts"), MssqlEmitter.Emit(fixture.Ir, options).Expected());
            WriteValibot(generated, fixture.Name, fixture.Ir, package == RepositoryPaths.EmitCheck);
            WriteTypes(generated, fixture.Name, fixture.Ir, package == RepositoryPaths.EmitCheck);
        }

        // A module combined with a baseline, of the forms only combining writes: keys that may be left out whatever their value,
        // unions of another kind, result sets that may be missing, parameters left out or narrowed.
        File.WriteAllText(Path.Combine(generated, "combined.zod.ts"), ZodEmitter.Emit(Combined()).Expected());
        File.WriteAllText(
            Path.Combine(generated, "combined.mssql.ts"),
            MssqlEmitter.Emit(Combined(), new MssqlOptions { SchemaModule = "./combined.zod.js", IsReserved = TypeScriptNames.IsReserved }).Expected());

        WriteValibot(generated, "combined", Combined(), package == RepositoryPaths.EmitCheck);
        WriteTypes(generated, "combined", Combined(), package == RepositoryPaths.EmitCheck);

        // Every way a function sends a decimal too wide for the driver's own, and reads one back.
        File.WriteAllText(Path.Combine(generated, "decimals.zod.ts"), ZodEmitter.Emit(Decimals()).Expected());
        File.WriteAllText(
            Path.Combine(generated, "decimals.mssql.ts"),
            MssqlEmitter.Emit(Decimals(), new MssqlOptions { SchemaModule = "./decimals.zod.js", IsReserved = TypeScriptNames.IsReserved }).Expected());
        WriteValibot(generated, "decimals", Decimals(), package == RepositoryPaths.EmitCheck);

        // Every date and time type as an OUTPUT parameter, whose ISO text is sent as a Date.
        File.WriteAllText(Path.Combine(generated, "dates.zod.ts"), ZodEmitter.Emit(Dates()).Expected());
        File.WriteAllText(
            Path.Combine(generated, "dates.mssql.ts"),
            MssqlEmitter.Emit(Dates(), new MssqlOptions { SchemaModule = "./dates.zod.js", IsReserved = TypeScriptNames.IsReserved }).Expected());
        WriteValibot(generated, "dates", Dates(), package == RepositoryPaths.EmitCheck);

        // OUTPUT parameters the functions leave out, which src/left-out-usage.ts and src/left-out.mjs call.
        File.WriteAllText(Path.Combine(generated, "left-out.zod.ts"), ZodEmitter.Emit(LeftOut()).Expected());
        File.WriteAllText(
            Path.Combine(generated, "left-out.mssql.ts"),
            MssqlEmitter.Emit(LeftOut(), new MssqlOptions { SchemaModule = "./left-out.zod.js", IsReserved = TypeScriptNames.IsReserved }).Expected());
        WriteValibot(generated, "left-out", LeftOut(), package == RepositoryPaths.EmitCheck);

        // Objects an array could pass for, which src/arrays.mjs and src/arrays-usage.ts give one.
        File.WriteAllText(Path.Combine(generated, "arrays.zod.ts"), ZodEmitter.Emit(ValibotArrayTests.Document).Expected());
        File.WriteAllText(
            Path.Combine(generated, "arrays.mssql.ts"),
            MssqlEmitter.Emit(ValibotArrayTests.Document, new MssqlOptions { SchemaModule = "./arrays.zod.js", IsReserved = TypeScriptNames.IsReserved }).Expected());
        WriteValibot(generated, "arrays", ValibotArrayTests.Document, package == RepositoryPaths.EmitCheck);

        // Text that would break a module at each place it is written, were it not made safe there.
        var awkward = AwkwardNamesTests.Document(new IrScalar(IrScalarKind.Number, IrFormat.Int32, "int"));
        File.WriteAllText(Path.Combine(generated, "awkward.zod.ts"), ZodEmitter.Emit(awkward).Expected());
        File.WriteAllText(
            Path.Combine(generated, "awkward.mssql.ts"),
            MssqlEmitter.Emit(awkward, new MssqlOptions { SchemaModule = "./awkward.zod.js", IsReserved = TypeScriptNames.IsReserved }).Expected());
        WriteValibot(generated, "awkward", awkward, package == RepositoryPaths.EmitCheck);
        WriteTypes(generated, "awkward", awkward, package == RepositoryPaths.EmitCheck);

        // Recursive types whose cycle goes through a union, whose written-out types and annotations only tsc can judge.
        File.WriteAllText(Path.Combine(generated, "cycles.zod.ts"), ZodEmitter.Emit(ValibotCycleTests.Document).Expected());
        File.WriteAllText(Path.Combine(generated, "cycles-text.zod.ts"), ZodEmitter.Emit(ValibotCycleTests.TextDocument).Expected());
        WriteValibot(generated, "cycles", ValibotCycleTests.Document, package == RepositoryPaths.EmitCheck);
        WriteTypes(generated, "cycles", ValibotCycleTests.Document, package == RepositoryPaths.EmitCheck);

        File.WriteAllText(Path.Combine(generated, "cycles-random.zod.ts"), ZodEmitter.Emit(ValibotCycleTests.RandomDocument).Expected());
        WriteValibot(generated, "cycles-random", ValibotCycleTests.RandomDocument, package == RepositoryPaths.EmitCheck);
        File.WriteAllText(Path.Combine(generated, "cycles-random.types.ts"), TypesEmitter.Emit(ValibotCycleTests.RandomDocument).Expected());

        // Procedures named as the module's own helpers and the global types it writes, which must still compile.
        var zodNames = ZodEmitter.Emit(HelperNames()).Expected();
        AssertDefines(zodNames, HelperConstants.Except(ValibotHelpers));
        File.WriteAllText(Path.Combine(generated, "names.zod.ts"), zodNames);
        // Valibot is imported as a namespace, v, which a declaration can't share (TypeScriptPlannerTests): the rest are its names, and
        // a key of any JSON value, so that the module's schema of one must take a name the procedure jsonValue leaves it.
        var names = HelperNames();
        IrField[] added = [new IrField("doc", new IrAnyJson(), IrPresence.Always, []), new IrField("open", new IrRef("OpenThing"), IrPresence.Always, [])];
        var types = names.Types.ToDictionary(t => t.Key, t => t.Key == "JsonValueRow" ? t.Value with { Fields = [.. t.Value.Fields, .. added] } : t.Value, StringComparer.Ordinal);
        types["OpenThing"] = new IrObjectType([new IrField("n", new IrScalar(IrScalarKind.Number, null, null), IrPresence.Optional, [])]) { Open = true };
        var valibotNames = ValibotEmitter.Emit(names with { Objects = [.. names.Objects.Where(o => o.Name != "v")], Types = types }).Expected();
        Assert.Contains("const jsonValue2: v.GenericSchema<jsonValue2>", valibotNames, StringComparison.Ordinal);
        AssertDefines(valibotNames, HelperConstants);
        File.WriteAllText(Path.Combine(generated, "names.valibot.ts"), valibotNames);
        WriteTypes(generated, "names", HelperNames() with { Types = types }, package == RepositoryPaths.EmitCheck);

        // Microsoft's two sample databases, whose SQL was not written to test haruspex: a module for each schema, since two schemas of
        // one have a procedure of the same name.
        foreach (var run in Corpus.Corpus.Runs)
        {
            foreach (var schema in run.Document.Objects.GroupBy(o => o.Id[..o.Id.IndexOf('.', StringComparison.Ordinal)], StringComparer.Ordinal))
            {
                // A document defines only the table types its parameters take.
                var taken = schema.SelectMany(o => o.Parameters).Select(p => p.TableType).ToHashSet(StringComparer.Ordinal);
                var own = run.Document with { Objects = [.. schema], TableTypes = [.. run.Document.TableTypes.Where(t => taken.Contains(t.Key))] };
                var named = ConfigApplication.Apply(own, HaruspexConfig.None("."), []).Expected();
                WriteTypes(generated, $"corpus-{run.Corpus.Name}-{schema.Key}", named, package == RepositoryPaths.EmitCheck);
            }
        }

        // The mapping helper, which is the same for every module, once: src/mapping-usage.ts checks it against the fixtures' types,
        // and the lint holds it to the rules every generated file meets.
        File.WriteAllText(Path.Combine(generated, HaruspexCli.MappingFileName), MappingModule.Text);

        // The same checks against the Valibot modules' types, which the helper works on as it does on Zod's: a folder of its own,
        // which only tsconfig.json compiles, as it does src/.
        if (package == RepositoryPaths.EmitCheck)
        {
            Directory.CreateDirectory(Path.Combine(generated, "valibot"));
            var usage = File.ReadAllText(Path.Combine(package, "src", "mapping-usage.ts"))
                .Replace("from '../generated/", "from '../", StringComparison.Ordinal)
                .Replace(".zod'", ".valibot'", StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(generated, "valibot", "mapping-usage.ts"), usage);

            // And against the plain types, which "mapping" may stand on alone.
            Directory.CreateDirectory(Path.Combine(generated, "types"));
            File.WriteAllText(Path.Combine(generated, "types", "mapping-usage.ts"), usage.Replace(".valibot'", ".types'", StringComparison.Ordinal));
        }

        // A project fixture through the CLI, with its config file: the shop's strict objects, overrides and an import
        // that tsconfig.json maps to src/shop-types.ts.
        foreach (var fixture in Fixture.All.Where(f => f.IsProject))
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var exitCode = HaruspexCli.Run(["generate", "--out", Path.Combine(generated, fixture.Name)], output, error, fixture.Folder);
            Assert.True(exitCode == 0, error.ToString());
        }

        // The project fixtures' plain types, split where the project is, which none of their config files asks for.
        WriteProjectTypes(generated, package == RepositoryPaths.EmitCheck);

        // The shop's Valibot module, whose override imports the application's own schema: under "valibot" that is a Valibot
        // schema, so the import is pointed at the Valibot one (src/shop-types.valibot.ts), and the module must use it as it is.
        var shop = ValibotEmitter.Emit(Fixture.Named("shop").Ir).Expected();
        Assert.Contains("from '@shop/types'", shop, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(generated, "shop-imports.valibot.ts"), shop.Replace("from '@shop/types'", "from '@shop/valibot-types'", StringComparison.Ordinal));
    }

    /// <summary>
    /// <paramref name="name"/>'s Valibot module, <c>name.valibot.ts</c>, with the functions that import it, <c>name.valibot-mssql.ts</c>,
    /// the same functions as Zod's: they check through Standard Schema, which both libraries implement. With
    /// <paramref name="parity"/>, its parity file too.
    /// </summary>
    private static void WriteValibot(string generated, string name, IrDocument document, bool parity)
    {
        var module = ValibotEmitter.Emit(document).Expected();
        File.WriteAllText(Path.Combine(generated, $"{name}.valibot.ts"), module);
        var options = new MssqlOptions { SchemaModule = $"./{name}.valibot.js", IsReserved = TypeScriptNames.IsReserved };
        File.WriteAllText(Path.Combine(generated, $"{name}.valibot-mssql.ts"), MssqlEmitter.Emit(document, options).Expected());
        if (parity)
            File.WriteAllText(Path.Combine(generated, $"{name}.parity.ts"), Parity(name, module));
    }

    /// <summary>
    /// <paramref name="name"/>'s module of plain types, <c>name.types.ts</c>, which exports the names its Zod module does. With
    /// <paramref name="equality"/>, the Zod module its types are compared with, and the file that compares them
    /// (<see cref="TypesEquality"/>).
    /// </summary>
    private static void WriteTypes(string generated, string name, IrDocument document, bool equality)
    {
        var module = TypesEmitter.Emit(document).Expected();
        var zod = TypesEquality.ZodModule(document);
        Assert.Equal(TypesEquality.Exports(zod), TypesEquality.Exports(module));
        TypesEquality.AssertNamesOnce(module);
        File.WriteAllText(Path.Combine(generated, $"{name}.types.ts"), module);
        if (!equality)
            return;
        File.WriteAllText(Path.Combine(generated, $"{name}.types-zod.ts"), zod);
        File.WriteAllText(Path.Combine(generated, $"{name}.types-equal.ts"), TypesEquality.File(module, $"./{name}.types.js", $"./{name}.types-zod.js"));
    }

    /// <summary>
    /// The shop's plain types in one module, and the market's split by schema with the file they share, each compared as
    /// <see cref="WriteTypes"/>'s are. Both projects' overrides import the application's own schema by a name, which a module of
    /// types imports as a type: <c>src/shop-types.plain.ts</c> exports both under one name, as an application that emits the two would.
    /// </summary>
    private static void WriteProjectTypes(string generated, bool equality)
    {
        static string Own(string module) => module.Replace("from '@shop/types'", "from '@shop/plain-types'", StringComparison.Ordinal);
        static bool Queries(IrObject obj) => obj.Kind == IrObjectKind.Query;

        var shop = Fixture.Named("shop").Ir;
        var types = Own(TypesEmitter.Emit(shop).Expected());
        Assert.Contains("import type { ProductAttributesSchema } from '@shop/plain-types'", types, StringComparison.Ordinal);
        Write(generated, "shop-imports", types, Own(TypesEquality.ZodModule(shop)));

        var market = Fixture.Named("market").Ir;
        var modules = IrModules.Of(market, market.Objects.ToDictionary(o => o.Id, o => Queries(o) ? "queries" : o.Id[..o.Id.IndexOf('.', StringComparison.Ordinal)], StringComparer.Ordinal));
        var folder = Path.Combine(generated, "market-types");
        Directory.CreateDirectory(folder);
        var schemas = ZodEmitter.Emit(TypesEquality.WithoutFolds(market), new ZodOptions { SharedModule = "./shared.types-zod.js" }, modules).Expected();
        var split = TypesEmitter.Emit(market, new TypesOptions(), modules).Expected();
        Assert.Equal(schemas.Keys.Order(StringComparer.Ordinal), split.Keys.Order(StringComparer.Ordinal));
        Assert.Contains(IrModules.Shared, split.Keys);
        foreach (var (module, text) in split)
            Write(folder, module, Own(text), Own(schemas[module].Replace(TypesEquality.XmlBrand, "", StringComparison.Ordinal)));

        void Write(string at, string name, string module, string zod)
        {
            Assert.Equal(TypesEquality.Exports(zod), TypesEquality.Exports(module));
            TypesEquality.AssertNamesOnce(module);
            File.WriteAllText(Path.Combine(at, $"{name}.types.ts"), module);
            if (!equality)
                return;
            File.WriteAllText(Path.Combine(at, $"{name}.types-zod.ts"), zod);
            File.WriteAllText(Path.Combine(at, $"{name}.types-equal.ts"), TypesEquality.File(module, $"./{name}.types.js", $"./{name}.types-zod.js"));
        }
    }

    /// <summary>
    /// A file that compiles only where every type <paramref name="name"/>'s Valibot module exports and its Zod module's type of the
    /// same name accept each other's values: the two are read from the same IR by separate code, so a type one of them gets wrong,
    /// such as a recursive type's written-out part wider than its schema (<c>ValibotPrinter</c>), shows as a difference. A brand
    /// is each library's own marker on a string, so each is read, at any depth, as the plain string it marks.
    /// </summary>
    internal static string Parity(string name, string valibotModule)
    {
        var types = valibotModule.Split('\n').Where(l => l.StartsWith("export type ", StringComparison.Ordinal))
            .Select(l => l["export type ".Length..l.IndexOf(' ', "export type ".Length)]).ToList();
        var text = new StringBuilder()
            .Append("// Each type of the Valibot module and the Zod module's of the same name accept each other's values.\n")
            .Append("import type * as v from 'valibot'\n")
            .Append("import type * as z from 'zod'\n")
            .Append("import type * as V from './").Append(name).Append(".valibot.js'\n")
            .Append("import type * as Z from './").Append(name).Append(".zod.js'\n\n")
            .Append("type Same<A, B> = [A] extends [B] ? ([B] extends [A] ? true : false) : false\n")
            .Append("type Expect<T extends true> = T\n\n");
        // Only a module that brands needs the brands read away, which a type of any JSON value, recursive, would take too deep (TS2589).
        var brands = valibotModule.Contains("v.brand(", StringComparison.Ordinal);
        if (brands)
            text.Append("type Plain<T> = T extends z.$brand<'Xml'> | v.Brand<'Xml'> ? string : T extends Date | Buffer ? T : T extends object ? { [K in keyof T]: Plain<T[K]> } : T\n");
        var (open, close) = brands ? ("Plain<", ">") : ("", "");
        foreach (var type in types)
            text.Append("export type ").Append(type).Append("Agrees = Expect<Same<").Append(open).Append("V.").Append(type).Append(close).Append(", ").Append(open).Append("Z.").Append(type).Append(close).Append(">>\n");
        return text.ToString();
    }

    /// <summary>The helpers only the Valibot module defines.</summary>
    private static readonly string[] ValibotHelpers =
    [
        TypeScriptModuleNames.NoArrayHelperName, TypeScriptModuleNames.PlainObjectHelperName, TypeScriptModuleNames.PlainRecordHelperName,
        TypeScriptModuleNames.OpenObjectHelperName, TypeScriptModuleNames.OwnKeyHelperName,
    ];

    /// <summary>The name of every helper a schema module may define, read from the names themselves, so that a new one can't be left out.</summary>
    private static IReadOnlyList<string> HelperConstants { get; } =
    [
        .. typeof(TypeScriptModuleNames).GetFields().Where(f => f.IsLiteral && f.Name.EndsWith("HelperName", StringComparison.Ordinal)).Select(f => (string)f.GetRawConstantValue()!),
        .. TypeScriptModuleNames.CanonicalNames,
    ];

    /// <summary>
    /// Fails unless <paramref name="module"/>, compiled beside types named as the global ones, defines each of <paramref name="helpers"/>: one it
    /// doesn't define may name a global type unseen.
    /// </summary>
    private static void AssertDefines(string module, IEnumerable<string> helpers) =>
        Assert.All(helpers, name => Assert.Contains($"\nconst {name} = ", module, StringComparison.Ordinal));

    /// <summary>
    /// Procedures each declaring a type named as a binding the module itself makes or a global type a helper could write: a module
    /// with JSON text and a canonical value set, so that both helpers are in it, whose procedures are named <c>Fold</c>,
    /// <c>Record</c>, <c>Map</c> and the other generic types of TypeScript's library, and, as a naming rule that keeps case would
    /// name them, <c>z</c>, <c>jsonText</c>, <c>canonicalOf</c>, <c>canonicalForm</c> and <c>folds</c>. A declaration's name is a
    /// type (and its schema a <c>…Schema</c> constant), so it clashes only with a type the module names: before the canonical helper
    /// named none, a procedure named <c>Fold</c> made the module fail to compile (TS2300) while haruspex reported success.
    /// </summary>
    private static IrDocument HelperNames()
    {
        const string Tables = "CREATE TABLE names.item (id int NOT NULL PRIMARY KEY, state varchar(10) COLLATE Latin1_General_100_CI_AS NOT NULL CHECK (state IN ('open', 'shut')));";
        string[] pascal = ["fold", "record", "map", "set", "array", "readonly_array", "partial", "promise", "object", "string", "date", "buffer", "json", "weak_map", "error"];
        string[] camel = ["z", "json_text", "canonical_of", "canonical_form", "folds", "v", "json_value", "is_multiple_of"];
        var procedures = string.Join(
            "\nGO\n",
            pascal.Concat(camel).Select(name =>
                $"CREATE PROCEDURE names.[{name}] AS SELECT i.id, i.state, (SELECT j.state FROM names.item AS j WHERE j.id = i.id FOR JSON PATH) AS card FROM names.item AS i;"));
        // Parameters whose checks call the helpers that JSON sent and a decimal's step need, and a map that holds itself, whose type
        // the Valibot module writes out.
        const string Sends = """
            CREATE PROCEDURE names.send @text json, @lines json, @narrow varchar(max), @price decimal(9, 2) AS
            SELECT l.n, k.m, @text AS stored, @price AS price
            FROM OPENJSON(@lines) WITH (n float) AS l CROSS JOIN OPENJSON(@narrow) WITH (m nvarchar(50)) AS k;
            """;
        const string Nested = """
            CREATE FUNCTION names.nested (@id int) RETURNS nvarchar(max) AS
            BEGIN
                DECLARE @json nvarchar(max) = (
                    SELECT i.id, JSON_QUERY((SELECT JSON_OBJECTAGG(j.state : JSON_QUERY(names.nested(j.id))) FROM names.item AS j WHERE j.id > i.id)) AS items
                    FROM names.item AS i WHERE i.id = @id
                    FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
                RETURN @json;
            END;
            """;
        const string ShowNested = "CREATE PROCEDURE names.show_nested @id int AS SELECT JSON_QUERY(names.nested(@id)) AS tree FOR JSON PATH;";
        var document = InferProcedure.Infer(
            "names.*", ("schema.sql", "CREATE SCHEMA names;"), ("tables.sql", Tables), ("procedures.sql", procedures), ("send.sql", Sends), ("nested.sql", Nested), ("show_nested.sql", ShowNested));

        // Under "case": "camel", or "preserve" with these names in the SQL, the first letter is lower case.
        var lower = camel.Select(n => string.Concat(n.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w[1..]))).ToHashSet(StringComparer.Ordinal);
        return document with { Objects = [.. document.Objects.Select(o => lower.Contains(o.Name) ? o with { Name = char.ToLowerInvariant(o.Name[0]) + o.Name[1..] } : o)] };
    }

    /// <summary>
    /// <c>OUTPUT</c> parameters no driver type receives, each with a default: beside others, the only one of its procedure, and
    /// one whose name is no identifier.
    /// </summary>
    private static IrDocument LeftOut() => InferProcedure.Infer(
        "hangar.*",
        ("schema.sql", "CREATE SCHEMA hangar;"),
        ("list_kites.sql", "CREATE PROCEDURE hangar.list_kites @colour nvarchar(20), @log xml = NULL OUTPUT AS SELECT @colour AS colour;"),
        ("count_kites.sql", """
            CREATE PROCEDURE hangar.count_kites @colour nvarchar(20), @log json = NULL OUTPUT, @last_seen# sql_variant = 1 OUTPUT, @n int OUTPUT, @spare money = NULL OUTPUT
            AS SELECT @colour AS colour;
            """),
        ("where_next.sql", "CREATE PROCEDURE hangar.where_next @spot geography = NULL OUTPUT AS SELECT 1 AS n;"));

    /// <summary>The date and time types as <c>OUTPUT</c> parameters, one with a default, beside an input one, which is sent as text.</summary>
    private static IrDocument Dates() => InferProcedure.Infer(
        "rota.*",
        ("schema.sql", "CREATE SCHEMA rota;"),
        ("shift.sql", """
            CREATE PROCEDURE rota.shift
                @day date OUTPUT, @clock time(7) OUTPUT, @slot smalldatetime OUTPUT, @logged datetime OUTPUT,
                @opened datetime2(7) OUTPUT, @stamped datetimeoffset(7) OUTPUT, @since datetime2(0), @until datetime2(0) = NULL OUTPUT
            AS SELECT 1 AS n;
            """));

    /// <summary>
    /// Decimals of more than 15 digits and <c>money</c>, in, <c>OUTPUT</c>, <c>OUTPUT</c> with a default, and in a table type's
    /// columns, beside ones the driver sends as numbers.
    /// </summary>
    private static IrDocument Decimals() => InferProcedure.Infer(
        "depot.*",
        ("schema.sql", "CREATE SCHEMA depot;"),
        ("type.sql", "CREATE TYPE depot.rate_list AS TABLE (id int NOT NULL, rate decimal(38,30) NULL, price money NULL, part decimal(9,2) NULL);"),
        ("quote.sql", """
            CREATE PROCEDURE depot.quote
                @rate decimal(38,30) OUTPUT, @total money OUTPUT, @tip smallmoney OUTPUT,
                @most decimal(38,0), @price money, @part decimal(9,2),
                @spare decimal(20,10) = NULL OUTPUT, @extra money = NULL OUTPUT
            AS SELECT 1 AS n;
            """),
        ("load.sql", "CREATE PROCEDURE depot.load_rates @rates depot.rate_list READONLY AS SELECT 1 AS n;"));

    /// <summary>
    /// Invented procedures before a change and after, combined (<see cref="IrCombination"/>): a nullable key only the candidate
    /// returns, one only the baseline does, a value of another kind in each, a trailing set in one, a JSON key left out when null
    /// in one and sent as null in the other, a rename, and parameters only one has or of another width.
    /// </summary>
    private static IrDocument Combined()
    {
        const string Tables = "CREATE TABLE blend.item (id int NOT NULL PRIMARY KEY, name nvarchar(20) NOT NULL, note nvarchar(20) NULL, qty tinyint NOT NULL);";
        const string Before = """
            CREATE PROCEDURE blend.get_item @id int, @code nvarchar(20), @old bit = 0 AS
            SELECT i.id, i.name AS label, i.qty AS amount, i.note AS gone FROM blend.item AS i WHERE i.id = @id;
            GO
            CREATE PROCEDURE blend.get_card AS SELECT i.id, i.note FROM blend.item AS i FOR JSON PATH;
            """;
        const string After = """
            CREATE PROCEDURE blend.get_item @id int, @code nvarchar(10), @new bit = 0 AS
            SELECT i.id, i.name AS title, i.name AS amount, i.note AS channel FROM blend.item AS i WHERE i.id = @id;
            SELECT i.qty FROM blend.item AS i;
            GO
            CREATE PROCEDURE blend.get_card AS SELECT i.id, i.note FROM blend.item AS i FOR JSON PATH, INCLUDE_NULL_VALUES;
            """;
        var baseline = InferProcedure.Infer("blend.*", ("schema.sql", "CREATE SCHEMA blend;"), ("tables.sql", Tables), ("procedures.sql", Before));
        var candidate = InferProcedure.Infer("blend.*", ("schema.sql", "CREATE SCHEMA blend;"), ("tables.sql", Tables), ("procedures.sql", After));
        var combined = IrCombination.Of(baseline, candidate, new IrFitOptions());
        Assert.DoesNotContain(combined.Findings, f => f.Kind == IrCombinationKind.Unbridgeable);
        return combined.Document;
    }

    /// <summary>
    /// The JSON text helper, as a generated module writes it, builds its content's schema once, on the first value it checks,
    /// however many it checks, and still checks each: <c>src/json-text-once.mjs</c> counts the calls.
    /// </summary>
    [Fact]
    public void The_json_text_helper_builds_its_content_s_schema_once_however_many_values_it_checks() =>
        BuiltOnce("zod", ZodEmitter.Emit);

    /// <summary>The Valibot module's helper is built on the first value checked too, and kept.</summary>
    [Fact]
    public void The_valibot_json_text_helper_builds_its_content_s_schema_once_however_many_values_it_checks() =>
        BuiltOnce("valibot", ValibotEmitter.Emit);

    private static void BuiltOnce(string library, Func<IrDocument, Outcome<string>> emit)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the JSON text helper was not run");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);
        var document = new IrDocument(
            new IrSource("tsql"),
            [new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(IrEncoding.Rowset, new IrArray(new IrRef("PRow")), [])])],
            new Dictionary<string, IrObjectType> { ["PRow"] = new([new IrField("v", new IrJsonText(new IrAnyJson()), IrPresence.Always, [])]) },
            []);
        var module = emit(document).Expected();
        Assert.Contains("const jsonText = ", module, StringComparison.Ordinal);

        // Under accept/, which git ignores, so that the module's import of zod resolves to the package's own.
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "module.ts"), module + "export { jsonText }\n");
            Assert.True(
                EmitCheckPackage.TryRun("node", [Path.Combine("src", "json-text-once.mjs"), folder, library], RepositoryPaths.EmitCheck, out var output, out var why),
                $"The JSON text helper built its content other than once ({why}):\n{output}");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// The evidence for the two checks of a <c>decimal(p, s)</c>: Zod 4.6.7's <c>.multipleOf(1e-s)</c>, and the helper a module
    /// defines, <c>isMultipleOf</c>. Each must accept every decimal of each scale, as <c>JSON.parse</c> reads it and, where a module
    /// calls it on a row, as the mssql driver divides it, and must refuse a value with too many decimal places.
    /// <c>src/multiple-of.mjs</c> says how it sweeps.
    /// </summary>
    [Fact]
    public void A_decimal_s_step_is_checked_without_floating_point_false_failures()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the checks of a decimal's step were not run");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "helper.ts"), $$"""
                {{TypeScriptHelpers.MultipleOfHelper}}
                export { {{TypeScriptModuleNames.MultipleOfHelperName}} }

                """);
            Assert.True(
                EmitCheckPackage.TryRun("node", [Path.Combine("src", "multiple-of.mjs"), folder], RepositoryPaths.EmitCheck, out var output, out var why),
                $"A check of a decimal's step decided wrongly ({why}):\n{output}");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
