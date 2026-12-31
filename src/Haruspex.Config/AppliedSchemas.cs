namespace Haruspex.Config;

/// <summary>
/// Which schemas may apply to a value, a key of it or an item of it, so that any of them may say the key is only read or only written
/// (<see cref="Mark"/>). Shared by a service's schemas, whose places are pointers, and a declaration's.
/// </summary>
/// <param name="into">The place of a schema, given the place of the one that holds it and the steps from that to it.</param>
/// <param name="refer">What a <c>$ref</c>, or a keyword like it, applies; null for nothing.</param>
/// <param name="way">How a schema's file was reached, as text: a reference in the same schema may mean another schema by another way (<see cref="SchemaWay"/>).</param>
/// <param name="check">Refuses a schema that can't be asked, by throwing.</param>
internal sealed class AppliedSchemas<TPlace>(
    Func<TPlace, string[], JsonObjectValue, TPlace> into, Func<Applied<TPlace>, JsonMember, Applied<TPlace>?> refer, Func<TPlace, string> way, Action<Applied<TPlace>>? check = null)
{
    /// <summary>
    /// How many ways to one schema are followed. A file that gives itself a relative address and is reached again from itself has another each time, without
    /// end, so past this the schema counts as <see cref="Unknown"/>.
    /// </summary>
    private const int MostWays = 8;

    /// <summary>A schema that can't be read, which may say anything: that the value, or any key or item in it, is only read or only written.</summary>
    public static readonly JsonObjectValue Unknown = new(
        [new JsonMember("readOnly", new JsonOtherValue(System.Text.Json.JsonTokenType.True, "true", 0, 0), 0, 0), new JsonMember("writeOnly", new JsonOtherValue(System.Text.Json.JsonTokenType.True, "true", 0, 0), 0, 0)], 0, 0);

    /// <summary>Whether any schema that applies to a value, <paramref name="schemas"/> or one they apply in turn, has one of <paramref name="marks"/>.</summary>
    public bool Marked(IEnumerable<Applied<TPlace>> schemas, KeyMarks marks) =>
        marks != KeyMarks.None && Applying(schemas).Any(a => a.Schema.Members.Any(m => (marks & Mark(m)) != 0));

    /// <summary>What a keyword says of the key whose schema has it.</summary>
    private static KeyMarks Mark(JsonMember member) => member switch
    {
        { Name: "readOnly", Value: JsonOtherValue { Kind: System.Text.Json.JsonTokenType.True } } => KeyMarks.ReadOnly,
        { Name: "writeOnly", Value: JsonOtherValue { Kind: System.Text.Json.JsonTokenType.True } } => KeyMarks.WriteOnly,
        _ => KeyMarks.None,
    };

    /// <summary>
    /// <paramref name="schemas"/> and every schema they apply, or may apply, to the same value: what a <c>$ref</c> names, each
    /// branch, and each schema that applies where a condition holds, whichever holds. A keyword of any draft counts, whichever the schema is read by, since
    /// one more schema only lets more keys be left out. <c>not</c> applies none, since what it holds is what the value isn't.
    /// </summary>
    public List<Applied<TPlace>> Applying(IEnumerable<Applied<TPlace>> schemas)
    {
        var all = new List<Applied<TPlace>>();
        var seen = new Dictionary<JsonObjectValue, HashSet<string>>(ReferenceEqualityComparer.Instance);
        var next = new Stack<Applied<TPlace>>(schemas.Reverse());
        while (next.TryPop(out var applied))
        {
            if (!seen.TryGetValue(applied.Schema, out var ways))
                seen[applied.Schema] = ways = new HashSet<string>(StringComparer.Ordinal);
            if (!ways.Add(way(applied.Place)))
                continue;
            if (ways.Count > MostWays)
            {
                all.Add(applied with { Schema = Unknown });
                continue;
            }

            all.Add(applied);
            check?.Invoke(applied);
            foreach (var member in applied.Schema.Members)
            {
                switch (member)
                {
                    case { Name: "$ref" or "$dynamicRef" or "$recursiveRef" }:
                        if (refer(applied, member) is { } named)
                            next.Push(named);
                        break;
                    case { Name: "allOf" or "anyOf" or "oneOf", Value: JsonArrayValue branches }:
                        foreach (var branch in Listed(branches, applied.Place, member.Name))
                            next.Push(branch);
                        break;
                    case { Name: "if" or "then" or "else", Value: JsonObjectValue conditional }:
                        next.Push(In(conditional, applied.Place, member.Name));
                        break;
                    case { Name: "dependentSchemas" or "dependencies", Value: JsonObjectValue dependent }:
                        foreach (var each in Named(dependent, applied.Place, member.Name))
                            next.Push(each);
                        break;
                }
            }
        }

        return all;
    }

    /// <summary>
    /// The schemas <paramref name="applying"/> gives the key <paramref name="name"/>. A pattern isn't matched with the name, since haruspex doesn't read
    /// ECMA-262's patterns, so each may be of any key.
    /// </summary>
    public List<Applied<TPlace>> OfKey(List<Applied<TPlace>> applying, string name)
    {
        var found = new List<Applied<TPlace>>();
        foreach (var applied in applying)
        {
            var listed = false;
            foreach (var member in applied.Schema.Members)
            {
                if (member is not { Name: "properties", Value: JsonObjectValue properties })
                    continue;
                listed |= properties.Members.Any(p => p.Name == name);
                if (properties.Members.FirstOrDefault(p => p.Name == name)?.Value is JsonObjectValue property)
                    found.Add(In(property, applied.Place, member.Name, name));
            }

            found.AddRange(Patterned(applied, unlisted: !listed));
        }

        return found;
    }

    /// <summary>The schemas <paramref name="applying"/> may give a key that <paramref name="of"/>, one of them, doesn't list.</summary>
    public List<Applied<TPlace>> OfAnyKey(List<Applied<TPlace>> applying, JsonObjectValue of)
    {
        var found = new List<Applied<TPlace>>();
        foreach (var applied in applying)
        {
            if (!ReferenceEquals(applied.Schema, of) && applied.Schema.Members.FirstOrDefault(m => m.Name == "properties")?.Value is JsonObjectValue properties)
                found.AddRange(Named(properties, applied.Place, "properties"));
            found.AddRange(Patterned(applied, unlisted: true));
        }

        return found;
    }

    /// <summary>The schemas <paramref name="applying"/> may give an item of an array, whichever it is.</summary>
    public List<Applied<TPlace>> OfItems(List<Applied<TPlace>> applying)
    {
        var found = new List<Applied<TPlace>>();
        foreach (var applied in applying)
        {
            if (ReferenceEquals(applied.Schema, Unknown))
                found.Add(applied);
            foreach (var member in applied.Schema.Members)
            {
                if (member is { Name: "items" or "additionalItems" or "contains" or "unevaluatedItems", Value: JsonObjectValue items })
                    found.Add(In(items, applied.Place, member.Name));
                else if (member is { Name: "prefixItems" or "items", Value: JsonArrayValue first })
                    found.AddRange(Listed(first, applied.Place, member.Name));
            }
        }

        return found;
    }

    /// <summary>The schemas a keyword lists.</summary>
    public IEnumerable<Applied<TPlace>> Listed(JsonArrayValue schemas, TPlace place, string keyword) =>
        schemas.Items.SelectMany((s, i) => s is JsonObjectValue schema ? new[] { In(schema, place, keyword, i.ToString(System.Globalization.CultureInfo.InvariantCulture)) } : []);

    /// <summary><paramref name="schemas"/> without <paramref name="value"/>, the one they are beside.</summary>
    public static List<Applied<TPlace>> Others(List<Applied<TPlace>> schemas, JsonValue value) => [.. schemas.Where(s => !ReferenceEquals(s.Schema, value))];

    /// <summary>What a schema says beside its keyword <paramref name="keyword"/>, which applies to what that keyword's schemas do.</summary>
    public static Applied<TPlace> Without(JsonObjectValue schema, string keyword, TPlace place) =>
        new(schema with { Members = [.. schema.Members.Where(m => m.Name != keyword)] }, place);

    /// <summary>The schemas an object schema may give a key by a pattern and, where it doesn't list the key, those for the rest.</summary>
    private IEnumerable<Applied<TPlace>> Patterned(Applied<TPlace> applied, bool unlisted)
    {
        if (ReferenceEquals(applied.Schema, Unknown))
            yield return applied;
        foreach (var member in applied.Schema.Members)
        {
            if (member is { Name: "patternProperties", Value: JsonObjectValue patterns })
            {
                foreach (var pattern in Named(patterns, applied.Place, member.Name))
                    yield return pattern;
            }
            else if (unlisted && member is { Name: "additionalProperties" or "unevaluatedProperties", Value: JsonObjectValue rest })
            {
                yield return In(rest, applied.Place, member.Name);
            }
        }
    }

    private IEnumerable<Applied<TPlace>> Named(JsonObjectValue schemas, TPlace place, string keyword) =>
        schemas.Members.Where(m => m.Value is JsonObjectValue).Select(m => In((JsonObjectValue)m.Value, place, keyword, m.Name));

    private Applied<TPlace> In(JsonObjectValue schema, TPlace place, params string[] steps) => new(schema, into(place, steps, schema));
}
