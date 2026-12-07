using Haruspex.Collections;

namespace Haruspex.Ir;

public static partial class IrCombination
{
    private sealed partial class Combiner
    {
        /// <summary>
        /// The candidate's claims declared of a place in results both list (a field's not-null, type or exact values), and its
        /// declared results, or a callee's declared results that its results are, where the baseline infers its own, that the
        /// combined value no longer rests on, each said, once for the
        /// object: the baseline's value there is wider, so the widened one holds of both databases without the claim, and keeping
        /// the claim would say a declaration is in effect that isn't.
        /// The baseline was an IR file written before the claim, or a source whose procedure couldn't take it, where the config
        /// file is applied to it (<c>HaruspexConfig.AppliedToBaseline</c>). A claim on a key only the candidate returns rests on
        /// the candidate's value alone, which the baseline never sends, and stays; so does one the candidate's own value doesn't
        /// show, which the combination has nothing to say of
        /// (docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md).
        /// </summary>
        private HashSet<IrOverride> ClaimsWidenedAway(List<IrObject> objects, IReadOnlyDictionary<string, IrObjectType> types)
        {
            var widened = new HashSet<IrOverride>();
            var now = candidate.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal);
            foreach (var obj in objects.Where(o => o.Results is not null))
            {
                var claims = new List<string>();
                foreach (var claim in candidate.Overrides.Where(o => o.Object == obj.Id && o.Via is null && o.Path.StartsWith("results[", StringComparison.Ordinal)
                    && o.Setting is IrOverrideSetting.NotNull or IrOverrideSetting.Type or IrOverrideSetting.ExactValues))
                {
                    if (ValueAt(candidate.Types, now[obj.Id].Results, claim.Path) is not { } claimed || !Shows(claim.Setting, claimed, claimed))
                        continue;
                    if (ValueAt(types, obj.Results, claim.Path) is { } combined && Shows(claim.Setting, combined, claimed))
                        continue;
                    widened.Add(claim);
                    claims.Add(claim.Setting switch
                    {
                        IrOverrideSetting.NotNull => $"{claim.Path} not null, where the baseline's may be null",
                        IrOverrideSetting.Type => $"{claim.Path} of a declared type, where the baseline's is of another type",
                        _ => $"{claim.Path} with exact values, where the baseline's aren't known to be exact",
                    });
                }

                // Declared results are a claim only where the candidate's procedure can't list them (inference that lists them
                // checks a declaration instead, HAR4201), so a baseline that lists its own has inferred them: the combined results
                // take what it infers too, and "declared, not inferred" isn't true of what the baseline's database returns.
                if (candidate.Overrides.FirstOrDefault(o => o.Object == obj.Id && o.Via is null && o.Path == "results" && o.Setting == IrOverrideSetting.Results) is { } declared
                    && baseline.Objects.FirstOrDefault(o => o.Id == obj.Id) is { Results: not null }
                    && !baseline.Overrides.Any(o => o.Object == obj.Id && o.Via is null && o.Path == "results" && o.Setting == IrOverrideSetting.Results))
                {
                    widened.Add(declared);
                    claims.Add("its declared results, where the baseline infers its own");
                }

                // A caller's results that rest on a callee's declared results (inference's claim, through the callee) rest on it
                // only where the callee's results can't be listed. A baseline whose caller makes no such claim lists the results by
                // inference, so the combined results take what it infers too, and the claim through the callee isn't true of them.
                foreach (var inherited in candidate.Overrides.Where(o => o.Object == obj.Id && o.Via is not null && o.Path == "results" && o.Setting == IrOverrideSetting.Results))
                {
                    if (baseline.Objects.FirstOrDefault(o => o.Id == obj.Id) is { Results: not null }
                        && !baseline.Overrides.Any(o => o.Object == obj.Id && o.Via == inherited.Via && o.Path == "results" && o.Setting == IrOverrideSetting.Results))
                    {
                        widened.Add(inherited);
                        claims.Add($"its results declared through {inherited.Via}, where the baseline infers its own");
                    }
                }

                if (claims.Count > 0)
                {
                    findings.Add(new IrCombinationFinding(IrCombinationKind.ClaimsWidened, obj.Id, "results",
                        $"the claims declared of its results aren't in effect where the baseline's values are wider ({string.Join("; ", claims.Distinct(StringComparer.Ordinal))})"));
                }
            }

            return widened;
        }

        /// <summary>
        /// Whether a value shows the claim: never null where it is declared so, a value set exact where its values are, and the
        /// claimed value's own type, the declared one, where a type is declared. A type that is a union with the declared one among
        /// its variants doesn't show it: the claim is of the whole value, and the path to a value can't name a variant.
        /// </summary>
        private static bool Shows(IrOverrideSetting setting, Claimed value, Claimed claimed) => setting switch
        {
            IrOverrideSetting.NotNull => value.Reasons.Count == 0,
            IrOverrideSetting.ExactValues => value.Type is IrScalar { Facets.Values.Match: IrValueMatch.Exact },
            _ => Declared(claimed.Type) && value.Type == claimed.Type,
        };

        /// <summary>Whether a type is a declared one: an import, or an array of them.</summary>
        private static bool Declared(IrType type) => type switch
        {
            IrImport => true,
            IrArray array => Declared(array.Items),
            _ => false,
        };

        /// <summary>A value and why it may come to a reader as nothing.</summary>
        private sealed record Claimed(IrType Type, EquatableArray<IrNullReason> Reasons);

        /// <summary>
        /// The value at a claim's path in results, as a path override reaches it; null where the path leads nowhere, as through a
        /// union, which a path can't choose a variant of.
        /// </summary>
        private static Claimed? ValueAt(IReadOnlyDictionary<string, IrObjectType> types, EquatableArray<IrResult>? results, string path)
        {
            if (results is null || !IrPath.TryParse(path, out var segments, out _) || segments is not [IrPathKey { Key: "results" }, IrPathIndex { Index: var index }, ..]
                || index >= results.Count)
            {
                return null;
            }

            Claimed? slot = new(results[index].Type, [.. results[index].AbsentBecause, .. results[index].MissingBecause]);
            foreach (var segment in segments.Skip(2))
            {
                slot = (segment, slot.Type) switch
                {
                    (IrPathKey key, IrRef reference) when types.TryGetValue(reference.Name, out var obj) && obj.Fields.FirstOrDefault(f => f.Name == key.Key) is { } field
                        => new Claimed(field.Type, field.NullableBecause),
                    (IrPathItems, IrArray array) => new Claimed(array.Items, array.ItemsNullableBecause),
                    (IrPathIndex at, IrTuple tuple) when at.Index < tuple.Items.Count => new Claimed(tuple.Items[at.Index].Type, tuple.Items[at.Index].NullableBecause),
                    (IrPathValues, IrRecord record) => new Claimed(record.Values, record.ValuesNullableBecause),
                    (IrPathJson, IrJsonText { Content: { } content }) => new Claimed(content, []),
                    _ => null,
                };
                if (slot is null)
                    return null;
            }

            return slot;
        }
    }
}
