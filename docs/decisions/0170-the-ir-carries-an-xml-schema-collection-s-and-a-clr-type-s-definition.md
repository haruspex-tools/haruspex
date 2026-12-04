# The IR carries an xml schema collection's and a CLR type's definition

**Date:** 4 Dec 2026

**Decision.** IR 0.48 holds the definitions of the `xml` schema collections and CLR types that the parameters and table types'
columns are declared with, so that `check --baseline` and `generate --baseline` can show one unchanged, as 0.26 does for a table
type ([decision 0077](0077-the-ir-carries-a-table-type-s-definition.md)):

- `xmlSchemaCollections`, by key (`schema.name`): each collection's schema documents, in order, each as its target namespace and
  the SHA-256 of a canonical form of it.
- `clrTypes`, by key (`schema.name`): each type's assembly and class.
- `assemblies`, by name: each assembly a CLR type's values come from, and every one that needs, with its version, the SHA-256 of
  its bytes, its permission set and the assemblies it refers to.
- A parameter or a table type's column names its collection (`xmlSchemaCollection`) or CLR type (`clrType`) by its key.

The version is labelled by content ([decision 0162](0162-the-ir-is-reset-at-0-46-and-read-alone.md)): a document that holds a
definition is 0.48, and every other is labelled 0.47 or 0.46 and written byte for byte as before. The reader refuses a definition
under an older label, the label 0.48 on a document without one, a key that names nothing, a definition nothing uses, and an
assembly no CLR type reaches; the schema of 0.48 says the same where JSON Schema can.

A definition is held only where the source proves all of it, and otherwise the type is named as before and the fit refuses it as
unproven:

- **A collection** whose every schema, the one it is created with and each one `ALTER XML SCHEMA COLLECTION … ADD` adds, is a
  literal of XML Schema documents alone.
- **A CLR type** whose `CREATE TYPE … EXTERNAL NAME` names its class, and whose assembly, and every assembly that one refers to, the
  source creates from its bytes: from one binary literal in a script, never altered by `ALTER ASSEMBLY`, or from one assembly
  source in a package with a permission set the reader knows. An assembly whose bytes name another assembly is not held, since
  the server refuses it. A reference to one of the libraries the server loads itself is left out; the list is Microsoft's
  "Supported .NET Framework libraries", kept in one place, `ClrServerLibraries`. Any other reference must be an assembly the
  source defines, or the type gets no definition.

**The canonical form of a schema document.** The texts are read in order, the creating one then each addition, and split into
their top-level `xs:schema` elements; a text that holds anything else, or isn't well-formed, or declares a DTD, leaves the
collection without a definition. Each element is written again, and its SHA-256 taken over the UTF-8 bytes. The form leaves out
only what XML gives no meaning, so no change it hides can change what a schema validates:

| Left out | Why it can't change validation |
|---|---|
| The XML declaration | It says how the text is encoded; the characters read are the same. |
| Comments and processing instructions | XML Schema builds a schema's components from its elements and attributes alone. |
| Text of white space alone between elements | A schema's elements hold elements only, except `xs:documentation` and `xs:appinfo`, which validation doesn't read. |
| The order of an element's attributes, namespace declarations included | XML gives an element's attributes no order. |
| How a character is escaped: a character reference, a predefined entity, a CDATA section, single or double quotes | The parser reads the same characters. A line break or tab written in an attribute's value is read as a space, and one given by a character reference as itself, so the two digest apart, as the server holds them apart (observed: as an enumeration's value, each refuses the other's document, 6926; as a default, each gives an absent attribute its own value). |
| An empty element written as one tag or two | The parser reads the same element. |

