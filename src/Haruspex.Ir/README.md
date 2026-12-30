# Haruspex.Ir: the IR format, version 0.49

This is the specification of haruspex's intermediate representation (the IR) in its file form, `haruspex.ir.json`, at
version 0.49, which reads 0.46, the format reset before haruspex's first release, labels a document 0.47 only when a field's
side says `optional`, labels it 0.48 only when it holds the definition of an `xml` schema collection or a CLR type, and labels it
0.49, which no release has carried and so may still change, only when a parameter's JSON is inferred or says why it isn't,
a number is `whole` or has a `step`, a table type's column is JSON text, a reason's rule is `key-unusable` or `proposed-row`, an unknown's reason is `refused`, or a source's
`compatibilityLevel`, `collation` or `assumptions` is given ("Changelog", below): what a document holds,
what each part claims, and what a program that writes or reads one must do. *Must*,
*must not* and *may* have their usual meanings. The format's JSON Schema, generated from the model, is
[`schemas/ir`](../../schemas/ir/README.md), a file per version, each at an address that names it; the reasons behind the format are in the
guide's chapter [The IR as a contract](../../docs/internals/10-the-ir-as-a-contract.md). What SQL Server's constructs give in
the IR's terms is in [a page of its own](../../docs/ir-by-construct.md).

The IR is the product: front ends write it, emitters read it, and it is a file, so each side can be written in whatever
language suits it; an npm package reads it for one written in JavaScript or TypeScript
([writing a backend](../../docs/writing-a-backend.md)). This project holds the model (`IrDocument` and the records it holds, one to a file), its writer, its
reader, the generator of its schema, and the walks every reader needs: `IrTypeTree` for the structure of one type and
`IrTypeGraph` for what a document's types refer to, which of them lie on a cycle, and an order that puts each after the
types it refers to. `IrComparison` says what changed between two documents, claim by claim, for `haruspex check`;
`IrFit` whether one document's values fit within another's, for `haruspex check --baseline`; and `IrCombination` combines two
documents into one whose types hold against both databases, for `haruspex generate --baseline`. `IrReasons` says what each of the
IR's codes means, in words, `IrSurprises` which fields differ from what their columns declare, `IrFieldText` the lines that
explain one in generated code, and `IrFieldPlaces` the path a person names a field by, for `haruspex explain`
([decision 0079](../../docs/decisions/0079-a-surprise-is-explained-where-it-is-written.md)).

## How data flows through it

Inference builds an `IrDocument`; the config layer transforms it (overrides, names); `IrJsonWriter` writes it;
`IrJsonReader` reads a file back into the same document; emitters read it. Its vocabulary is no dialect's: the SQL type of a
value is kept as text, which a few readers parse where the IR has no fact of its own ("The SQL type a scalar keeps", below).

```mermaid
flowchart LR
    inference["Inference"] --> document["IrDocument"]
    document --> objects["IrObject: IrParameter, IrResult"]
    document --> types["named types: IrObjectType, IrField"]
    types --> nodes["IrType nodes: IrScalar, IrArray, IrTuple, IrRecord, IrUnion, IrRef, IrJsonText, IrAnyJson, IrImport, IrUnknownType"]
    document --> unknowns["IrUnknown: what could not be typed, and why"]
    document --> overrides["IrOverride: claims a person made"]
    document --> writer["IrJsonWriter"]
    writer --> json["haruspex.ir.json"]
    json --> reader["IrJsonReader"]
    reader --> emitters["emitters: Zod, Valibot, plain types, JSON Schema, mssql functions"]
    schema["IrJsonSchema"] --> published["the current version's file in schemas/ir"]
    document --> typeGraph["IrTypeGraph: references, cycles, order"]
    typeGraph --> emitters
```

## Example

```csharp
var document = IrInference.Infer(model, [new ObjectName("sales", "get_order")]).Value;
File.WriteAllText("haruspex.ir.json", IrJsonWriter.Write(document));

// Elsewhere, perhaps in another program: the same document, or an IrFormatException that names the path at fault.
var read = IrJsonReader.Read(File.ReadAllText("haruspex.ir.json"));
```

"A document", below, shows one annotated; the guide's [first chapter](../../docs/internals/01-the-shape-of-the-problem.md)
shows one whole, with an unknown.

## What it guarantees

- **Every claim holds for every execution.** A field with no `nullableBecause` is never null; a value set holds every value
  the code can produce; a result with neither `mayBeAbsent` nor `mayBeMissing` always arrives with a value. The differential tests check each against SQL
  Server's real output.
- **Nothing is left out silently.** Whatever could not be typed is an `unknown` node in place and an entry in `unknowns`,
  with a reason from a closed list, a sentence and a location. So is a place of known type whose nullability rests on an
  unknown ("Unknowns and overrides", below).
- **The format is closed.** An emitter that handles the nodes listed here handles every document of this version.
- **The same input gives the same bytes**, on every machine ("Writing a document", below).
- **Reading a file gives back the document written**, and writing it again the same bytes. `IrJsonReader` refuses, naming
  the path, a file of another version, an unknown property or name, and everything else a reader must refuse
  ("Conformance", below); it supplies no defaults ([decision 0024](../../docs/decisions/0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md)).
- **The schema is the model's.** The current version's file in `schemas/ir` is generated by `IrJsonSchema`, its vocabularies from
  the enums, and every file haruspex writes passes it ([decision 0023](../../docs/decisions/0023-the-ir-schema-is-generated-from-the-model.md)):
  the command checks each IR it writes against the schema of the IR's own label (`schemas/ir/0.46.schema.json` for a document
  labelled 0.46) before writing it, and writes none that breaks it
  ([decision 0164](../../docs/decisions/0164-every-file-haruspex-writes-is-checked-against-its-schema.md)). The records refuse,
  as they are built, a list of reasons of a rule the schema refuses there (a result absent for a reason other than no rows). A
  parameter's NULL argument is one value of three cases (`IrNullArgument`: untested, accepted with why, refused with what refuses
  it), so a parameter that refuses NULL and says why it is accepted, or has a refused default without refusing NULL, can't be
  built ([decision 0165](../../docs/decisions/0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md)). Only an
  input parameter holds one (`IrPassing`: input, `OUTPUT` or table-valued), so an `OUTPUT` or table-valued parameter that refuses
  NULL or says why it is accepted can't be built, nor can an `OUTPUT` table-valued one.
- **Types compare by value.** Two type nodes, fields or results describing the same thing are equal, lists included
  (`EquatableArray`), and two documents are equal when their files say the same, so code that asks whether two are the
  same asks the records, never their JSON.
- **Every closed vocabulary is an enum**, and its names in the JSON are in one table, `IrWireNames`, which the writer uses
  and the reader reads backwards.
- **A comparison reports every change of claim, and only those.** `IrComparison.Compare` lists each difference in what two
  documents claim as an `IrChange`, where it is (`results[0][].note`) and how it changed (`became nullable`), and nothing for
  what only says where a claim came from: a location, a reason, the source of a fact, a package's hash, the build that wrote it. Equality of documents
  is stricter: two documents with no changes between them may still differ there.
- **A fit is a comparison with a direction.** `IrFit.Of` asks what an application built against one document does when it
  meets a database described by another, and reports each difference that matters as an `IrFitFinding`: the change, worded
  as `IrComparison` words it, and whether the application refuses it or ignores it. Results are judged as the database
  gives them to the application, parameters as the application sends them to the database, so a narrower string fits in a
  result and is refused in a parameter
  ([decision 0068](../../docs/decisions/0068-a-baseline-fits-when-the-running-application-accepts-every-value.md)).
- **A combined document holds against both databases.** `IrCombination.Of` combines a baseline's document with a candidate's:
  results widen, so every value either database returns is accepted, and parameters narrow, so every call is one both
  procedures take. What no one call bridges is reported as an `IrCombinationFinding` and its object left out. The result is held
  to `IrFit` against each database, and refused there for nothing
  ([decision 0073](../../docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md)).

## What it deliberately doesn't do

- **No SQL, and no dialect's vocabulary.** It depends on nothing. Its names say what a value is and why it may be null,
  never which construct of which dialect made it ([decision 0025](../../docs/decisions/0025-null-reasons-in-neutral-terms.md)),
  so a second front end writes the same format. A dialect's own words appear in data the format carries: a scalar's `sql`
  type, the type an unknown names in its `detail`, and the names of the session's options (`source.session`). The format gives
  them no meaning, but some readers parse a scalar's `sql` where the IR has no fact of its own, and fall back to the claim that
  needs none when they can't ("The SQL type a scalar keeps", below).
- **No target language.** It knows no language's keywords or module system: which names TypeScript reserves, and how an
  import is written, are the Zod emitter's (`TypeScriptNames`).
- **No JSON Schema.** It maps to JSON Schema without loss, but isn't it ([decision 0003](../../docs/decisions/0003-an-ir-of-its-own.md)).
- **No migration.** A file of a version the reader doesn't read is refused, not converted: it is regenerated from its source
  ([decision 0162](../../docs/decisions/0162-the-ir-is-reset-at-0-46-and-read-alone.md)). A reader reads an older version only
  where every document of it means the same in its own
  ([decision 0024](../../docs/decisions/0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md)). A
  reader refuses a document whose label is newer than every version it reads, by the label's path (`$.irVersion`), before it
  reads anything else in the document, and never skips what it doesn't know
  ([decision 0168](../../docs/decisions/0168-from-1-0-a-minor-version-of-the-ir-only-adds.md)).

## Why not JSON Schema

JSON Schema is an open validation language (`oneOf`, `allOf`, `if`/`then`, `$ref` anywhere), so every
emitter would have to handle all of it, and it has no notion of procedures, result sets, provenance or
unknowns. The IR is small and closed instead: an emitter that handles the IR's records (`IrDocument` and the records it
holds, one to a file in this folder) handles every document. It maps to JSON Schema without loss.

## Conformance

A **document** is a JSON text, UTF-8 without a byte order mark, whose root is an object as this page describes. Three kinds
of program handle one.

**A writer** (a front end, or a tool that transforms documents):
- must write `irVersion` as `"0.49"` for a document that holds anything 0.49 added ("Changelog", below), as `"0.48"` for any other
  that holds a definition in `xmlSchemaCollections`, `clrTypes` or
  `assemblies`, as `"0.47"` for any other in which a field's side says `optional`, and as `"0.46"` for the rest, and a document
  that this page and the schema allow;
- should name the build that wrote it (`source.writtenBy`), as every document haruspex's command line writes does, and must name
  its baseline's writer only when it names its own; and must name a build only for claims that build made ("A document", below);
- must list in a source's `builds` only packages that source read, each once: its `package`, or a reference found (one with
  `sha256`), by the name the source gives it;
- must write a source's `paths` only for a source read from two or more folders, each once, and then no `path`; a source read
  from one folder names it in `path`;
- must write a table type in `tableTypes` exactly when a parameter names it, and a parameter that refers to a named type only as
  an array of the rows of the table type its `tableType` names ("Table types", below);
