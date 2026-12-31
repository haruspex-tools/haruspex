# Haruspex.SqlServer.Semantics

What a SQL Server schema and the references in a body *mean*, over a
[Haruspex.SqlServer.Model](https://github.com/haruspex-tools/haruspex/blob/main/src/Haruspex.SqlServer.Model/README.md). The model
holds declarations as written; this layer holds the rules SQL Server applies to them, so that every tool that reads a schema
(lint, diff, inference) reads it the same way. It needs neither DacFx nor a database.

## How data flows through it

It does three things, side by side:

```mermaid
flowchart LR
    model["DatabaseModel"] --> binder["Binder"]
    body["a body's ScriptDom fragment"] --> binder
    names["NameEnvironment: CTEs, #temp tables, table variables"] --> binder
    binder --> scope["QueryScope: BoundSource per table source, each a table or a RelationSymbol"]
    binder --> column["Resolution: the column a reference reads, or why not"]
    binder --> call["CallTarget: the procedure an EXEC runs, or why its results are unknowable"]
    model --> rules["SchemaRules, CheckReader"]
    catalogue["BuiltInType, ScalarType, ConversionChart"] --> rules
    rules --> facts["ColumnFacts: never null, lengths, digits, ranges, value sets"]
```

- **Binding.** `Binder` binds the references in one procedure or function body to the objects they mean: the table sources
  of a `FROM` clause, with their aliases, scopes and joins (inner, outer and `APPLY`, with which side may be missing), each
  column reference to the column it reads, and each `EXEC` to the procedure it runs or the reason its results can't be
  known (dynamic SQL, `EXEC @name`, a procedure outside the project). One of SQL Server's own procedures that the catalogue
  `SystemProcedures` lists (data: what each returns, its return code and its parameters) binds to its entry
  (`SystemProcedureCall`). A source that is not a table of the schema reads a
  `RelationSymbol`: a CTE, a derived table (bound with its query, so the whole is a tree, `BoundQuery`), a `VALUES` list, a
  view, a table-valued function's call, a `#temp` table, a table variable, each with its columns' names. A table-valued parameter
  and a variable declared with a table type are table variables of the type's definition (`BodyDeclarations`,
  `SchemaRules.ResolveTableType`), so a query reads either as it reads a table variable declared with its own columns. The names a body
  defines (`NameEnvironment`) are an argument, and each query is bound once for each set of them (`Bindings`).
  `Binder.Resolve` is the one rule a column reference is resolved by, and gives a `Resolution`; a column or star qualified by
  its table's schema and name (`shop.orders.order_id`) names the source exposed under that name (`ExposedName`), as the
  guide's [binding chapter](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/03-binding.md#a-full-name) says; a variable reference
  resolves to a parameter, a variable the body declares or neither (`VariableResolution`), from what the whole body declares
  (`BodyDeclarations`). A name written without a schema means what `SchemaNames.Resolve` decides (one object, several or none), for every kind of
  name, by where it is written (`SchemaSearch`): in a module's definition, its own schema and then `dbo`; elsewhere, and in an
  `EXEC`, the caller's default schema and then `dbo`. A name that SQL Server keeps for an object of its own, such as `sysfiles`, never means the project's in
  `dbo` or without a schema, which `ServerNames` says first ([decision 0290](../../docs/decisions/0290-a-name-the-server-keeps-for-itself-is-never-the-project-s.md)). A window an `OVER` clause names is resolved through its query's `WINDOW` clause, and through the windows each is
  defined on, by `NamedWindows`, into the partition, order and frame it is computed over (`ResolvedWindow`).
- **Which DDL event a statement raises.** `DdlStatements` is the one list, for a body's results and for the graph.
- **What a piece of SQL touches.** `WrittenNames` gives every name in it: what is done to it (read, written, run or only named), each object it may mean, and whether that
  is sure. `Binder` stops at what it can't model, and this doesn't: what can't be followed, such as SQL built at run time, is given with its reason. A closed list says what each
  kind of statement does to what it names (`StatementAccess`,
  [decision 0281](../../docs/decisions/0281-what-each-statement-does-to-what-it-names-is-a-closed-list.md)).
