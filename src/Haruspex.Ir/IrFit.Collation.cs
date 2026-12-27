using System.Globalization;

namespace Haruspex.Ir;

public static partial class IrFit
{
    /// <summary>
    /// Whether the application sends the database <c>char</c> or <c>varchar</c> text that each holds in its own default collation, and neither says which that is:
    /// the fit then says nothing of the characters it keeps.
    /// </summary>
    /// <param name="application">The document the application was built against.</param>
    /// <param name="database">The document of the database it meets.</param>
    public static bool IsCollationUnknown(IrDocument application, IrDocument database)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(database);
        return application.Source.Collation is null && database.Source.Collation is null && HeldInCollation(application, database).Count > 0;
    }

    /// <summary>
    /// The database's default collation become another, judged once for every <c>char</c> and <c>varchar</c> the application sends that it holds: refused where it
    /// holds fewer characters, and undecided where that isn't known. Where neither document gives one, <see cref="IsCollationUnknown"/> says so.
    /// Why: docs/decisions/0254-a-source-gives-its-collation-where-what-a-caller-sends-is-held-in-it.md.
    /// </summary>
    private static void DatabaseCollation(IrDocument application, IrDocument database, IrFitOptions options, List<IrFitFinding> findings)
    {
        var (was, now) = (application.Source.Collation, database.Source.Collation);
        if (was is null && now is null)
            return;
        var pages = new IrCodePages(options.CodePage);
        var held = HeldInCollation(application, database).Where(h => pages.Keeps(was, now, h.Unlimited) != true).ToList();
        if (held.Count == 0)
            return;

        var lost = held.Any(h => pages.Keeps(was, now, h.Unlimited) == false);
        const int Named = 3;
        List<string> ids = [.. held.Select(h => h.Object).Distinct(StringComparer.Ordinal)];
        var procedures = $"{ids.Count.ToString(CultureInfo.InvariantCulture)} {(ids.Count == 1 ? "procedure" : "procedures")} ({string.Join(", ", ids.Take(Named))}{(ids.Count > Named ? $" and {(ids.Count - Named).ToString(CultureInfo.InvariantCulture)} more" : "")})";
        var why = !lost ? "it isn't known that it keeps every character the other kept"
            : pages.IsUtf8(now) ? "it counts a limited length in bytes, so text with a character past ASCII may be cut without an error"
            : "its code page is another, so a character outside it is changed without an error";
        findings.Add(new IrFitFinding(
            new IrChange(IrChangeKind.CollationChanged, "", "source.collation", IrClaimText.Collation(was), IrClaimText.Collation(now)),
            lost ? IrFitVerdict.Refused : IrFitVerdict.Ignored,
            $"it holds the char or varchar text the application sends to {procedures}: {why}"));
    }

    /// <summary>
    /// Each place the application sends text that both documents hold in the database's collation (<see cref="IrDatabaseCollation"/>), by the procedure's id, and whether
    /// its type now limits the length: a parameter of the same name, or a key at the same path of a parameter's JSON.
    /// </summary>
    private static List<(string Object, bool Unlimited)> HeldInCollation(IrDocument application, IrDocument database)
    {
        var found = new List<(string, bool)>();
        var met = database.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal);
        foreach (var known in application.Objects.OrderBy(o => o.Id, StringComparer.Ordinal).Where(o => met.ContainsKey(o.Id)))
        {
            foreach (var sent in known.Parameters)
            {
                if (met[known.Id].Parameters.FirstOrDefault(p => p.Name == sent.Name) is not { } taken)
                    continue;
                if (IrDatabaseCollation.IsHeldInIt(sent) && IrDatabaseCollation.IsHeldInIt(taken))
                    found.Add((known.Id, IsUnlimited(taken.Type)));
                if (sent.JsonContent is { } before && taken.JsonContent is { } after)
                    Keys(known.Id, before, after, []);
            }
        }

        return found;

        void Keys(string id, IrType sent, IrType taken, HashSet<(string, string)> followed)
        {
            foreach (var (before, after) in Pairs(sent, taken))
            {
                if (!followed.Add((before.Name, after.Name)))
                    continue;
                foreach (var field in application.Types[before.Name].Fields)
                {
                    if (database.Types[after.Name].Fields.FirstOrDefault(f => f.Name == field.Name) is not { } now)
                        continue;
                    if (field.Reads.Any(IrDatabaseCollation.IsHeldInIt))
                        found.AddRange(now.Reads.Where(IrDatabaseCollation.IsHeldInIt).Select(r => (id, r.Type is { } type && IsUnlimited(type))));
                    Keys(id, field.Type, now.Type, followed);
                }
            }
        }

        // An object is read against an object, and an array's items against an array's.
        static IEnumerable<(IrRef Sent, IrRef Taken)> Pairs(IrType sent, IrType taken) =>
            [.. from s in Variants(sent) from t in Variants(taken)
                from pair in (s, t) switch
                {
                    (IrRef a, IrRef b) => [(a, b)],
                    (IrArray a, IrArray b) => Pairs(a.Items, b.Items),
                    _ => Enumerable.Empty<(IrRef, IrRef)>(),
                }
                select pair];

        static IEnumerable<IrType> Variants(IrType type) => type is IrUnion union ? union.Variants.SelectMany(Variants) : [type];

        static bool IsUnlimited(IrType type) => type is IrScalar { Facets: null or { Length: null } };
    }
}