- must write an `xml` schema collection's or a CLR type's definition exactly when a parameter or a table type's column names it,
  and an assembly exactly when a CLR type's values come from it, directly or through another's references ("User types'
  definitions", below);
- must write `text` on an object exactly when its kind is `query`;
- must write a flag and its reasons together: `nullable`, `itemsNullable`, `valuesNullable`, `mayBeAbsent` and `mayBeMissing` are `true`
  exactly when the matching list of reasons (`nullableBecause`, …) is there, with at least one reason;
- must write every `ref` as the name of a type in `types`, and every `values.fold` as the name of a fold in `folds`;
- must write a number in a facet (a bound, a value set's item) as plain decimal text, with no exponent;
- must claim only what holds for every execution, and must write anything it can't prove as an `unknown` node with an
  entry in `unknowns`;
- may leave out any property this page marks optional, which then means what this page says its absence means.

**A reader**:
- must read `irVersion` first and must refuse a document of any version but 0.46, 0.47, 0.48 and 0.49, older or newer, without reading
  further. It must refuse a document whose label is newer than every version it reads, by the label's path (`$.irVersion`),
  before it reads anything else in the document, and must not skip what it doesn't know
  ([decision 0168](../../docs/decisions/0168-from-1-0-a-minor-version-of-the-ir-only-adds.md));
- may refuse a document nested deeper than it can read, saying that this is why. The reader in `Haruspex.Ir` reads 1,000 levels of objects
  and arrays, and the npm package's reads 500
  ([decision 0206](../../docs/decisions/0206-a-backend-in-any-language-reads-the-ir-through-a-package.md));
- must refuse a side that says `optional` in a document labelled 0.46, and a document labelled 0.47 in which no side
  does;
- must refuse a definition in `xmlSchemaCollections`, `clrTypes` or `assemblies` in a document labelled 0.46 or 0.47, and a
  document labelled 0.48 that holds none;
- must refuse an `xmlSchemaCollection` that names no collection in `xmlSchemaCollections`, or that is given on a value that isn't
  `xml` typed by that collection; a `clrType` that names no type in `clrTypes`, that is given on a table-valued parameter, or
  on a value of a type haruspex models; a collection or CLR type nothing names; an assembly no CLR type's values come from; a
  CLR type's `assembly`, or a name in an assembly's `references`, that `assemblies` doesn't hold, and `references` that name an
  assembly twice; and a collection with no schema documents;
- must refuse `tableTypes`, `xmlSchemaCollections`, `clrTypes` or `assemblies` written empty, since a document that holds
  none leaves it out, and either of `clrTypes` and `assemblies` without the other;
- must refuse, in a document whose `source` names no `baseline`, a reason whose rule is `not-in-both` and a field's `sides`; and a
  document whose source names no `writtenBy` while its baseline names one;
- must refuse a claim on a declared column, endpoint, parameter or function (`column-json`, `endpoint-json`, `parameter-json`,
  `function-json`) whose `via` names nothing the document declares, a parameter's `content` in a document that declares no
  parameter, and a reason of the rule `null-accepted` anywhere but a parameter;
- must refuse a parameter's `refusesNull` other than `true` or without `refusedBy`, its `refusedBy` without `refusesNull`, its
  `acceptedBecause` beside `refusesNull`, empty or with a rule other than `null-accepted`, `refusesNull` for an `OUTPUT` or
  table-valued parameter, and a parameter's `defaultRefused` other than `true`, without `refusesNull` or without `hasDefault` true;
- must refuse a field with both `name` and `unnamed`, with neither, or with `unnamed` false, and a field that is `unnamed` in a
  type that is no rowset result's row;
- must refuse a field's `mayBeRequired` other than `true`, or on a field whose `presence` isn't `optional`, and an array's
  `itemsMayBeNonNull` other than `true`, or without `itemsNullable` true;
- must refuse a field's `reads` that is empty or gives one read twice, a read whose `type` is no scalar, one by `json-value`
  without a `type`, one by `object` with a `type`, one that is no `with-column` with a `collation`, and a read's `certain` other than `true`;
- must refuse an empty `description`;
- must refuse a source's `paths` with fewer than two folders, a folder twice or an empty one, and `paths` beside `path`;
- must refuse `whole` on a value that isn't a number, and in a document labelled before 0.49;
- must refuse `step` on a value that isn't a number, a `step` whose `value` isn't above 0, and either in a document labelled
  before 0.49;
- must refuse a reason whose rule is `key-unusable` or `proposed-row` in a document labelled before 0.49, by the path of its `rule`;
- must refuse an unknown, a type's or a listed one, whose reason is `refused` in a document labelled before 0.49, by the path of its
  `reason`;
- must refuse a table type's column whose `type` is JSON text in a document labelled before 0.49, by the path of its `type`;
- must refuse a source's `compatibilityLevel` that is no whole number above 0, and one in a document labelled before 0.49;
- must refuse a source's `collation` that is empty, and one in a document labelled before 0.49;
- must refuse a source's `assumptions` that is empty, that has an empty name or a name twice, and one in a document labelled before 0.49;
- must refuse a binary value with a `format`, or with any facet but `length` or `maxLength`, and a binary value's length in
  `utf16` or with an `encoding`;
- must refuse an XML value with a `format` or with any facet;
- must refuse a parameter's `tableType` that names no table type in `tableTypes`, a table type no parameter names, a parameter
  that refers to a named type other than the rows of its table type, and a table type's row with a field that is neither a scalar nor JSON text, and a column of either kind
  whose `type` is neither;
- must refuse two objects with one `id`, two fields with one name in a type, and two parameters with one name in an object;
- must refuse a rowset whose type is not rows: an array of a named type or of an unknown, a `union` of such arrays, an `unknown`,
  or a type the config file declared (an `import`, or arrays of one) ("Results", below);
- must refuse a SHA-256 that is not 64 lower-case hexadecimal digits, a commit that is not 40 or 64 of them, a build's empty
  `version`, and a fold's class of no characters;
- must refuse a source's `builds` that is empty, that names a package twice, or that names a package the source didn't read:
  neither its `package` nor a reference with a `sha256`;
- must refuse a declared endpoint's `method` other than `GET`, `POST`, `PUT`, `PATCH` and `DELETE`, and an endpoint whose `schema`
  isn't its document's `openapi`;
- must refuse a result's `absentBecause` with a rule other than `no-rows`, and its `missingBecause` with one other than `not-run`,
  `not-in-both` or `declared`;
- must refuse a property this page doesn't list, a property given twice in one object, a name outside its vocabulary, a
  missing required property, an object of kind `query` without `text` or of another kind with it, a value of the wrong JSON
  type, a count that is negative or past 2,147,483,647, a number in a
  facet that is not plain decimal text, a union of fewer than two variants, a flag that disagrees with its reasons, a
  `ref` that names no type, a value set's `fold` that names no fold, a fold in `folds` that no value set names, and a `fold` on a
  set whose match isn't `canonical` or none on one whose match is;
- must not supply a default for a required property;
- should read numbers in facets as exact decimals, not as binary floating point;
- must follow the reader conventions for results that are absent or missing, which are the `mssql` driver's ("Results", below);
- must stop at a recursive type when it expands references ("Recursive types", below).

**An emitter** is a reader that writes code. It must not claim more than the document does: a value with reasons to be
null is nullable in what it writes, a `collation` value set is not an exact set, and an `unknown` is a value of any shape.

**Rules a reader need not check.** Three rules bind writers only, because a reader can't check them cheaply or doesn't
need to: once names are settled, every `name` and every key of `types` is an identifier ("Paths", below); a union's variants
are all different; and `recursive` is set exactly on the types that can reach themselves (a reader that needs to know may
find the cycles itself, "Recursive types"). `IrJsonReader` doesn't check them; an emitter must refuse a name it can't bind.

`IrJsonReader` and `IrJsonWriter` are this project's reader and writer, and follow every rule here that binds them.

**Rules only the reader checks.** The schema states every rule above that JSON Schema can, so a file it accepts and the reader
refuses breaks one of these. JSON Schema sees a document after it is parsed, and can't compare one value with another elsewhere
in it, so it can't state:

- **a number's form**: a count is written as digits alone (`99`, never `99.0` or `1e1`, which JSON Schema's `integer` accepts),
  and a facet's number as plain decimal text (`-12.5`, never `1e5`);
- **a key given twice** in one object, which a parser keeps one of;
- **a name that names nothing**: a `ref` must name a type in `types`, a value set's `fold` a fold in `folds`, a parameter's
  `tableType` a table type in `tableTypes`, a `column-json` claim's `via` a declared column, an `endpoint-json` claim's `via` a
  declared endpoint, a `parameter-json` claim's `via` a declared parameter, a `function-json` claim's `via` a declared function's
  value or column, and a source's `builds` its `package` or a reference with a `sha256`; a document in which a parameter has
  `content` must hold `declarations.parameters`; a declaration's `files` must hold
  its own `schema`; a table type must be one a parameter takes, a parameter may refer to a named type only as the rows of its table
  type, and a key's columns are the table type's; a parameter's or a column's
  `xmlSchemaCollection` must name a collection in `xmlSchemaCollections`, the one its `sql` names, and its `clrType` a type in
  `clrTypes`, whose `assembly`, and each name in an assembly's `references`, must name an assembly in `assemblies`;
- **a definition nothing uses**: an `xml` schema collection or CLR type no parameter or column names, an assembly no CLR type's
  values come from, and a fold in `folds` no value set names;
- **a value that must be another's**: the `schema` of an endpoint that has a `document` is that document's `openapi`;
- **a read given twice** in a field's `reads`: two alike but for `certain`;
- **a name given twice**: two objects of one `id`, two fields of one name in a type, two parameters of one name in an object, two
  result sets of one name, an assembly twice in another's `references`, a column, an endpoint, a parameter, or a function's value or column declared twice, and two columns of a table type whose names differ only in case;
- **a column without a name outside a rowset's row**: a field that is `unnamed` (0.44) belongs only to a type that a rowset
  result's array holds, which JSON Schema can't follow from the type to where it is used.

`IrReaderSchemaAgreementTests` breaks files both ways and names, for each one the schema accepts, which of these it breaks. It also
makes every single edit of the samples, and holds each that the reader alone refuses to this list.

## A document

```jsonc
{
  "irVersion": "0.46",                // versioned separately from the tool; a reader checks it first; 0.47 where a side says
                                      // optional; 0.48 where it holds a user type's definition
  "source": { "dialect": "tsql",      // the package is left out for a folder of scripts or a project file, the references for a folder
    "writtenBy": { "version": "0.0.0-preview-0123abcd", "commit": "0123abcd…" },  // the build whose claims these are
    "package": "sales.dacpac", "sha256": "3f1c…",
    "references": [{ "package": "ledger.dacpac", "sha256": "9a0e…", "database": "$(Ledger)" }],
    "builds": ["sales.dacpac"],       // the packages read that the config file declared builds; left out when none is
    "session": { "ansiWarnings": true } },  // the session is left out when the callers' options aren't declared
  "objects": [{                       // sorted by id
    "id": "sales.get_order",          // the name in the database: the object's identity
    "name": "GetOrder",               // the name for generated code, from the config file's naming rules
    "description": "One order, with its lines.",  // the database's own, from an extended property; left out when none
    "kind": "procedure",
    "at": "procedures/get_order.sql:1:1",
    "returnsCode": false,             // whether a call may end with a return code other than 0
    "parameters": [{ "name": "@order_id", "description": "The order to read.", "type": { … }, "hasDefault": false, "output": false }],
    "results": [{                     // null when they cannot be listed
      "encoding": "json", "type": { "ref": "GetOrderRow" },
      "mayBeAbsent": true, "absentBecause": [{ "rule": "no-rows", "at": "procedures/get_order.sql:7:5" }],
      "mayBeMissing": false,          // whether the set may not arrive at all, the sets after it in its place
      "cardinality": "at-most-one"    // how many rows: "one", "at-most-one" or "many"
    }]
  }],
  "types": {                          // named object types, sorted by name
    "GetOrderRow": { "kind": "object",
      "identity": { "procedure": "sales.get_order", "path": "results[0]" },   // what it is, whatever it is named
      "fields": [
      { "name": "shippedAt", "description": "When the order left the warehouse.", "type": { "kind": "datetime", "format": "offset", "sql": "datetimeoffset(0)" },
        "presence": "omitted-when-null", "nullable": true,
        "nullableBecause": [{ "rule": "nullable-column", "at": "sales.order.shipped_at" }],
        "from": [{ "column": "sales.order.shipped_at", "sql": "datetimeoffset(0)", "at": "tables/order.sql:6:5" }] },  // where it is read from
      { "name": "status", "type": { "kind": "string", "sql": "varchar(10)",
          "maxLength": { "value": 10, "unit": "bytes", "encoding": "single-byte", "from": { "type": "varchar(10)" } },
          "values": { "match": "canonical", "items": ["closed", "open"], "from": [{ "check": "sales.ck_order_status" }],
            "fold": "SQL_Latin1_General_CP1_CI_AS.codepage" } },
        "presence": "always", "nullable": false },
      { "name": "total", "type": { "kind": "number", "format": "decimal", "sql": "decimal(19,2)",
          "digits": { "precision": 19, "scale": 2, "from": { "type": "decimal(19,2)" } },
          "min": { "value": 0, "inclusive": false, "from": { "check": "sales.ck_order_total" } },
          "max": { "value": 99999999999999999.99, "inclusive": true, "from": { "type": "decimal(19,2)" } } },
        "presence": "always", "nullable": false }
    ] }
  },
  "unknowns": [                       // everything that could not be typed, and why
    { "object": "sales.order_report", "path": "results[0][].customer_name",
      "reason": "unsupported-expression", "detail": "The expression upper(c.name) is not modelled yet.",
      "at": "procedures/order_report.sql:6:8" }
  ],
  "overrides": [                      // claims the config file made rather than inference
    { "object": "sales.get_order", "path": "results[0].customer.email", "setting": "not-null",
      "why": "checkout requires an email" }
  ],
  "folds": {                          // how a collation compares strings, for the canonical value sets; sorted by name
    "SQL_Latin1_General_CP1_CI_AS.codepage": { "ignored": "",
      "classes": { " ": " ", "-": "-", ".": ".", "0": "0", "A": "Aa", "B": "Bb", …, "_": "_" } }
  }
}
```

Every property shown is required unless this page says it may be left out. An object's `results` is `null`, not `[]`, when
its result sets can't be listed: an empty list claims it returns none.

An object's `kind` is `procedure` or (0.22) `query`. A **query** is a file of the application holding one batch of SQL, which is
run with its parameters rather than called by a name: its `id` is the file's path, relative to the folder of the config file it
belongs to, with `/` between folders (`queries/get_order_card.sql`); `text` holds what it runs, the file's text with LF line
endings, and only a query has `text`. Its `parameters` are the variables its text uses without declaring, in the order of their
first use, each `hasDefault` and `output` false; each one's type is what a call declares it as, by its `sql`, and is the
`undecided-parameter` unknown where the file's uses don't decide it. A query's results are written as a procedure's are, and
its types' identity names it as `{ "query": "queries/get_order_card.sql", "path": … }`.

A result's `name` (0.23) is the key the object's function returns the set under, `order` or `lines`, as the config file names it
([decision 0070](../../docs/decisions/0070-a-procedure-s-result-sets-are-named-all-or-none.md)). An object's sets are named all or
none: a writer must give every set a `name` or leave it out of every one; each name must be an identifier (an ASCII letter, `_` or
`$`, then letters, digits, `_` or `$`), and no two sets of an object may have the same one. A reader refuses a document that
breaks any of these. `output` and `returnValue` are names the `mssql` emitter refuses, not the format: the function it writes for
an object returns the named sets in one object beside those two keys, under which it returns the `OUTPUT` parameters and the
return code, so a set of either name would collide with one
([decision 0070](../../docs/decisions/0070-a-procedure-s-result-sets-are-named-all-or-none.md)). That emitter refuses such a set
([HAR5203](../../docs/diagnostics/HAR5203.md)), and the config file refuses the names first
([HAR3023](../../docs/diagnostics/HAR3023.md)), so haruspex writes no document that holds one. Likewise a name a target's
language can't hold as a key, such as `__proto__` in JavaScript, is that target's emitter's to refuse.

`returnsCode` (0.22) says whether a call of the object may end with a return code other than 0: `true` when its body has a
`RETURN` whose value isn't the constant 0 or NULL, or when the body can't be read; `false` when every call that succeeds ends with
0, so the code tells a caller nothing, as for a body with no such `RETURN`, and for every query (SQL Server refuses `RETURN` with a
value in a batch run through `sp_executesql`). `at` is a source location, `path:line:column`
relative to the source root, or for a null reason the column it applies to (`schema.table.column`). What a location's path is
relative to depends on the document: the folder of a source read from one folder, or the project file's folder; the config
file's folder for a query file, and for every script of a source that lists `paths` (0.32), so that the path names the folder
listed (`procedures/get_order.sql`); inside a package, the package's name (`sales.dacpac/[sales].[get_order]`).

`source.dialect` names the SQL dialect of the source, the language the dialect's words the document carries are in: a scalar's
`sql`, the names of `session`'s options, a parameter's spelling and the type an unknown's `detail` names. It is a string, not a
closed vocabulary. SQL Server's front end writes `tsql`, the only value written today; a front end for another dialect writes a
name of its own, which no rule here reserves. A comparison reports a change of it. No reader in this project reads it otherwise:
the readers that parse `sql` ("The SQL type a scalar keeps", below) know T-SQL's names whatever it says, and fall back to the
claim that needs no name for one they don't know.

`source.package` and `source.sha256` (0.19) name the package the source was read from, such as a DACPAC, by its file name
without a folder, and the SHA-256 of its bytes as 64 lower-case hexadecimal digits; both are left out, together, for a source
that is not a package. `source.references` (0.19) lists the packages it refers to (for a project file, the packages it and the
projects it reads refer to), sorted by `package` and then `database`, the
same database first: each with its `sha256` when one was found and read, left out when none was (then nothing the package
holds is known, and an object it may define is an unknown like any other the source lacks), and a `database` when it is
another database, named as the reference names it (`master`, or a SQLCMD variable such as `$(Ledger)`, whose value is only
known when it is deployed). It is left out when there are none, and must not be written empty. A package's hash makes the
claims reproducible: the same packages give the same document. A claim about a table of another database rests on that
database's package being what is deployed there, which it may not be, since another database is deployed on its own schedule:
regenerate the document when a referenced package's hash changes.

`folds` (0.20) holds, by name, each fold a `canonical` value set names (`values.fold`), and no others; it is `{}` when none does.
A reader must refuse a fold that no set names, which a document read and written again would not keep. In the model a canonical
match carries its fold (`IrCanonicalMatch`), and the writer writes `folds` from the folds the matches carry (`IrDocumentFolds`),
so a set naming a fold the table lacks can't be built; two different folds under one name can, and the writer refuses them. A fold
says how a column's collation compares strings: `ignored`, the characters it ignores, and `classes`, the characters it holds equal
to each class, by the class's name, each as a string of UTF-16 code units in ordinal order. The **canonical form** of a string,
under a fold, is made in this order: drop each code unit in `ignored`; put a class's name in place of each code unit of that
class; keep every other code unit; then drop trailing spaces (U+0020). The order matters: a value ending with a space and an
ignored character is padded, as the database compares it. Two strings a column can hold are equal under its collation exactly when
their canonical forms are equal. A front end gives a fold only where it has shown that, for every string the column can hold
([decision 0043](../../docs/decisions/0043-a-value-set-is-canonical-by-a-fold-observed-from-the-server.md)).

`source.baseline` (0.24) is there exactly when the document combines two databases: the types `haruspex generate` writes
with a baseline, which hold against the database before a change is deployed (the baseline) and after it (the source). It is
the baseline's own source, written as a source is but without a `baseline` of its own: its `dialect`, and its `package`,
`sha256` and `references` when it was read from a package. Every claim in a combined document holds for both databases. A
reason only the baseline gives, and an unknown only the baseline has, place it (`at`) in the baseline's source, not the
document's ([decision 0072](../../docs/decisions/0072-a-document-written-with-a-baseline-is-the-combined-one-and-says-so.md)).
Where a combined object's `results` is null, its one unknown in them is the one at `results`, and no override is at or inside
`results`, as in a document of one database. Where they are listed, no unknown or override is at or inside a set past them, such
as one the baseline returns that the config file's names cut off
([decision 0073](../../docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md)).

`source.writtenBy` (0.30) names the build of the tool that wrote the document, and so whose rules made its claims: `version`, the
tool's version as it says it, never empty, and `commit`, the whole commit it was built from as 40 (or, in a repository that names
commits by SHA-256, 64) lower-case hexadecimal digits, left out when the build didn't know it, as one made from a copy of the source
without its history doesn't. Every document haruspex's command line writes has it; one a program writes through the library may
leave it out, and then says nothing of whose rules made its claims. A baseline's `writtenBy` names the build that wrote the baseline's
claims: the same build when the baseline was inferred from its source, the one its IR file named when it was read from one, and left
out when that file named none. A fix to one of a writer's rules may change a claim without changing the format, so two documents of
one version may say different things of the same source; a reader that holds a later build can tell, from `writtenBy`, that a
document's claims may be ones a fix has since withdrawn, and infer the source again. It isn't a claim: a comparison reports no change
in it ([decision 0117](../../docs/decisions/0117-an-ir-document-names-the-build-that-made-its-claims.md)).

