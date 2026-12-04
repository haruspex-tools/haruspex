namespace Haruspex.Ir;

public static partial class IrFit
{
    private sealed partial class ObjectWalk
    {
        /// <summary>
        /// A value the procedure takes as <c>xml</c> typed by a collection, judged by the definitions both documents hold (0.48);
        /// false when it isn't one, or either document doesn't hold its collection's definition, for <see cref="Values"/> to judge,
        /// which refuses it as unproven.
        /// </summary>
        /// <remarks>
        /// The server validates what is sent against the procedure's collection, whatever the application's is named, so the
        /// collections fit when their schema documents are the same, in the same order (<see cref="IrXmlSchemaCollection.Defines"/>).
        /// Anything else is refused, a collection that only gained documents included: observed, a document a lax wildcard let
        /// through is refused once an <c>ALTER XML SCHEMA COLLECTION … ADD</c> declares its element (error 6926). A collection that
        /// takes only a whole document refuses content of several top-level nodes, which an application of a collection that
        /// doesn't may send. Why: docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md.
        /// </remarks>
        private bool TypedXml(IrPathSegment[] path, IrType accepting, string? acceptingKey, IrType given, string? givenKey)
        {
            if (accepting is not IrScalar { Kind: IrScalarKind.Xml } taken || given is not IrScalar { Kind: IrScalarKind.Xml } sent
                || IrXmlTypes.Collection(taken.Sql) is null
                || acceptingKey is null || givenKey is null
                || !Database.XmlSchemaCollections.TryGetValue(acceptingKey, out var now)
                || !Application.XmlSchemaCollections.TryGetValue(givenKey, out var was))
            {
                return false;
            }

            if (IrXmlTypes.IsDocument(taken.Sql) && !IrXmlTypes.IsDocument(sent.Sql))
                Add(findings, IrChangeKind.SqlTypeChanged, path, IrFitVerdict.Refused, "the procedure takes only a whole document, and the application may send content of several top-level nodes", sent.Sql, taken.Sql);
            if (!was.Defines(now))
            {
                Add(findings, IrChangeKind.XmlSchemaCollectionChanged, path, IrFitVerdict.Refused,
                    was.IsAddedToBy(now)
                        ? "the procedure's collection adds schema documents to the application's, which may declare an element a lax wildcard let through, so a document the application may send may be refused (error 6926)"
                        : "the procedure's collection holds other schema documents, so a document the application may send may be refused",
                    IrClaimText.XmlSchemaCollection(was), IrClaimText.XmlSchemaCollection(now));
            }

            return true;
        }

        /// <summary>
        /// A value of a CLR type, judged by the definitions both documents hold (0.48); false when either doesn't hold one, for the
        /// caller to judge as a type the IR doesn't model. The application sends the type's bytes, which the procedure's class reads,
        /// so it fits only when the type is the same: its name, its class, and every assembly its values come from, defined alike.
        /// </summary>
        private bool ClrTyped(IrPathSegment[] path, string? knownKey, string? metKey)
        {
            if (knownKey is null || metKey is null || !Application.ClrTypes.TryGetValue(knownKey, out var was) || !Database.ClrTypes.TryGetValue(metKey, out var now))
                return false;
            var why = !string.Equals(was.Bracketed, now.Bracketed, StringComparison.OrdinalIgnoreCase)
                ? "the application sends a value of the type it names, which the procedure no longer takes"
                : !string.Equals(was.Class, now.Class, StringComparison.Ordinal) || !string.Equals(was.Assembly, now.Assembly, StringComparison.OrdinalIgnoreCase)
                    ? "the type's values now come from another class, which may read what the application sends otherwise, or refuse it"
                    : !IrClrTypes.SameAssemblies(Application, was.Assembly, Database, now.Assembly)
                        ? "an assembly the type's values come from changed, which may read what the application sends otherwise, or refuse it"
                        : null;
            if (why is not null)
                Add(findings, IrChangeKind.ClrTypeChanged, path, IrFitVerdict.Refused, why, IrClaimText.ClrType(was, Application), IrClaimText.ClrType(now, Database));
            return true;
        }
    }
}
