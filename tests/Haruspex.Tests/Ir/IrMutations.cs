using System.Collections;
using System.Globalization;
using System.Reflection;
using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// Copies of a document that each differ from it in one property of one record, so that a test can ask what a comparison makes of
/// that property alone. Each occurrence of each property is given every other value its type suggests: a flag turned, a number one
/// more and one less, text with a letter more, each other member of an enumeration, a list with an item gone or its order turned, a map with
/// an entry gone, nothing where it may be null, and every value the property has elsewhere in the document.
/// </summary>
internal static class IrMutations
{
    /// <summary>Every property a record of the format is built from: the ones that can be set, which the derived ones follow from.</summary>
    public static IReadOnlyList<PropertyInfo> Properties { get; } =
    [
        .. typeof(IrDocument).Assembly.GetExportedTypes()
            .Where(IsRecord)
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(p => p.SetMethod is not null)),
    ];

    /// <summary>Each copy of <paramref name="document"/>, with the property it differs in after each property that holds it, the document's first.</summary>
    public static IEnumerable<(PropertyInfo[] Path, IrDocument Document)> Of(IrDocument document)
    {
        var seen = Properties.ToDictionary(p => p, _ => new HashSet<object?>());
        Collect(document, seen);
        return Records(document, seen).Select(m => (m.Path, (IrDocument)m.Copy));
    }

    /// <summary>Whether <paramref name="type"/> is a record of the format's. A place in a path, and what can be done about a value, are ones only to an operation.</summary>
    private static bool IsRecord(Type type) =>
        type.IsVisible && !type.IsAbstract && type.Assembly == typeof(IrDocument).Assembly && type.GetMethod("<Clone>$") is not null && !type.IsSubclassOf(typeof(IrPathSegment))
        && type != typeof(IrWayOut) && type != typeof(IrConfigEntry);

    private static void Collect(object? value, Dictionary<PropertyInfo, HashSet<object?>> seen)
    {
        switch (value)
        {
            case null or string:
                return;
            case IDictionary or IEnumerable:
                foreach (var item in (IEnumerable)value)
                    Collect(Entry(item) is { } entry ? entry.Value : item, seen);
                return;
            case { } record when IsRecord(record.GetType()):
                foreach (var property in Settable(record))
                {
                    var held = property.GetValue(record);
                    seen[property].Add(held);
                    Collect(held, seen);
                }

                return;
        }
    }

    private static IEnumerable<PropertyInfo> Settable(object record) => Properties.Where(p => p.DeclaringType!.IsInstanceOfType(record));

    /// <summary>The copies of a record, each with one property changed, its own or one of a record inside it.</summary>
    private static IEnumerable<(PropertyInfo[] Path, object Copy)> Records(object record, Dictionary<PropertyInfo, HashSet<object?>> seen)
    {
        foreach (var property in Settable(record))
        {
            var held = property.GetValue(record);
            var others = Others(property, held).Concat(seen[property]).Where(v => !Equals(v, held)).Distinct();
            foreach (var other in others)
            {
                if (With(record, property, other) is { } copy)
                    yield return ([property], copy);
            }

            foreach (var (inner, changed) in Inside(held, property.PropertyType, seen))
            {
                if (With(record, property, changed) is { } copy)
                    yield return ([property, .. inner], copy);
            }
        }
    }

    /// <summary>The copies of what a property holds, each with one record inside it changed.</summary>
    private static IEnumerable<(PropertyInfo[] Path, object Copy)> Inside(object? held, Type type, Dictionary<PropertyInfo, HashSet<object?>> seen)
    {
        switch (held)
        {
            case null or string:
                yield break;
            case IEnumerable many:
                var items = many.Cast<object>().ToList();
                for (var i = 0; i < items.Count; i++)
                {
                    var entry = Entry(items[i]);
                    var value = entry?.Value ?? items[i];
                    if (!IsRecord(value.GetType()))
                        yield break;
                    foreach (var (path, copy) in Records(value, seen))
                    {
                        var changed = items.ToList();
                        changed[i] = entry is { Key: var key } ? Pair(items[i].GetType(), key, copy) : copy;
                        yield return (path, Rebuilt(type, changed));
                    }
                }

                yield break;
            default:
                if (IsRecord(held.GetType()))
                {
                    foreach (var changed in Records(held, seen))
                        yield return changed;
                }

                yield break;
        }
    }

    /// <summary>The other values a property's type suggests.</summary>
    private static IEnumerable<object?> Others(PropertyInfo property, object? held)
    {
        if (new NullabilityInfoContext().Create(property).WriteState == NullabilityState.Nullable)
            yield return null;

        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        if (type.IsEnum)
        {
            foreach (var member in Enum.GetValues(type))
                yield return member;
        }

        switch (held)
        {
            case bool flag:
                yield return !flag;
                break;
            case null when type == typeof(bool):
                yield return true;
                break;
            case int number:
                yield return number + 1;
                yield return number - 1;
                break;
            case null when type == typeof(int):
                yield return 1;
                break;
            case string text when decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount):
                yield return (amount + 1).ToString(CultureInfo.InvariantCulture);
                yield return (amount - 1).ToString(CultureInfo.InvariantCulture);
                break;
            case string text:
                yield return text + "x";
                break;
            case null when type == typeof(string):
                yield return "x";
                break;
            case IEnumerable many:
                var items = many.Cast<object>().ToList();
                if (items.Count > 0)
                    yield return Rebuilt(property.PropertyType, items[1..]);
                if (items.Count > 1)
                    yield return Rebuilt(property.PropertyType, [.. Enumerable.Reverse(items)]);
                break;
        }
    }

    /// <summary>The record with one property changed, or null where the record refuses the value.</summary>
    private static object? With(object record, PropertyInfo property, object? value)
    {
        var copy = record.GetType().GetMethod("<Clone>$")!.Invoke(record, null)!;
        try
        {
            property.SetValue(copy, value);
            return copy;
        }
        catch (TargetInvocationException e) when (e.InnerException is ArgumentException)
        {
            return null;
        }
    }

    private static (object Key, object Value)? Entry(object item) =>
        item.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)
            ? (type.GetProperty("Key")!.GetValue(item)!, type.GetProperty("Value")!.GetValue(item)!)
            : null;

    private static object Pair(Type type, object key, object value) => Activator.CreateInstance(type, key, value)!;

    /// <summary>A list or a map of the property's own type that holds <paramref name="items"/>.</summary>
    private static object Rebuilt(Type type, List<object> items)
    {
        var parts = type.GetGenericArguments();
        var name = parts.Length == 2 ? nameof(Map) : nameof(List);
        return typeof(IrMutations).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(parts).Invoke(null, [items])!;
    }

    private static EquatableArray<T> List<T>(List<object> items) => [.. items.Cast<T>()];

    private static EquatableMap<TKey, TValue> Map<TKey, TValue>(List<object> items)
        where TKey : notnull => items.Cast<KeyValuePair<TKey, TValue>>().ToEquatableMap(i => i.Key, i => i.Value);
}
