using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Types;

/// <summary>
/// Files that compile only where each type of a module of plain types is identical to the type the Zod module exports under the
/// same name. Identical, not only assignable each way, which <c>unknown</c>, an optional key and a wider member can hide.
/// </summary>
internal static class TypesEquality
{
    /// <summary>The call that brands XML, which is all that is taken out of a Zod module before its types are compared.</summary>
    public const string XmlBrand = ".brand<\"Xml\">()";

    /// <summary>The names of the types a module exports, in its order, what a split's shared file keeps to itself (<c>@internal</c>) left out.</summary>
    public static IReadOnlyList<string> Exports(string module)
    {
        var lines = module.Split('\n');
        return
        [
            .. lines.Index().Where(l => l.Item.StartsWith("export type ", StringComparison.Ordinal) || l.Item.StartsWith("export interface ", StringComparison.Ordinal))
                .Where(l => !lines.Take(l.Index).TakeLast(2).Any(above => above is " * @internal" or "/** @internal */"))
                .Select(l => l.Item.Split(' ')[2]),
        ];
    }

    /// <summary>
    /// Every name a module declares or imports is there once. TypeScript merges two interfaces of one name into one type and says
    /// nothing, so a clash that fails to compile between two <c>type</c>s has to be looked for here.
    /// </summary>
    public static void AssertNamesOnce(string module)
    {
        var names = module.Split('\n').Select(l => l.StartsWith("export ", StringComparison.Ordinal) ? l["export ".Length..] : l).SelectMany(l =>
            l.StartsWith("import type { ", StringComparison.Ordinal) ? l["import type { ".Length..l.IndexOf(" }", StringComparison.Ordinal)].Split(", ")
            : l.StartsWith("type ", StringComparison.Ordinal) || l.StartsWith("interface ", StringComparison.Ordinal) ? [l.Split(' ')[1]]
            : []);
        Assert.Empty(names.CountBy(n => n, StringComparer.Ordinal).Where(n => n.Value > 1).Select(n => n.Key));
    }

    /// <summary>
    /// The Zod module of <paramref name="document"/>, as its types are compared: without XML's brand, which only Zod can give a
    /// string, and with the members of each value set compared by canonical form read as the column sends them
    /// (<see cref="WithoutFolds"/>), since no type can fold a value.
    /// </summary>
    public static string ZodModule(IrDocument document) => ZodEmitter.Emit(WithoutFolds(document)).Expected().Replace(XmlBrand, "", StringComparison.Ordinal);

    /// <summary>
    /// <paramref name="document"/> with each value set compared by canonical form made one compared by the column's collation. A
    /// Zod schema gives back the value its set lists and so can type it as one of them; a value no schema has been near is whatever
    /// case and width the column holds, which is what a set compared by collation says.
    /// </summary>
    public static IrDocument WithoutFolds(IrDocument document)
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(document))!;
        Visit(json);

        // No set names a fold now, so the table holds none, as the format requires.
        json["folds"] = new JsonObject();
        return IrJsonReader.Read(json.ToJsonString());

        static void Visit(JsonNode? node)
        {
            if (node is JsonArray array)
            {
                foreach (var item in array)
                    Visit(item);
            }
            else if (node is JsonObject obj)
            {
                if (obj["match"]?.ToString() == "canonical" && obj.Remove("fold"))
                    obj["match"] = "collation";
                foreach (var (_, value) in obj)
                    Visit(value);
            }
        }
    }

    /// <summary>
    /// A file comparing each type <paramref name="module"/> exports with the Zod module's. A procedure's tuple of results is
    /// compared by its length and then result by result. Compared whole, the tuple of <c>cafe.dirty_tab</c>, two arrays of rows of one
    /// shape, is found not identical to Zod's, and so is one made of Zod's own inferred row: observed on TypeScript 6.0.3 and 7.0.2,
    /// inside a type alias, as here, and not where the same comparison annotates a constant. A union of two such arrays, as
    /// AdventureWorks' <c>uspSearchCandidateResumes</c> returns, is found different in the same way, so one that isn't
    /// identical whole may still be so by its items' type, with each union taking the other's values.
    /// </summary>
    /// <param name="module">The text of the module of types.</param>
    /// <param name="typesModule">What the file imports it by.</param>
    /// <param name="zodModule">What the file imports the Zod module by.</param>
    public static string File(string module, string typesModule, string zodModule)
    {
        var text = new StringBuilder()
            .Append("// Each type of the module of types is identical to the Zod module's of the same name.\n")
            .Append("import type * as T from '").Append(typesModule).Append("'\n")
            .Append("import type * as Z from '").Append(zodModule).Append("'\n\n")
            .Append("type Same<A, B> = (<X>() => X extends A ? 1 : 2) extends (<X>() => X extends B ? 1 : 2) ? true : false\n")
            .Append("type SameEach<A extends unknown[], B extends unknown[]> = [Same<A['length'], B['length']>, { [K in keyof A]: Same<A[K], B[K & keyof B]> }] extends [true, true[]] ? true : false\n")
            .Append("type Item<A> = A extends unknown[] ? A[number] : ['no array', A]\n")
            .Append("type SameArrays<A, B> = Same<A, B> extends true ? true : [Same<Item<A>, Item<B>>, [A] extends [B] ? true : false, [B] extends [A] ? true : false] extends [true, true, true] ? true : false\n")
            .Append("type Expect<X extends true> = X\n\n");
        foreach (var name in Exports(module))
        {
            var same = module.Contains($"export type {name} = [", StringComparison.Ordinal) ? "SameEach"
                : Regex.IsMatch(module, $@"^export type {Regex.Escape(name)} = [\w$]+\[\]( \| [\w$]+\[\])+$", RegexOptions.Multiline) ? "SameArrays"
                : "Same";
            text.Append("export type ").Append(name).Append("IsSame = Expect<").Append(same).Append("<T.").Append(name).Append(", Z.").Append(name).Append(">>\n");
        }

        return text.ToString();
    }
}
