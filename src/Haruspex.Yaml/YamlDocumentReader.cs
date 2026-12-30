using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Haruspex.Yaml;

/// <summary>
/// Reads one YAML document into JSON text, and nothing else: the one place haruspex reads YAML, for a service's OpenAPI document,
/// which a team may publish in YAML (docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md).
/// The JSON is what a JSON document of the same content would be, so whoever reads it reads one format.
/// </summary>
/// <remarks>
/// <para>A plain scalar is typed by YAML 1.2's core schema: <c>null</c>, <c>Null</c>, <c>NULL</c>, <c>~</c> and nothing are null;
/// <c>true</c> and <c>false</c> (or <c>True</c>, <c>TRUE</c>…) a boolean; a decimal, <c>0o</c> octal or <c>0x</c> hexadecimal integer
/// a number; a decimal with a fraction or an exponent a number; anything else a string. So <c>yes</c>, <c>on</c> and <c>no</c>,
/// which YAML 1.1 read as booleans, are strings, and <c>0123</c>, which YAML 1.1 read as octal, is 123. The core schema is the
/// rule because it is YAML 1.2's default: what any YAML 1.2 reader of the same document gives. A number is written as JSON writes
/// one, without a leading zero or a <c>+</c>. A quoted or block scalar is a string.</para>
/// <para>Refused, each naming what and where: a key twice in one mapping; a key that isn't a scalar; a tag other than the core
/// schema's (<c>!!str</c>, <c>!!int</c>, <c>!!float</c>, <c>!!bool</c>, <c>!!null</c>, <c>!!map</c>, <c>!!seq</c>); a stream of more
/// than one document, or of none; an alias to a node it is inside (a recursive one), or to no anchor; <c>.inf</c> and <c>.nan</c>,
/// which JSON can't write; a node inside more than <see cref="MostDeep"/> others; and aliases that write out to more than <see cref="MostNodes"/> nodes, or deeper than that.</para>
/// <para>Only YamlDotNet's parser is used, event by event: never its object mapping, which reflects, so a Native AOT build stays free of
/// warnings.</para>
/// </remarks>
public static partial class YamlDocumentReader
{
    /// <summary>How many nodes the JSON may hold, aliases written out, before the document is refused as too large.</summary>
    public const int MostNodes = 1_000_000;

    /// <summary>
    /// How deep the JSON's arrays and objects may go, aliases written out: what whoever reads a JSON document allows (<c>System.Text.Json</c>'s default), so that a document in YAML is refused where one in JSON is, and
    /// here, where its line can be named. It also ends the reading of a document far deeper before the stack does.
    /// </summary>
    public const int MostDeep = 64;

    private const string CoreTag = "tag:yaml.org,2002:";

    /// <summary>
    /// The JSON text of the one document <paramref name="yaml"/> holds; or why there is none, with the line and column.
    /// </summary>
    /// <param name="yaml">The document's bytes, UTF-8, with or without a byte order mark.</param>
    public static YamlReading Read(byte[] yaml)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        var start = yaml.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0;
        string text;
        try
        {
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(yaml, start, yaml.Length - start);
        }
        catch (DecoderFallbackException)
        {
            return new YamlReading(null, "it is not UTF-8 text");
        }

