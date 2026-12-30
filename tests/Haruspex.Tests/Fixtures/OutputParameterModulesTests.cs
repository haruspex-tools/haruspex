using Haruspex.Emit.Mssql;
using Haruspex.Emit.Types;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Fixtures;

/// <summary>
/// A module whose only value of a type is an <c>OUTPUT</c> parameter defines every helper it calls: whatever a schema or a function
/// needs of the module, it needs wherever the type is met. Each type has a module of its own, for Zod and Valibot and the functions over
/// each, whole and split, which compiles and loads. A module of many types would hide a helper that one type leaves out behind
/// another that writes it. The plain types of each, whole and split, compile beside them. A type no driver type receives has a warning in place of its function where it has no default, and
/// with one a function that leaves it out; both compile.
/// </summary>
public class OutputParameterModulesTests
{
    /// <summary>Types no driver type receives, the ones haruspex doesn't know among them, and of those an alias the project doesn't define: a procedure whose <c>OUTPUT</c> parameter of one has no default has no function.</summary>
    private static readonly string[] NotReceived = ["xml", "json", "sql_variant", "hierarchyid", "geography", "geometry", "text", "ntext", "vector(3, float16)", "depot.elsewhere"];

    private static readonly string[] Types =
    [
        "bigint", "int", "smallint", "tinyint", "bit", "decimal(9,2)", "decimal(38,30)", "money", "smallmoney", "float", "real",
        "date", "time(0)", "time(7)", "datetime", "smalldatetime", "datetime2(0)", "datetime2(7)", "datetimeoffset(0)", "datetimeoffset(7)",
        "char(5)", "varchar(5)", "varchar(max)", "nchar(5)", "nvarchar(5)", "nvarchar(max)", "sysname",
        "binary(4)", "varbinary(4)", "varbinary(max)", "rowversion", "uniqueidentifier", "vector(3)", "depot.stamp",
        .. NotReceived,
    ];

    /// <summary>One procedure in each of two schemas, so that the split has two modules, each with the type as an <c>OUTPUT</c> parameter alone.</summary>
    private static IrDocument Document(string type) => InferProcedure.Infer(
        "*.*",
        ("schemas.sql", "CREATE SCHEMA depot;\nGO\nCREATE SCHEMA yard;"),
        ("stamp.sql", "CREATE TYPE depot.stamp FROM datetime2(3);"),
        ("keep.sql", $"CREATE PROCEDURE depot.keep @held {type} OUTPUT AS SET NOCOUNT ON;"),
        ("hold.sql", $"CREATE PROCEDURE yard.hold @held {type} = NULL OUTPUT AS SET NOCOUNT ON;"),
        ("count.sql", "CREATE PROCEDURE depot.tally @n int OUTPUT AS SET NOCOUNT ON;"));

    /// <summary>
    /// Two procedures that other scripts alter, so that no parameter of theirs has a type (decision 0261): one is left out for its <c>OUTPUT</c>
    /// parameter, and the other's function sends an input and a table without one.
    /// </summary>
    private static IrDocument Changed() => InferProcedure.Infer(
        "*.*",
        ("schemas.sql", "CREATE SCHEMA depot;\nGO\nCREATE SCHEMA yard;\nGO\nCREATE TYPE yard.ids AS TABLE (id int NOT NULL);"),
        ("keep.sql", "CREATE PROCEDURE depot.keep @held int OUTPUT AS SET NOCOUNT ON;"),
        ("hold.sql", "CREATE PROCEDURE yard.hold @label nvarchar(20), @ids yard.ids READONLY, @held int = NULL OUTPUT AS SET NOCOUNT ON;"),
        ("count.sql", "CREATE PROCEDURE depot.tally @n int OUTPUT AS SET NOCOUNT ON;"),
        ("later.sql", "ALTER PROCEDURE depot.keep @held date OUTPUT AS SET NOCOUNT ON;\nGO\nALTER PROCEDURE yard.hold @label nvarchar(3) AS SET NOCOUNT ON;"));

    [Fact]
    public void A_module_whose_only_value_of_a_type_is_an_output_parameter_defines_every_helper_it_calls()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the modules of OUTPUT parameters were not compiled");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        // Under accept/, which git ignores, so that the modules' imports resolve to the package's own.
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var files = Types.SelectMany((type, i) => Write(folder, $"t{i}", Document(type), NotReceived.Contains(type))).ToList();
            files.AddRange(Write(folder, "changed", Changed(), notReceived: true));
            File.WriteAllText(Path.Combine(folder, "tsconfig.json"), """{ "extends": "../../tsconfig.nodenext.json", "include": ["*.ts"] }""");
            var tsc = Path.Combine(RepositoryPaths.EmitCheck, "node_modules", "typescript", "bin", "tsc");
            Assert.True(EmitCheckPackage.TryRun("node", [tsc, "--noEmit", "-p", "."], folder, out var compiled, out var why), $"tsc rejected a module ({why}; t<n> is the type at n):\n{compiled}");

