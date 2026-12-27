# Haruspex.SqlServer.Model

A SQL Server database's schema as plain .NET data, for tools that need to read a schema without a database and without
DacFx: linters, diff tools, documentation generators, code generators.
[Haruspex.SqlServer.Sources](https://github.com/haruspex-tools/haruspex/blob/main/src/Haruspex.SqlServer.Sources/README.md)
fills it from a folder of `.sql` scripts or from a DACPAC.

It holds tables with their columns, declared types, collations, NULL or NOT NULL, identity, primary keys, unique keys,
CHECK constraints and the key index of their full-text index (`FullTextKey`); alias, CLR and table types (`CREATE TYPE`), a CLR type with its assembly and class, the assemblies the source creates (`ClrAssembly`) with their definitions where it proves them, a table type with its columns, keys and CHECK constraints as a
table has them; XML schema collections with the text of each schema and their declarations (`XmlSchemaDeclarations`: global elements, content models, attributes, simple types and their facets), and the collection a typed `xml` names; stored procedures, functions of each kind, views and triggers on a table or view,
with their parameters, return types and options as data and their bodies as
[ScriptDom](https://www.nuget.org/packages/Microsoft.SqlServer.TransactSql.ScriptDom) statements and expressions; synonyms
with the name each stands for; the triggers on the database or the server with the events each fires for (`DdlTrigger`); sequences with their type; and foreign keys whose actions change the referencing table (`CascadingKey`). A column
records whether it is `HIDDEN`, `SPARSE` or the table's column set, and a table whether it is a node or an edge table
(`GraphKind`), since each changes what `SELECT *` returns, and the kind decides which pseudo-columns it has. Every
object knows where it was read (`SourceSpan`).

Beside the schema, a `QueryFile` is a query file of an application: one batch it runs through `sp_executesql`, with its text and
the parameters its comments declare. It isn't part of a database, so no model holds one; it is read against one.

## How data flows through it

A `DatabaseModel` is built once and only read after that. Everything in it is a declaration as written.

```mermaid
flowchart LR
    sources["Sources reads scripts"] --> model["DatabaseModel"]
    model --> tables["Table: Column, UniqueKey, CheckConstraint, FullTextKey, CascadingKey"]
    model --> code["Module: Procedure, Function, View, Trigger"]
    model --> ddl["DdlTrigger: DdlEvents"]
    model --> types["UserType: AliasType, ClrType, TableType"]
    model --> named["Synonym: the name it stands for"]
    model -.->|changed after its definition| redefinition["Redefinition"]
```

[Haruspex.SqlServer.Syntax](https://github.com/haruspex-tools/haruspex/blob/main/src/Haruspex.SqlServer.Syntax/README.md)
reads a table definition as written (`SyntaxReader.Table`), and a body's own tables (`CREATE TABLE #t`,
`DECLARE @t TABLE`, a function's return table) the same way (`SyntaxReader.Declared`), and a table type's definition too
(`SyntaxReader.TableType`); a table-valued parameter or a variable of a table type is the type's columns under the body's name
(`TableType.As`). Those are a `DeclaredTable`, named as
the body writes them and in no schema, not a `Table`: the schema's rules read either through `ITable`.

## Example

```csharp
var model = SqlScriptFolder.Read("path/to/database").Model;
foreach (var table in model.Tables)
    Console.WriteLine($"{table.Name}: {string.Join(", ", table.Columns.Select(c => $"{c.Name} {c.Type}"))}");
```

## What it guarantees

- **One of several is a closed set of kinds.** A function is a `ScalarFunction`, an `InlineFunction` or a `TableFunction`, a
  body a `SqlBody`, a `ClrBody`, a `NoBody` or an `EncryptedBody` (text the source doesn't hold), a user type an `AliasType`, a `ClrType` or a `TableType`: a reader matches on the kind and gets
  exactly its fields. The set is closed to haruspex's own assemblies, which a build-time rule holds; an assembly built
  elsewhere can still add a kind through a record's copy constructor, and that is unsupported
  ([decision 0031](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0031-the-model-is-closed-hierarchies-of-records.md)
  and its amendment of 2 Dec 2026).
- **ScriptDom only in code.** ScriptDom's types appear only as bodies and expressions; names, types, parameters and options
  are the model's own values.
- **One order.** Every collection of schema objects is in source order: by file, in ordinal order of the relative paths,
  then by where each object starts. The same folder gives the same model however its files are listed.
- **Names are two-part** (`schema.name`, `ObjectName`) and compared ignoring case and trailing spaces, which finds what the
  collation finds while no two names in one namespace differ only in case, so reading refuses them. A lookup in a body compares
  names as the catalog's collation does (`NameComparison`, `DatabaseModel.Names`) ([decision 0119](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0119-names-that-differ-only-in-case-are-an-error.md)).
- **Declarations are kept as written**, so a tool reading the model sees what the source says, not an interpretation.
- **Collations are a closed list** (`CollationCatalogue`): every collation SQL Server 2025 has, with the code page its `char`
  and `varchar` data is stored in, checked against `sys.fn_helpcollations()` by a test. A name off the list is no collation's,
  so it is never read as some other collation's.
- **What the source records of the database itself is kept, and only that.** A source that records the database's settings
  (a DACPAC does) gives its collation, compatibility level and `SET` defaults (`DatabaseSettings`); a folder of scripts
  doesn't, and `DatabaseModel.Settings` is null. The `SET` defaults are recorded, not applied: a caller's options are the
  caller's. The collation, the catalog's and the level are applied, from `DatabaseModel.DefaultCollation`,
  `DatabaseModel.CatalogCollation` and `DatabaseModel.CompatibilityLevel`, which hold them where the rest can't be read. What the source refers to but couldn't read, such as a referenced package that
  wasn't found, is listed (`DatabaseModel.Unread`), so a name missing from the model can say where it may be.
- **An object changed after its definition says so.** When the source changes an object (`ALTER TABLE`, `DROP PROCEDURE`,
  `ALTER FUNCTION`) and doesn't say which runs last, the model records a `Redefinition` rather than applying one. Within one
  script the order is the script's, so a procedure, function or view is the definition that stands once it has run. A CHECK
  constraint that a later `ALTER TABLE … NOCHECK CONSTRAINT` may disable records where (`CheckConstraint.DisabledAt`).
  A table with a columnstore index, or one that an indexed view reads, says so (`Table.KeyScan`), since the server may scan it for a key, and whether that goes for its clustered key too (`Table.ClusteredKeyScan`).

## What it deliberately doesn't do

- **No building, comparing or deploying.** The model is read-only. It never builds a DACPAC, never writes one, and never
  talks to a server.
- **No knowledge of where the schema came from.** A file path appears only in source locations, so errors can point at a
  line. Reading `.sql` files and a DACPAC's `model.xml` belongs to Sources.
- **No interpretation.** Whether a column can be null follows from its declaration, its key, its identity and its alias
  type together; what a CHECK constraint says about values (a set, a range) is a reading of its expression; what a
  reference in a body points to depends on scopes and the caller's default schema. Those are
  [Haruspex.SqlServer.Semantics](https://github.com/haruspex-tools/haruspex/blob/main/src/Haruspex.SqlServer.Semantics/README.md)'s
  questions, not the model's.

It is part of [haruspex](https://github.com/haruspex-tools/haruspex), and pre-release: its API will change. Its chapter of the guide is
[*The inputs and the model*](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/02-the-inputs-and-the-model.md).