`source.builds` (0.31) lists the packages the source read that the config file declared built from a project (its `builds`),
by the names its `package` and `references` give them, each once, sorted by ordinal order: the source's own package, or a
reference found (one with a `sha256`). A package a writer declared a build but didn't read is not listed, since nothing was
assumed of it. Every claim that rests on a listed package's primary key or unique constraint (that a result has at most one row,
for one) assumes the user's word that the package was built and its keys are enforced, which a package extracted from a database
can't say ([decision 0120](../../docs/decisions/0120-an-extract-s-key-constraints-are-no-key.md)). It is left out when none is,
and must not be written empty. A baseline lists its own. It is an assumption the claims rest on, as `session` is, so a comparison
reports a package listed in one document and not the other, at `source.builds["sales.dacpac"]` (or the baseline's)
([decision 0122](../../docs/decisions/0122-the-ir-records-the-packages-declared-builds.md)).

`source.compatibilityLevel` (0.49) is the database's compatibility level as the config file declares it, a whole number above 0
such as `120`, for a source that doesn't record one, such as a folder of scripts. Every claim in the document assumes it. It is left
out when none is declared, and when the source records its own level, which is used instead: a declared level that wasn't used isn't
an assumption. A baseline has its own. A comparison reports it changing, at `source.compatibilityLevel` (or the baseline's)
([decision 0200](../../docs/decisions/0200-a-folder-s-compatibility-level-is-declared-in-the-config-file.md)).

`source.collation` (0.49) is the database's default collation, such as `Latin1_General_100_CI_AS`, whose code page decides which characters a
`char` or `varchar` keeps. It is given only in a document that has such text a caller sends and the database holds in it: a parameter that is one, or
a key of a parameter's inferred JSON whose `reads` have a `with-column` of one without a `collation` of its own. A table type's column gives its own.
**In a document that has such text, a `collation` left out says that it isn't known**, and a program that compares two must not take it to be the same
as another. In any other document nothing needs it, so leaving it out says nothing. A baseline gives its own, as its own document gave it. A
comparison reports it changing where both documents need it, at `source.collation` (or the baseline's)
([decision 0254](../../docs/decisions/0254-a-source-gives-its-collation-where-what-a-caller-sends-is-held-in-it.md)).

`source.assumptions` (0.49) lists what the config file has the tool assume of the database though the server doesn't promise it, by the dialect's name for each, sorted. The T-SQL front end has one, `scansFindEachKeyOnce`: a scan meets each key once, whatever another session writes
while it runs. Any claim in the document may rest on each, and none says that it does. It is left out when nothing is assumed, and must not be written empty. A program that doesn't know a name must not take the claims for guarantees. A baseline lists its own. A comparison reports the list
changing, at `source.assumptions` (or the baseline's), and a fit reports it as ignored, since what fits may do so by an assumption
([decision 0245](../../docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md)).

`source.paths` (0.32) lists the folders of a source read from several folders of scripts as one database, each by its name as
found on disk, relative to the config file's folder, with `/`: in the case the disk has it, as each location and `files` name
it, whatever case the config file's list wrote it in. Each is listed once, sorted by ordinal order; the source then has no `path`, since no
one path says where it is. A source read from one folder, a project or a package names it in `path` and leaves `paths` out, so
a document of one source has no `paths`. The locations of a document read from several folders are relative to the
config file's folder (`tables/orders.sql:3:5`), so that each says which folder its script is in; a document of one folder keeps
them relative to that folder. Which scripts make up the database is what every claim rests on, so where either document's source
lists `paths`, a comparison reports a folder read in one and not the other, at `source.paths["db/tables"]` (or the baseline's),
taking a source of one folder as its `path`; two sources each of one place compare no paths
([decision 0127](../../docs/decisions/0127-a-source-may-be-several-folders.md)).

`source.session` (0.17) holds the options the callers' sessions are declared to set, by the dialect's name for each as the
config file writes it, `true` for on and `false` for off: for `tsql`, `ansiWarnings`, `arithAbort` and `concatNullYieldsNull`
(each since 0.17), `numericRoundAbort` (since 0.18) and `unmask` (since 24 Nov 2026, within 0.30: a reader doesn't interpret the
names, so a new one moved no version). `unmask` is not a `SET` option but a permission: `true` says the callers hold
`UNMASK`, so a masked column gives them its values
([decision 0118](../../docs/decisions/0118-a-masked-column-claims-only-its-type-nullability-and-greatest-length.md)). Every claim in the document assumes them. It is left out when none is declared, and must not be
written empty: then every claim holds whatever the callers set. A reader doesn't interpret
the names; an emitter should say what was assumed where its output is read, as the Zod emitter's header does
([decision 0038](../../docs/decisions/0038-the-callers-session-is-declared.md)).

## Table types

A **table-valued parameter** (0.26) is a parameter of a table type, a type the database defines as a table's columns, keys and
CHECK constraints, which a caller sends as a table of rows. Its `type` is an array of a named object type, the type's row, and
its `tableType` names the type's definition in the document's `tableTypes`. A document has `tableTypes` exactly when a parameter
names one, and holds only the types its parameters name
([decision 0077](../../docs/decisions/0077-the-ir-carries-a-table-type-s-definition.md)).

```jsonc
"parameters": [{ "name": "@lines", "type": { "kind": "array", "items": { "ref": "LineListRow" } },
  "tableType": "sales.line_list", "hasDefault": true, "output": false }],
…
"types": { "LineListRow": { "kind": "object",
  "identity": { "tableType": "sales.line_list", "path": "<sales.line_list>" },   // owned by the type, shared by its parameters
  "fields": [ { "name": "product_id", "type": { "kind": "number", "format": "int32", "sql": "int", … },
      "presence": "always", "nullable": false }, … ] } },
"tableTypes": {                       // by the name a parameter's tableType gives; sorted
  "sales.line_list": { "schema": "sales", "name": "line_list", "at": "types/line_list.sql:1:1",
    "columns": [                      // in the order declared, which is the order they are sent in
      { "name": "product_id", "sql": "int", "type": { "kind": "number", … }, "nullable": false },
      { "name": "qty", "sql": "smallint", "type": { …, "min": { "value": 0, "inclusive": false, … } }, "nullable": false },
      { "name": "serial", "sql": "int", "type": { … }, "nullable": false, "generated": "identity" },
      { "name": "note", "sql": "nvarchar(200)", "type": { … }, "nullable": true, "collation": "Latin1_General_100_CI_AS" } ],
    "keys": [{ "columns": ["product_id"] }, { "columns": ["note"], "ignoresDuplicates": true }],
    "checks": ["qty > 0"] } }
```

The **row** is what a client sends: every column of the type, in the type's order, each a key that is always there, typed as a
parameter of the column's type is ([decision 0054](../../docs/decisions/0054-a-parameter-is-checked-against-its-declared-type.md)),
nullable only where the column takes NULL, and each field's `from` is its column, named as a table's column is
(`sales.line_list.note`), so that its derivation starts there. A result read from a table-valued parameter, or from a table
variable of a table type, names the type's columns the same way, in its `from` and its reasons. The row's fields must be scalars, or JSON text
for a `json` or `vector(n)` column (0.49), typed as a parameter of the type is: any JSON text for `json`, and for `vector(n)` the
array of exactly n reals within the range a `real` keeps ([decision 0196](../../docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md)). A type with a column no row can give (an identity,
computed or `rowversion` column) has no row: its parameter's `type` is `unknown`, with its reason in `unknowns`, and the
parameter still names the definition. A table-valued parameter's `hasDefault` is `true`: a caller may leave it out, and the
procedure then reads no rows.

The **definition** is the database's side: the type's `schema` and `name` as the database names them, where it is defined
(`at`), and its `columns`, `keys` and `checks`. A column has its `name`; its `sql` type as the source spells it, left out only for
a computed column; its `type`, a scalar with the facts its declaration and the type's CHECK constraints prove, or (0.49) the
JSON text of a `json` or `vector(n)` column, the same as its row's field, left out when the type isn't modelled; whether it is `nullable`; `generated`, how the server fills it when a row can't (`identity`, `computed` or
`rowversion`), left out for any other; and its `collation`, given for a string column whose collation is known. A key lists its
columns in key order, and `ignoresDuplicates` is `true` when a row whose key another has is dropped without an error rather than
refused (left out when false). Each of `checks` is a CHECK constraint's condition as written, on one line, its comments and runs of white
space each one space, so that one condition from two sources (a folder and its DACPAC) reads alike. A column's default is not
recorded: a row sent never takes it.

## User types' definitions

A parameter, or a table type's column, may be declared with a type the database defines that isn't a table type: `xml` typed by
an **XML schema collection**, or a **CLR type**, whose values come from .NET code. The IR models neither's values, but from 0.48 it
may hold their definitions, so that two documents can show one unchanged
([decision 0170](../../docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md)). A value of
such a type names its definition by key: `xmlSchemaCollection` beside a typed `xml` scalar, and `clrType` beside a parameter whose
`type` is `unknown`, or a column without a `type`. A definition is held only where the source proves all of it; a value whose type
has none names nothing, as before 0.48, and nothing says its type is unchanged.

```jsonc
"parameters": [
  { "name": "@shape", "type": { "kind": "xml", "sql": "xml(DOCUMENT sales.spec_schema)" },
    "xmlSchemaCollection": "sales.spec_schema", "hasDefault": false, "output": false },
  { "name": "@spot", "type": { "kind": "unknown", "reason": "unsupported-sql-type" },
    "clrType": "geo.point", "hasDefault": true, "output": false } ],
…
"xmlSchemaCollections": {             // by the name a typed xml's sql gives (schema.name); sorted
  "sales.spec_schema": { "schema": "sales", "name": "spec_schema", "at": "types/spec_schema.sql:1:1",
    "schemas": [                      // in the order given: the one it is created with, then each ALTER … ADD's
      { "targetNamespace": "urn:spec", "sha256": "1111…" },
      { "targetNamespace": "", "sha256": "2222…" } ] } },
"clrTypes": {                         // by schema.name; sorted
  "geo.point": { "schema": "geo", "name": "point", "at": "types/point.sql:3:1", "assembly": "GeoClr", "class": "Geo.Point" } },
"assemblies": {                       // by the name the database gives each; sorted
  "GeoClr": { "at": "types/point.sql:1:1", "version": "1.0.0.0", "sha256": "3333…", "permissionSet": "safe",
    "references": ["GeoCore"] },
  "GeoCore": { "at": "types/core.sql:1:1", "version": "2.1.0.0", "sha256": "4444…", "permissionSet": "external-access",
    "references": [] } }
```

A **collection** is its `schema` and `name`, where it is created (`at`), and its `schemas`, the top-level `xs:schema` elements of
the texts it was given, in order, each with its `targetNamespace` (empty for none) and the SHA-256 of a canonical form of it: the
element written again without what XML gives no meaning (the XML declaration, comments, processing instructions, white space alone
between elements, the order of attributes, how a character is escaped, how an empty element is written), and with everything else,
prefixes included. Two collections whose `schemas` are equal, in order, take the same documents.

A **CLR type** is its `schema` and `name`, where it is created, its `assembly`, by the name the database gives it, and its `class`,
with its namespace. An **assembly** is where it is created, its `version` from its own metadata, the SHA-256 of its bytes, its
`permissionSet` (`safe`, `external-access` or `unsafe`), and the names of the assemblies it refers to (`references`), leaving out the
libraries the server loads itself. So every name is a key of `assemblies`: a type whose assemblies the source doesn't all hold, with their
bytes, has no definition. Two CLR types are the same type when their names, classes and every assembly their values come
from are equal, wherever each is created.

## Type nodes

A type node is one of these, and nothing else:

| Node | Written as | Means |
|---|---|---|
| scalar | `{ "kind", "format"?, "sql"?, facets… }` | a value of a logical kind (below), refined by `format`, with the source's own type in `sql` (left out only when it has none: in declared results, and in a JSON literal's scalars), which some readers parse ("The SQL type a scalar keeps", below), and its facets ("Facets", below) |
| reference | `{ "ref" }` | the named object type `ref` in `types`, which must exist |
| array | `{ "kind": "array", "items", "itemsNullable"?, "itemsNullableBecause"?, "minItems"?, "maxItems"? }` | any number of items of one type. Items are never null unless `itemsNullable` is `true`, with its reasons; `itemsNullable` may be left out when false. `minItems` and `maxItems`, when there, bound how many there are |
| tuple | `{ "kind": "tuple", "items": [{ "type", "nullable", "nullableBecause"? }, …] }` | exactly these positions, in order, each with its own type and nullability |
| record | `{ "kind": "record", "values", "valuesNullable", "valuesNullableBecause"? }` | an object whose keys are data: any string keys (possibly repeated in the text, which `JSON.parse` reads as the last), each to a value of `values` |
| union | `{ "kind": "union", "variants": […] }` | a value of one of the variants: at least two, all different |
| JSON text | `{ "kind": "json-text", "content"? }` | a string holding JSON, which the consumer parses. With `content`, a non-null string parses to a value of that type (the JSON was built here). Without it, only "JSON" is claimed |
| any JSON | `{ "kind": "any-json", "objectOrArray"? }` | (0.28) any JSON value: an object, an array, a string, a number, a boolean or `null`, of any content. Not an unknown: the value is known to be JSON, so it nests as JSON, and a consumer may check that it is, but nothing of its shape is claimed. With `objectOrArray` `true` it is only ever an object or an array; left out when false. A column declared with the schema `{}` or `true` holds it ([decision 0094](../../docs/decisions/0094-any-json-is-a-type-of-its-own.md)) |
| import | `{ "kind": "import", "name", "from" }` | a value the config file declares to be of the application's own schema: `name`, exported by the module `from`. `from` is a path relative to the folder the IR file is in, when it starts `./` or `../`, and otherwise a name the target resolves itself (a package, a path alias). Emitters import and use it as it is, so the value is still checked, by that schema, which receives the value as it arrives: the string, where it replaces JSON text |
| unknown | `{ "kind": "unknown", "reason" }` | a value of any shape: nothing is claimed. The document's `unknowns` says why, and where |

A named object type, in `types`, is `{ "kind": "object", "recursive"?, "nameDeclared"?, "open"?, "identity"?, "fields": […] }`; each field is
`{ "name", "description"?, "type", "presence", "nullable", "nullableBecause"?, "from"?, "sides"? }`. `presence` is `always` (the key is there, null or not),
`omitted-when-null` (the key is left out when the value is null), or (0.24) `optional` (the key may be left out whatever its
value, and when it is there, its value is null only with a reason). A combined document has `optional` where one of its
databases doesn't return the key, or one of that database's types at that place doesn't, or one leaves it out when null where
the other sends the null, or a database's own field may be left out (its side says so); `explain` says which from the field's
sides ("Where a field came from", below); and (0.28) a document has it in
JSON a column is declared to hold, for a key the schema doesn't require: the application may leave it out, or write it null where
the schema allows null. `recursive` may be left out
when false. `nameDeclared` (0.23) is `true` when the config file gave the type its name rather than
the naming rules, and may be left out when false: an emitter that declares a shape several types share once declares it under such a
name ([decision 0071](../../docs/decisions/0071-a-shared-shape-is-named-by-declaration-or-by-its-structure.md)). `open` (0.28) is
`true` when its values may hold keys it doesn't list, each of any JSON value: an object in JSON a column is declared to hold, whose
schema doesn't close it, since the application that wrote it may have added others; it may be left out when false, when its values
hold only its fields' keys, as every object the database builds does. An emitter must never refuse a value of an open type for a key
it doesn't list: not under a strict objects setting, and not to tell a union's variants apart. `identity` is left
out only in a document built by hand.

**Columns without a name** (0.44). A rowset's column that SQL Server sends without a name (an expression with no alias,
`count(*)`) is a field in its place, `{ "unnamed": true, "type", "presence", "nullable", … }`, with no `name`: never an empty
one, which SQL Server refuses for a column (1038). It is a column of a rowset's row and of nothing else, since SQL Server
refuses one wherever a name is needed (a JSON key, a derived table's column), and a path finds it by its place, `[#2]`
(below). The document says only what SQL Server sends; what a reader that keys a row by name receives is that reader's
convention, under "Results"
([decision 0159](../../docs/decisions/0159-an-unnamed-column-is-typed-in-its-place.md)).

**Descriptions** (0.33). An object, a parameter and a field may have a `description`: the database's own text for it, from an
extended property the config file names (`MS_Description` by default), never empty. A field's is the description of the one
table or view column it is, unchanged, or of a set operation's column whose every query's column has that same description; a
field read from several columns, from an expression over one, or a variant of a union that joining made, has none. An object's is its procedure's, and a parameter's its own; a query
file has none. A description is documentation, not a claim: a comparison reports no change in it, and a fit ignores it. In a
combined document, an object's, a parameter's or a field's is kept only where both databases give the same text
([decision 0128](../../docs/decisions/0128-a-column-s-description-reaches-the-fields-that-are-that-column.md)). Its line
endings are LF.

**Where a field came from** (0.25). `from` lists the table columns the field's value is read from, in the order the SQL first
reads them, each `{ "column", "sql"?, "at" }`: the column as `schema.table.column` (as a `nullable-column` reason names it), its
type as a scalar's `sql` is written (left out for a column the IR doesn't type as a scalar), and where it is declared. A column
only tested (a `WHEN`, a condition), only ordering or partitioning a window, or read in a subquery, is not one of them, and
`from` is left out when there are none: a literal, a count of rows, a parameter. With the field's null reasons, each a rule and
where it applied, it is the field's derivation, which `haruspex explain` shows without the SQL
([decision 0078](../../docs/decisions/0078-the-ir-says-where-each-field-came-from.md)). In a combined document, `sides` gives the
field as each database gave it before they were combined, `{ "baseline"?, "candidate"? }`, each
`{ "presence", "nullable", "nullableBecause"?, "sql"?, "from"? }`, a side left out where that database doesn't return the key,
and at least one given: a combined field comes from one database or both, the three cases of `IrFieldSides`, so sides with
neither can't be built, and the reader refuses them; `sides` is left out where both databases give the field exactly as it is,
which it would only repeat.
A side's `presence` (0.47) may be `optional`, as a database's own field may be since 0.28: a key a column's declared JSON schema
doesn't require, which that database may leave out whatever its value. One combined type may accept several of the baseline's
types, as a candidate's row accepts the rows of a branch the candidate removed beside its own (a union's variants pair one to
one, [decision 0167](../../docs/decisions/0167-a-union-s-variants-pair-one-to-one.md)); its candidate side is then still the
candidate's own field, and its baseline side stands for each of those types that returns the key. It is that one's field where
they give it alike, and otherwise `always` where each always sends the key, `omitted-when-null` where each leaves it out when null
or always sends it and never null, and `optional` otherwise: where one may leave the key out whatever its value, or where one
sends the key as null and another leaves it out when null, which together may do either. Its `nullableBecause` and `from` are each
type's together, and its `sql` is given only where each gives the same. A key one of them doesn't return is shown by the combined
field's `optional`, not by its side. A document in which a side says `optional` is labelled 0.47, and every other is labelled 0.46
and written as before, so that a reader of 0.46 goes on reading it
([decision 0078](../../docs/decisions/0078-the-ir-says-where-each-field-came-from.md), amended;
[decision 0166](../../docs/decisions/0166-a-side-may-say-optional.md)).
A source's `path` (0.25) is where it was read from, as the config file names it, relative to that file's folder and
`/`-separated, so the same on every machine; `explain` labels each side of a combined field with it. A source's `files` (0.25) gives the SHA-256 of each script file the document's locations point into, by its path as a location
writes it, of its text with LF line endings in UTF-8, so that a reader can tell the file in front of it is the one a location
was written from, as `sha256` tells a package. None of these is a claim: a comparison reports no change in them.

**Logical kinds.** `string`, `number`, `boolean`, `date` (no time, no zone), `time` (no date, no zone), `datetime`,
`uuid` (8-4-4-4-12 hex digits, not necessarily an RFC 9562 UUID), (0.27) `bytes`, a string of bytes, whose only facet is its
length in bytes and which has no format
([decision 0081](../../docs/decisions/0081-binary-values-are-a-kind-of-their-own-counted-in-bytes.md)), and (0.34) `xml`, XML
text, as the engine writes the instance in every encoding, with no format and no facets; its `sql` names the schema collection
that types it, if any (`xml(DOCUMENT dbo.card_schema)`), whose schemas the IR doesn't hold, so a fit takes an untyped `xml`
parameter and refuses a typed one
([decision 0133](../../docs/decisions/0133-an-xml-value-is-a-kind-of-its-own-a-branded-string.md)). `format` refines a `number` as `uint8`, `int16`,
`int32`, `int64`, `decimal` or `float`, and a `datetime` as `local` (no offset) or `offset`. Dates, times, identifiers and bytes
are kinds, not strings, because in JSON they arrive as strings in a known format and in a rowset as a driver's native
values, so an emitter can validate them only if it knows which each one is. What each kind's JSON value looks like is the
front end's to say, from what its engine writes ([SQL Server's](../../docs/ir-by-construct.md#scalars-in-json)).

## Null reasons

A value can be null, a key absent or a result missing only for a reason, and the reason says why, never which construct
of which dialect made it ([decision 0025](../../docs/decisions/0025-null-reasons-in-neutral-terms.md)). Each reason is
`{ "rule", "at", "detail"? }`, `at` pointing at the construct or the column. `detail` (0.29) says what, there, makes it so, in
words, when there is more to say than the rule: for a value read from JSON at a path, the steps that may find nothing or `null`
("`$.address` may be left out, as the schema doesn't require it"), which `explain` prints beside the rule
([decision 0097](../../docs/decisions/0097-a-path-into-json-of-known-shape-is-walked-step-by-step.md)). It is prose for a person,
not a claim: a reader must not read meaning from its words. A reader must refuse a `rule` not in this list.

| `rule` | The value can be null because |
|---|---|
| `nullable-column` | the stored column it reads may hold null |
| `unmatched-row` | it comes from the optional side of an outer join that had no row to match |
| `unmatched-lateral-row` | it comes from the right side of an outer lateral join whose query returned no row for the left's row |
| `empty-subquery` | it is a subquery's value, null when the subquery returns no row |
| `all-fields-null` | it is a nested object that is left out when every one of its fields is null |
| `empty-aggregate` | it is an aggregate over a whole query, null over no rows |
| `function-result` | it is a function's result, typed from its declared return type only |
| `parameter` | it is a parameter, which a caller may pass as null |
| `null-input` | it is a call of a function that returns null, without running, when given a null argument |
| `no-rows` | (of a result, its `absentBecause`) the query returns no row at all when nothing matches |
| `not-run` | (of a result, its `missingBecause`) the statement that returns it may not run, so the result set is missing, not empty |
| `variable` | it is a variable, null until a value never null is assigned on every path |
| `count-overflow` | it is a count, which overflows its type over enough rows, and the engine or the caller's session may make that null |
| `arithmetic-overflow` | it is arithmetic or a conversion that can overflow or divide by zero, and the engine or the caller's session may make that null |
| `precision-loss` | it is a decimal that may be rounded to fewer places, and the engine or the caller's session may make that null |
| `failed-conversion` | it is a conversion that gives null rather than an error when the value doesn't convert |
| `subtotal-row` | it is a grouped column or expression, and the query adds subtotal rows, which total over it and hold null in it |
| `missing-for-action` | it is a column a statement taking several actions reports, which some of the actions don't set |
| `proposed-row` | (0.49) it is a column of a row a statement proposed, where other code runs in place of storing it, so the table never checked it: SQL Server's `INSTEAD OF` trigger |
| `no-branch-matched` | it is a choice with no branch for when none of its conditions holds |
| `null-literal` | it is, or may be, the null literal |
| `out-of-range` | it is given an index, a code, a position, a count or a length that may be outside the range it reads, or a name or an id that may resolve to nothing, or to something the caller isn't allowed to see, and gives null for it: SQL Server's `CHOOSE`, `CHAR` and `STUFF` past their ranges, and `DB_NAME(id)`, `IDENT_CURRENT`, `OBJECT_ID` and the other catalogue functions, even of an object the project defines |
| `read-twice` | it is read a second time after it was tested, and may have changed between the reads, or been computed again for the second |
| `null-when-equal` | it is made null when it equals a given value |
| `json-null-or-absent` | it is read from JSON at a path, where the JSON may hold null, nothing, or the wrong kind of value |
| `empty-frame` | it is a window function over a frame that may hold no row |
| `window-edge` | it reads a row before or after the current one, which may be past the edge of its partition |
| `domain-error` | it is a math function that may be given a value outside its domain, and the engine or the caller's session may make that null |
| `too-few-values` | it is a sample statistic, null over fewer than two values |
| `unknown` | it rests on a value whose type is unknown, so nothing is proved about it: its own, or one given to a variable or column it reads, which keeps its type ("Unknowns and overrides", below) |
| `declared` | its declaration says it may be null, or absent (in declared results, in the config file or the SQL), which for a result doesn't say how, so it is among its `missingBecause`; `at` is the procedure declared |
| `not-in-both` | (0.24, of a result in a combined document, its `missingBecause`) only one of the two databases returns it, so against the other it is missing; `at` is the object |
| `xml-value` | (0.34) it is read from XML by `.value()`, or as an `OPENXML` column, which is null where its path finds no node, or the XML is null; `at` is the `.value()` or `OPENXML` call |
| `session-state` | (0.38) it reads the state of the session or the server, which holds no value in some states: SQL Server's `SCOPE_IDENTITY()` and `@@IDENTITY` before an insert gives an identity, the error functions outside a `CATCH`, `CONTEXT_INFO()` before it is set, `@@REMSERVER` with no remote caller, `@@SERVERNAME` on a server with no local name, `SCHEMA_ID()` and `SCHEMA_NAME()` for a user whose default schema does not exist, `COLUMNS_UPDATED()` outside a DML trigger and `EVENTDATA()` outside a DDL trigger, a procedure a trigger runs included; where it is read never removes it; `detail` says which states; `at` is the call |
| `computed-again` | (0.39) it is computed by a call the server may run again after a filter, a `CASE` branch or `COALESCE` tested it: SQL Server's CLR scalar function, or a T-SQL scalar function that reaches one, which the server copies into the filter and the select list; or any call not known to give one value each time, such as `NEWID()`, in a `VALUES` list of several rows or a `UNION ALL` that reads no table, whose values the server computes where they are read; so the test proves nothing of what is read, and the value keeps its other reasons; `detail` names the call; `at` is the call |
| `null-accepted` | (0.43) only on a parameter: the body tests it for NULL, as a guard would, but a NULL argument may still not fail the call; `at` is where the NULL's path is let through (a `RETURN` or the end, an assignment, a statement with an effect, or a construct not followed), and `detail` says which ("A parameter a NULL argument fails", below) |
| `key-unusable` | (0.49) it is encrypted, decrypted or signed with a key the call may not be able to use, and gives null rather than an error: SQL Server's `ENCRYPTBYKEY` and `DECRYPTBYKEY` when the symmetric key isn't open in the session, a decryption of bytes that are another key's ciphertext or none, by a wrong passphrase or with an authenticator that doesn't fit, and a protected private key's missing or wrong password; where it is read never removes it; `detail` says which states; `at` is the call ([decision 0193](../../docs/decisions/0193-a-key-a-call-may-not-be-able-to-use-is-a-null-reason-of-its-own.md)) |

## Unknowns and overrides

An unknown is `{ "object", "path", "reason", "detail", "at" }`: the object it belongs to, where in it ("Paths", below), a reason,
a sentence for people (which one reader also reads, failing safe when it can't: "The SQL type a scalar keeps", below), and the
source location. A reader must refuse a `reason` not in this list.

An entry is for a place whose claim rests on an unknown, in one of two ways
([decision 0223](../../docs/decisions/0223-an-unknown-is-counted-where-a-claim-in-the-output-rests-on-it.md)):

- **Its type is unknown:** the node at `path` is `unknown`, with the same `reason`.
- **Its type is known, and an unknown is among its reasons to be null:** a reason whose rule is `unknown`, whose `at` is the
  entry's `at` or is named in its detail. A variable of a declared type keeps its type whatever it is assigned, so an unknown
  assigned to it reaches each place the variable's value goes as that reason alone. So does an unknown written to a column whose
  type is fixed already: one `SELECT … INTO` made, or a recursive CTE's. So does one written to a declared column that may be
  null, which holds what its writes stored, and gives that reason beside its own. The entry gives the reason, the detail and the place of
  the unknown, and its detail names any other unknown the place rests on. A reader must not take an entry at a path to mean that the type there is unknown: the type node says that.

Each place an unknown reaches is an entry, so one unknown read into two columns is two, and a count of `unknowns` counts the places
in the output that claim less than a known value would let them. An unknown that changes no claim, as a column that can't be found
in a `WHERE`, has no entry.

| `reason` | What could not be typed |
|---|---|
| `unsupported-statement` | a statement not modelled yet, which may return results of its own |
| `external-code` | results produced by code outside the project |
| `redefined` | an object defined more than once, or one that another statement changes, or whose name another statement may give to something else |
| `unsupported-query` | a query form not modelled yet |
| `unsupported-expression` | an expression or function not modelled yet |
| `unsupported-source` | a table source or join not modelled yet |
| `unsupported-sql-type` | a SQL type not modelled yet |
| `unresolved-table` | a table not defined in the project |
| `unresolved-column` | a column that cannot be found, or is ambiguous, in the tables in scope |
| `unnamed-column` | a column without a name where a name is needed (`FOR JSON`, a table `SELECT … INTO` makes), or named after one the source doesn't record; a rowset's column without a name is typed in its place ("Columns without a name") |
| `duplicate-column` | two result columns that claim the same key |
| `unresolved-recursion` | functions that call themselves and reached no fixed point, or never return a value |
| `json-shape-unknown` | JSON whose shape is in the data, not the project |
| `caller-temp-table` | a temporary table the caller may have created, whose shape depends on who calls |
| `varying-results` | result sets that depend on the path in a way a list can't express |
| `dynamic-sql` | SQL built as a string when the procedure runs |
| `procedure-variable` | a call of a procedure chosen when the call runs |
| `system-procedure` | a call of one of the engine's own procedures |
| `missing-procedure` | a call of a procedure that is not in the project |
| `ambiguous-procedure` | a call whose procedure depends on the caller's default schema |
| `trigger-results` | a statement firing a trigger that may return result sets of its own: one of the project, or one of another database a DDL statement names |
| `hidden-column` | a result set with a column the server marks hidden, which some drivers list and others don't |
| `encrypted-definition` | (0.19) a module created `WITH ENCRYPTION` whose definition the source doesn't hold, such as a DACPAC extracted from a database |
| `sqlcmd-variable` | (0.21) a literal or a name holding a SQLCMD variable, `$(Region)`, which a deployment replaces with its value, so nothing drawn from the written text holds |
| `undecided-parameter` | (0.22) a query's parameter whose uses don't decide its type: none does, or two decide differently; a declaration in the file decides it instead |
| `refused` | (0.49) SQL the database refuses, or may, when it is created or when it runs; the detail says which, the error and what to change, and no declaration makes it run |

An override is `{ "object", "path", "setting", "via"?, "why"? }`: a claim the config file made rather than inference, kept so
that what the database proves and what a person asserts stay apart. `setting` is `not-null` (declared never null), `type`
(declared an imported schema), `exact-values` (a `collation` value set declared exact), `results` (the results declared,
not inferred; with `via`, a caller's results include a declared callee's, named by `via`) or (0.28) `column-json` (the object
reads a column declared to hold JSON of a schema, named by `via` as `schema.table.column`, which `declarations.columns` must declare; its
`path` is `results`) or (0.36) `endpoint-json` (the object reads the response declared for an external REST endpoint, named by
`via` as its method and URL, `GET https://billing.example/plans/{id}`, which `declarations.endpoints` must declare; its `path` is `results`)
or (0.37) `parameter-json` (the object takes a parameter declared to hold JSON of a schema, or reaches a body that does, named by
`via` as `schema.object.@name`, which `declarations.parameters` must declare; its `path` is `results`) or (0.40) `function-json` (the object
calls a CLR function whose value is declared to be JSON of a schema, or reads such a CLR table function's column, or reaches a body
that does, named by `via` as `schema.function` or `schema.function.column`, which `declarations.functions` must declare; its `path` is
`results`).
`why` is the reason the config
file gives, when it needs one. An emitter needs neither: the types already carry the result.

## What rests on a person's word

Most of a document is proved from the source. Some of it is a person's word instead, through the config file or an annotation
in the SQL: a claim nothing in the source proves, which the generated code checks where it can. A reader that must tell proved
from declared finds each kind here.

| What a person declares | Where the document records it |
|---|---|
| that a value may be null, or a result absent | a reason whose rule is `declared`, among a value's reasons to be null or a result's `missingBecause`; its `at` is the procedure declared ("Null reasons", above) |
| a value set, or a minimum length | a facet whose `from` is `{ "declared": "<what>" }`, naming the column or the procedure declared ("Facets", below) |
| a claim made over what was inferred | an entry in `overrides`, by its `setting`: `not-null`, `type`, `exact-values`, `results`, `column-json`, `endpoint-json`, `parameter-json` or `function-json` ("Unknowns and overrides", above) |
| the JSON a column, an endpoint, a parameter or a CLR function holds | the declarations themselves, under `declarations`: `columns`, `endpoints`, `parameters` and `functions`, each with the hash of every file it read ("Column declarations", "Endpoint declarations", "Parameter declarations" and "Function declarations", below) |
| that a package was built from a project, so its keys are enforced | `source.builds`, and the baseline's ("A document", above) |
| the database's compatibility level, where its source doesn't record it | `source.compatibilityLevel`, and the baseline's ("A document", above) |
| what the callers' sessions set | `source.session` ("A document", above) |
| a race the project accepts | `source.assumptions`, and the baseline's ("A document", above) |

The first four are claims about values; the last four are premises every claim in the document rests on, written once in `source`.

## Paths

Unknowns, type identities and the config file's overrides write a place the same way (`IrPath.cs`): keys as `.key`, or
`["a key"]` (its text a JSON string) when the key is not an identifier; a tuple's position as `[0]`, a record's values as
`{}`, an array's items as `[]` and what JSON text parses to as `<json>`; a union's variants share their path. A row's column
without a name (0.44) is its place, counting every column from one as SQL Server's `column_ordinal` does: `results[0][][#2]`.
The config file's overrides don't take one: the column is named by an alias in the SQL. Inside a
recursive type the path starts at the type, named by its function, `<bom.components>.part.label`, because the type is
shared: the unknown is listed under every object whose results reach it.

An identifier is an ASCII letter, `_` or `$` followed by letters, digits, `_` or `$` (`IrIdentifiers.cs`): the format's own
rule, the ASCII part of what most languages accept. Once names are settled (Haruspex.Config settles them after inference),
every `name` and every key of `types` is an identifier; a front end's own document, before that, holds each object's id as
its name. A target may reserve some identifiers for itself, and its emitter must refuse those as names it binds.

## Names and identity

The IR keeps SQL names as the canonical identity: each object's `id`, and each object type's `identity`, the object
(`procedure`, `query` (0.22), `function` for a recursive function's types, or (0.26) `tableType` for a table type's row) and the
path that own it. A query's identity is
its file's path, since a file has no name in the database. Generated names (`name`, and
the keys of `types`) come from the config file's naming rules and overrides, applied by Haruspex.Config after
inference; an emitter uses them as they are and never reads the config file. Two types can share an identity: the
variants of a union share a path.

Some rules about names are the format's own, and some are the dialect's, carried as data:

- **The brackets are the IR's.** Where a name's parts are joined by dots in one string (a declared parameter's `parameter`, a
  declared function's `function`, and the `via` that names either, a table function's column included), a part that holds a dot or
  a bracket is written in brackets, each `]` in it doubled: `shop.[order.v2].@id`. The brackets look like T-SQL's quoting, but
  they are the IR's own rule, whatever the dialect quotes a name with: a front end for a dialect that quotes with double quotes
  still writes brackets, so that every document's names are split one way. An object's `id` is written by the same rule, and
  haruspex also brackets a part of one that is empty or ends with a space (U+0020): `[trail ].plain`. A part that ends with a
  space splits the same way bare or bracketed; an empty one splits only in brackets (`lab.` doesn't split).
- **A parameter's `@` is the dialect's.** A parameter's `name`, and the last part of `schema.object.@name`, are spelt as the
  dialect spells them, `@order_id` in T-SQL. The format gives the `@` no meaning: an emitter that makes a key of the name drops a
  leading `@` if there is one, and a dialect whose parameters have no such mark writes them without it.
- **Comparing names ignoring case is the dialect's.** A reader refuses two columns of a table type whose names differ only in
  case, and matches a key's columns to them ignoring case ("Conformance", above). That is T-SQL's rule under a case-insensitive
  collation, and finds what any collation finds in a namespace without two such names: under a case-sensitive one SQL Server
  holds two such names apart, and haruspex refuses a source that has two in one namespace rather than model them
  ([decision 0119](../../docs/decisions/0119-names-that-differ-only-in-case-are-an-error.md)), so no document it writes holds a
  pair. `IrJsonReader` applies the rule to every document whatever its `source.dialect`. A front end for a dialect, or a
  collation, in which two such names are two columns would need the rule made the dialect's.

## Recursive types

An object type may refer to itself, directly or through other types: a scalar function that calls itself builds a
tree of any depth (a bill of materials, a category's subcategories). Such a type is written once in `types` and marked
`"recursive": true`; its fields refer to it by `{ "ref" }` like any other.

**A reader detects a cycle** by the flag, or by itself: follow `ref`s (through arrays, tuples, records, unions and
JSON text's `content`) keeping the names it is expanding, and stop at a name already on that list. A reader that
inlines references must do one or the other, or it never ends. The flag is set exactly on the types that can reach
themselves. This project's `IrTypeGraph` finds them as the strongly connected components of the graph of references, and
the SQL Server front end sets the flag from it.

The type does not say how deep a tree goes. SQL Server stops at 32 nested calls of a function with error 217
(observed), which fails the query rather than returning a value, so no output is deeper than that, but the IR does not
express the bound.

## Facets: what a scalar's values are guaranteed to be

A scalar may carry facets, each a guarantee about its **non-null** values, and each with `from`: where it came
from, `{ "type": "<type or alias type>" }` or `{ "check": "<schema.constraint>" }` (the constraint's location
when it has no name), or `{ "engine": "<what>" }` for a closed set the engine itself writes or a range it fixes (`ASCII`'s
0 to 255), or `{ "expression":
"<location>" }` for the literals an expression gives, or (0.28) `{ "declared": "<what>" }` for a value set or a minimum length a
declaration in the config file states (`<what>` is the column declared, `schema.table.column`, or the procedure whose results are
declared), or (0.35) `{ "xml-schema": "<collection> <declaration>" }` for a facet of the simple type of the node XML's
`value()` reads, in an instance typed by the collection, carried where the conversion to the value's type keeps it
(`shop.order_schema {urn:shop}order/@id`;
[decision 0139](../../docs/decisions/0139-xml-is-typed-from-its-schema-collection-where-the-schema-proves-it.md)), or (0.41)
`{ "filter": "<location>" }` for a value set a filter of the query that reads the value proves, a `WHERE`, `HAVING` or join's
`ON` that keeps only rows whose value equals one of a list of literals, by the comparison it made, at the condition's location
([decision 0153](../../docs/decisions/0153-a-filter-proves-the-values-it-compares-a-column-with.md)), for the origins graph. A facet that is not proved is left out:
absence claims nothing. None says anything about null, which is the field's `nullable`: a CHECK constraint passes when
its condition is UNKNOWN, as it is for null, so a constraint never makes a value non-null and a value set never excludes
null.

| Facet | Meaning |
|---|---|
| `maxLength` / `length` | at most, or exactly (padded, as a stored `nchar(n)` or `char(n)` is), `value` of `unit`: `utf16` (UTF-16 code units), `bytes` (of the stored encoding), or (0.28) `code-points` (Unicode code points, as JSON Schema's `maxLength` counts them, a character outside the Basic Multilingual Plane and a lone surrogate one each; only as a maximum, which a declaration gives, or a type whose own maximum its engine counts in code points: no SQL Server type does, so its front end writes it only for a declaration). With `bytes`, `encoding` is `single-byte` (a byte is a code unit: exact), `utf-8` or `double-byte` (a character takes several, so a maximum is an upper bound on UTF-16 length and a fixed length is only a maximum), or left out when unknown. A scalar has one or the other, never both. A binary value's (0.27) counts its bytes, `bytes` with no `encoding`, since they encode no text: `binary(32)` is exactly 32, `varbinary(8000)` at most 8,000 |
| `minLength` | at least `value` UTF-16 code units, or (0.29) code points when `unit` is `code-points`, its one other value: a declaration's `minLength`, and a CHECK's `LEN` where it counts a surrogate pair as one character, or on a string of a single-byte code page, which has none (decision 0095 says where), count code points. A reader must refuse any other `unit` |
| `digits` | an exact decimal of at most `precision` digits, `scale` of them after the point |
| `min` / `max` | a bound, `inclusive` or not. `value` is a JSON number written as plain decimal text (`99999999999999999.99`, `-9223372036854775808`), so a reader that parses decimals loses nothing |
| `whole` | (0.49) the number has no fractional part, of any size: a declaration's `integer` of no format. Only on a number. A `digits` scale of 0 and an integer `format` say it already, so it is written only where neither does ([decision 0190](../../docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md)) |
| `step` | (0.49) the number is a whole multiple of `value`, a number above 0 written as plain decimal text (`0.01`, `250`), checked exactly on the number's text, never on a double: a declaration's `multipleOf`. Only on a number, and only in a parameter's declared content ([decision 0194](../../docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md)) |
| `values` | the value is one of `items` (strings, or numbers as plain decimal text). `match` is `exact`, or `collation`: equal under the database's string comparison, which may ignore case, accents and trailing spaces, so `"Open "` can be a value of a set holding `"open"`. A `collation` set is true but not exact, and an emitter must not treat it as an enum. `padded`: one of the items followed by any number of spaces (U+0020), as a binary collation compares; on a column of a fixed length, whose padding is known, the set is `exact` instead and its items have their spaces. `canonical` (0.20): the value's canonical form under the fold `fold` names (see `folds`) is an item's, so an emitter may map a value to the item whose canonical form it has and then treat the set as exact; its items are in ordinal order, and where two share a canonical form, a value maps to the first. `fold` is there exactly when `match` is `canonical` |

A length is the server's, in its unit. A target that counts another, as Zod and JSON Schema count code points, reads it through
`IrLength.FewestCodePoints` and `IrMinLength.FewestCodePoints`: a maximum of any unit is a maximum of code points, since a code point
takes at least one of each, but a fixed length or a minimum is a minimum only of the fewest code points a value of it can hold
(an `nchar(4)` holding two emoji is two). `IrLength.FewestUtf16Units` gives the same for a minimum in UTF-16 code units, which is
how a fixed length becomes a minimum when two documents are combined. A minimum in code points is claimed as it is, and is at least
as many code units (`IrMinLength.FewestUtf16Units`); two minima in different units are compared by what each guarantees in the
other's (`IrMinLength.Implies`): 6 code units imply 3 code points, but 4 code units and 3 code points imply neither. A value converted to `nchar(n)` from another type or length, by
`CAST` or a variable, is `maxLength` n and `minLength` n - 1: under a supplementary-character (`_SC`)
collation a conversion cuts a value before a pair that doesn't fit and doesn't pad it
([decision 0095](../../docs/decisions/0095-a-length-is-the-server-s-and-a-target-claims-the-fewest-code-points-it-can-hold.md)). One that
may be short, such as a parameter read in the body, has no `minLength` ([decision 0285](../../docs/decisions/0285-an-exact-length-is-a-fact-of-the-value.md)). A parameter's own type is what a caller
may send; an `OUTPUT` one of `binary(n)` or `nchar(n)` may give back a shorter value than its `length`.

Every count (a length, `digits`, `minItems`, `maxItems`) is a whole number from 0 to 2,147,483,647.

Facets travel with a value only while it passes through unchanged: a column reference, under aliases, through
joins, nesting and the JSON constructors. Through any expression they are dropped, which leaves the type wider and still
true. A parameter's facets are its declared type's: what SQL Server keeps of a value a caller sends, which it converts to
that type, cutting a string short or rounding a decimal without an error. So they hold inside the body, and they are also the
rule a client checks a value against before sending it
([decision 0054](../../docs/decisions/0054-a-parameter-is-checked-against-its-declared-type.md)). Where SQL Server's front end finds them, and
which constraints it trusts, is in [what each construct gives](../../docs/ir-by-construct.md#facets-from-types-and-constraints).

## Results

A document says what the server sends. What an application receives also depends on the driver that reads it, so this section
states three **reader conventions**, each marked where it is given. All three are the `mssql` driver's, the Node driver for SQL
Server that the generated functions call and the differential tests observe: what it hands over for an absent JSON result, for a
missing result set and for a row's columns. `IrKeyedRow` holds the third, and is that driver's rule too, though it sits in this
project for every emitter that writes for it. Another driver's conventions would be stated beside these, under its name, and the
document would not change. A driver may differ in each: for example, another driver that keys a row by name may let a later column
of one name win, where `mssql` collects them into an array.

- **Encoding.** A result is a `rowset`, whose type is an array of row objects, or `json`, a JSON document the caller parses.
- **A result can be absent.** A JSON result may arrive with no value at all: `mayBeAbsent: true` with the reason `no-rows`, the
  one reason in `absentBecause` (SQL Server's top-level `FOR JSON` over no rows returns no row, observed; its result set still
  arrives). A rowset with no rows is an empty result set, always present. **Reader convention** (the `mssql` driver's): a reader that finds no value for a JSON result that may be absent yields
  `null`, whatever the result's type, which is what the mssql driver hands an application for it
  ([decision 0048](../../docs/decisions/0048-an-absent-json-result-reads-as-null.md)). Emitters rely on it: a JSON result that may
  be absent is nullable, an array as much as an object.
- **A result can be missing.** A result whose statement may not run is not there at all, not empty, and a result after it arrives
  in its place (observed). Results are listed by position: `results[k]` is everything a successful path can return k-th, a `union`
  of the whole results when paths differ (a rowset is then a union of arrays: every row of one result set comes from one
  statement). A position some path does not reach has `mayBeMissing: true` with `not-run` in `missingBecause`, at each statement
  that can return it there, and so does every position after it: the result sets a client receives are always the first ones
  listed. **Reader convention** (the `mssql` driver's): a reader pads the missing ones as it reads an absent one, `[]` for a rowset
  and `null` for a JSON result. In a combined document, a trailing result set only one of the two databases returns has
  `not-in-both`, and is missing against the other in the same way. A result the config file or the SQL declares may be absent has
  `declared` there too: the declaration doesn't say how, so it is taken as the wider claim, missing. `missingBecause` holds these
  three rules alone, and `absentBecause` `no-rows` alone; a reader refuses another rule in either, since it would say the other
  claim. The two claims differ for a reader that counts the sets: a set that may be absent still arrives, so the `mssql` emitter
  counts it among those every call returns, and one that may be missing stops the count.
- **The IR describes calls that succeed.** A path that ends in an error the caller sees describes no call that returns, and
  is left out.
- **A result says how many rows it returns** (`cardinality`): `one`, `at-most-one` or `many`, counting a rowset's rows, or a
  JSON result's objects (its array's items, or its one object without the array). It is how many the query returns when it
  runs; whether the result set may be missing is `missingBecause`. `many` claims nothing. A generated client can return one
  row, or a row or null, rather than a list. Emitters bound an array result by it. A rowset that may be missing reads as
  `[]`, so it is only bounded above. A JSON array never reads as `[]`: `FOR JSON` over no rows returns no row, which reads
  as `null`, so an array that arrives has between one item and as many as `cardinality` allows.
- **One object without a proof of one row.** A JSON result written as one object (SQL Server's `WITHOUT_ARRAY_WRAPPER`) is
  claimed as one object even where `cardinality` is `many`. The claim can't be silently wrong: several rows produce
  `{...},{...}`, which is not valid JSON, so parsing fails loudly before any schema is applied.
- **A row as a reader by name receives it.** A rowset's row is its columns, in order, each with a name but those without one
  (0.44). **Reader convention** (the `mssql` driver's): a reader that keys a row by column name, as that driver does, finds every
  column without a name under the key `""`, by the driver's rule: a column whose key already holds a value that is neither null
  nor undefined joins it in an array, and otherwise takes the key, overwriting a null. So one such column is the value of `""`,
  null included; several whose first is never null are an array of all of them, in order, each null kept; and several whose first
  may be null are a value in one row and an array of fewer in another, since a null before the first value is dropped, which no
  type states. `IrKeyedRow` states this rule of the `mssql` driver once, as the fields such a reader receives, for every emitter
  that writes for one; the document holds nothing of it, and a reader that takes a row by position (SqlClient by ordinal,
  `INSERT … EXEC`) reads the columns as they are
  ([decision 0159](../../docs/decisions/0159-an-unnamed-column-is-typed-in-its-place.md)).
- **A result in words.** `IrResultText.Describe` says what a result is and what it reads as when absent, and why (`no-rows`,
  `not-run`, `not-in-both`, or `declared`, the config file's declaration): "JSON, null when no rows match". `IrSourceText`
  says what a combined document means for the code written from it, for an emitter's header. Every emitter's summary of a
  procedure uses it, so they say the same of the same result.

## Decisions

- **Presence is separate from nullability.** Each construct decides presence on its own: `FOR JSON` leaves
  a null key out unless `INCLUDE_NULL_VALUES` keeps it, while a rowset always has every column. An emitter
  needs both to tell an absent key (`.optional()` in Zod) from a null value (`.nullable()`).
- **Nullable is derived from its reasons.** A field is nullable exactly when `nullableBecause` is not empty,
  so the flag and its explanation cannot disagree, and non-null is only ever claimed with nothing against it.
- **Logical types, with the SQL type kept.** `format` refines a kind in neutral terms (`int32`, `int64`, `decimal`; `local`
  or `offset` for a `datetime`), because an emitter needs to know that a 64-bit integer does not fit a JavaScript number,
  not that it was a `bigint`. `sql` is kept for people, and for the readers that parse it where the IR has no fact yet
  ("The SQL type a scalar keeps", below).
- **Live JSON versus JSON text.** JSON that nests as JSON is a type node of its shape; a string holding JSON, which the
  consumer must parse, is `json-text`, with `content` when its shape is known. The difference matters because an engine
  escapes JSON as text once it passes through a column or a variable, and a consumer must know whether to parse.
- **Types live in a named table.** Names are decided once, from the config file, before any emitter runs, so every
  emitter agrees on them. Identical shapes are not merged yet.
- **Unknowns are listed at the top level** with the object, a path, a reason code and the source location,
  so a CI check can count and report them. The type node in place carries the reason code too.
- **Names are neutral.** A null reason names why, not the construct; the construct is where `at` points
  ([decision 0025](../../docs/decisions/0025-null-reasons-in-neutral-terms.md)).

## The SQL type a scalar keeps

A scalar's `sql` is the source's own name for its type, which the format doesn't define. The IR has no fact yet for a date or
time type's range or the places of its fraction, nor for what tells `float` from `real` or `varchar(max)` from `nvarchar(max)`, so four readers parse `sql` for them, by the names SQL Server's front end
spells ([decision 0041](../../docs/decisions/0041-a-type-is-spelt-with-its-defaults-written-out.md)): `date`, `time(n)`, `datetime2(n)`, `datetimeoffset(n)`, `datetime` and `smalldatetime`,
with `n` from 0 to 7. `IrFit` asks by them whether a procedure takes every date or time an application sends, and `IrCombination`
which of two types both procedures take; the Zod emitter (`DateTimes`) and the JSON Schema emitter (`SentScalars`) check a date
or time parameter's range and fraction by them. All four read the name through `IrDateTimes`, which holds the one pattern that
spells these types. `IrFit` and `IrCombination` ask of a number or a string through `IrSqlTypes`, by the name before its length: whether every
value of one type is kept by the other ([decision 0241](../../docs/decisions/0241-a-type-fits-only-where-the-server-keeps-every-value.md)). `IrCombination` also spells a combined decimal from
`decimal(p,s)` or `numeric(p,s)`, and `IrFit` compares two types it doesn't model by the name an unknown gives them in its
`detail` ("The type hierarchyid is not modelled yet.").

That last is the one place a reader in this project takes meaning from an unknown's `detail`, which "Unknowns and overrides" calls
a sentence for people; everywhere else it is shown to people as written. `IrFit` finds the type's name in an
`unsupported-sql-type` unknown by the pattern `The type <name> is not modelled yet.`, and only when that unknown is the one at its
path. It fails safe: a sentence worded otherwise, or another writer's, gives no name, and the fit can't be shown, as for any
unknown. A field of the unknown's own for the type it names would end the exception; it isn't needed yet.

A writer for another dialect, or one that spells a type otherwise, gets the claim that needs no name: a fit that can't be shown,
a combination that leaves the object out, and a parameter checked without its range or fraction, with a note that a finer
fraction may be rounded. Nothing is claimed from a name these readers don't know. Facets for a date or time's range and fraction
would let a writer say them in the IR's own terms; they are planned.

## Writing a document

`IrJsonWriter` writes a document the same, byte for byte, on every machine: keys in the order this page shows them,
`objects` sorted by `id`, `types` by name, `unknowns` by object, path, location and reason, `overrides` by object, path,
setting and `via`; two spaces of indentation, LF line endings, no byte order mark, a final newline; no timestamps and no
absolute paths. Characters are escaped only where JSON requires it. A CI check that compares the file sees a change only
when the claims change. Another writer need not write the same bytes, but must write a document a reader reads as the same.

## Declarations

What a person declares JSON to be is written under one key, `declarations`, which holds four lists: `columns`, `endpoints`,
`parameters` and `functions`, each below. Under one key, none is read for a part of the document of the same name (an object's
`parameters`, a table type's `columns`). `declarations` is left out when nothing is declared, and must not be written empty, and
each list in it the same.

```jsonc
"declarations": {
  "columns": [{ "column": "sales.orders.settings", "schema": "schemas/settings.schema.json", "files": { … } }],
  "parameters": [{ "parameter": "shop.place_order.@order", "schema": "schemas/order.schema.json", "files": { … } }]
}
```

## Column declarations

`declarations.columns` (0.28) lists the columns declared to hold JSON of a schema, by the config file or by the extended property
`haruspex.jsonSchema` in the SQL, which the document doesn't tell apart (decision 0141), sorted by `column`; it is left out when
none is, and must not be written empty. Each is `{ "column", "schema", "pointer"?, "files" }`: the column as `schema.table.column`; the
schema file, relative to the folder of the config file and `/`-separated; the JSON Pointer to the schema used inside the file,
left out for the whole file; and `files`, the SHA-256 of every file the declaration read (the schema file itself, which it must
list, and every file a `$ref` reached), by path, as 64 lower-case hexadecimal digits: of the file's text, without a UTF-8 byte
order mark and with every CRLF and lone CR as LF, so that one schema checked out with either line ending gives one hash. A declaration completes the column's type:
every value read from the column holds JSON of the schema, as a claim a person makes, which the generated code checks. A file's
hash makes a change to its text a change to the document, which `haruspex check` reports
([decision 0093](../../docs/decisions/0093-a-column-s-json-is-part-of-its-type-completed-by-the-config.md)).

## Endpoint declarations

`declarations.endpoints` (0.36) lists the external REST endpoints the config file declares a response for, sorted by method and
then `url`; it is left out when none is, and must not be written empty. Each is `{ "method", "url", "schema", "pointer"?, "files"
}`: the HTTP method, one of `GET`, `POST`, `PUT`, `PATCH` and `DELETE`; the URL as the declaration writes it, each `{name}`
standing for one segment of its path or one value of its query; and the schema, pointer and `files` as a column declaration has
them. A declaration types the body of the reply that a call of `sys.sp_invoke_external_rest_endpoint` reads into its envelope's
`result`, where every URL and method the call may send match it, as a claim a person makes about someone else's service, which the
generated code checks. The envelope around it is the server's, observed, and claimed without a declaration ([decision
0140](../../docs/decisions/0140-a-rest-response-is-typed-from-a-schema-declared-for-its-endpoint.md)).

An endpoint that is an operation of a service's OpenAPI document (0.42, the config file's `services`) has `document`, `{ "url",
"openapi" }`: the service's URL, which the operation's path follows in `url`, and the document as the config file names it, a
file relative to its folder or a URL. Its `schema` is that document, its `pointer` the operation's responses
(`/paths/~1plans~1{id}/get/responses`), and `files` every document it read, a URL by the URL. Only an operation a claim rests
on is recorded; each carries every document's hash, so a changed document is a change whichever operations are read
([decision 0156](../../docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md)).

## A parameter a NULL argument fails

A procedure's input parameter may say what a NULL argument does to a call (0.43,
[decision 0158](../../docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md)). Its fields are named for what they
claim, and none is named for nullability, since a parameter's absent field says nothing, where a field's `nullable` is always
written:

```jsonc
"parameters": [
  { "name": "@ticket_id", "type": { … }, "hasDefault": false, "output": false,
    "refusesNull": true,              // a NULL argument fails every call
    "refusedBy": [{ "at": "procedures/admit.sql:4:24", "error": "THROW 50001" }] },
  { "name": "@holder", "type": { … }, "hasDefault": false, "output": false,
    // the body tests it for NULL, but a NULL may still not fail the call
    "acceptedBecause": [{ "rule": "null-accepted", "at": "procedures/scan.sql:6:1", "detail": "a NULL @holder reaches …" }] }
]
```

`refusesNull` claims that every path a NULL argument takes through the body ends in an error the caller is handed, before any
statement that may change something outside the procedure: a client may refuse NULL itself, which changes nothing the procedure
would have done. It is written only `true`, and always with `refusedBy`, which lists, in the order of the body, each statement that
ends such a path, where it is and its error in words from the SQL (`THROW 50001`, `THROW` for a number that isn't a literal,
`RAISERROR severity 16`, or `an error the IF's condition may raise` where a condition that may fail lets the procedure go on past
the `IF`). Those words and locations are for people, as a reason's are: only `refusesNull` is a claim, and `check` reports only a
change of it (`parameter-refuses-null-changed`). `an error the IF's condition may raise` goes on through the `IF`'s `ELSE` arm, if
it has one, which the server takes when the condition raises.

A parameter refused with `hasDefault` true may be left out: the server accepts that call, which takes the default. When that
default is NULL (the literal, or in T-SQL the keyword `DEFAULT`, which is NULL), the call then fails as one that sent NULL, so the default is refused too, and the parameter says so
with `defaultRefused` true (0.45,
[decision 0161](../../docs/decisions/0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md)): it may not be left out.
`defaultRefused` is written only there, on a parameter with `refusesNull` and `hasDefault` true, where it decides a claim, and is
never written false: **its absence says nothing of what a default is**, only that leaving the parameter out isn't known to fail.
`check` reports a parameter that keeps its default but may no longer be left out, or may be again
(`parameter-left-out-changed`); a default that becomes or stops being NULL on a parameter that isn't refused is no change.

`acceptedBecause`, with one reason of the rule `null-accepted`, says that the body tests the parameter for NULL, as a guard would,
but that a NULL may still not fail the call; its `at` is where the NULL's path is let through, and its `detail` says how. It
explains, and claims nothing its absence doesn't: either way a caller may send NULL. A parameter with neither `refusesNull` nor
`acceptedBecause` says nothing: it may be NULL. An `OUTPUT` or table-valued parameter has neither: its NULL argument is never
tested, since the body reads an `OUTPUT` parameter's caller's value only where it reads it, and SQL Server refuses a NULL for a
table-valued one before the body runs (error 206). Nor is a table-valued parameter ever `OUTPUT`, which SQL Server can't declare
(error 352). The reader and the schema refuse each.

## Parameter declarations

`declarations.parameters` (0.37) lists the procedures' and functions' parameters declared to hold JSON of a schema that the
document's objects take or rest on, sorted by `parameter`; it is left out when there is none, and must not be written empty. Each
is `{ "parameter", "schema", "pointer"?, "files" }`: the parameter as `schema.object.@name`, each part as the source names it, in
the IR's brackets when it holds a dot or a bracket ("Names and identity", above); and the schema, pointer and `files` as a column
declaration has them. A parameter so declared has `content` beside its `type`: what a non-null value of it parses to, as declared,
the JSON a caller is to send, which its `type`, the SQL type it is sent as, still bounds. A declaration is a claim about every
caller, which the body's reads of the parameter take as given until it is assigned, and which the generated code checks before it
sends a value ([decision 0143](../../docs/decisions/0143-a-parameter-s-json-may-be-declared.md)).

```jsonc
"parameters": [{ "name": "@order", "type": { "kind": "string", "sql": "nvarchar(max)" },
  "content": { "ref": "PlaceOrderOrder" }, "hasDefault": false, "output": false }],
// …
"declarations": { "parameters": [{ "parameter": "shop.place_order.@order", "schema": "schemas/order.schema.json",
  "files": { "schemas/order.schema.json": "…" } }] }
```

## Parameters whose JSON is inferred

A parameter may have `inferredContent` (0.49) beside its `type`: what a non-null value of it parses to, as the procedure's reads of
it, and those of the procedures and functions it passes it to whole, accept, with its object types in `types`. A value it refuses is one a read certain to run fails on, or one no read keeps; an
object it holds is closed, since a key no read names is lost. It is proven from the body, not declared, so no declaration or
override names it. A parameter the body reads as JSON whose JSON isn't inferred has `contentNotInferred` instead, `{ "because",
"detail", "at" }`: `because` is `other-use` (a use of the parameter that isn't an understood read, the first in the body), `isjson-test` (a test
of it by `ISJSON`, which lets the procedure handle text that isn't JSON),
`path-not-read` (a path that isn't a literal of keys) or `callee` (it is passed whole to a procedure or function whose JSON for
it can't be taken: one outside the project, an `OUTPUT` or declared target, a conversion that changes the JSON, a cycle, or a
callee that doesn't infer it, with its reason), `detail` says which, and `at` is where. A parameter has at most one of
`content`, `inferredContent` and `contentNotInferred`
([decision 0181](../../docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)).

A strict read that isn't certain to run (under a `WHERE`, a branch, `TOP`) fails no call the content refuses, but may fail one:
an optional key such a read would require has `"mayBeRequired": true`, and an array whose null item such a read would fail on
has `"itemsMayBeNonNull": true` beside `itemsNullable`. Each is written only when true, and only where it says something: on an
optional key, and on an array whose items may be null. `check --baseline` reads them so as not to refuse a value the baseline's
procedure may have failed on too
([decision 0185](../../docs/decisions/0185-a-baseline-s-json-content-is-judged-by-a-witness.md)).

A key of the inferred content that is read as a scalar lists each way it is read, in the field's `reads`
([decision 0253](../../docs/decisions/0253-each-key-of-a-parameter-s-json-lists-its-reads.md)). Each entry is
`{ "by", "type"?, "collation"?, "certain"? }`:

- `by` is `with-column` (a column of `OPENJSON … WITH`), `json-value` (`JSON_VALUE`, always as `nvarchar(4000)`, which gives NULL for
  longer text and doesn't cut it), or `object` (a read that keeps an object around the key whole, at any depth, so the key's value is
  returned as it was sent). `JSON_QUERY` of the key itself is no such read, since it gives NULL for a scalar.
- `type` is the scalar the value is read as, as a parameter of that SQL type has it. A `with-column` read has none where haruspex gives
  its type no scalar, so what it keeps isn't known. An `object` read never has one, for another reason: it converts the value to no
  type, and keeps all of it.
- `collation` is the one a `with-column` read writes for its column (`COLLATE`), whose code page decides which characters a `char` or
  `varchar` keeps. A read without it is in the database's own.
- `certain` is `true` where the read is certain to run, and left out otherwise. Two reads alike but for it are one entry, certain where
  either is. A read in a procedure or function the parameter is passed to is certain only where the call is too.

Entries are sorted by `by`, in the order above, then by the SQL type and then by the collation, one without first. An alias type is given as the
type it is an alias of. A key that takes a scalar and has no `reads` is one whose reads
the document doesn't give, as where two databases' are combined and read it differently. It never means that there are none.

```jsonc
"fields": [{ "name": "code", "type": { "kind": "union", "variants": [ … ] }, "presence": "optional", …
  "reads": [{ "by": "with-column", "type": { "kind": "number", "format": "int32", "sql": "int" } },
            { "by": "with-column", "type": { "kind": "string", "sql": "varchar(3)", … }, "certain": true }] }]
```

```jsonc
"parameters": [{ "name": "@lines", "type": { "kind": "string", "sql": "nvarchar(max)" },
  "inferredContent": { "kind": "union", "variants": [{ "ref": "PlaceLinesLines" }, { "kind": "array", "items": { "ref": "PlaceLinesLines2" } }] },
  "hasDefault": false, "output": false }]
```

## Function declarations

`declarations.functions` (0.40) lists the CLR functions' values and table functions' columns declared to return JSON of a schema
that the document's objects rest on, sorted by `function` and then `column`, a value before any column; it is left out when there is none,
and must not be written empty. Each is `{ "function", "column"?, "schema", "pointer"?, "files" }`: the function as
`schema.function`, each part as the source names it, in the IR's brackets when it holds a dot or a bracket ("Names and identity",
above); the table function's column, left out for a scalar function's value; and the schema, pointer and `files` as a column
declaration has them. The function's .NET code is not in the project, so a declaration is a claim about it, which every call or
read takes as what the text holds, typed as JSON text of the schema's type, and which the generated code checks. It says nothing
of NULL, which stays the value's own ([decision 0151](../../docs/decisions/0151-json-a-clr-function-returns-may-be-declared.md)).
A table function's column is listed here, not in `declarations.columns`, which holds a table's.

```jsonc
"declarations": { "functions": [
  { "function": "rest.get_plan", "schema": "schemas/plan.schema.json", "files": { "schemas/plan.schema.json": "…" } },
  { "function": "io.read_lines", "column": "payload", "schema": "schemas/stock-line.schema.json", "files": { … } }
] }
```

## Changelog

The format's versions, newest first. A change a reader would notice moves the version once a release has carried it. Until then it
may be made within the version, and is recorded here with its date and the labels it affects
([decision 0163](../../docs/decisions/0163-what-no-release-has-carried-changes-without-compatibility.md)). A reader
reads only its own version, or one whose every document means the same in it ([decision 0024](../../docs/decisions/0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md)).
0.46 reset the format; the versions before it are history, whose files the reader refuses
([decision 0162](../../docs/decisions/0162-the-ir-is-reset-at-0-46-and-read-alone.md)), and each version after it labels only the
documents that hold what it added. At 1.0 every document is written `1.0` and the 0.x labels from 0.46 on are still read; after it
a minor version only adds, and anything else is 2.0
([decision 0168](../../docs/decisions/0168-from-1-0-a-minor-version-of-the-ir-only-adds.md)). One file from each version is kept in
[`tests/ir-versions`](../../tests/ir-versions/README.md).

A version says which properties a document uses, not whose rules made its claims: a fix to a rule may change a claim without
changing the format. From 0.30 a document names the build that wrote it (`source.writtenBy`), which says that; a document labelled
before 0.30 names none, and its label says only which properties it uses.

**0.49** (7 Dec 2026, a parameter's JSON inferred from what the procedure reads; no release has carried it, so it may still
change). A parameter's `inferredContent` and `contentNotInferred` ("Parameters whose JSON is inferred", above; [decision
0181](../../docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)). Only a document in which a
parameter has one is labelled 0.49: a document in which none has is written as before, labelled 0.48 or earlier by what else it
says, and means what it meant: this reader reads it. A reader refuses either in a document labelled before 0.49, and the label
0.49 on a document that holds neither. The reason `callee` was added on 8 Dec 2026, within 0.49, and the content a callee's
reads give; a field's `mayBeRequired` and an array's `itemsMayBeNonNull` on 9 Dec 2026, within 0.49 as no release has
carried it; a number's `whole` facet on 9 Dec 2026, within 0.49 too, and a document in which a number is whole is
labelled 0.49 ("Facets", above; [decision 0190](../../docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md));
the null rule `key-unusable` on 10 Dec 2026, within 0.49 too, and a document in which a reason has it is labelled 0.49
("Null reasons", above; [decision 0193](../../docs/decisions/0193-a-key-a-call-may-not-be-able-to-use-is-a-null-reason-of-its-own.md));
and a number's `step` facet on 10 Dec 2026, within 0.49 too, and a document in which a number has one is labelled 0.49
("Facets", above; [decision 0194](../../docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md));
and a table type's column of JSON text on 10 Dec 2026, within 0.49 too, and a document in which one is labelled 0.49 ("Table
types", above; [decision 0196](../../docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md));
and a source's `compatibilityLevel` on 12 Dec 2026, within 0.49 too, and a document whose source or baseline has one is labelled
0.49 ("A document", above; [decision 0200](../../docs/decisions/0200-a-folder-s-compatibility-level-is-declared-in-the-config-file.md));
and the null rule `proposed-row` on 24 Dec 2026, within 0.49 too, and a document in which a reason has it is labelled 0.49
("Null reasons", above; [decision 0246](../../docs/decisions/0246-inserted-under-an-instead-of-trigger-is-the-row-proposed.md));
and the unknown reason `refused` on 23 Dec 2026, within 0.49 too, and a document in which an unknown has it is labelled 0.49
("Unknowns and overrides", above; [decision 0247](../../docs/decisions/0247-a-refusal-is-an-unknown-reason-of-its-own.md));
and a field's `reads` on 25 Dec 2026, within 0.49 too ("Parameters whose JSON is inferred", above; [decision
0253](../../docs/decisions/0253-each-key-of-a-parameter-s-json-lists-its-reads.md));
and a source's `collation` on 26 Dec 2026, within 0.49 too, and a document whose source or baseline gives one is labelled 0.49
("A document", above; [decision 0254](../../docs/decisions/0254-a-source-gives-its-collation-where-what-a-caller-sends-is-held-in-it.md));
and a source's `assumptions` on 27 Dec 2026, within 0.49 too, and a document whose source or baseline has any is labelled 0.49
("A document", above; [decision 0245](../../docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md)). What `refused` says was
`unsupported-query` or another reason of a form not modelled before
([decision 0163](../../docs/decisions/0163-what-no-release-has-carried-changes-without-compatibility.md)).

*Changed in place* (16 and 18 Dec 2026, in 0.46 to 0.49). An entry of `unknowns` may be at a place whose type is known, where an
unknown is among its reasons to be null ("Unknowns and overrides", above; [decision
0223](../../docs/decisions/0223-an-unknown-is-counted-where-a-claim-in-the-output-rests-on-it.md)). Before, the type at each entry's
path was `unknown`, so a program that relied on that must now read the type node.

*Changed in place* (16 Dec 2026, in 0.46 to 0.49). An object's `id` writes a part that ends with a space in brackets, `lab.[trail ]`,
as it already wrote an empty one ("Names and identity", above).

*Corrected in place* (15 Dec 2026, in 0.46 to 0.49). A reader refuses a fold in `folds` that no value set names. No document haruspex wrote held one.

*Corrected in place* (14 Dec 2026, in 0.46 to 0.49). The reader and the schemas each refuse what the other, or this page, already
did: an empty map of definitions and an endpoint's method outside the five, among others.
[The schemas' README](../../schemas/ir/README.md) lists them. No document haruspex wrote held any.

*Widened in place* (5 Dec 2026, in 0.48). The null rule `out-of-range` ("Null reasons", above) says that it covers a name or an
id that resolves to nothing, or to something the caller isn't allowed to see, as well as an index, a code or a position outside
what a function reads. `DB_NAME(id)` and `IDENT_CURRENT` used it so already; the catalogue functions now do. The format is
unchanged and the rule's name and meaning for every value it held before are the same: no document changes, and no version moves
([decision 0174](../../docs/decisions/0174-a-catalogue-lookup-is-nullable-whatever-the-project-defines.md)).

*Widened in place* (5 Dec 2026, in 0.48). The null rule `session-state` ("Null reasons", above) is the state of the session or
the server, not only of the session or the call, so that it covers `@@SERVERNAME`, NULL on a server with no local name. The format
is unchanged and the rule's name and meaning for every value it held before are the same: no document changes, and no version
moves ([decision 0173](../../docs/decisions/0173-a-session-or-server-value-is-typed-as-observed-in-every-state-a-client-can-make.md)).

**0.48** (4 Dec 2026, user types' definitions). A document may hold the definitions of the `xml` schema collections and CLR
types its parameters and table types' columns are declared with, and the assemblies the CLR types need, in `xmlSchemaCollections`,
`clrTypes` and `assemblies`, and a parameter or a column names its own by `xmlSchemaCollection` or `clrType` ("User types'
definitions", above; [decision 0170](../../docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md)).
Only a document that holds one is labelled 0.48: every 0.46 or 0.47 document is a 0.48 document that holds none, meaning the same,
so it is still written as before, byte for byte, and this reader reads all three. A reader refuses a definition in a document
labelled 0.46 or 0.47, and the label 0.48 on a document that holds none. Before 0.48 such a type was named without its definition,
so a baseline refused every value of one, unchanged or not.

**0.47** (3 Dec 2026, a side that says optional). A combined field's side may say `optional` ("Where a field came from", above;
[decision 0166](../../docs/decisions/0166-a-side-may-say-optional.md)): a database's own field optional since 0.28, or a baseline
side that stands for types of which one sends the key as null and another leaves it out when null. Only a document in which a side
says `optional` is labelled 0.47: every 0.46 document is a 0.47 document in which none does, meaning the same, so a document that
holds none is still written as 0.46, byte for byte, and this reader reads both. A reader refuses a side that says `optional` in
a document labelled 0.46, and the label 0.47 on a document in which none does. Before 0.47 such a procedure was left out of a
combined document (HAR6046, never released, now removed).

*Corrected in place* (4 Dec 2026, in 0.46 and 0.47). An `OUTPUT` or table-valued parameter that refuses NULL or says why NULL is
accepted, and an `OUTPUT` table-valued parameter, are refused by the reader and by both versions' schemas ("A parameter a NULL argument fails", above). The
reader already refused the first; it read the second as a claim no inference made, and the third, which SQL Server can't declare.
No document haruspex wrote held any of the three, and no release has carried a reader that read them
([decision 0163](../../docs/decisions/0163-what-no-release-has-carried-changes-without-compatibility.md)).

**0.46** (1 Dec 2026, the reset before the first release). The format is read alone: a reader reads 0.46 and refuses every
other version, saying to write the file again from its source, and every document is written as 0.46 whatever it holds
([decision 0162](../../docs/decisions/0162-the-ir-is-reset-at-0-46-and-read-alone.md)). What any document claims is what a 0.45
document of the same source claimed; the format, its names and what this page promises a reader changed:

- **No label rules.** The rules that held a label to what a document holds are gone; those that hold whatever it holds stay, and
  one becomes a rule of its own: a document that names its baseline's writer names its own. A document may name no writer
  (`source.writtenBy`), as one a program writes through the library may not; every document the command line writes names one.
- **A result's two ways not to arrive are two fields.** `mayBeAbsent` with `absentBecause` (`no-rows`) for a set that arrives with
  no value, and `mayBeMissing` with `missingBecause` (`not-run`, `not-in-both`, `declared`) for one that may not arrive at all,
  which `check` reports apart (`became-may-be-missing`, `became-always-returned`).
- **A parameter's NULL fields are named for what they claim.** `nullable` false with `refusedBy` is `refusesNull` true with
  `refusedBy`, `nullable` true with `nullableBecause` is `acceptedBecause` alone, and `defaultNull` is `defaultRefused`; `check`'s
  `parameter-nullability-changed` is `parameter-refuses-null-changed`, its before and after the `refusesNull` flag.
- **Every value in kebab case.** The presence `omittedWhenNull` is `omitted-when-null`, and the cardinality `atMostOne` is
  `at-most-one` (its page moves to `reasons/at-most-one`).
- **The declarations under one key.** `columns`, `endpoints`, `parameters` and `functions` are under `declarations`
  (`IrDocument.Declarations`), each list as it was.
- **A set may be named `output` or `returnValue`.** The `mssql` emitter refuses those names (HAR5203), since they are its keys,
  not the format's.
- **A maximum length in `code-points` may come from a type** whose own maximum its engine counts in code points, as well as from a
  declaration ("Facets").

After 0.46 a version is labelled by content again, as decision 0024 says.

**0.45** (1 Dec 2026, a refused parameter whose default is NULL). A parameter's `defaultNull` ("A parameter a NULL argument fails",
above; [decision 0161](../../docs/decisions/0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md)). Only a document
that holds one is labelled 0.45: a document that holds none is written as before, labelled 0.44 or earlier by what else it says,
and means what it meant: this reader reads it.

**0.44** (30 Nov 2026, result columns without a name). A field that is `unnamed`, with no `name` ("Columns without a name",
above; [decision 0159](../../docs/decisions/0159-an-unnamed-column-is-typed-in-its-place.md)), and the path segment `[#2]` for
it. Only a document that holds one is labelled 0.44: a document that holds none is written as before, labelled 0.43 or earlier
by what else it says, and means what it meant: this reader reads it.

**0.43** (30 Nov 2026, what a NULL argument does to a parameter). A
parameter's `nullable`, with `refusedBy` or `nullableBecause`, and the null rule `null-accepted` ("A parameter a NULL argument
fails", above; [decision 0158](../../docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md)). Only a document that
says it of some parameter is labelled 0.43: a document that says it of none is written as before, labelled 0.42 or earlier by
what else it says, and means what it meant: this reader reads it.

**0.42** (29 Nov 2026, operations of services' OpenAPI documents). An
endpoint's `document` ("Endpoint declarations", above; [decision
0156](../../docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md)). Only a document that records
one is labelled 0.42: a document that records none is written as before, labelled 0.41 or earlier by what else it says, and
means what it meant: this reader reads it.

**0.41** (29 Nov 2026, facts a filter proves). The fact source
`filter` ("Facets", above; [decision 0153](../../docs/decisions/0153-a-filter-proves-the-values-it-compares-a-column-with.md)):
a value set a filter proves, of any match the format has. Only a document that holds one is labelled 0.41: a document that holds
none is written as before, labelled 0.40 or earlier by what else it says, and means what it meant: this reader reads it.

**0.40** (29 Nov 2026, declared CLR functions). The document's
`functions` and the override setting `function-json` ("Function declarations" and "Unknowns and overrides", above; [decision
0151](../../docs/decisions/0151-json-a-clr-function-returns-may-be-declared.md)). Only a document that declares the JSON a CLR
function returns is labelled 0.40: a document that declares none is written as before, labelled 0.39 or earlier by what else it
says, and means what it meant: this reader reads it.

**0.39** (28 Nov 2026, values the server may compute again). The null
rule `computed-again` ("Null reasons", above; [decision
0150](../../docs/decisions/0150-a-value-the-server-may-compute-again-is-proved-by-no-filter.md)). Only a document that holds a
reason of that rule is labelled 0.39: a document that holds none is written as before, labelled 0.38 or earlier by what else it
says, and means what it meant: this reader reads it.

**0.38** (28 Nov 2026, values of the session's state). The null rule
`session-state` ("Null reasons", above; [decision
0146](../../docs/decisions/0146-a-session-value-is-nullable-unless-it-is-never-null-in-any-state.md)). Only a document that holds
a reason of that rule is labelled 0.38: a document that holds none is written as before, labelled 0.37 or earlier by what else it
says, and means what it meant: this reader reads it.

**0.37** (27 Nov 2026, declared parameters). The document's
`parameters`, a parameter's `content`, and the override setting `parameter-json` ("Parameter declarations" and "Unknowns and
overrides", above; [decision 0143](../../docs/decisions/0143-a-parameter-s-json-may-be-declared.md)). Only a document that
declares a parameter's JSON is labelled 0.37: a document that declares none is written as before, labelled 0.36 or earlier by
what else it says, and means what it meant: this reader reads it.

**0.36** (27 Nov 2026, declared endpoints). The document's
`endpoints`, and the override setting `endpoint-json` ("Endpoint declarations" and "Unknowns and overrides", above;
[decision 0140](../../docs/decisions/0140-a-rest-response-is-typed-from-a-schema-declared-for-its-endpoint.md)). Only a document
that declares an endpoint's response is labelled 0.36: a document that declares none is written as before, labelled 0.35 or
earlier by what else it says, and means what it meant: this reader reads it.

**0.35** (27 Nov 2026, facts of an XML schema collection). The fact source `xml-schema`: a facet of a value read from XML by
`value()` that the instance's schema collection proves ("Facets", above;
[decision 0139](../../docs/decisions/0139-xml-is-typed-from-its-schema-collection-where-the-schema-proves-it.md)). Only a
document that holds one is labelled 0.35: a document that holds none is written as before, labelled 0.34 or earlier by what else
it says, and means what it meant: this reader reads it.

**0.34** (26 Nov 2026, XML values). The scalar kind `xml`, XML text with no format and no facets, and the null rule `xml-value`,
of a value read from XML ("Logical kinds" and "Null reasons", above;
[decision 0133](../../docs/decisions/0133-an-xml-value-is-a-kind-of-its-own-a-branded-string.md)). Only a document that holds
one of them is labelled 0.34: a document that holds neither is written as before, labelled 0.33 or earlier by what else it says,
and means what it meant: this reader reads it.

**0.33** (26 Nov 2026, descriptions). An object's, a parameter's and a field's `description`, the database's own text from an
extended property ("Descriptions", above; [decision 0128](../../docs/decisions/0128-a-column-s-description-reaches-the-fields-that-are-that-column.md)).
A document that records none is written as before, labelled 0.32 or earlier by what else it says, and means what it meant:
this reader reads it.

**0.32** (26 Nov 2026, several folders). A source's `paths`, the folders of a source read from several, with no `path` beside
them ("A document", above; [decision 0127](../../docs/decisions/0127-a-source-may-be-several-folders.md)). A document whose
sources were each read from one place is written as before, labelled 0.31 or earlier by what else it says, and means what it
meant: this reader reads it.

**0.31** (25 Nov 2026, packages declared builds). A source's `builds`, the packages it read that the config file declared builds
("A document", above; [decision 0122](../../docs/decisions/0122-the-ir-records-the-packages-declared-builds.md)). A document that
records none is written as before, labelled 0.30 or earlier by what else it says, and means what it meant: this reader reads it.

**0.30** (23 Nov 2026, the build that wrote it). A source's `writtenBy`, the build of the tool that wrote the document's claims, its
`version` and, when known, its `commit` ("A document", above;
[decision 0117](../../docs/decisions/0117-an-ir-document-names-the-build-that-made-its-claims.md)). Every document of 0.30 names its
own; haruspex then wrote no other. A 0.29, 0.28, 0.27, 0.26, 0.25, 0.24 or 0.23 document says nothing 0.30 changed the meaning of:
it is what a 0.30 document would be without its `writtenBy`, under its own label, so this reader reads all seven
([decision 0024](../../docs/decisions/0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md)). **Older
files may hold claims later builds corrected.** A file labelled 0.25 to 0.29 says nothing of the build that wrote it, and fixes made
within those versions changed claims without moving the version. One is
[decision 0095](../../docs/decisions/0095-a-length-is-the-server-s-and-a-target-claims-the-fewest-code-points-it-can-hold.md)
(21 Nov 2026): a file of 0.25 to 0.29 written before it claims `length` n for a value converted to `nchar(n)`, which is false under
a supplementary-character (`_SC`) collation, where the value may be n - 1 code units long; it is `maxLength` n and `minLength` n - 1
since. Write such a file again from its source; `haruspex generate` and `check` warn of one given as a baseline (HAR6043).

**0.29** (22 Nov 2026, paths into JSON). A reason's `detail`, what makes it so in words ("Null reasons", above;
[decision 0097](../../docs/decisions/0097-a-path-into-json-of-known-shape-is-walked-step-by-step.md)); and a minimum length's `unit`,
`code-points` for a minimum in code points ("Facets", above;
[decision 0095](../../docs/decisions/0095-a-length-is-the-server-s-and-a-target-claims-the-fewest-code-points-it-can-hold.md)).
Only a document that has one of these is labelled 0.29: every 0.28, 0.27, 0.26, 0.25, 0.24 and 0.23 document is a 0.29 document that
has neither, meaning the same, so this reader reads all seven
([decision 0024](../../docs/decisions/0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md)).

**0.28** (21 Nov 2026, declared JSON). A document's `columns`, each column the config file declares to hold JSON of a schema
("Column declarations", above); the type node `any-json`, any JSON value, and narrowed, any object or array ("Type nodes", above); an object type's `open`;
the fact source `declared`; a maximum length's unit `code-points`; the override setting `column-json`; and the presence
`optional` in a document of one database, for a key a declared schema doesn't require
([decision 0093](../../docs/decisions/0093-a-column-s-json-is-part-of-its-type-completed-by-the-config.md),
[decision 0094](../../docs/decisions/0094-any-json-is-a-type-of-its-own.md)). Only a document that says one of these is labelled
0.28: every 0.27, 0.26, 0.25, 0.24 and 0.23 document is a 0.28 document that declares nothing, meaning the same, so this reader
reads all six ([decision 0024](../../docs/decisions/0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md)).

**0.27** (19 Nov 2026, binary values). The scalar kind `bytes`, a string of bytes, such as SQL Server's `binary`, `varbinary`
and `rowversion`, whose only facet is its length in bytes ("Logical kinds", above;
[decision 0081](../../docs/decisions/0081-binary-values-are-a-kind-of-their-own-counted-in-bytes.md)). Only a document that holds
a binary value is labelled 0.27: every 0.26, 0.25, 0.24 and 0.23 document is a 0.27 document without one that means the same, so
this reader reads all five ([decision 0024](../../docs/decisions/0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md)).

**0.26** (19 Nov 2026, table types). A document's `tableTypes`, the definition of each table type its parameters take; a
parameter's `tableType`, naming its definition; and the type owner `tableType`, a table type's row, which a table-valued
parameter's `type` is an array of ("Table types", above;
[decision 0077](../../docs/decisions/0077-the-ir-carries-a-table-type-s-definition.md)). Only a document that defines a table type
has any of the three, and only it is labelled 0.26: every 0.25, 0.24 and 0.23 document is a 0.26 document without one that means
the same, so this reader reads all four ([decision 0024](../../docs/decisions/0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md)).

**0.25** (19 Nov 2026, where a field came from). A field's `from`, the table columns its value is read from; in a combined
document, its `sides`, the field as each database gave it, where they differ; and a source's `files`, the hash of each script
file its locations point into
([decision 0078](../../docs/decisions/0078-the-ir-says-where-each-field-came-from.md)). A document is labelled 0.25 when a field
has either, which a document inferred from SQL almost always does; one that says neither is labelled 0.24 or 0.23 as before, and
this reader reads all three.

**0.24** (18 Nov 2026, combined documents). A document combining two databases, which `haruspex generate` writes with a
baseline: `source.baseline`, the baseline's source; the presence `optional`; and the null rule `not-in-both`
([decision 0072](../../docs/decisions/0072-a-document-written-with-a-baseline-is-the-combined-one-and-says-so.md)). Only a combined
document has any of the three, and only it is labelled 0.24: every 0.23 document is a 0.24 document of one database that means
the same, so a document of one database is still written as 0.23, and this reader reads both
([decision 0024](../../docs/decisions/0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md)).

**0.23** (18 Nov 2026, named result sets). A result set's `name`, the key its function returns it under, given for all of an
object's sets or none ([decision 0070](../../docs/decisions/0070-a-procedure-s-result-sets-are-named-all-or-none.md)); and a
type's `nameDeclared`, whether the config file gave it its name, under which an emitter declares a shape several types share
([decision 0071](../../docs/decisions/0071-a-shared-shape-is-named-by-declaration-or-by-its-structure.md)). A 0.22 file doesn't say
which names were declared, so this reader reads 0.23 only.

**0.22** (16 Nov 2026, query files). The object kind `query`, a file of the application holding one batch, identified by its path,
with `text`, what it runs; the type owner `query`; and the unknown reason `undecided-parameter`, for a query's parameter whose uses
don't decide its type ([decision 0059](../../docs/decisions/0059-a-query-file-s-parameters-are-typed-from-their-uses.md)); and every
object's `returnsCode`, whether a call may end with a return code other than 0, which decides the shape of its function
([decision 0060](../../docs/decisions/0060-a-call-returns-its-one-result-itself.md)). A 0.21 file doesn't say that, so this reader
reads 0.22 only.

**0.21** (15 Nov 2026, SQLCMD variables in bodies). The unknown reason `sqlcmd-variable`: a literal holding a SQLCMD variable,
such as `'$(Region)'`, or a key holding one, which a deployment replaces with the variable's value before SQL Server sees the
text ([decision 0046](../../docs/decisions/0046-a-sqlcmd-variable-in-a-body-is-unknown.md)). A 0.20 document claimed the written
text's length, value and type there, from every kind of source, and nothing in it says whether its source had such a literal,
so this reader reads 0.21 only. Within 0.21, the reader convention for an absent JSON array changed from `[]` to `null`,
as the mssql driver hands it over ([decision 0048](../../docs/decisions/0048-an-absent-json-result-reads-as-null.md)). No
document changed, nor what one means: the convention is what a reader makes of a result that isn't there. So the version
didn't move. Also within 0.21, `out-of-range` was widened from a choice by an index out of range to any argument
outside the range a construct reads, as a string function's code, position, count or length; its name and its sense, null
because of an argument the construct can't use, are as they were, so a 0.21 document stays valid and a reader needs no change.
So, within 0.21, is the fact source `engine` on a `min` and `max`: a range the engine fixes, such as `ASCII`'s 0 to 255, where it
was a closed set's only; the schema already allowed it. And within 0.21, a parameter's type carries its declared type's facts
(`maxLength`, `length`, `digits`, `min`, `max`), where a 0.21 document had left them out
([decision 0054](../../docs/decisions/0054-a-parameter-is-checked-against-its-declared-type.md)), and a table-valued parameter has
`hasDefault`, since a caller may leave it out. The schema already allowed both, and a document without them claims less, never
something false, so a reader needs no change and the version didn't move.

**0.20** (14 Nov 2026, canonical value sets). The value match `canonical`, its set's `fold`, and the document's `folds`: a set of
strings a `char` or `varchar` column's CHECK gives, under a collation whose comparison is proven, is exact once a value is
mapped by its canonical form. Such a set was `collation` in 0.19, so a 0.19 file claims less than a 0.20 file of the same source,
and this reader reads 0.20 only ([decision 0024](../../docs/decisions/0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md)).

**0.19** (14 Nov 2026, DACPACs). `source.package` and `source.sha256`, the package a source was read from, and
`source.references`, the packages it refers to, found or not; all are left out for a folder of scripts. The unknown reason
`encrypted-definition`: a module created `WITH ENCRYPTION` that a DACPAC extracted from a database holds only a placeholder
for. Nothing inferred from a folder changed, so this reader also reads 0.18, whose every document is a 0.19 document that
names no package; a 0.18 reader would refuse a reason it doesn't know, which is why the version changed.

**0.18** (14 Nov 2026, precision lost under `NUMERIC_ROUNDABORT`). The null rule `precision-loss`: a decimal that may be
rounded to fewer places than it has, which is NULL for a caller whose session has `NUMERIC_ROUNDABORT` on and
`ANSI_WARNINGS` and `ARITHABORT` off, and under `TRY_CAST` whenever `NUMERIC_ROUNDABORT` is on; and the session option
`numericRoundAbort`, which a declaration of it off removes the rule with. A rule of its own rather than `arithmetic-overflow`,
because what removes it differs: `numericRoundAbort` declared off removes it and leaves an overflow NULL, and `ansiWarnings`
declared on removes an overflow but not a rounding under `TRY_CAST`. **With nothing declared the output changes**, on purpose:
every value 0.17 claimed never null where precision may be lost is now nullable, which closes the gap
[decision 0038](../../docs/decisions/0038-the-callers-session-is-declared.md) recorded. With `ansiWarnings` or `arithAbort`
declared on, only a rounding under `TRY_CAST` gains it. A 0.17 reader would meet a null rule it does not know, which is why
the version changed. This reader no longer reads 0.16 or 0.17: a file of either
claims never null, with nothing declared, a decimal 0.18 says may lose precision, so read as 0.18 it would carry an older
engine's claim under the newer label ([decision 0024](../../docs/decisions/0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md)).

**0.17** (14 Nov 2026, the callers' session). `source.session`: the options the callers' sessions are declared to set, left
out when none is. With `ANSI_WARNINGS` or `ARITHABORT` declared on, `arithmetic-overflow`, `count-overflow` and
`domain-error` are not given; with `CONCAT_NULL_YIELDS_NULL` declared off, string `+` is null only when both sides may be.
A document that declares nothing is what 0.16 wrote, byte for byte but for `irVersion`, so the reader reads 0.16 too
([decision 0038](../../docs/decisions/0038-the-callers-session-is-declared.md)). A 0.16 reader would meet `session` and
refuse it, which is why the version changed: read without it, a document that declares a session would claim, to a
reader that can't tell, more than holds for every caller.

**0.16** (12 Nov 2026). Null reasons are named for the reason, not the SQL construct
([decision 0025](../../docs/decisions/0025-null-reasons-in-neutral-terms.md)); seven names change:

| 0.15 | 0.16 |
|---|---|
| `outer-join` | `unmatched-row` |
| `outer-apply` | `unmatched-lateral-row` |
| `grouping-set` | `subtotal-row` |
| `merge-action` | `missing-for-action` |
| `no-else` | `no-branch-matched` |
| `nullif` | `null-when-equal` |
| `json-value` | `json-null-or-absent` |

Nothing else in a document changes: every claim means what it meant in 0.15. The reader refuses a `ref` that names no type,
and a negative count, which no writer of 0.15 wrote. A 0.15 reader would meet names it does not know, which is why the version
changed. Changes within 0.16, before any release: its first commit (`8a7c00d`) wrote three of these names otherwise, `grouping-set`
as `rolled-up`, `outer-apply` as `unmatched-row` like `outer-join`, and `nullif` as a past-tense form of `null-when-equal`.
A file that commit wrote is refused if it holds either of the other two, and may give a lateral join's reason as
`unmatched-row`; generate it again.

**0.15** (11 Nov 2026, decimal arithmetic and the numeric functions). The null rules `domain-error` and `too-few-values`.
Decimal arithmetic past 38 digits, `%`, `AVG`, the statistics and the numeric functions were unknown
(`unsupported-expression`) before; a `bit` beside a decimal was typed as `decimal(1,0)` and is now the decimal's own type, as
the server converts it; a division by a literal of at least 1 lost `arithmetic-overflow`. A 0.14 reader would meet null rules
it does not know, which is why the version changed. Combining types by data type precedence and JSON built in the project
and traced to where it is read came later in 0.15, adding no record, rule or reason, so the version stayed.

**0.14** (10 Nov 2026, built-in and window functions). The null rules `empty-frame` and `window-edge`. These functions,
float, money and date arithmetic, and `GENERATE_SERIES` were unknown (`unsupported-expression`, `unsupported-source`) before;
a negated `tinyint` was typed `tinyint` and is now `smallint`, as the server types it. A 0.13 reader would meet null rules it
does not know, which is why the version changed.

**0.13** (10 Nov 2026, set operations, the other joins and `OPENJSON`). The null rule `json-value`. Set operations, `CROSS
JOIN`, `FULL OUTER JOIN` and `OPENJSON` were unknown (`unsupported-query`, `unsupported-source`) before; `outer-join` now also
names a side of a `FULL OUTER JOIN`. A 0.12 reader would meet a null rule it does not know, which is why the version changed.

**0.12** (10 Nov 2026, `CASE` and `COALESCE` over JSON). The null rules `no-else`, `null-literal`, `out-of-range`, `nullif`
and `read-twice`; the fact source `expression`. These expressions were unknown (`unsupported-expression`) before, and a
`COALESCE` read twice gave its argument's reasons instead of `read-twice`. A 0.11 reader would meet null rules and a fact
source it does not know, which is why the version changed.

**0.11** (10 Nov 2026, expressions and table-valued functions). The null rules `arithmetic-overflow` and
`failed-conversion`. Expressions and table-valued functions were unknown (`unsupported-expression`, `unsupported-source`)
before; a key read uncommitted no longer bounds a result. A 0.10 reader would meet a null rule it does not know, which is why
the version changed.

**0.10** (10 Nov 2026, `APPLY` and views). The null rule `outer-apply`. `APPLY`, `VALUES` and views were unknown
(`unsupported-source`, `unresolved-table`) before; a result may now be `atMostOne` through an `APPLY` or a keyed view. A 0.9
reader would meet a null rule it does not know, which is why the version changed.

**0.9** (10 Nov 2026, writes). The unknown reasons `trigger-results` and `hidden-column`; the null rule `merge-action`; the
fact source `engine`. Writes to permanent tables, `OUTPUT`, `WITH` before a write and cursors were `unsupported-statement`
before. A 0.8 reader that does not know `engine` would read a `values` facet's `from` it cannot place, which is why the
version changed.

**0.8** (10 Nov 2026, refinement). A result's `cardinality`; the null rules `count-overflow` and `grouping-set` (a grouped
column of a query grouped by `ROLLUP`, `CUBE` or `GROUPING SETS`, NULL in its super-aggregate rows; such a query's grouped
columns were wrongly claimed non-null before). Refinement tightens nullability and adds `minItems`/`maxItems` to `FOR JSON`
subqueries' arrays, which 0.7 readers read as before, but a 0.7 reader would not know a result is one row, and a document
always writes `cardinality`, which is why the version changed.

**0.7** (10 Nov 2026, calls). The unknown reasons `dynamic-sql`, `procedure-variable`, `system-procedure`,
`missing-procedure` and `ambiguous-procedure`; the null rule `declared`; the override setting `results` and an override's
`via`; a scalar's `sql` may be left out (in declared results). A 0.6 reader that ignores unknown keys would read a caller's
declared results as inferred, which is why the version changed.

**0.6** (10 Nov 2026, statement flow). The result reason `not-run`, under which a result set may be missing altogether
(only trailing ones, padded by readers as absent); a rowset result that is a `union` of arrays of rows; the null rule
`variable`; the unknown reasons `caller-temp-table` and `varying-results`; and results described for calls that succeed,
so a path that throws no longer makes them unknown. A 0.5 reader would take a missing result set for a wrong count, which
is why the version changed.

**0.5** (9 Nov 2026, the config file). An object type's `identity`; the `import` node; the document's `overrides`; names
settled from the config file (the schema left out unless its block gives a `prefix`), with no number added to break a
clash between objects, which is an error instead; a path inside a recursive type starts with the function's name
(`<bom.components>`), not the type's; and `$` counts as an identifier character in paths (`.a$b`, not `["a$b"]`). A 0.4
reader that ignores unknown keys would miss the `import` node and the overrides, which is why the version changed.

**0.4** (9 Nov 2026). An object type's `recursive` flag, and references that form cycles; JSON text's `content`; the null
rules `function-result`, `parameter` and `null-input`; the unknown reason `unresolved-recursion`. A 0.3 reader that
expands references would loop on a recursive type, which is why the version changed.

**0.3** (9 Nov 2026). The array's `itemsNullable`, `itemsNullableBecause`, `minItems` and `maxItems`; the `tuple`, `record`
and `union` nodes; the null rule `empty-aggregate`. An array `FOR JSON` builds is written as in 0.2. A 0.2 reader that
ignores unknown keys would read an array's possibly-null items as never null, which is why the version changed.

**0.2** (9 Nov 2026). Scalars gained facets (`maxLength`, `length`, `minLength`, `digits`, `min`, `max`, `values`), each
with its `from`. A reader of 0.1 that ignores unknown keys reads 0.2 documents unchanged, but the version changed because the
facets are claims a 0.2 reader may rely on.

**0.1** (9 Nov 2026). The first version. Changes within it, before any release: with `INCLUDE_NULL_VALUES`, a nested object
is always present and never null, as observed, where it was claimed only as possibly absent; the `time` kind was added, and
SQL `time` is typed with it instead of being unknown; results gained `mayBeAbsent` and `absentBecause`; the reasons
`no-rows`, `external-code` and `redefined` were added; a result's root object is named `<Procedure>Row` in every case.

**Planned:** origins (column lineage) beyond each facet's `from` and each null reason's `at`, and documentation.
