using Haruspex.Collections;

namespace Haruspex.Ir;

public static partial class IrCombination
{
    private sealed partial class Combiner
    {
        /// <summary>
        /// The collection a combined <c>xml</c> value keeps (0.48): the candidate's, where both databases hold the same definition
        /// and the combined type is typed by it; null otherwise, so that nothing claims the two collections take the same documents.
        /// </summary>
        private string? KeptCollection(string? was, string? now, IrType? combined) =>
            was is not null && now is not null
            && baseline.XmlSchemaCollections.TryGetValue(was, out var before)
            && candidate.XmlSchemaCollections.TryGetValue(now, out var after)
            && before.Defines(after)
            && combined is IrScalar { Kind: IrScalarKind.Xml } xml
            && string.Equals(IrXmlTypes.Collection(xml.Sql), now, StringComparison.OrdinalIgnoreCase)
                ? now
                : null;

        /// <summary>
        /// The CLR type a combined value keeps (0.48): the candidate's, where both databases hold the same type, assemblies and all;
        /// null otherwise.
        /// </summary>
        private string? KeptClrType(string? was, string? now) =>
            was is not null && now is not null
            && baseline.ClrTypes.TryGetValue(was, out var before)
            && candidate.ClrTypes.TryGetValue(now, out var after)
            && IrClrTypes.Same(baseline, before, candidate, after)
                ? now
                : null;

        /// <summary>A combined table type's column, keeping its collection or CLR type only as <see cref="KeptCollection"/> and <see cref="KeptClrType"/> do.</summary>
        private IrTableColumn Kept(IrTableColumn before, IrTableColumn after, IrScalar? combined) => after with
        {
            XmlSchemaCollection = KeptCollection(before.XmlSchemaCollection, after.XmlSchemaCollection, combined),
            ClrType = combined is null ? KeptClrType(before.ClrType, after.ClrType) : null,
        };

        /// <summary>
        /// The combined document with the definitions its kept parameters and table types name (0.48), each the candidate's, which
        /// <see cref="KeptCollection"/> and <see cref="KeptClrType"/> have shown the baseline's too, with the assemblies each CLR type
        /// needs.
        /// </summary>
        private IrDocument UserTypes(IrDocument document)
        {
            var columns = document.TableTypes.Values.SelectMany(t => t.Columns).ToList();
            var parameters = document.Objects.SelectMany(o => o.Parameters).ToList();
            var collections = parameters.Select(p => p.XmlSchemaCollection).Concat(columns.Select(c => c.XmlSchemaCollection)).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var clrTypes = parameters.Select(p => p.ClrType).Concat(columns.Select(c => c.ClrType)).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var assemblies = clrTypes.SelectMany(t => IrClrTypes.Closure(candidate, candidate.ClrTypes[t].Assembly)?.Keys.AsEnumerable() ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return document with
            {
                XmlSchemaCollections = candidate.XmlSchemaCollections.Where(c => collections.Contains(c.Key)).ToEquatableMap(c => c.Key, c => c.Value),
                ClrTypes = candidate.ClrTypes.Where(t => clrTypes.Contains(t.Key)).ToEquatableMap(t => t.Key, t => t.Value),
                Assemblies = candidate.Assemblies.Where(a => assemblies.Contains(a.Key)).ToEquatableMap(a => a.Key, a => a.Value),
            };
        }
    }
}
