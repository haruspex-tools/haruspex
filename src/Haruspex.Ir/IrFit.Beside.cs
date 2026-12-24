namespace Haruspex.Ir;

public static partial class IrFit
{
    private sealed partial class ObjectWalk
    {
        /// <summary>
        /// What a value at a place may be instead, where the application's type is a union: its other variants, and at every place inside a
        /// variant, what those hold there. A schema library takes the first variant that accepts a value, so the schemas tell a union's variants apart by
        /// refusing in each the keys the others list, and one that is beside a type of any keys may refuse every key it doesn't list. So a key added to
        /// one variant isn't stripped where another may have it: the application refuses the value.
        /// Why: docs/decisions/0241-a-type-fits-only-where-the-server-keeps-every-value.md.
        /// </summary>
        private sealed partial class Values
        {
            private const string ListedBeside = "another variant of the application's union lists this key, so its schema refuses it here";

            private const string MayBeBeside = "another variant of the application's union may hold any key or lists one this may now hold, so its schema may refuse it here";

            private const string StrictRefuses = "the application's schema, with \"objects\": \"strict\", refuses a key it doesn't list";

            private static readonly IrAnyJson Any = new();

            private static IEnumerable<IrType> Flat(IrType type) => type is IrUnion union ? union.Variants.SelectMany(Flat) : [type];

            /// <summary>The application's object type a sibling names, or null.</summary>
            private IrObjectType? Named(IrType type) => type is IrRef reference ? Accepting.Types.GetValueOrDefault(reference.Name) : null;

            /// <summary>Whether a sibling may be any JSON as far as the document says, so that anything may be inside it.</summary>
            private static bool IsAny(IrType type) => type is IrAnyJson or IrUnknownType or IrImport;

            /// <summary>The keys a sibling lists.</summary>
            private IEnumerable<string> Listed(IrType sibling) => Named(sibling) is { } type ? IrKeyedRow.Fields(type).Select(KeyOf) : [];

            /// <summary>
            /// Whether an object is beside a type that may hold any key, whose schema may then refuse a key it doesn't list. An object in JSON text
            /// isn't: the text is checked and handed over as it is, so a key stripped from it is not lost.
            /// </summary>
            private bool Closed(IrPathSegment[] path, IReadOnlyList<IrType> beside) =>
                !path.Any(s => s is IrPathJson) && beside.Any(b => IsAny(b) || b is IrRecord || Named(b) is { Open: true });

            /// <summary>Whether a key the application lists takes any JSON value, <c>null</c> too.</summary>
            private static bool TakesAnyValue(IrField field) => field.Type is IrUnknownType or IrAnyJson { ObjectOrArray: false };

            /// <summary>What a sibling may hold at a key, where it is an object that may have it.</summary>
            private IEnumerable<IrType> AtKey(IrType sibling, string key) => Flat(sibling).SelectMany(IEnumerable<IrType> (type) => type switch
            {
                IrRecord record => [record.Values],
                _ when IsAny(type) => [Any],
                _ when Named(type) is { } target => IrKeyedRow.Fields(target).FirstOrDefault(f => KeyOf(f) == key) is { } field ? [field.Type] : target.Open ? [Any] : [],
                _ => [],
            });

            /// <summary>What a sibling may hold at any key, where it is an object.</summary>
            private IEnumerable<IrType> ValuesOf(IrType sibling) => Flat(sibling).SelectMany(IEnumerable<IrType> (type) => type switch
            {
                IrRecord record => [record.Values],
                _ when IsAny(type) => [Any],
                _ when Named(type) is { } target => [.. IrKeyedRow.Fields(target).Select(f => f.Type), .. target.Open ? [Any] : System.Array.Empty<IrType>()],
                _ => [],
            });

            /// <summary>What a sibling may hold at any position, where it is an array.</summary>
            private static IEnumerable<IrType> ItemsOf(IrType sibling) => Flat(sibling).SelectMany(IEnumerable<IrType> (type) => type switch
            {
                IrArray array => [array.Items],
                IrTuple tuple => tuple.Items.Select(i => i.Type),
                _ when IsAny(type) => [Any],
                _ => [],
            });

            /// <summary>What a sibling may hold at a position of an array of so many items.</summary>
            private static IEnumerable<IrType> ItemsOf(IrType sibling, int position, int count) => Flat(sibling).SelectMany(type =>
                type is not IrTuple tuple ? ItemsOf(type) : tuple.Items.Count == count ? [tuple.Items[position].Type] : []);
        }
    }
}
