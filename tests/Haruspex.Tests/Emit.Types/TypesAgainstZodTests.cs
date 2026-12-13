using Haruspex.Emit.Types;
using Haruspex.Emit.Types.Model;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Types;

/// <summary>
/// The module of plain types beside the Zod module of the same IR, compiled in one run of <c>tsc</c> in a folder of its own: that
/// the comparison every fixture is put through (<c>EmitCheckTests</c>, <see cref="TypesEquality"/>) sees each kind of wrong type,
/// that a module stays right when a procedure or a type takes a name the module writes, and the three places where a type here is
/// not all that Zod's is (<c>docs/decisions/0205-plain-types-for-teams-that-validate-elsewhere.md</c>).
/// </summary>
public class TypesAgainstZodTests
{
    private const string Tables = """
        CREATE TABLE loft.crate (
            id int NOT NULL PRIMARY KEY,
            name nvarchar(20) NULL,
            rigid bit NOT NULL,
            state varchar(10) COLLATE Latin1_General_100_CI_AS NOT NULL CHECK (state IN ('open', 'shut')),
            manifest xml NOT NULL,
            packed datetime2(0) NOT NULL,
            seal varbinary(8) NOT NULL);
        """;

    private const string Procedures = """
        CREATE PROCEDURE loft.list_crates @id int AS SELECT c.id, c.name, CASE WHEN c.rigid = 1 THEN 'box' ELSE 'sack' END AS kind, c.state, c.manifest, c.packed, c.seal FROM loft.crate AS c WHERE c.id = @id;
        GO
        CREATE PROCEDURE loft.crate_card AS SELECT c.id, c.name FROM loft.crate AS c FOR JSON PATH;
        GO
        CREATE PROCEDURE loft.crate_sets AS BEGIN SELECT c.id FROM loft.crate AS c; SELECT c.name FROM loft.crate AS c FOR JSON PATH; END;
        GO
        CREATE PROCEDURE loft.either @id int AS BEGIN IF @id = 1 SELECT c.id, c.name FROM loft.crate AS c; ELSE SELECT c.id, c.name FROM loft.crate AS c WHERE c.id = 2; END;
        """;

    /// <summary>The types module's faults, each the text it is planted in and what takes its place.</summary>
    private static readonly (string Fault, string Right, string Wrong)[] TypesPlants =
    [
        ("a field widened to unknown", "  packed: Date\n", "  packed: unknown\n"),
        ("a field widened to any", "  packed: Date\n", "  packed: any\n"),
        ("a null dropped", "  name: string | null\n", "  name: string\n"),
        ("a null added", "  packed: Date\n", "  packed: Date | null\n"),
        ("an optional field required", "  name?: string | undefined\n", "  name: string\n"),
        ("an optional field that can't be given undefined", "  name?: string | undefined\n", "  name?: string\n"),
        ("a union cut to its first member", "\"box\" | \"sack\"", "\"box\""),
        ("a union widened to its members' type", "\"box\" | \"sack\"", "string"),
        ("a field left out", "  packed: Date\n", ""),
        ("an absent result's null dropped from a tuple", "CrateSetsResult2Row[] | null]", "CrateSetsResult2Row[]]"),
        ("a result left out of a tuple", ", CrateSetsResult2Row[] | null]", "]"),
        ("a result added to a tuple", "CrateSetsResult2Row[] | null]", "CrateSetsResult2Row[] | null, CrateSetsResult2Row[]]"),
        ("a result of a tuple made optional", "CrateSetsResult2Row[] | null]", "(CrateSetsResult2Row[] | null)?]"),
        ("a result of a tuple widened to any", "[CrateSetsResult1Row[],", "[any,"),
        ("a result of a tuple widened to unknown", "[CrateSetsResult1Row[],", "[unknown,"),
        ("an array in place of a tuple", "[CrateSetsResult1Row[], CrateSetsResult2Row[] | null]", "(CrateSetsResult1Row[] | CrateSetsResult2Row[] | null)[]"),
        ("an item of a union of arrays widened to any", "= EitherRow[] | EitherRow2[]", "= EitherRow[] | any[]"),
        ("an item of a union of arrays widened to unknown", "= EitherRow[] | EitherRow2[]", "= EitherRow[] | unknown[]"),
        ("an item of a union of arrays of another shape", "= EitherRow[] | EitherRow2[]", "= EitherRow[] | CrateSetsResult1Row[]"),
        ("null added to a union of arrays", "= EitherRow[] | EitherRow2[]", "= EitherRow[] | EitherRow2[] | null"),
        ("one row in place of a union's array", "= EitherRow[] | EitherRow2[]", "= EitherRow[] | EitherRow2"),
        ("a read-only array in a union of arrays", "= EitherRow[] | EitherRow2[]", "= EitherRow[] | readonly EitherRow2[]"),
    ];

