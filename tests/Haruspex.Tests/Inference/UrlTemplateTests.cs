using Haruspex.SqlServer.Inference;

namespace Haruspex.Tests.Inference;

// UrlTemplate against every case: each number of up to three characters is written out in the sent URL, and the template asked about
// each whole URL, which holds no number.
public class UrlTemplateTests
{
    private const string Host = "https://billing.example";

    private static readonly string[] Paths =
    [
        "/s/{a}", "/s/5", "/s/-5", "/s/0.5", "/s/5.0", "/s/50", "/s/*", "/s/", "/s/{a}5", "/s/5{a}", "/s/{a}-{b}", "/s/{a}.{b}", "/s/{a}.5", "/s/-{a}", "/s/*{a}",
        "/s/{a}*", "/s/5-5", "/s/{a}5{b}", "/s/{a}/z", "/s/5/z", "/s/5?q={a}", "/s/{a}?q=5", "/s/x{a}", "/s/x5", "/s/.{a}", "/s/..5",
    ];

    private static readonly string[] Unreadable = ["/s/{a", "/s/5{a", "/s/{a}5}", "/s/5}", "/s/{a}{b}5?x", "/s/-5#x", "/s/{a}.5?x", "/{s/a}"];

    // N is a number.
    private static readonly string[] Sent = ["/s/N", "/s/NN", "/s/N-N", "/s/N.N", "/s/xN", "/s/Nx", "/s/5N", "/s/N5", "/s/.N", "/s/..N", "/s/-N", "/s/N/z", "/s/N?q=N", "/N"];

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void A_template_matches_as_it_does_each_url_the_number_may_make(bool negative, bool point, bool star)
    {
        var written = new NumberText(negative, point, 3, star);
        var numbers = Numbers(written).ToList();
        var templates = Paths.SelectMany(p => new[] { UrlTemplate.Parse(Host + p, out _), UrlTemplate.Parse(Host + p, out _, anyQuery: true) }).OfType<UrlTemplate>()
            .Concat(Unreadable.Select(p => UrlTemplate.Any(Host + p)))
            .Append(UrlTemplate.Under(Host + "/s"))
            .ToList();
        Assert.Equal((Paths.Length * 2) + Unreadable.Length + 1, templates.Count);

        var surely = 0;
        var only = 0;
        foreach (var template in templates)
        {
            foreach (var sent in Sent)
            {
                var text = Text(sent, written);
                var each = Written(sent, numbers).Select(url => template.Matches(Literal(url))).ToList();
                var said = $"{template.Text} and {sent}";
                if (template.Matches(text))
                {
                    surely++;
                    Assert.True(each.TrueForAll(m => m), $"{said}: matches, though not every number does");
                    Assert.True(template.MayMatch(text), $"{said}: matches, and may not");
                }

                if (each.Contains(true))
                {
                    only++;
                    Assert.True(template.MayMatch(text), $"{said}: a number matches, and it may not");
                }
            }
        }

        Assert.True(surely > 20 && only > surely, $"{surely} surely, {only} for some number");
    }

    /// <summary>Each number of up to three characters among the digits 0 and 5 that a type writes, and <c>*</c>.</summary>
    private static IEnumerable<string> Numbers(NumberText written)
    {
        string[] whole = ["0", "5", "50", "55", "500", "505", "550", "555"];
        foreach (var sign in written.Signed ? new[] { "", "-" } : [""])
        {
            foreach (var digits in whole)
            {
                foreach (var part in written.Point ? new[] { ".0", ".5" } : [""])
                {
                    if (sign.Length + digits.Length + part.Length <= written.MostLength + (part.Length > 0 ? 1 : 0))
                        yield return sign + digits + part;
                }
            }
        }

        if (written.Star)
            yield return "*";
    }

    private static IEnumerable<string> Written(string sent, List<string> numbers)
    {
        var at = sent.IndexOf('N', StringComparison.Ordinal);
        return at < 0 ? [sent] : numbers.SelectMany(n => Written(sent[(at + 1)..], numbers).Select(rest => sent[..at] + n + rest));
    }

    private static SentText Literal(string path) => new([new SentText.Literal(Host + path)]);

    private static SentText Text(string sent, NumberText written)
    {
        var literals = (Host + sent).Split('N');
        return new([.. literals.SelectMany((l, i) => new SentText.Part?[] { i > 0 ? new SentText.Number(written) : null, l.Length > 0 ? new SentText.Literal(l) : null }).OfType<SentText.Part>()]);
    }
}
