using System.Globalization;
using System.Numerics;
using System.Text;

namespace Haruspex.TestSupport;

/// <summary>
/// JSON texts weighted to the edges of what SQL Server's <c>json</c> type takes: each limit with its nearest neighbours
/// (<see cref="Edges"/>) and random ones from a seed (<see cref="Random"/>). The server's verdict on each is observed at compatibility
/// levels 160 and 170 for a parameter and a table type's column (<c>JsonTextObservationTests</c>), and the generated check's is held
/// to it. Why: docs/decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md.
/// </summary>
internal static class JsonTexts
{
    /// <summary>A text, the error the server refuses it with or null where it takes it, and whether the check lets a refused one through.</summary>
    public sealed record Edge(string Name, string Text, int? Refused = null, bool LetThrough = false);

    private const char High = '\uD800';
    private const char OtherHigh = '\uD801';
    private const char Low = '\uDC00';
    private const char ByteOrderMark = (char)0xFEFF;
    private const char Replacement = (char)0xFFFD;

    private static string Times(string text, int count) => new StringBuilder(text.Length * count).Insert(0, text, count).ToString();

    private static string Nested(int levels) => new string('[', levels) + new string(']', levels);

    private static string Key(string key) => "{\"" + key + "\":1}";

    /// <summary>Two keys, the second's value one the type refuses where it is kept: taken where the server reads the keys as alike.</summary>
    private static string Twice(string first, string second, string value = "1e30") => "{\"" + first + "\":1,\"" + second + "\":" + value + "}";

