using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Haruspex.Ir;

/// <summary>
/// Whether a JSON value belongs to an IR type, as the IR claims it: a parameter's JSON content, declared or inferred, and the types
/// it reaches. It answers yes, no, or can't say, and says no only where the claim itself refuses the value, so a no is a fact about
/// the claim, never a guess. <c>check --baseline</c> uses it to prove that a value one document's content admits is one another's
/// refuses (<see cref="IrFit"/>). Why: docs/decisions/0185-a-baseline-s-json-content-is-judged-by-a-witness.md.
/// </summary>
/// <remarks>
/// <para>
/// A key or an item that is JSON <c>null</c> is judged by its place: a field, an array's items or a record's values each say
/// whether they may be null. An object's keys are compared by their exact names, as SQL Server's JSON paths compare them.
/// </para>
/// <para>
/// What it doesn't decide is can't say: a string format other than <c>date</c> and <c>uuid</c>; a <c>uuid</c> of the right
/// shape, since the generated schemas check more than the shape; a value set matched by a collation, by padding or as canonical,
/// unless the value is one of its items exactly; a length in bytes of a string past ASCII; a number written with an exponent, or
/// with a fraction of zeros at an integer format; a value of a type that isn't JSON content (<c>bytes</c>, <c>xml</c>, JSON text,
/// an import, an unknown).
/// </para>
/// </remarks>
public static partial class IrJsonValues
{
    /// <summary>A key's name: an object's keys are named; only a row's unnamed columns aren't, and they are never keys here.</summary>
    private static string Named(IrField field) => field.Name ?? throw new InvalidOperationException("an object's key has a name");