    /// <summary>The Zod module's, where its type is narrower than a plain string: XML's brand alone is taken out of what is compared.</summary>
    private static readonly (string Fault, string Right, string Wrong)[] ZodPlants =
    [
        ("a brand other than XML's", "packed: z.date()", "packed: z.date().brand<\"Packed\">()"),
        ("a string of one brand in Zod", "manifest: z.string()", "manifest: z.string().brand<\"Manifest\">()"),
        ("a string of one value in Zod", "manifest: z.string()", "manifest: z.literal(\"<a/>\")"),
    ];

    private static IrDocument Loft() => InferProcedure.Infer("loft.*", ("schema.sql", "CREATE SCHEMA loft;"), ("tables.sql", Tables), ("procedures.sql", Procedures));

    /// <summary>Each fault, in a module whose Zod has XML's brand taken out before it is compared and in one that has no XML.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_comparison_with_zod_s_types_fails_for_each_planted_fault_and_only_there(bool branded)
    {
        var document = branded ? Loft() : InferProcedure.Infer("loft.*", ("schema.sql", "CREATE SCHEMA loft;"), ("tables.sql", Tables.Replace("manifest xml", "manifest varchar(max)", StringComparison.Ordinal)), ("procedures.sql", Procedures));
        var types = TypesEmitter.Emit(document).Expected();
        Assert.Equal(branded, ZodEmitter.Emit(document).Expected().Contains(TypesEquality.XmlBrand, StringComparison.Ordinal));
        var zod = TypesEquality.ZodModule(document);
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        Add("sound", types, zod);
        foreach (var ((_, right, wrong), i) in TypesPlants.Select((p, i) => (p, i)))
            Add($"types{i}", Planted(types, right, wrong), zod);
        foreach (var ((_, right, wrong), i) in ZodPlants.Select((p, i) => (p, i)))
            Add($"zod{i}", types, Planted(zod, right, wrong));

        var output = Compiled(files, succeeds: false);

        Assert.DoesNotContain("sound.", output, StringComparison.Ordinal);
        foreach (var ((fault, _, _), i) in TypesPlants.Select((p, i) => (p, i)))
            Assert.True(output.Contains($"types{i}.equal.ts(", StringComparison.Ordinal), $"tsc accepted {fault}.\n{output}");
        foreach (var ((fault, _, _), i) in ZodPlants.Select((p, i) => (p, i)))
            Assert.True(output.Contains($"zod{i}.equal.ts(", StringComparison.Ordinal), $"tsc accepted {fault}.\n{output}");
        Assert.All(output.Split('\n').Where(l => l.Contains("error TS", StringComparison.Ordinal)), l => Assert.Contains(".equal.ts(", l, StringComparison.Ordinal));

        void Add(string name, string typesModule, string zodModule)
        {
            files[$"{name}.types.ts"] = typesModule;
            files[$"{name}.zod.ts"] = zodModule;
            files[$"{name}.equal.ts"] = TypesEquality.File(types, $"./{name}.types.js", $"./{name}.zod.js");
        }
    }