- **Schema rules.** `SchemaRules` and `CheckReader` turn declarations into facts about values: whether a column is never
  null (declared `NOT NULL`, in the primary key, or `IDENTITY`), which keys every row satisfies, what an alias type stands
  for, and what a type and its CHECK constraints guarantee about a column's non-null values (lengths, digits, ranges,
  minimum lengths and closed value sets). A fixed length is claimed only where the server pads to it: a nullable `char(n)` or
  `binary(n)` column of a table created while `ANSI_PADDING` is off keeps its values with their padding cut, and the source
  doesn't say which tables were, so such a column is at most n. `nchar(n)`, a column that is never null, a table type's and a
  table variable's pad whatever the setting (`SchemaRules.ColumnFacts`, observed in `CheckConstraintObservationTests`).
- **XML schema collections.** `XmlPaths` follows an XML method's path (`XmlPath`, the simple form a schema can follow) through a
  collection's declarations, from a typed instance's top level or from a node `nodes()` gave, and says which node it reaches,
  whether one is always there and whether at most one is, or why nothing is proved: SQL Server validates a typed instance on
  every write, so what the schemas require is there. Its rules, and what stops them (`CONTENT`, a second global element,
  `xsi:type`, substitution groups, wildcards), are in [decision 0139](../../docs/decisions/0139-xml-is-typed-from-its-schema-collection-where-the-schema-proves-it.md),
  observed in `XmlSchemaObservationTests`.