    public static IReadOnlyList<Edge> Edges { get; } =
    [
        // The grammar: JSON.parse's.
        new("object", """{"a":1}"""), new("array", "[1,2]"), new("white space", " \t\r\n{ \"a\" :\t1 }\n"),
        new("empty", "", 13609), new("blank", " ", 13609), new("a byte order mark first", ByteOrderMark + "{}", 13609), new("a byte order mark last", "{}" + ByteOrderMark, 13609),
        new("a no-break space", "{}\u00a0", 13609), new("a form feed", "{}\f", 13609), new("NUL last", "{}\0", 13609), new("a line separator", "\u2028{}", 13609),
        new("trailing text", "{} x", 13609), new("two values", "{}{}", 13609), new("a trailing comma", "[1,]", 13609), new("unclosed", "{\"a\":1", 13609), new("single quotes", "{'a':1}", 13609),
        new("a bare key", "{a:1}", 13609), new("a comment", "/*c*/{}", 13609), new("True", "[True]", 13609), new("NaN", "[NaN]", 13609), new("01", "[01]", 13609), new(".5", "[.5]", 13609), new("1.", "[1.]", 13609), new("+1", "[+1]", 13609), new("0x10", "[0x10]", 13609),
        new("a raw control character", "[\"a\u001fb\"]", 13609), new("a raw line feed in a key", "{\"a\nb\":1}", 13609), new("U+007F", "[\"a\u007fb\"]"), new("U+2028 in a string", "[\"\u2028\"]"),
        new("an unknown escape", "[\"\\x41\"]", 13609), new("a short escape", "[\"\\u12\"]", 13609), new("\\u0000", "[\"\\u0000\"]"),
        new("a raw lone surrogate", "[\"" + High + "\"]"), new("an escaped lone surrogate", "[\"\\ud800\"]"), new("quotes and brackets in a string", "[\"\\\\\",\"\\\"[[{\",\"]\"]"),

        // The top: an object or an array.
        new("number at the top", "1", 13609), new("string at the top", "\"s\"", 13609), new("true at the top", "true", 13609), new("null at the top", " null ", 13609),

        // Nesting.
        new("128 arrays", Nested(128)), new("129 arrays", Nested(129), 13645),
        new("128 objects", Times("{\"a\":", 127) + "{}" + new string('}', 127)), new("129 objects", Times("{\"a\":", 128) + "{}" + new string('}', 128), 13645),
        new("128 mixed", Times("[{\"a\":", 64) + "1" + Times("}]", 64)), new("129 mixed", "[" + Times("[{\"a\":", 64) + "1" + Times("}]", 64) + "]", 13645),
        new("128 arrays twice", "[" + Nested(127) + "," + Nested(127) + "]"), new("brackets in a string", "[\"" + new string('[', 200) + "\"]"),

        // A key's bytes of UTF-8, as written.
        new("a key of 7998 bytes", Key(new string('k', 7998))), new("a key of 7999 bytes", Key(new string('k', 7999)), 13646), new("a string of 7999 bytes", "[\"" + new string('k', 7999) + "\"]"),
        new("a key of 3999 é", Key(new string('é', 3999))), new("a key of 4000 é", Key(new string('é', 4000)), 13646), new("a key of 2666 lone surrogates", Key(new string(High, 2666))), new("a key of 2667 lone surrogates", Key(new string(High, 2667)), 13646),
        new("a key of 3999 \\n", Key(Times("\\n", 3999))), new("a key of 4000 \\n", Key(Times("\\n", 4000)), 13646), new("a key of 1333 \\u0041", Key(Times("\\u0041", 1333))), new("a key of 1334 \\u0041", Key(Times("\\u0041", 1334)), 13646),
        // 2666 UTF-16 units are at most 7998 bytes, so the check counts the bytes of a longer key only.
        new("a key of 2666 中", Key(new string('中', 2666))), new("a key of 2666 中 and an a", Key(new string('中', 2666) + "a"), 13646), new("a key of 2667 中", Key(new string('中', 2667)), 13646),
        new("a key of 2665 中 and three a", Key(new string('中', 2665) + "aaa")), new("a key of 2665 中 and four a", Key(new string('中', 2665) + "aaaa"), 13646),
        new("a key of 1333 \\n", Key(Times("\\n", 1333))), new("a key of 1333 \\n and an a", Key(Times("\\n", 1333) + "a")),
        new("a long key inside", "[{\"a\":{\"" + new string('k', 7999) + "\" :1}}]", 13646),

        // A number's characters: its sign, its point and its exponent each count.
        new("128 characters", "[1." + new string('5', 126) + "]"), new("129 characters", "[1." + new string('5', 127) + "]", 13648),
        new("128 characters with a sign", "[-1." + new string('5', 125) + "]"), new("129 characters with a sign", "[-1." + new string('5', 126) + "]", 13648),
        new("128 characters with an exponent", "[1." + new string('0', 123) + "e+1]"), new("129 characters with an exponent", "[1." + new string('0', 124) + "e+1]", 13648),
        new("128 characters in an exponent", "[1e" + new string('0', 125) + "1]"), new("129 characters in an exponent", "[1e" + new string('0', 126) + "1]", 13648),

        // A number's size: 38 digits written plainly, else the double 1e28.
        new("38 nines", "[" + new string('9', 38) + "]"), new("-38 nines", "[-" + new string('9', 38) + "]"), new("39 digits", "[1" + new string('0', 38) + "]", 1007), new("37 digits and 1", "[" + new string('9', 37) + ".9]"), new("37 digits and 2", "[" + new string('9', 37) + ".99]", 1007),
        new("28 digits and 12", "[" + new string('9', 28) + "." + new string('9', 12) + "]"), new("29 digits and 10", "[" + new string('9', 29) + "." + new string('9', 10) + "]", 1007),
        new("1e28", "[1e28]"), new("-1e+28", "[-1e+28]"), new("0.1e29", "[0.1e29]"), new("1e29", "[1e29]", 1007), new("-1E29", "[-1E29]", 1007), new("1e400", "[1e400]", 1007), new("0e400", "[0e400]"), new("1e-400", "[1e-400]"), new("1e-11, which is rounded", "[1e-11]"),
        new("the server's greatest", "[10000000000000000683212699999e0]"), new("the server's next", "[10000000000000000683212700000e0]", 1007, LetThrough: true),
        new("the double after 1e28", "[1.0000000000000002e28]", 1007, LetThrough: true), new("the second double after 1e28", "[1.0000000000000004e28]", 1007),
        new("a number in a string", "[\"1e29\"]"), new("a number in a key", "{\"1e29\":1}"),

        // A key written as one before it: its value is only read as JSON.
        new("a key twice", Twice("a", "a")), new("a key twice, then a third", "{\"a\":1,\"a\":1e30,\"b\":1e30}", 1007), new("a key twice, the first refused", "{\"a\":1e30,\"a\":1}", 1007), new("a key twice, not JSON", Twice("a", "a", "01"), 13609),
        new("a key twice, a long number", Twice("a", "a", "1." + new string('1', 400))), new("a key twice, a long key", Twice("a", "a", Key(new string('k', 7999)))), new("a key twice, a thing after it", "[" + Twice("a", "a", "{\"b\":[1e30]}") + ",1e30]", 1007),
        new("a key twice, 128 deep", Twice("a", "a", Nested(128))), new("a key twice, 129 deep", Twice("a", "a", Nested(129)), 13606, LetThrough: true),
        new("an empty key twice", Twice("", "")), new("an escaped key twice", Twice("\\u0061", "\\u0061")),
        new("a key and the same escaped", Twice("a", "\\u0061"), 1007), new("an escaped key and the same not", Twice("\\u0061", "a"), 1007), new("a key in two cases", Twice("a", "A"), 1007), new("an escape in two cases", Twice("\\u004A", "\\u004a"), 1007),
        new("two lone surrogates", Twice(High.ToString(), OtherHigh.ToString())), new("a high and a low one", Twice(High.ToString(), Low.ToString())), new("a lone surrogate and U+FFFD", Twice(High.ToString(), Replacement.ToString())),
        new("a lone surrogate and the same escaped", Twice(High.ToString(), "\\ud800"), 1007), new("two escaped lone surrogates", Twice("\\ud800", "\\ud801"), 1007),
        new("a key in two objects", "[{\"a\":1},{\"a\":1e30}]", 1007), new("a key inside itself", "{\"a\":{\"a\":1e30}}", 1007), new("a key after an object holding it", "{\"b\":{\"a\":1},\"a\":1e30}", 1007),
    ];

#pragma warning disable CA5394 // A seeded Random gives the same texts on every run, which is the point; nothing here is secret.
    /// <summary><paramref name="count"/> texts from <paramref name="seed"/>: mostly JSON, some of it broken by one edit, with numbers, keys, nesting and repeated keys at each limit.</summary>
    public static List<string> Random(int seed, int count)
    {
        var maker = new Maker(new Random(seed));
        return [.. Enumerable.Range(0, count).Select(_ => maker.Text())];
    }

