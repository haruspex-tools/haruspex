namespace Haruspex.Emit.Valibot.Model;

/// <summary>
/// An expression and every expression inside it, object schemas' properties included: what a module split into files asks of a
/// declaration, to know which bindings and helpers its file must import or define.
/// </summary>
internal static class ValibotParts
{
    /// <summary><paramref name="expression"/> and every expression inside it, at any depth.</summary>
    public static IEnumerable<ValibotExpression> Within(ValibotExpression expression) => Parts(expression).SelectMany(Within).Prepend(expression);

    /// <summary>The bindings <paramref name="expression"/> names: schemas declared in the module, or imported, and the module's schema of any JSON value (<see cref="ValibotModule.JsonValue"/>). An object's spread is named too.</summary>
    public static IEnumerable<string> Names(ValibotExpression expression) =>
        Within(expression).SelectMany(e => e switch
        {
            ValibotExpression.Name name => [name.Path],
            ValibotExpression.ObjectSchema { Spread: { } spread } => [spread],
            _ => Array.Empty<string>(),
        });

    private static IEnumerable<ValibotExpression> Parts(ValibotExpression expression) => expression switch
    {
        ValibotExpression.Call call => call.Arguments,
        ValibotExpression.Pipe pipe => [pipe.Schema, .. pipe.Steps],
        ValibotExpression.Union union => union.Variants,
        ValibotExpression.ObjectSchema obj => obj.Properties.Select(p => p.Value),
        ValibotExpression.Lazy lazy => [lazy.Target],
        ValibotExpression.LazyEntry entry => [entry.Schema],
        ValibotExpression.JsonObject obj => [obj.Values],
        ValibotExpression.PlainRecord record => [record.Values],
        ValibotExpression.JsonText text => [text.Content],
        ValibotExpression.JsonSent sent => [sent.Content, sent.Fits],
        ValibotExpression.Noted noted => [noted.Expression],
        ValibotExpression.ArrayLiteral array => array.Items,
        ValibotExpression.Name or ValibotExpression.Number or ValibotExpression.Text or ValibotExpression.PaddedValues or ValibotExpression.Canonical
            or ValibotExpression.BigIntLiteral or ValibotExpression.Pattern or ValibotExpression.TextRange or ValibotExpression.CodePoints
            or ValibotExpression.IntegerTextRange or ValibotExpression.MultipleOfStep or ValibotExpression.TextAtMost or ValibotExpression.Boolean or ValibotExpression.JsonTypeKeeps or ValibotExpression.JsonTypeChange or ValibotExpression.JsonTypeRefusesNothing or ValibotExpression.JsonTypeRefusal => [],
    };
}