    /// <summary>
    /// What differs from the Zod module's types, with nothing taken out of it: XML has no brand, a set compared by canonical form is
    /// the string the column holds, and a row is an interface, which isn't assignable to an index signature as Zod's type is.
    /// </summary>
    [Fact]
    public void The_stated_differences_from_zod_s_types_are_what_the_compiler_sees()
    {
        var document = Loft();
        var usage = """
            import type * as T from './loft.types.js'
            import type * as Z from './loft.zod.js'

            type Same<A, B> = (<X>() => X extends A ? 1 : 2) extends (<X>() => X extends B ? 1 : 2) ? true : false
            type Expect<X extends true> = X

            // XML: a plain string here, and one only Zod's parse can make there.
            export type PlainXml = Expect<Same<T.ListCratesRow['manifest'], string>>
            export const xmlReadByZod = (row: Z.ListCratesRow): T.ListCratesRow['manifest'] => row.manifest
            // @ts-expect-error A plain string has no brand.
            export const brandedXml = (row: T.ListCratesRow): Z.ListCratesRow['manifest'] => row.manifest

            // A set compared by canonical form: Zod gives back the value the set lists, and nothing here folds one.
            export type AsSent = Expect<Same<T.ListCratesRow['state'], string>>
            export type Folded = Expect<Same<Z.ListCratesRow['state'], 'open' | 'shut'>>

            // An index signature takes Zod's type, and an interface only once its properties are spread into an object.
            export const zodAsRecord = (row: Z.CrateCardRow): Record<string, unknown> => row
            // @ts-expect-error An interface has no index signature (TS2322).
            export const typeAsRecord = (row: T.CrateCardRow): Record<string, unknown> => row
            export const spreadAsRecord = (row: T.CrateCardRow): Record<string, unknown> => ({ ...row })
            """;

        Compiled(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["loft.types.ts"] = TypesEmitter.Emit(document).Expected(),
                ["loft.zod.ts"] = ZodEmitter.Emit(document).Expected(),
                ["usage.ts"] = usage,
            },
            succeeds: true);
    }

    /// <summary>
    /// A procedure, and apart from it a type, of each name the module itself may write: every <see cref="GlobalType"/> and the type
    /// of any JSON value, whose second name is taken too. Each module names every one of them in its rows, and its types are still
    /// Zod's.
    /// </summary>
    [Fact]
    public void A_procedure_or_type_named_as_a_type_the_module_writes_takes_nothing_s_place()
    {
        var loft = Loft();
        var everything = loft with
        {
            Types = loft.Types.ToDictionary(
                t => t.Key,
                t => t.Key == "ListCratesRow"
                    ? t.Value with { Fields = [.. t.Value.Fields, new IrField("doc", new IrAnyJson(), IrPresence.Always, []), new IrField("sizes", new IrRecord(new IrScalar(IrScalarKind.Boolean, null, null), []), IrPresence.Always, [])] }
                    : t.Value,
                StringComparer.Ordinal),
        };
        string[] names = [.. Enum.GetNames<GlobalType>(), TypesModule.JsonValueName, TypesModule.JsonValueName + "2"];
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            // The second name is only looked for when the first is taken.
            var second = name == TypesModule.JsonValueName + "2";
            Add("procedure" + name, everything with { Objects = [.. everything.Objects.Select(o => Named(o, name, second))] }, name);
            Add("type" + name, IrJsonReader.Read(IrJsonWriter.Write(everything).Replace("\"CrateCardRow\"", $"\"{name}\"", StringComparison.Ordinal)), name);
        }

        Compiled(files, succeeds: true);

        static IrObject Named(IrObject obj, string name, bool second) => obj.Name switch
        {
            "CrateCard" => obj with { Name = name },
            "CrateSets" when second => obj with { Name = TypesModule.JsonValueName },
            _ => obj,
        };

        void Add(string file, IrDocument document, string name)
        {
            var module = TypesEmitter.Emit(document).Expected();
            if (Enum.TryParse<GlobalType>(name, out _))
                Assert.Contains($"globalThis.{name}", module, StringComparison.Ordinal);
            TypesEquality.AssertNamesOnce(module);
            files[$"{file}.types.ts"] = module;
            files[$"{file}.zod.ts"] = TypesEquality.ZodModule(document);
            files[$"{file}.equal.ts"] = TypesEquality.File(module, $"./{file}.types.js", $"./{file}.zod.js");
        }
    }

    /// <summary>
    /// An override's <c>import</c> serves a Zod module as a schema and this one as a type: one name may be both, and a module that
    /// exports the schema alone is refused by the compiler where the type is used (TS2749), as the configuration page says.
    /// </summary>
    [Fact]
    public void An_imported_name_must_be_exported_as_a_type()
    {
        var types = TypesEmitter.Emit(Fixture.Named("shop").Ir).Expected();
        const string Schema = "import { z } from 'zod'\nexport const ProductAttributesSchema = z.string()\n";
        var output = Compiled(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["schema.ts"] = Schema,
                ["both.ts"] = Schema + "export type ProductAttributesSchema = z.infer<typeof ProductAttributesSchema>\n",
                ["over-schema.ts"] = types.Replace("'@shop/types'", "'./schema.js'", StringComparison.Ordinal),
                ["over-both.ts"] = types.Replace("'@shop/types'", "'./both.js'", StringComparison.Ordinal),
            },
            succeeds: false);

        Assert.Contains("over-schema.ts(", output, StringComparison.Ordinal);
        Assert.Contains("TS2749", output, StringComparison.Ordinal);
        Assert.DoesNotContain("over-both.ts(", output, StringComparison.Ordinal);
    }

    private static string Planted(string module, string right, string wrong)
    {
        Assert.Contains(right, module, StringComparison.Ordinal);
        return module.Replace(right, wrong, StringComparison.Ordinal);
    }

    /// <summary>
    /// What <c>tsc</c> says of <paramref name="files"/>, compiled as the generated modules are, by a config that extends theirs and has
    /// Node's types, which give a module its <c>Buffer</c>: beside the mssql functions, the driver's types bring them.
    /// </summary>
    private static string Compiled(IReadOnlyDictionary<string, string> files, bool succeeds)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the plain types were not compared with Zod's");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        // Under accept/, which git ignores, so that the modules' imports resolve to the package's own.
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var (name, text) in files)
                File.WriteAllText(Path.Combine(folder, name), text);
            File.WriteAllText(Path.Combine(folder, "tsconfig.json"), """{ "extends": "../../tsconfig.nodenext.json", "compilerOptions": { "types": ["node"] }, "include": ["*.ts"] }""");
            var tsc = Path.Combine(RepositoryPaths.EmitCheck, "node_modules", "typescript", "bin", "tsc");
            Assert.True(succeeds == EmitCheckPackage.TryRun("node", [tsc, "--noEmit", "-p", "."], folder, out var output, out var why), $"tsc {(succeeds ? "rejected the files" : "accepted every file")} ({why}):\n{output}");
            return output;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