        using var reader = new StringReader(text);
        var scanner = new Scanner(reader);
        var parser = new Parser(scanner);
        try
        {
            parser.Consume<StreamStart>();
            if (!parser.TryConsume<DocumentStart>(out _))
                return new YamlReading(null, "it holds no document");
            var root = new Composer(parser).Node(1);
            parser.Consume<DocumentEnd>();
            if (parser.Accept<DocumentStart>(out var next))
                return new YamlReading(null, $"it holds more than one document: another starts at line {next.Start.Line}, and an OpenAPI document is one");
            parser.Consume<StreamEnd>();

            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false, SkipValidation = false }))
            {
                var written = 0;
                // Found once the text is parsed, at no one place, so the problem names none.
                if (Write(json, root, 1, ref written) is { } problem)
                    return new YamlReading(null, problem);
            }

            return new YamlReading(Encoding.UTF8.GetString(buffer.ToArray()), null);
        }
        catch (YamlException e)
        {
            // YamlDotNet marks an error at the start of the text with Mark.Empty, which is line 1, column 1, so it is named as that
            // (observed, YamlDotNet 18.1.0: each one seen starts there; YamlDocumentReaderTests). YamlDotNet's messages end in a full
            // stop, which a caller's sentence would double, so it is left off.
            return new YamlReading(null, $"{Place(e.Start)}: {e.Message.TrimEnd('.')}");
        }
        catch (ArgumentException e) when (e.ParamName is "highSurrogate" or "lowSurrogate")
        {
            // YamlDotNet's scanner joins the two escapes it finds together with char.ConvertToUtf32, which throws where they aren't
            // a pair (observed, YamlDotNet 18.1.0). It says no place, so the one the scanner had come to, inside the string, is named.
            return new YamlReading(null, $"{Place(scanner.CurrentPosition)}: a string escapes half of a UTF-16 surrogate pair alone, so it is not text");
        }
    }

    private static string Place(Mark at) => $"line {at.Line.ToString(CultureInfo.InvariantCulture)}, column {at.Column.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>Writes the node as JSON; or stops, and says why, once more than <see cref="MostNodes"/> are written, or one deeper than <see cref="MostDeep"/>, as an alias inside an alias makes one.</summary>
    private static string? Write(Utf8JsonWriter json, Node node, int depth, ref int written)
    {
        if (++written > MostNodes)
            return $"its aliases write out to more than {MostNodes.ToString(CultureInfo.InvariantCulture)} nodes";
        if (depth > MostDeep && node is not Scalar)
            return $"its aliases write out to arrays and objects more than {MostDeep.ToString(CultureInfo.InvariantCulture)} deep, and haruspex reads no more";
        switch (node)
        {
            case Scalar { Kind: ScalarKind.Null }:
                json.WriteNullValue();
                break;
            case Scalar { Kind: ScalarKind.Boolean } boolean:
                json.WriteBooleanValue(boolean.Json == "true");
                break;
            case Scalar { Kind: ScalarKind.Number } number:
                json.WriteRawValue(number.Json, skipInputValidation: false);
                break;
            case Scalar text:
                json.WriteStringValue(text.Json);
                break;
            case Sequence sequence:
                json.WriteStartArray();
                foreach (var item in sequence.Items)
                {
                    if (Write(json, item, depth + 1, ref written) is { } problem)
                        return problem;
                }

                json.WriteEndArray();
                break;
            case Mapping mapping:
                json.WriteStartObject();
                foreach (var (key, value) in mapping.Entries)
                {
                    json.WritePropertyName(key);
                    if (Write(json, value, depth + 1, ref written) is { } problem)
                        return problem;
                }

                json.WriteEndObject();
                break;
        }

        return null;
    }

    /// <summary>A plain scalar's kind and its JSON (a number's text, a boolean's <c>true</c> or <c>false</c>), by the core schema.</summary>
    internal static (ScalarKind Kind, string Json) Typed(string value, Mark at)
    {
        if (value is "" or "~" or "null" or "Null" or "NULL")
            return (ScalarKind.Null, "null");
        if (value is "true" or "True" or "TRUE")
            return (ScalarKind.Boolean, "true");
        if (value is "false" or "False" or "FALSE")
            return (ScalarKind.Boolean, "false");
        if (Decimal().IsMatch(value))
            return (ScalarKind.Number, Integer(value));
        if (Octal().IsMatch(value))
            return (ScalarKind.Number, Whole(value[2..], 8));
        if (Hexadecimal().IsMatch(value))
            return (ScalarKind.Number, BigInteger.Parse("0" + value[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
        if (Float().IsMatch(value))
            return (ScalarKind.Number, JsonNumber(value));
        if (Infinite().IsMatch(value) || value is ".nan" or ".NaN" or ".NAN")
            throw new YamlException(at, at, $"{value} is a number JSON can't write");
        return (ScalarKind.String, value);
    }

    /// <summary>A core schema decimal integer as JSON writes it: no <c>+</c> and no leading zero (<c>0123</c> is 123).</summary>
    private static string Integer(string value)
    {
        var text = value.TrimStart('+');
        var negative = text.StartsWith('-');
        var digits = (negative ? text[1..] : text).TrimStart('0');
        return (negative ? "-" : "") + (digits.Length == 0 ? "0" : digits);
    }

    private static string Whole(string digits, int radix)
    {
        var value = BigInteger.Zero;
        foreach (var digit in digits)
            value = (value * radix) + (digit - '0');
        return value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>A core schema float as JSON writes a number: no <c>+</c>, a digit before and after a point.</summary>
    private static string JsonNumber(string value)
    {
        var text = value.TrimStart('+');
        var negative = text.StartsWith('-');
        if (negative)
            text = text[1..];
        var exponent = text.IndexOfAny(['e', 'E']);
        var mantissa = exponent < 0 ? text : text[..exponent];
        var rest = exponent < 0 ? "" : text[exponent..];
        if (mantissa.StartsWith('.'))
            mantissa = "0" + mantissa;
        if (mantissa.EndsWith('.'))
            mantissa += "0";
        var integer = mantissa.Split('.')[0].TrimStart('0');
        mantissa = (integer.Length == 0 ? "0" : integer) + (mantissa.Contains('.', StringComparison.Ordinal) ? mantissa[mantissa.IndexOf('.', StringComparison.Ordinal)..] : "");
        return (negative ? "-" : "") + mantissa + rest;
    }

    [GeneratedRegex("^[-+]?[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Decimal();

    [GeneratedRegex("^0o[0-7]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Octal();

    [GeneratedRegex("^0x[0-9a-fA-F]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Hexadecimal();

    [GeneratedRegex(@"^[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Float();

    [GeneratedRegex(@"^[-+]?\.(inf|Inf|INF)$", RegexOptions.CultureInvariant)]
    private static partial Regex Infinite();

    /// <summary>Builds the document's nodes from the parser's events, each anchor's node kept for the aliases that name it.</summary>
    private sealed class Composer(IParser parser)
    {
        private readonly Dictionary<string, Node?> anchors = new(StringComparer.Ordinal);

        public Node Node(int depth)
        {
            if (parser.TryConsume<AnchorAlias>(out var alias))
            {
                return anchors.TryGetValue(alias.Value.Value, out var target)
                    ? target ?? throw new YamlException(alias.Start, alias.End, $"the alias *{alias.Value.Value} is inside the node its anchor names, so it would write out for ever")
                    : throw new YamlException(alias.Start, alias.End, $"the alias *{alias.Value.Value} names no anchor before it");
            }

            if (parser.TryConsume<YamlDotNet.Core.Events.Scalar>(out var scalar))
            {
                var node = ScalarNode(scalar);
                Anchor(scalar.Anchor, node);
                return node;
            }

            if (depth > MostDeep && parser.Current is { } inner)
                throw new YamlException(inner.Start, inner.End, $"arrays and objects go more than {MostDeep.ToString(CultureInfo.InvariantCulture)} deep here, and haruspex reads no more");

            if (parser.TryConsume<SequenceStart>(out var sequenceStart))
            {
                Tagged(sequenceStart.Tag, "seq", sequenceStart.Start);
                Open(sequenceStart.Anchor);
                var items = new List<Node>();
                while (!parser.TryConsume<SequenceEnd>(out _))
                    items.Add(Node(depth + 1));
                var node = new Sequence(items);
                Anchor(sequenceStart.Anchor, node);
                return node;
            }

            var mappingStart = parser.Consume<MappingStart>();
            Tagged(mappingStart.Tag, "map", mappingStart.Start);
            Open(mappingStart.Anchor);
            var entries = new List<(string, Node)>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            while (!parser.TryConsume<MappingEnd>(out _))
            {
                var at = parser.Current?.Start ?? mappingStart.Start;
                if (Node(depth + 1) is not Scalar key)
                    throw new YamlException(at, at, $"a key is a mapping or a sequence, which JSON's keys can't be");
                if (!keys.Add(key.Text))
                    throw new YamlException(at, at, $"the key \"{key.Text}\" is given twice in one mapping");
                entries.Add((key.Text, Node(depth + 1)));
            }

            var mapping = new Mapping(entries);
            Anchor(mappingStart.Anchor, mapping);
            return mapping;
        }

        private static Scalar ScalarNode(YamlDotNet.Core.Events.Scalar scalar)
        {
            var value = scalar.Value;
            if (!scalar.Tag.IsEmpty && scalar.Tag.Value != "!")
            {
                var tag = Tagged(scalar.Tag, null, scalar.Start);
                if (tag == "str")
                    return new Scalar(ScalarKind.String, value, value);
                var (kind, json) = Typed(value, scalar.Start);
                var wanted = tag switch { "null" => ScalarKind.Null, "bool" => ScalarKind.Boolean, "int" or "float" => ScalarKind.Number, _ => ScalarKind.String };
                if (kind != wanted || (tag == "int" && json.Contains('.', StringComparison.Ordinal)))
                    throw new YamlException(scalar.Start, scalar.End, $"\"{value}\" is not a value of its tag !!{tag}");
                return new Scalar(kind, json, value);
            }

            // A quoted, literal or folded scalar is a string, as is a plain one given the tag ! alone.
            if (scalar.Style != ScalarStyle.Plain || !scalar.Tag.IsEmpty)
                return new Scalar(ScalarKind.String, value, value);
            var (plainKind, plainJson) = Typed(value, scalar.Start);
            return new Scalar(plainKind, plainJson, value);
        }

        /// <summary>The core tag's name (<c>str</c>, <c>map</c>…), or null for none; any other tag is refused.</summary>
        private static string? Tagged(TagName tag, string? only, Mark at)
        {
            if (tag.IsEmpty || tag.Value == "!")
                return null;
            var name = tag.Value.StartsWith(CoreTag, StringComparison.Ordinal) ? tag.Value[CoreTag.Length..] : null;
            if (name is not ("str" or "int" or "float" or "bool" or "null" or "map" or "seq") || (only is not null && name != only) || (only is null && name is "map" or "seq"))
                throw new YamlException(at, at, $"the tag {tag.Value} is not one of YAML's core schema that fits here (!!str, !!int, !!float, !!bool, !!null on a scalar; !!map, !!seq)");
            return name;
        }

        /// <summary>Marks an anchor as being built, so that an alias to it inside the node is found to be recursive.</summary>
        private void Open(AnchorName anchor)
        {
            if (!anchor.IsEmpty)
                anchors[anchor.Value] = null;
        }

        private void Anchor(AnchorName anchor, Node node)
        {
            if (!anchor.IsEmpty)
                anchors[anchor.Value] = node;
        }
    }

    /// <summary>What a plain scalar is, by the core schema.</summary>
    internal enum ScalarKind
    {
        /// <summary>Null.</summary>
        Null,

        /// <summary>True or false.</summary>
        Boolean,

        /// <summary>A number, its JSON text in <see cref="Scalar.Json"/>.</summary>
        Number,

        /// <summary>A string.</summary>
        String,
    }

    /// <summary>A node of the document: a class, not a record, since it is never compared, and an alias is the same node again.</summary>
    private abstract class Node;

    /// <summary>A scalar: its kind, its JSON (a string's text), and its text as written, which a key is.</summary>
    private sealed class Scalar(ScalarKind kind, string json, string text) : Node
    {
        public ScalarKind Kind { get; } = kind;

        public string Json { get; } = json;

        public string Text { get; } = text;
    }

    private sealed class Sequence(List<Node> items) : Node
    {
        public List<Node> Items { get; } = items;
    }

    private sealed class Mapping(List<(string Key, Node Value)> entries) : Node
    {
        public List<(string Key, Node Value)> Entries { get; } = entries;
    }
}