- **SQL Server's type system, as data.** `BuiltInType` is the catalogue of every built-in type, with its family, its place
  in data type precedence, its digits, range and defaults; `ScalarType` is a type with its arguments (`decimal(19,2)`); and
  `ConversionChart` says which conversions the server allows, implicitly or only explicitly. Each row is observed against a
  real server; [the guide's chapter](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/08-the-sql-server-type-system-as-data.md)
  says why it is data and how. Bounds on numbers are one lattice, `Bounds`, which the schema rules and inference both use. The built-in functions haruspex reads are a catalogue
  too, `BuiltInFunctions`, each with a stable code (`window.count`).

## Example

```csharp
var model = SqlScriptFolder.Read("path/to/database").Model;
var orders = model.FindTable(new ObjectName("sales", "orders"))!;
foreach (var column in orders.Columns)
{
    var facts = SchemaRules.ColumnFacts(model, orders, column);
    var nullable = !SchemaRules.IsNeverNull(model, orders, column);
    Console.WriteLine($"{column.Name}: {facts.Type?.SourceName}{(nullable ? " null" : "")}");
}
```

## What it guarantees

- **A reference it can't bind for certain is unbound, never guessed.** An ambiguous column, a table outside the project or
  a name only dynamic SQL could create becomes a binding that says why, and the layers above treat it as unknown. When the
  source left part of the database unread (a referenced package that wasn't found), a name that binds to nothing says where
  it may be defined (`SchemaGaps.MayBeIn`). A three-part name binds a table of another database only through a reference the
  source holds for it by that very name, and hands the table on with what is true of it there (`OtherDatabases`); a view,
  function or procedure there stays unbound, with that reason.
- **A full name binds only where SQL Server binds it.** `shop.orders.order_id` names a source without an alias exposed under
  that name: an alias hides it; a one-part name in FROM is exposed under the schema it resolves to, and leaves the column
  unknown when that is the caller's to decide; a temporary table under any schema, a CTE under none; two sources under one
  name are refused by SQL Server (1013), so the column is ambiguous; a table of another database the project holds has no
  full name, so the name passes it by, outward; a source in a database that may or may not be the current one, and a
  four-part name, leave it unknown. `OUTPUT` can't name its target this way (4104), so such a column is
  unknown. Each rule is observed in `BindingObservationTests`, at every compatibility level from 100 to 170.
- **A source that isn't modelled still has its names.** A column read through one is unknown, so the binder must know every name
  the source puts in scope: one it missed would be read from an enclosing query's source of that name, or written to a table of
  that name. `{oj …}` has those of the join inside it, and `PREDICT` and `VECTOR_SEARCH` that of the table they read, beside their own
  alias (`DmlTarget.NamedInside`). A write's target can name a source inside the first and the last, but never the table `PREDICT`
  reads: `UPDATE d … FROM PREDICT(… AS d)` writes the CTE or the table called `d` (`DmlTarget.Sources`; observed:
  `A_write_names_a_source_inside_an_odbc_join_or_a_vector_search_and_never_the_table_predict_reads`). `PIVOT`, `UNPIVOT`, `CHANGETABLE` and a derived table hide the names inside them (observed:
  `A_source_not_modelled_has_the_names_it_puts_in_scope`).
- **A fact is never narrower than the truth.** A CHECK constraint is read only in the forms `CheckReader` understands, and
  anything else is ignored, which leaves a type wider than it could be, never narrower. A constraint that a later
  `ALTER TABLE … NOCHECK` may disable, and a key whose index may be disabled, prove nothing.
- **Numbers are compared exactly**, as `ExactDecimal`, never as doubles, because the bounds of `decimal(38, s)` don't survive
  a double.
- **A set of strings says how its values compare, and is exact only where the server's comparison is proven.** Under a
  collation, `'Paid '` passes `IN ('paid')`, so a set is `Collation`. It is `Canonical` only for a `char` or `varchar` column in
  a code page whose collation has a fold observed from the server (`Collations/CollationFold`, its data in `Collations/*.json`),
  and literals written without `N`. A value then maps to the one string whose fold it shares
  ([decision 0043](../../docs/decisions/0043-a-value-set-is-canonical-by-a-fold-observed-from-the-server.md)). An `N'…'` literal
  makes the server compare by the collation's Unicode rules instead, and a literal without `N` outside printable ASCII is
  converted to the database's code page first, so either set is `Collation` (`CheckReader`). Where that conversion may change the
  literal, no set is read: `CHECK (c IN ('Ω', 'ok'))` in a database of code page 1252 lets in `O`, not `Ω`. The literal is known to
  be compared as written only where it is ASCII, or where the database's code page holds it (`CodePages`) and the column is
  `nchar`, `nvarchar` or of that same code page; under a `COLLATE` in the condition, or where the database's collation isn't known,
  only where it is ASCII (observed: `A_literal_without_n_is_the_text_written_only_where_haruspex_reads_it`). A filter and a `CASE`
  read their literals by the same rule. A column without
  `COLLATE` takes the database's default only when it is a table of the schema (`SchemaRules.EffectiveCollation`): a temporary
  table's columns take `tempdb`'s, which the model doesn't know.
- **No chain of objects overflows the stack.** `ObjectChains` finds, from the names in every body, the deepest chain of objects that use each other, before anything reads one through another
  ([decision 0274](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0274-sql-that-is-too-deep-is-an-error.md)).

## What it deliberately doesn't do

- **No result shapes.** What a query returns, its nullability and its JSON structure are
  [Haruspex.SqlServer.Inference](https://github.com/haruspex-tools/haruspex/blob/main/src/Haruspex.SqlServer.Inference/README.md)'s
  work. This layer says what a reference points to and what the schema guarantees, and stops there.
- **No values.** What a CTE's or temporary table's columns hold is inference's concern; binding needs only their names.
- **No IR.** It never sees the intermediate representation, so other tools can use it without taking haruspex's output
  format with it.
- **No files.** It reads a model already built; Sources builds one from a folder of scripts.

The layers and what each may know are in
[docs/architecture.md](https://github.com/haruspex-tools/haruspex/blob/main/docs/architecture.md). It is part of
[haruspex](https://github.com/haruspex-tools/haruspex), and pre-release: its API will change. Its chapter of
[the guide](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/README.md) is
[*Binding*](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/03-binding.md).