            Assert.True(
                EmitCheckPackage.TryRun("node", [Path.Combine("src", "load.mjs"), folder], RepositoryPaths.EmitCheck, out var loaded, out why),
                $"A module did not load ({why}; t<n> is the type at n):\n{loaded}");
            Assert.Contains($"{files.Count} modules loaded", loaded, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// The schemas and the plain types are written for any driver, so the comment on a parameter that not every driver can receive doesn't say that
    /// what it holds comes back; every other type's does, one with a default only when it is given a value, since left out it isn't sent.
    /// </summary>
    [Fact]
    public void An_output_parameter_is_said_to_come_back_only_where_every_driver_can_receive_it()
    {
        const string Back = "An OUTPUT parameter: it may be left out, and what it holds when the procedure ends comes back with the results";
        const string WhenGiven = "An OUTPUT parameter: it may be left out, and its default then applies. What it holds when the procedure ends comes back only when it is given a value, with the results";
        const string Perhaps = "An OUTPUT parameter: it may be left out. What it holds when the procedure ends comes back only through a driver that can receive a value of its type, which not every driver can.";
        Assert.All(Types, type =>
        {
            var document = Document(type);
            foreach (var module in new[] { ZodEmitter.Emit(document).Expected(), ValibotEmitter.Emit(document).Expected(), TypesEmitter.Emit(document).Expected() })
            {
                // keep and hold have the type, hold with a default, and tally an int.
                var held = NotReceived.Contains(type) ? 2 : 0;
                Assert.Equal((held, held == 0 ? 1 : 0, held == 0 ? 2 : 1), (Count(Perhaps), Count(WhenGiven), Count(Back)));

                int Count(string sentence) => module.Split(sentence).Length - 1;
            }
        });
    }

    /// <summary>The modules of <paramref name="document"/>, whole and split by schema, for both libraries; the names of their files. Whether the type is one <paramref name="notReceived"/> says which functions there are.</summary>
    private static List<string> Write(string folder, string name, IrDocument document, bool notReceived)
    {
        var modules = IrModules.Of(document, document.Objects.ToDictionary(o => o.Id, o => o.Id[..o.Id.IndexOf('.', StringComparison.Ordinal)], StringComparer.Ordinal));
        var files = new List<string>();
        void Add(string file, string text)
        {
            // A split module names the files it imports by their module, so each type's and library's are named apart.
            File.WriteAllText(Path.Combine(folder, file), text.Replace("from './shared.", $"from './{name}.shared.", StringComparison.Ordinal));
            files.Add(file);
        }

        Add($"{name}.zod.ts", ZodEmitter.Emit(document).Expected());
        Add($"{name}.valibot.ts", ValibotEmitter.Emit(document).Expected());
        foreach (var (module, text) in ZodEmitter.Emit(document, new ZodOptions(), modules).Expected())
            Add($"{name}.{module}.zod.ts", text);
        foreach (var (module, text) in ValibotEmitter.Emit(document, new ValibotOptions(), modules).Expected())
            Add($"{name}.{module}.valibot.ts", text);
        Add($"{name}.types.ts", TypesEmitter.Emit(document).Expected());
        foreach (var (module, text) in TypesEmitter.Emit(document, new TypesOptions(), modules).Expected())
            Add($"{name}.{module}.types.ts", text);
        foreach (var library in new[] { "zod", "valibot" })
        {
            var whole = Functions(MssqlEmitter.Emit(document, new MssqlOptions { SchemaModule = $"./{name}.{library}.js" }));
            Assert.Contains("function tally(", whole, StringComparison.Ordinal);
            Assert.Equal((name, !notReceived, true), (name, whole.Contains("function keep(", StringComparison.Ordinal), whole.Contains("function hold(", StringComparison.Ordinal)));
            Assert.Equal(notReceived, whole.Contains("held?: never", StringComparison.Ordinal));
            Add($"{name}.{library}-mssql.ts", whole);
            foreach (var (module, text) in Functions(MssqlEmitter.Emit(document, new MssqlOptions(), modules, m => $"./{name}.{m}.{library}.js")))
                Add($"{name}.{module}.{library}-mssql.ts", text);
        }

        return files;
    }

    /// <summary>What was written, beside a warning of a parameter no driver type receives (HAR5206).</summary>
    private static T Functions<T>(Haruspex.Diagnostics.Outcome<T> outcome) => Assert.IsType<Haruspex.Diagnostics.Succeeded<T>>(outcome).Value;
}
