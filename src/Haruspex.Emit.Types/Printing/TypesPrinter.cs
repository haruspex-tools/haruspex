using System.Text;
using Haruspex.Emit.Types.Model;
using Haruspex.Emit.TypeScript;
using Haruspex.Emit.TypeScript.Printing;

namespace Haruspex.Emit.Types.Printing;

/// <summary>
/// Writes a <see cref="TypesModule"/> as TypeScript: the only stage of the emitter that knows its syntax. It decides nothing
/// about what the module says. The layout is fixed, as every module haruspex writes is.
/// </summary>
/// <remarks>
/// An object is an <c>interface</c> and anything else a <c>type</c>, which is what typescript-eslint's
/// <c>consistent-type-definitions</c> asks for (decision 0062). To the compiler the two are the same type, but for one thing: an
/// interface isn't assignable to a type with an index signature, such as <c>Record&lt;string, unknown&gt;</c>, and the type Zod
/// infers is.
/// </remarks>
internal static class TypesPrinter
{
    /// <summary>The module as text.</summary>
    public static string Print(TypesModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        var output = new StringBuilder();
        foreach (var line in module.Header.SelectMany(TypeScriptText.Wrapped))
            output.Append(line.Length == 0 ? "//" : "// " + TypeScriptText.Comment(line)).Append('\n');
        foreach (var import in module.Imports)
            output.Append("import type { ").Append(string.Join(", ", import.Names)).Append(" } from ").Append(TypeScriptText.SingleQuoted(import.From)).Append('\n');

        var types = new Writer(module.Bound, module.JsonValue);
        if (module.UsesJsonValue)
        {
            // An index signature, since a recursive alias can't name Record of itself (TS2456).
            var name = module.JsonValue;
            output.Append("\n/** Any JSON value, as JSON.parse gives it. */\n")
                .Append("type ").Append(name).Append(" = string | number | boolean | null | ").Append(name).Append("[] | { [key: string]: ").Append(name).Append(" }\n");
        }

        foreach (var declaration in module.Declarations)
        {
            output.Append('\n').Append(TypeScriptText.Documentation(
                [
                    .. TypeScriptText.DescriptionLines(declaration.Description),
                    .. declaration.Summary is { } summary ? [summary] : Array.Empty<string>(),
                    .. declaration.Type.Notes(),
                    .. declaration.Explanation,
                ],
                "",
                declaration.Internal ? TypeScriptText.InternalTag : null));
            output.Append(declaration.Exported || declaration.Internal ? "export " : "");
            if (declaration.Type.Bare is TypeExpression.ObjectOf { Properties.Count: > 0 } obj)
                Interface(output, declaration.Name, obj, types);
            else
                output.Append("type ").Append(declaration.Name).Append(" = ").Append(types.Type(declaration.Type)).Append('\n');
        }

        return output.ToString();
    }

    /// <summary>A type on one line, for a sentence about it: a global type is its plain name there, and any JSON value <c>JsonValue</c>.</summary>
    public static string Inline(TypeExpression type) => new Writer(new HashSet<string>(StringComparer.Ordinal), TypesModule.JsonValueName).Type(type);

    /// <summary>A shape as text, its notes and descriptions with it, which its name is made from.</summary>
    public static string Text(TypeExpression.ObjectOf shape)
    {
        var output = new StringBuilder();
        Interface(output, "", shape, new Writer(new HashSet<string>(StringComparer.Ordinal), TypesModule.JsonValueName));
        return output.ToString();
    }

    /// <summary>An interface, a property to a line, each with its comment above it, so that an editor shows them together.</summary>
    private static void Interface(StringBuilder output, string name, TypeExpression.ObjectOf obj, Writer types)
    {
        output.Append("interface ").Append(name).Append(" {\n");
        foreach (var property in obj.Properties)
        {
            output.Append(TypeScriptText.Documentation([.. TypeScriptText.DescriptionLines(property.Description), .. property.Type.Notes(), .. property.Explanation], "  "))
                .Append("  ").Append(types.Property(property)).Append('\n');
        }

        if (obj.Open)
            output.Append("  [key: string]: unknown\n");
        output.Append("}\n");
    }

    /// <summary>Types as text, in a module that binds <paramref name="bound"/>.</summary>
    /// <param name="bound">The names the module binds, any of which would take a global type's place.</param>
    /// <param name="jsonValue">The name the type of any JSON value is declared under.</param>
    private sealed class Writer(IReadOnlySet<string> bound, string jsonValue)
    {
        public string Type(TypeExpression type) => type switch
        {
            TypeExpression.Keyword keyword => keyword.Name,
            TypeExpression.Reference reference => reference.Name,
            TypeExpression.Member member => Type(member.Object) + "[" + TypeScriptText.DoubleQuoted(member.Key) + "]",
            TypeExpression.JsonValue => jsonValue,
            TypeExpression.Text text => TypeScriptText.DoubleQuoted(text.Value),
            TypeExpression.Number number => JavaScriptNumbers.Literal(number.Value),
            TypeExpression.Global global => Global(global.Type) + (global.Arguments.Count == 0 ? "" : "<" + string.Join(", ", global.Arguments.Select(Type)) + ">"),
            TypeExpression.ArrayOf array => array.Items.Bare is TypeExpression.Union ? "(" + Type(array.Items) + ")[]" : Type(array.Items) + "[]",
            TypeExpression.TupleOf tuple => "[" + string.Join(", ", tuple.Items.Select(Type)) + "]",
            TypeExpression.Union union => string.Join(" | ", union.Variants.Select(Type)),
            TypeExpression.Noted noted => Type(noted.Type),

            // Zod infers Record<string, never> for an object with no keys, and the linter refuses {} and an empty interface.
            TypeExpression.ObjectOf { Properties.Count: 0 } empty => Global(GlobalType.Record) + "<string, " + (empty.Open ? "unknown" : "never") + ">",
            TypeExpression.ObjectOf obj => "{ " + string.Join("; ", [.. obj.Properties.Select(Property), .. obj.Open ? ["[key: string]: unknown"] : Array.Empty<string>()]) + " }",
        };

        /// <summary><c>key: T</c>, or <c>key?: T | undefined</c>.</summary>
        public string Property(TypeProperty property)
        {
            var type = Type(property.Type);
            var holdsUndefined = property.Type.Bare is TypeExpression.Keyword { Name: "undefined" or "unknown" };
            return TypeScriptText.Key(property.Key) + (property.Optional ? "?: " + type + (holdsUndefined ? "" : " | undefined") : ": " + type);
        }

        private string Global(GlobalType type)
        {
            var name = type.ToString();
            return bound.Contains(name) ? "globalThis." + name : name;
        }
    }
}