    private sealed class Maker(Random random)
    {
        /// <summary>The value halfway between the double 1e28 and the next, about which JavaScript's reading and the server's differ.</summary>
        private static readonly BigInteger Halfway = BigInteger.Parse("10000000000000000682631364608", CultureInfo.InvariantCulture);

        private string Pick(params string[] from) => from[random.Next(from.Length)];

        private bool OneIn(int n) => random.Next(n) == 0;

        private string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + random.Next(10))));

        private string Number()
        {
            switch (random.Next(8))
            {
                case 0:
                    return Pick("", "-") + Pick("0", "1", "00", ".5", "1.", "+1", "NaN", "1e", "1E+", "1e5", "1e-11", "1e28", "1e29", "1.0000000000000002e28", "0e500");
                case 1:
                    return Pick("", "-") + (1 + random.Next(9)) + Digits(random.Next(42)) + (OneIn(2) ? "." + Digits(1 + random.Next(20)) : "");
                case 2:
                    return 1 + random.Next(9) + Digits(random.Next(45)) + Pick("e", "E") + Pick("", "+", "-") + random.Next(45);
                case 3:
                    return Pick("", "-") + (Halfway + ((random.Next(2001) - 1000) * BigInteger.Pow(10, random.Next(13)))) + "." + Digits(9 + random.Next(30));
                case 4:
                    var edge = (Halfway + ((random.Next(2001) - 1000) * BigInteger.Pow(10, random.Next(13)))).ToString(CultureInfo.InvariantCulture);
                    var point = 1 + random.Next(28);
                    return edge[..point] + "." + edge[point..] + (OneIn(2) ? Digits(random.Next(30)) : "") + "e" + (29 - point);
                case 5:
                    return Pick("0.", "1.", "-1.") + Digits(122 + random.Next(7));
                case 6:
                    return (((random.NextDouble() * 2) - 1) * Math.Pow(10, random.Next(60) - 25)).ToString("R", CultureInfo.InvariantCulture);
                default:
                    return random.Next(1000).ToString(CultureInfo.InvariantCulture);
            }
        }

        private string Space() => OneIn(6) ? Pick(" ", "\t", "\n", "\r", " \n", "  ", "\t ", OneIn(8) ? "\u00a0" : " ", OneIn(8) ? "\f" : " ", OneIn(8) ? ByteOrderMark.ToString() : " ") : "";

        private string Character() => random.Next(5) > 0
            ? Pick("a", "b", "c", "é", "中", "/", ":", ",", "{", "}", "[", "]", "'", " ", "😀")
            : Pick("\\n", "\\\"", "\\\\", "\\/", "\\u0041", "\\ud800", "\\u0000", High.ToString(), Low.ToString(), "\u007f", "\u2028", OneIn(6) ? Pick("\\x", "\\u12", "\n", "\u0001", "\"", "\\") : "x");

        private string String() => "\"" + string.Concat(Enumerable.Range(0, random.Next(6)).Select(_ => Character())) + "\"";

        private string AnyKey()
        {
            if (OneIn(2))
                return "\"" + Pick("a", "a", "\\u0061", "A", High.ToString(), Low.ToString(), Replacement.ToString()) + "\"";
            if (!OneIn(100))
                return String();
            var of = Pick("a", "é", "中", "😀", "\\n", "\\u0041", "\\ud800", High.ToString(), "\\\\");
            var bytes = Encoding.UTF8.GetByteCount(of);
            return "\"" + Times(of, (7998 / bytes) - 1 + random.Next(3)) + new string('a', random.Next(bytes + 1)) + "\"";
        }

        private string Value(int depth) => random.Next(depth > 3 ? 4 : 7) switch
        {
            0 or 1 => Number(),
            2 => String(),
            3 => OneIn(12) ? Pick("True", "nul", "NULL", "", "undefined") : Pick("true", "false", "null"),
            4 or 5 => Array(depth),
            _ => Object(depth),
        };

        private string Joined(Func<string> item) =>
            string.Join(OneIn(60) ? Pick("", ",,", ";", " ") : ",", Enumerable.Range(0, random.Next(5)).Select(_ => Space() + item() + Space()));

        private string Array(int depth) => "[" + Joined(() => Value(depth + 1)) + (OneIn(60) ? "," : "") + "]";

        private string Object(int depth) => "{" + Joined(() => AnyKey() + Space() + (OneIn(80) ? Pick("", "::", "=") : ":") + Space() + Value(depth + 1)) + "}";

        private string Deep()
        {
            var (before, after) = (new StringBuilder(), "");
            for (var level = 125 + random.Next(7); level > 0; level--)
            {
                var array = OneIn(2);
                before.Append(array ? OneIn(20) ? "[1," : "[" : OneIn(40) ? "{\"k\":1,\"k\":" : "{\"k\":");
                after = (array ? "]" : "}") + after;
            }

            return before + Value(3) + after;
        }

        public string Text()
        {
            var text = Space() + (OneIn(40) ? Deep() : OneIn(12) ? Value(0) : OneIn(2) ? Array(0) : Object(0)) + Space();
            if (!OneIn(5))
                return text;
            var at = random.Next(text.Length + 1);
            var edit = random.Next(3);
            return text[..at]
                + (edit == 0 ? "" : Pick("[", "]", "{", "}", "\"", ",", ":", "\\", "-", "+", ".", "e", "0", " ", "1", "\0", ByteOrderMark.ToString(), "null"))
                + text[(edit == 1 ? at : Math.Min(at + 1, text.Length))..];
        }
    }
#pragma warning restore CA5394
}