    /// <summary>Whether <paramref name="type"/>, read in <paramref name="document"/>, admits <paramref name="value"/>, which isn't JSON <c>null</c>.</summary>
    public static IrJsonAnswer Admits(JsonElement value, IrType type, IrDocument document)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(document);
        return Type(value, type, document);
    }

    /// <summary>Whether a value at a place that may or may not be null is admitted there.</summary>
    private static IrJsonAnswer Placed(JsonElement value, IrType type, bool nullable, IrDocument document) =>
        value.ValueKind == JsonValueKind.Null ? Answer(nullable) : Type(value, type, document);

    private static IrJsonAnswer Type(JsonElement value, IrType type, IrDocument document) => type switch
    {
        IrUnion union => Any(union.Variants.Select(v => Type(value, v, document))),
        IrRef reference => document.Types.TryGetValue(reference.Name, out var named) ? Object(value, named, document) : IrJsonAnswer.CantSay,
        IrAnyJson any => Answer(!any.ObjectOrArray || value.ValueKind is JsonValueKind.Object or JsonValueKind.Array),
        IrArray array => Array(value, array, document),
        IrRecord record => value.ValueKind != JsonValueKind.Object
            ? IrJsonAnswer.No
            : All(value.EnumerateObject().Select(p => Placed(p.Value, record.Values, record.ValuesNullable, document))),
        IrTuple tuple => value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != tuple.Items.Count
            ? IrJsonAnswer.No
            : All(value.EnumerateArray().Select((item, i) => Placed(item, tuple.Items[i].Type, tuple.Items[i].NullableBecause.Count > 0, document))),
        IrScalar scalar => Scalar(value, scalar),
        _ => IrJsonAnswer.CantSay,
    };

    private static IrJsonAnswer Object(JsonElement value, IrObjectType type, IrDocument document)
    {
        if (value.ValueKind != JsonValueKind.Object)
            return IrJsonAnswer.No;
        var keys = value.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
        var listed = type.Fields.Where(f => f.Name is not null).ToDictionary(Named, StringComparer.Ordinal);
        var answers = new List<IrJsonAnswer>();
        foreach (var field in listed.Values)
        {
            if (keys.TryGetValue(Named(field), out var held))
                answers.Add(Placed(held, field.Type, field.Nullable, document));
            else if (field.Presence == IrPresence.Always)
                return IrJsonAnswer.No;
        }

        if (!type.Open && keys.Keys.Any(k => !listed.ContainsKey(k)))
            return IrJsonAnswer.No;
        return All(answers);
    }

    private static IrJsonAnswer Array(JsonElement value, IrArray array, IrDocument document)
    {
        if (value.ValueKind != JsonValueKind.Array)
            return IrJsonAnswer.No;
        var count = value.GetArrayLength();
        if (count < (array.MinItems ?? 0) || (array.MaxItems is { } most && count > most))
            return IrJsonAnswer.No;
        return All(value.EnumerateArray().Select(item => Placed(item, array.Items, array.ItemsNullable, document)));
    }

    private static IrJsonAnswer Scalar(JsonElement value, IrScalar scalar)
    {
        var facets = scalar.Facets ?? new IrFacets();
        switch (scalar.Kind)
        {
            case IrScalarKind.String or IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime or IrScalarKind.Uuid:
                if (value.ValueKind != JsonValueKind.String)
                    return IrJsonAnswer.No;
                var text = value.GetString() ?? throw new InvalidOperationException("a JSON string is a string");
                return All([Format(text, scalar.Kind), Length(text, facets), Values(text, isString: true, facets.Values)]);
            case IrScalarKind.Number:
                if (value.ValueKind != JsonValueKind.Number)
                    return IrJsonAnswer.No;
                return Number(value.GetRawText(), scalar.Format, facets);
            case IrScalarKind.Boolean:
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return IrJsonAnswer.No;
                return Values(value.ValueKind == JsonValueKind.True ? "true" : "false", isString: false, facets.Values);
            case IrScalarKind.Bytes or IrScalarKind.Xml:
                return IrJsonAnswer.CantSay;
        }

        return IrJsonAnswer.CantSay;
    }

    /// <summary>A string kind's form: any string for <c>string</c>; a calendar date for <c>date</c>; can't say for a time or a GUID.</summary>
    private static IrJsonAnswer Format(string text, IrScalarKind kind) => kind switch
    {
        IrScalarKind.String => IrJsonAnswer.Yes,
        IrScalarKind.Date => Answer(DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)),
        IrScalarKind.Uuid => Uuid().IsMatch(text) ? IrJsonAnswer.CantSay : IrJsonAnswer.No,
        _ => IrJsonAnswer.CantSay,
    };

    private static IrJsonAnswer Length(string text, IrFacets facets)
    {
        var answers = new List<IrJsonAnswer>();
        if (facets.Length is { } length && Count(text, length.Unit) is { } count)
            answers.Add(Answer(length.IsFixed ? count == length.Value : count <= length.Value));
        else if (facets.Length is not null)
            answers.Add(IrJsonAnswer.CantSay);
        if (facets.MinLength is { } least && Count(text, least.Unit) is { } held)
            answers.Add(Answer(held >= least.Value));
        else if (facets.MinLength is not null)
            answers.Add(IrJsonAnswer.CantSay);
        return All(answers);
    }

    /// <summary>A string's length in a unit; in bytes only where every character is ASCII, a byte each in any encoding.</summary>
    private static int? Count(string text, IrLengthUnit unit) => unit switch
    {
        IrLengthUnit.Utf16 => text.Length,
        IrLengthUnit.CodePoints => text.EnumerateRunes().Count(),
        _ => text.All(char.IsAscii) ? text.Length : null,
    };

    private static IrJsonAnswer Number(string text, IrFormat? format, IrFacets facets)
    {
        if (text.Contains('e', StringComparison.OrdinalIgnoreCase))
            return IrJsonAnswer.CantSay;
        var point = text.IndexOf('.', StringComparison.Ordinal);
        var fraction = point < 0 ? "" : text[(point + 1)..];
        var whole = (point < 0 ? text : text[..point]).TrimStart('-').TrimStart('0');
        var answers = new List<IrJsonAnswer>();
        switch (format)
        {
            case IrFormat.Uint8 or IrFormat.Int16 or IrFormat.Int32 or IrFormat.Int64:
                if (fraction.Length > 0)
                    return fraction.All(c => c == '0') ? IrJsonAnswer.CantSay : IrJsonAnswer.No;
                var (least, most) = IrIntegers.Range(format.Value);
                answers.Add(Answer(IrNumbers.Compare(text, least) >= 0 && IrNumbers.Compare(text, most) <= 0));
                break;
            case IrFormat.Decimal when facets.Digits is { } digits:
                answers.Add(Answer(fraction.TrimEnd('0').Length <= digits.Scale && whole.Length <= digits.Precision - digits.Scale));
                break;
            case null or IrFormat.Float or IrFormat.Decimal:
                break;
            default:
                return IrJsonAnswer.CantSay;
        }

        // A whole number has a zero fractional part, so 1.0 is one, as JSON Schema's integer says (0.49).
        if (facets.Whole is not null)
            answers.Add(Answer(fraction.All(c => c == '0')));

        // A multiple of a step: the value divided by it is a whole number, exactly (0.49).
        if (facets.Step is { } step)
            answers.Add(Answer(IrNumbers.IsMultipleOf(text, step.Value)));
        if (facets.Min is { } min)
            answers.Add(Answer(IrNumbers.Compare(text, min.Value) is var low && (low > 0 || (low == 0 && min.Inclusive))));
        if (facets.Max is { } max)
            answers.Add(Answer(IrNumbers.Compare(text, max.Value) is var high && (high < 0 || (high == 0 && max.Inclusive))));
        answers.Add(Values(text, isString: false, facets.Values));
        return All(answers);
    }

    /// <summary>A value set: one of its items, matched exactly; matched otherwise, yes for an item it is exactly and can't say for any other.</summary>
    private static IrJsonAnswer Values(string text, bool isString, IrValueSet? values)
    {
        if (values is null)
            return IrJsonAnswer.Yes;
        var listed = values.Items.Any(i => i.IsString == isString && (isString ? i.Text == text : IrNumbers.Compare(i.Text, text) == 0));
        return listed ? IrJsonAnswer.Yes : values.Match == IrValueMatch.Exact ? IrJsonAnswer.No : IrJsonAnswer.CantSay;
    }

    private static IrJsonAnswer Answer(bool admitted) => admitted ? IrJsonAnswer.Yes : IrJsonAnswer.No;

    /// <summary>All of several answers: no if any is, else can't say if any is, else yes.</summary>
    private static IrJsonAnswer All(IEnumerable<IrJsonAnswer> answers)
    {
        var result = IrJsonAnswer.Yes;
        foreach (var answer in answers)
        {
            if (answer == IrJsonAnswer.No)
                return IrJsonAnswer.No;
            if (answer == IrJsonAnswer.CantSay)
                result = IrJsonAnswer.CantSay;
        }

        return result;
    }

    /// <summary>Any of several answers: yes if any is, else can't say if any is, else no.</summary>
    private static IrJsonAnswer Any(IEnumerable<IrJsonAnswer> answers)
    {
        var result = IrJsonAnswer.No;
        foreach (var answer in answers)
        {
            if (answer == IrJsonAnswer.Yes)
                return IrJsonAnswer.Yes;
            if (answer == IrJsonAnswer.CantSay)
                result = IrJsonAnswer.CantSay;
        }

        return result;
    }

    [GeneratedRegex("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$", RegexOptions.CultureInvariant)]
    private static partial Regex Uuid();
}
