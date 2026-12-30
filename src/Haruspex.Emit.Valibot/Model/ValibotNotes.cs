using Haruspex.Collections;

namespace Haruspex.Emit.Valibot.Model;

/// <summary>The notes an expression carries for its reader, gathered from every <see cref="ValibotExpression.Noted"/> inside it.</summary>
internal static class ValibotNotes
{
    /// <summary>
    /// The notes of <paramref name="expression"/>, in order: a note before the notes of what it is about, and the notes of an
    /// expression's parts in order, each once, so a tuple of two strings of the same type says its note once.
    /// </summary>
    public static IReadOnlyList<ValibotNote> Of(ValibotExpression expression) => [.. All(expression).Distinct()];

    private static IEnumerable<ValibotNote> All(ValibotExpression expression) => expression switch
    {
        ValibotExpression.Noted noted => [noted.Note, .. All(noted.Expression)],
        _ => Parts(expression).SelectMany(All),
    };

    private static EquatableArray<ValibotExpression> Parts(ValibotExpression expression) => expression switch
    {
        ValibotExpression.Call call => [.. call.Arguments],
        ValibotExpression.Pipe pipe => [pipe.Schema, .. pipe.Steps],
        ValibotExpression.Union union => union.Variants,
        ValibotExpression.PlainRecord record => [record.Values],
        ValibotExpression.JsonText text => [text.Content],
        ValibotExpression.JsonSent sent => [sent.Content, sent.Fits],
        ValibotExpression.ArrayLiteral array => array.Items,

        // An object schema's properties each carry their own notes, written above the property.
        ValibotExpression.ObjectSchema => [],
        ValibotExpression.Name or ValibotExpression.Lazy or ValibotExpression.LazyEntry or ValibotExpression.Number or ValibotExpression.Text or ValibotExpression.PaddedValues
            or ValibotExpression.Canonical or ValibotExpression.BigIntLiteral or ValibotExpression.Pattern or ValibotExpression.TextRange or ValibotExpression.InstantInRange
            or ValibotExpression.CodePoints or ValibotExpression.IntegerTextRange or ValibotExpression.MultipleOfStep or ValibotExpression.TextAtMost or ValibotExpression.Boolean or ValibotExpression.JsonTypeKeeps
            or ValibotExpression.JsonTypeChange or ValibotExpression.JsonTypeRefusesNothing or ValibotExpression.JsonTypeRefusal => [],
        _ => throw new ArgumentOutOfRangeException(nameof(expression), expression, "An expression outside the model's closed set."),
    };
}