Everything else is kept: every prefix and namespace declaration where it is made, every element in order, every attribute's value
as XML reads it, and the text of documentation. A schema that differs in any of these digests apart even where it validates the same,
such as one whose `xs` prefix is spelt `xsd`, since the prefixes are bound in attribute values (`type="xs:int"`) that a form would
have to rewrite to treat them as equal. Two collections whose documents digest alike, in the same order, are held equal, and
nothing else is. A collection created with two schemas in one literal and one created with the first and given the second by
`ADD` hold the same documents, and digest alike (observed alike by the server's `XML_SCHEMA_NAMESPACE`).

**The fit.** A typed `xml` value fits where the procedure's collection holds the same documents as the application's, whatever
each is named, since the server validates what is sent against the procedure's. It is refused, naming what changed
(`xml-schema-collection-changed`), where they differ, a collection that only gained documents by `ADD` included: an `ADD` may
declare an element that a lax wildcard let through without validating it, and then the same document fails (observed: error 6926,
"Invalid simple type value"). A collection that now takes only a whole document (`DOCUMENT`) refuses content of several top-level
nodes, which an application of one that doesn't may send. A CLR value fits where the type has the same name and class, and every
assembly its values come from is defined alike: the same names, versions, digests, permission sets and references. Anything else
is refused (`clr-type-changed`), since the procedure's class reads the bytes the application sends.

The same holds for a table type's column, and it closes a gap: before 0.48 a table type with a CLR column, whose rows the IR
doesn't type, fitted on its definition's names alone, so a CLR column whose assembly or class changed fitted. The application's
value is unknown there, not absent, so it may build rows and send them (the generated schema is `z.unknown()`). Now such a column
fits only where its CLR type's definition is held alike in both documents, or its type is a built-in one whose name is all there
is to it; otherwise it is refused as unproven. A typed `xml` column was already refused unless both collections were untyped or
the procedure's was, and is now judged as a parameter is.

A combination keeps a definition only where both databases hold the same one; otherwise the combined value names its type without
it, and the fit decides as before (a typed `xml` parameter's procedure is left out, HAR6033, which names what changed where both databases hold a definition). A comparison says a definition
changed only where both documents hold it: one that holds none makes no claim to compare, as a document before 0.48 doesn't.

A package extracted from a database holds a collection's schemas as the server writes them back, which may differ from the
scripts in prefixes and layout. A folder and its extracted package may then digest apart and be refused as changed: sound, and
said in the check's documentation. A folder and a package built from it digest alike.

**Context.** Before 0.48 the IR named such a type without its definition, so the fit couldn't tell an unchanged one from a changed
one, and refused both: every procedure with a typed `xml` parameter was left out of a combined module and refused by `check`, its
type unchanged or not. That held a database's own schema collections against it for as long as it had them.

**Alternatives.**
- *Hash each text as written.* Simple, but a comment or a line break would be read as a change.
- *Compare what the server compiles* (`XML_SCHEMA_NAMESPACE`). It would treat every spelling of one schema as equal, but needs the
  server, which haruspex never reads.
- *A fuller canonical form* that renames prefixes and rewrites the names in attribute values. More schemas would compare equal, at
  the cost of a rewrite whose every mistake would hold two different collections equal. Refusing an equal one is the sound error.
- *Let a collection added to by `ADD` fit*, as a widening. It isn't one: the server's observed 6926 shows a document it accepted
  before refused after.
- *Hold an assembly by its version alone.* A version needn't change when the code does. The digest of the bytes does.
- *Hold an assembly's bytes.* The digest says the same for comparing, and a document stays small.

**Reason.** A baseline's job is to show what is unchanged. A digest of a form that keeps everything validation reads shows it for
a collection, and the bytes' digest shows it for an assembly, without the database at hand; where the source can't prove a
definition, nothing is claimed, and the fit refuses as it did.

**In the code:** `IrXmlSchemaCollection`, `IrClrType`, `IrAssembly`, `IrClrTypes`, `IrDocument.Version`, `IrJsonReader`,
`IrJsonWriter`, `IrJsonSchema`, `IrFit`, `IrCombination`, `IrComparison` and `IrClaimText` in `src/Haruspex.Ir`; `XmlSchemaCanonicalForm`, `ClrAssemblyImage`, `ScriptReader` and `PackageReader` in
`src/Haruspex.SqlServer.Sources`; `ClrAssembly`, `ClrServerLibraries`, `ClrType` and `XmlSchemaDocument` in
`src/Haruspex.SqlServer.Model`; `UserTypeDefinitions` in `src/Haruspex.SqlServer.Inference`; `XmlSchemaCanonicalFormTests`,
`ClrAssemblyTests`, `UserTypeBaselineTests`, `IrUserTypeTests`, `IrJsonReaderTests` and `IrReaderSchemaAgreementTests`.
