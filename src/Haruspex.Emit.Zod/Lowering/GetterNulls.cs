using Haruspex.Emit.Zod.Model;

namespace Haruspex.Emit.Zod.Lowering;

/// <summary>
/// Writes a null in a getter's schema so that TypeScript can infer the getter's type.
/// </summary>
/// <remarks>
/// A recursive type's reference to itself is in a getter, whose type TypeScript infers from what it returns. It can while the
/// reference is an argument as it is, <c>z.array(NodeSchema)</c>, or a method is called on the whole value,
/// <c>z.array(NodeSchema).nullable()</c>. It can't where <c>.nullable()</c> is called on it inside an argument: to check
/// <c>z.array(NodeSchema.nullable())</c> it needs the type it is inferring (TS7023). Every other method the emitter writes there compiles, and so
/// does <c>z.union([NodeSchema, z.null()])</c>, which takes and gives the same values, while <c>z.nullable(NodeSchema)</c> doesn't. Observed with
/// TypeScript 7.0.2 and Zod 4.6.7; the <c>trees</c> fixture has each place, which <c>EmitCheckTests</c> compiles.
/// </remarks>
internal static class GetterNulls
{
    /// <summary><paramref name="schema"/>, the whole of what a getter returns, with each null inside an argument that reaches the type's cycle written as a union's variant.</summary>
    /// <param name="schema">What the getter returns.</param>
    /// <param name="cycle">The bindings of the schemas on the type's own cycle.</param>
    public static ZodExpression Of(ZodExpression schema, IReadOnlySet<string> cycle) => Written(schema, cycle, inArgument: false);

    private static ZodExpression Written(ZodExpression expression, IReadOnlySet<string> cycle, bool inArgument)
    {
        return expression switch
        {
            ZodExpression.Call { Method: "nullable" } call when inArgument && ZodParts.Names(call.Target).Any(cycle.Contains) => WithNull(In(call.Target)),
            ZodExpression.Call call => call with { Target = In(call.Target), Arguments = [.. call.Arguments.Select(Argument)] },
            ZodExpression.Union union => union with { Variants = [.. union.Variants.Select(Argument)] },
            ZodExpression.ArrayLiteral array => array with { Items = [.. array.Items.Select(In)] },

            // A property of .extend({…}) is inferred alone, as the getter's own value is.
            ZodExpression.ObjectLiteral obj => obj with { Properties = [.. obj.Properties.Select(p => p with { Value = Written(p.Value, cycle, inArgument: false) })] },
            ZodExpression.Noted noted => noted with { Expression = In(noted.Expression) },

            // JSON text's content is in a function with a type of its own, and nothing else a result's type is written with holds a schema.
            _ => expression,
        };

        ZodExpression In(ZodExpression part) => Written(part, cycle, inArgument);
        ZodExpression Argument(ZodExpression part) => Written(part, cycle, inArgument: true);
    }

    private static ZodExpression.Union WithNull(ZodExpression schema)
    {
        var none = new ZodExpression.Call(new ZodExpression.Name(ZodModule.ZodName), "null", []);
        return schema is ZodExpression.Union union ? union with { Variants = [.. union.Variants, none] } : new([schema, none]);
    }
}
