# The inputs and the model

What haruspex reads is a SQL Server database project: a folder of `.sql` scripts, in no particular order, that together
define a schema, the project file that says which of them its build reads and what else it refers to, or the DACPAC a project
builds from them. Before anything can be inferred, those scripts become a *model*: the schema as data, each table, type, procedure,
function, view, trigger and synonym a value with a name and a place in the source. This chapter is about that step: what is
read, how a script becomes the model, why the model hides the parser it was read with, and the one order everything in it is
kept in. The code is in three projects, each a layer with a chapter of its own in brief:
[Sources](../../src/Haruspex.SqlServer.Sources/README.md) reads the folder, the project file or the package,
[Syntax](../../src/Haruspex.SqlServer.Syntax/README.md) reads what the parser parsed into model values, and
[Model](../../src/Haruspex.SqlServer.Model/README.md) is the model.

## What is read

A database project's scripts are written to be deployed, not read in order. An SSDT or `Microsoft.Build.Sql` project keeps
one object to a file, in folders by schema and kind, and the build works out the order to create them in. So the folder is a
set, not a sequence, and haruspex reads it as one: every `*.sql` file under it (or the ones a project file builds, when it is
given them), each decoded as UTF-8 unless a byte order mark says otherwise, since SQL Server Management Studio saves UTF-16.
A file that isn't the encoding it should be is an error, never read with characters replaced
([decision 0244](../decisions/0244-a-file-of-sql-is-decoded-strictly.md)).
A script written for sqlcmd is read as the server would receive it, with each `:setvar` variable replaced; a variable it
doesn't set is the deployment's, and what it holds is unknown ("SQLCMD variables", below). Each is parsed
with [ScriptDom](https://www.nuget.org/packages/Microsoft.SqlServer.TransactSql.ScriptDom), Microsoft's own T-SQL parser, and
never with DacFx, whose licence asks for an indemnity that haruspex, a free tool, doesn't give
([decision 0004](../decisions/0004-scriptdom-is-the-only-sql-dependency.md)).

What a script defines is read: `CREATE TABLE` with its columns, keys and CHECK constraints; `CREATE TYPE`; XML schema
collections, with their schemas compiled into declarations; procedures,
functions, views and DML triggers with their parameters and bodies; the triggers on the database or the server, with the events
each fires for; synonyms; and foreign keys with an `ON DELETE` or
`ON UPDATE` action, since those fire the referencing table's triggers. So is anything that changes a definition later (an
`ALTER` or a `DROP`), and anything that may disable a constraint (`ALTER TABLE … NOCHECK CONSTRAINT`,
`ALTER INDEX … DISABLE`). One kind of permission does change what a procedure returns: a column declared `MASKED WITH (FUNCTION =
…)` gives a caller without `UNMASK` its mask in place of each value. So a column's mask is read, and so is an `ALTER TABLE … ALTER
COLUMN … ADD MASKED` or `DROP MASKED` that changes it later (`MaskChange`), and whether a module runs `WITH EXECUTE AS` another
user, whose permissions it then reads with (`Module.RunsAsAnother`); what a mask leaves of a claim is inference's "Masked
columns" ([decision 0118](../decisions/0118-a-masked-column-claims-only-its-type-nullability-and-greatest-length.md)). Everything
else, data, grants and the rest of what indexes do, is passed over: none of it changes what a table's columns are or what a
procedure returns. Who the callers are, and so whether they hold `UNMASK`, is no script's to say: the config file declares it.

An application's own query files are the other input. They aren't part of the database, so they aren't read into the model:
each is a `QueryFile` (`QueryFileReader`), one batch read as the application sends it, with no SQLCMD variable replaced, and
inferred against the model as a procedure's body is. What it holds besides the SQL is the parameters' declarations in its
comments, and nothing else of the file's is read; the inference reference's "Query files" says how its parameters are typed.

Some facts are no script's to give, and the config file states them as claims a person makes: the results of a procedure whose
SQL is built as it runs, and the JSON a table's column holds, which only the team that writes it can vouch for
([decision 0093](../decisions/0093-a-column-s-json-is-part-of-its-type-completed-by-the-config.md)). Neither is read into the
model, which stays what the scripts say. The config layer reads each into the IR's terms (`DeclaredSchema`), and inference takes
them beside the model as inputs (`DeclaredResults`, `DeclaredColumn`): a column's declaration completes its type, read wherever
the column is read, as its SQL type is.

## A script becomes the model, in three steps

```mermaid
flowchart LR
    folder["a folder of .sql files"] --> files["ScriptFile: in order, each parsed"]
    files --> reader["ScriptReader: what each script declares"]
    reader --> declarations["SchemaDeclarations"]
    declarations --> passes["DefinitionsInEffect, ConstraintTrust"]
    passes --> model["DatabaseModel"]
```

`SqlScriptFolder.Read` is those three steps and nothing else.

1. **Which scripts, in which order** (`ScriptFile`). The scripts are read in ordinal order of their paths relative to the
   folder, whatever order the file system or the caller lists them in. A folder says no order, so haruspex picks one that
   depends only on the paths: two runs over the same files read them alike, and the first of two definitions of one name is
   the same one each time.
2. **What each script declares** (`ScriptReader`). One reader per script walks its statements in order and adds what each
   defines or changes to `SchemaDeclarations`, the reading's one piece of mutable state. Within the script, the order is
   known: its procedures, functions and views are played as the server runs its batches (`ScriptDefinitions`), so what the
   script adds is the definition it leaves standing. Anything that depends on another script is recorded beside the object's
   definition, not used to replace it.
3. **What is in effect** (`DefinitionsInEffect`, `ConstraintTrust`). Once every script is read, the passes decide what the
   model says of each object.

A script that creates a procedure as a stub and then alters it, or drops it and creates it again, is the usual way to deploy
a procedure that may already exist, and the definition that stands is fixed by the script's order: the last one that runs.
An `ALTER` replaces the whole definition, parameters included, whatever stood before; a second `CREATE` of a name that
stands is refused, so the first stands; a `DROP` (with or without `IF EXISTS`, or under `IF OBJECT_ID(…) IS NOT NULL` naming
the object) leaves none. Each is observed (`ExecObservationTests.Definitions.cs`), and the model keeps the definition that
stands, with no doubt:

```sql haruspex-example
CREATE TABLE shop.product (product_id int NOT NULL PRIMARY KEY, name nvarchar(80) NOT NULL);
GO
CREATE PROCEDURE shop.list_products AS RETURN 0;
GO
ALTER PROCEDURE shop.list_products
AS
SELECT p.product_id, p.name FROM shop.product AS p;
```

```json haruspex-ir unknowns
[]
```

A numbered procedure's other numbers (`CREATE` or `ALTER PROCEDURE shop.list_products;2`) are no part of this. The name means number 1,
whatever other numbers there are, so each of the others is passed over with a warning
([HAR1025](../diagnostics/HAR1025.md), [decision 0213](../decisions/0213-only-number-1-of-a-numbered-procedure-is-read.md)).

Between scripts, nothing applies an order, because nothing tells the reader one. A procedure created in one file and altered
in another has two definitions, and which is in effect on a server depends on the order the scripts ran there, which the
folder doesn't record. Guessing an order would make a claim haruspex can't support, so the model keeps the `CREATE` (for the
procedure's parameters) and records the doubt as a `Redefinition`; inference then says the procedure's results are unknown
(`redefined`), and why. An `ALTER PROCEDURE` that no other script's statement names is the one exception: whatever stood
before it, it replaces, and nothing the project holds runs after it, so it stands. (A function's isn't: the server refuses an
`ALTER` that would change a function's kind, and an unseen stub's kind is unknown.) That covers a stub made by dynamic SQL, which the reader
can't see (`exec sp_executesql N'create procedure … as return 0'` under `IF OBJECT_ID(…) IS NULL`), followed by its `ALTER`
([decision 0080](../decisions/0080-the-last-definition-in-a-script-stands.md)).

The same rules cover a function, a view and a synonym, which has no `ALTER`: one dropped and created again stands for its last
target, and one created in two scripts, or again after a drop that may not run, is HAR1002, since a synonym has no record of a
doubt. A `CREATE SYNONYM` that may run (under `IF`, in a block or a body, or in a deployment script) and names another target
is HAR1002 too. A table isn't played in order: one changed by `ALTER TABLE` in a way that could
change a column, dropped, or created a second time by a `CREATE TABLE` under `IF`, in a block or in a body, is a doubt wherever
the statement is, its own script included. Whether a statement under `IF` or in a body runs isn't knowable, so it may: the
guarded form of an idempotent migration (`IF COL_LENGTH(…) IS NOT NULL ALTER TABLE …`) loosens the column when it runs. Two
forms are no doubt, each observed: turning system versioning off, which leaves every column as it was, and dropping a period,
which changes only a table with a hidden column (it shows it to `SELECT *`); WideWorldImporters' load procedures do both to
most of its tables. Nor is an install script's drop and create: a `DROP TABLE` before the same script's own `CREATE TABLE`,
outside a body, runs before it, so the table that stands is the `CREATE`'s, as the last definition of a procedure is. One walk
finds every statement that weakens a claim, at any depth (`WeakeningStatements`), and it is run on every script haruspex reads:
a folder's or a project's, each module's text in a DACPAC, and the pre- and post-deployment scripts (below). An `ALTER TABLE` that can only tighten a table (adding a constraint, checking one, rebuilding) is no
doubt, since ignoring it can only leave a column more nullable than it is (`WeakeningStatements.OnlyTightens`). The primary keys and
unique constraints it adds are read as the table's own (`AddedKey`), since the server enforces them as it does those the table
declares; the CHECK constraints it adds are not.

A CHECK constraint and a unique key are only claims while SQL Server trusts them. `ALTER TABLE … NOCHECK CONSTRAINT` and
`ALTER INDEX … DISABLE` stop the server checking rows, and rows written meanwhile stay after a plain re-enable. A bulk load
that doesn't ask for `CHECK_CONSTRAINTS` (`BULK INSERT`, `INSERT BULK`, and `INSERT … WITH (IGNORE_CONSTRAINTS)` from
`OPENROWSET(BULK …)`) checks no row either and leaves every check of its table not trusted, so it counts as `NOCHECK
CONSTRAINT ALL`. So
`ConstraintTrust` marks each check or key that such a statement may name, wherever it is (inside a procedure, under `IF`),
since whether it runs isn't knowable. A key, once marked, stays so: re-enabling an index (a rebuild) isn't followed, which
only claims less. A check is trusted again only when a `WITH CHECK CHECK CONSTRAINT`, which validates every row, certainly
runs after the `NOCHECK` on it: both are statements of batches (not inside a body, a block or an `IF`) in the same script,
the re-enable comes later, names the table with its schema, and names the check, or `ALL`. The model records where a check or
key may be disabled (`CheckConstraint.DisabledAt`, `UniqueKey.DisabledAt`), and the schema's rules claim nothing from it. A key
declared `NOT ENFORCED`, a warehouse's form that SQL Server refuses (error 40514), is never checked at all, so it is kept with its
own place as where it stops holding; so is every key of a project or package built for another platform
([HAR1026](../diagnostics/HAR1026.md)), since a package doesn't say so in a form read and a Fabric build accepts a key without
the clause.

Two settings are read in order within a file. SQL Server keeps the `ANSI_NULLS` in force when a procedure, function,
view or table is created, and it changes what `= NULL` means in its body or its computed columns, so a `SET ANSI_NULLS OFF`
before a definition in the same script is kept with it (`Procedure.AnsiNullsOff`, `Table.AnsiNullsOff`). `QUOTED_IDENTIFIER`
decides whether `"x"` is a name or a string, and a `SET` of it takes effect where the server parses it: from there on in its
batch and every batch after, under an `IF` that is false too, but not in a procedure's or trigger's body. ScriptDom starts
each batch again with the setting it was given, so `ScriptParser` parses each batch with the setting the server has where it
starts ([decision 0112](../decisions/0112-a-script-is-parsed-as-the-server-parses-each-batch.md)). Another file's `SET` may run
before a script too, in an order the folder doesn't say; that isn't followed, and on
is assumed for both. The ODBC `sqlcmd` turns `QUOTED_IDENTIFIER` off unless it is run with `-I`
([what haruspex assumes](../../README.md#what-it-guarantees-and-what-it-cant-see)).

A tree is read by calls inside calls, one for each level: by the parser, by ScriptDom's visitors and by haruspex. SQL that a program writes can be deep enough to use up the stack, and a .NET program that does so ends at once, with
no message. So a run has a stack of its own, the same size on every system, and every parse first counts how deep its text goes (`SqlDepth`). It counts from the tokens, which are a flat list, and keeps what is open in a list of its own rather than on the
stack. What is deeper than the stack surely holds is an error, and so is a chain of views, functions or procedures whose depths add up to more (`ObjectChains`,
[decision 0274](../decisions/0274-sql-that-is-too-deep-is-an-error.md)).

## Why the model hides ScriptDom

The parser's syntax tree already holds every declaration, so the model could be the tree with an index over it. Then every
reader of the model would need ScriptDom to know what an object is: a function's kind read from the type of its return clause
at each use, a CLR body found as a statement list that is null, a parameter's type read from its declaration's syntax, each
reader reading the same syntax in its own way.

So the model is its own values, and ScriptDom stays where only syntax can say something: a body's statements, a view's
query, a default or a computed column's expression. A name, a type, a parameter, a function's kind and its options are
records the model defines. `ModelSurfaceTests` holds the line: by reflection over the model's public surface, the only
ScriptDom types it may show are `StatementList`, `SelectStatement`, `ScalarExpression` and `BooleanExpression`. Reading the
syntax into those values is one layer, Syntax (`SyntaxReader`, `ModuleReader`), which Sources reads scripts with and which
inference reads a body's own `CREATE TABLE #t` and `DECLARE @t TABLE` with, so a table declared in a body means what the
same declaration means in the schema.

What is one of several kinds is a *sum type*, the idea functional languages call an algebraic data type: a value is exactly one
of a closed set of cases, each with its own fields. A function is a `ScalarFunction`, an `InlineFunction` or a `TableFunction`;
what a module runs, its `ModuleBody`, is a `SqlBody`, a `ClrBody`, a `NoBody` or an `EncryptedBody`; a user type is an
`AliasType` or a `ClrType`. C# has no sum types as such, so each is a *closed hierarchy*: an abstract record whose constructor
only its own assembly can call, with a sealed record for each case. A reader matches on the case and gets exactly its fields;
there is no field that is null for every case but one, and no case can be added from another of haruspex's assemblies, so a
`switch` over the cases is known to be complete. A record's copy constructor is a way round the closed constructor that C#
leaves open, which a build-time rule refuses in haruspex's own projects but not in an assembly built elsewhere (decision 0031's
amendment of 2 Dec 2026). The alternative, one record with a kind and a field for each kind's data, makes every reader check the
kind and then trust that the right field is set ([decision
0031](../decisions/0031-the-model-is-closed-hierarchies-of-records.md)).

```mermaid
flowchart TB
    schemaObject["SchemaObject: a name and a SourceSpan"] --> table["Table"]
    schemaObject --> userType["UserType: AliasType, ClrType"]
    schemaObject --> synonym["Synonym"]
    schemaObject --> module["Module"]
    module --> procedure["Procedure"]
    module --> function["Function: ScalarFunction, InlineFunction, TableFunction"]
    module --> view["View"]
    module --> trigger["Trigger"]
```

A synonym is a schema object but not a module: SQL Server keeps a definition for its modules (`sys.sql_modules`), and a
synonym has none, only the name it stands for. A trigger on the database or the server is no schema object, since its name is in no
schema: it is a `DdlTrigger`, with a body as a module has, and the events it fires for of those haruspex follows.

## A DACPAC becomes the same model

A DACPAC is what a database project's build makes of its scripts: an OPC zip (the format of `.docx` files) whose
`model.xml` holds the schema, with `Origin.xml` saying what made it and when. DacFx, the library that writes and deploys one,
is the obvious way to read one too, and the one haruspex can't use, for the licence reason above. So `DacpacReader` reads
`model.xml` itself, with .NET's own zip and XML readers, into the same model a folder gives. `model.xml` has no published
specification: everything the reader knows of it was read from packages DacFx made, kept in
[`tests/dacpacs`](../../tests/dacpacs/README.md) with how each was built, and its words are in one place (`ModelXml`).

Its elements come in two kinds, and each is read the way that keeps one meaning for one thing:

- **Tables are data.** A table is an element listing its columns, each with a type, whether it is nullable and its
  collation; its constraints and indexes are elements of their own that name it. `TableReader` builds the model's `Table`
  from them directly. Only the expressions in them (a CHECK's condition, a computed column's) are text, parsed by ScriptDom
  as a folder's are. DacFx has already resolved what the script said, so a column's nullability is the one it deploys, and a
  type has all its arguments: `decimal` is there as `decimal(18,0)`, which is how haruspex spells it from a folder too.
- **Modules are text.** A procedure, function, view or trigger keeps its definition as written: the header DacFx stores in
  an annotation (`CREATE PROCEDURE … AS`, with any comment before it) and the body. `ModuleTextReader` puts the two back
  together, parses them with ScriptDom and hands the statement to the same `ModuleReader` a folder's scripts go through. So
  there is one reading of what a procedure is, not two that can drift. The settings a module was created with, which SQL
  Server keeps, reach the parse: one created with `QUOTED_IDENTIFIER` off reads `"word"` as the string it is there. A trigger on the
  database or the server is text too, but its events are data: the element lists each by its number in `sys.trigger_event_types`,
  a group already as the events in it. They are read from there, since the header may name an event ScriptDom doesn't know.

Every element is read, passed over for a reason the reader states (permissions, storage, documentation, defaults: nothing
that changes a shape), or counted in one note ([HAR1004](../diagnostics/HAR1004.md)), so a kind of element a newer DacFx
writes is never lost in silence.

**Built or extracted.** A package made by a project's build and one SqlPackage extracted from a database differ in what they
can know. A build keeps every module's text, encrypted or not; an extract can't, since SQL Server gives no one an encrypted
module's text, and keeps a placeholder that, read as a body, would claim the procedure returns nothing. A CLR module has no
text in either. Such a module is still read, from its element, which keeps what a caller needs: its parameters, a scalar
function's return type, a table function's columns, a view's column names, a trigger's table and events. Its body is a
`ClrBody` (the element names the assembly, class and method) or an `EncryptedBody`, so what calls it is typed from what it
declares, and what it does is unknown with the true reason (`external-code`, `encrypted-definition`).

Each also leaves out something about constraints, so each fact is taken from the side that records it. An extract marks each
check the server doesn't trust; a build doesn't say whether a check added by `ALTER TABLE … WITH NOCHECK` is trusted, so unless
a package is an extract only a check written in its table is read, as a folder reads none that `ALTER TABLE` adds. Both mark a
unique index that is disabled. But an extract writes nothing on a primary key or unique constraint whose index is disabled,
which a build can't hold, so unless a package is a build its key constraints are no key
([decision 0120](../decisions/0120-an-extract-s-key-constraints-are-no-key.md)). An extract never holds a trigger `ON ALL SERVER`,
which belongs to the server, where a build holds one its project declares. A package is an extract when its `Origin.xml`
names the server it came from, and a build when it names none and its product is DacFx's build task. DacFx's API, which
community SDKs build with, writes the same `Origin.xml` for an extract it loads and writes again as for a model of scripts, so
its packages, like any that say neither, are read as each rule's stricter side: a build for checks, an extract for keys.

**References.** A database split across projects builds a package per project, each referring to the ones it uses. The
reader follows them, breadth first, reading each package of the same database once into the one model, which is what the
database is: the sum of its packages. It looks for each beside the package that refers to it, where a build leaves it, then
in the folders the config file's `references` names, and only last at the path recorded when the package was built, which is a
path on another machine ([decision 0040](../decisions/0040-a-dacpac-is-read-with-the-packages-of-its-database.md)). A recorded
path that names a share is never looked in: on Windows that would connect to a server the package's builder chose. A package
of another database, or `master.dacpac`, is read the same way into a model of its own, which the model holds under the name a
body writes the database by (`DatabaseModel.Databases`). A three-part name then reads a table there, handed on as this database
sees it: named with its database, with its alias types resolved there and each column's collation that database's
([decision 0042](../decisions/0042-a-table-of-another-database-is-read-as-its-package-declares-it.md)); a SQLCMD variable is
bound only through the reference that names it. A view, function or procedure of another database stays unknown, since its
body binds against its own database. The system's views, in every database, are read from `master` by their two-part names;
`master.dacpac` lists their columns without types. A reference found nowhere is one warning, and a name that binds to nothing then says
where it may be defined (`DatabaseModel.Unread`), so the cause is found once rather than chased name by name.

**What the database itself says.** A package records the database's settings: its default collation, compatibility level
and the defaults of its `SET` options. It writes each only where it differs from DacFx's own default, so an option absent is
at that default, and an extract taken at its provider's level records no level, which is then the provider's. The model keeps them
(`DatabaseSettings`), and applies two: the collation a column without `COLLATE` takes, and the compatibility level, which
decides what some functions give. Each is read alone where another setting can't be, as in a project with a property that isn't
evaluated. A folder records neither, so the config file may declare each, and a source's own wins ([decision
0200](../decisions/0200-a-folder-s-compatibility-level-is-declared-in-the-config-file.md)). The `SET` defaults are never applied: a caller's options are the caller's ([decision
0038](../decisions/0038-the-callers-session-is-declared.md)). What a project accepts that the server doesn't promise is `Assumptions`, beside `SessionOptions` ([decision
0245](../decisions/0245-a-team-can-accept-a-rare-race-by-name.md)).

**Where things are, in a package.** A package keeps no file names, so a location names the package and the object, and a
line in the object's own text: `sales.dacpac/[sales].[get_order]:3:5`
([decision 0039](../decisions/0039-a-location-in-a-dacpac-names-the-package-and-the-object.md)). An extract keeps only that
text, so a line means the same however the package was made. A table has no text, so its parts are numbered by their place
in its list.

**Deployment scripts.** A package also holds the project's pre- and post-deployment scripts (`predeploy.sql`,
`postdeploy.sql`, with the files they include by `:r` already in their text), which a deployment runs every time, before and
after it deploys the model. They define nothing the model takes, but what they change stays changed in every database
deployed: seeding a table with its checks off leaves them off, and altering a procedure leaves its `ALTER`. So both readers,
of a package and of a project (each deployment script and its includes, read apart), read them for what they change
(`DeploymentScripts`): the walk above, and every procedure, function and view one creates, alters or drops is `redefined`. One
that doesn't parse, or an include that can't be found, is a warning, and every object whose name it holds is doubted. A
project's include is read with the variables its script has set before the `:r`, as sqlcmd keeps one set for both, and a package
reads them where the build inlined it. A statement that names what it changes through a variable no `:setvar` sets (`ALTER TABLE
dbo.$(Target) NOCHECK CONSTRAINT ALL`) may change any object, since the deployment gives the value and a project's default is only
a default, so it too is a warning and every object is doubted.

**The proof.** For every fixture that builds as a project, and for WideWorldImporters, the IR and Zod inferred from the
package are byte for byte those inferred from the folder, once each of the folder's locations is rewritten as the package's
(`DacpacEquivalenceTests`). The rewriting is built from names and texts, never from the reader's own positions, which would
agree with any reader. Nothing else differs, though a package can't know how a type was written, because haruspex never
writes a type as written: a column declared `decimal` is `decimal(18,0)` in the output from either
([decision 0041](../decisions/0041-a-type-is-spelt-with-its-defaults-written-out.md)).

## A project file becomes the same model

A `.sqlproj` says which of the scripts beside it its build reads, with which settings, and what database they make. It is
MSBuild, a language with expressions, functions and imports of its own, and running MSBuild would mean the .NET SDK, code from
the project run as it is read, and DacFx to build. So `SqlProjectReader` evaluates the part a database project uses, as
MSBuild does, and reports the rest ([decision 0044](../decisions/0044-a-project-file-is-evaluated-in-part-and-the-rest-reported.md)).

`ProjectEvaluator` makes MSBuild's two passes: every property first, in document order across the project and what it
imports (the nearest `Directory.Build.props` among them), then every item with the properties' final values. That is why a
project can turn the SDK's default items off with a property set after the SDK's own item: items are evaluated last. The
SDK's and SSDT's own files aren't read: what they do that the database's build reads is built in, as their files were read to
say. For `Microsoft.Build.Sql`, that is the item `**/*.sql` less `bin` and `obj`, before the project, and after it the
`Build Remove` of `None`, the deployment scripts and (from 2.3.0) `PrePlan`. `ProjectFiles` then takes out what the build takes
out as it runs, the files a deployment script includes with `:r`, and gives each script the settings it starts with: its item's
`AnsiNulls` and `QuotedIdentifier`, or its own project's, which are also the database's options (observed). Those settings
reach the parse and the model, so a script built with `QUOTED_IDENTIFIER` off reads `"ripe"` as a string, as its package does.
`ProjectSettings` gives the database's settings, with the defaults a build writes for a property a project doesn't set.

Every value carries what wasn't evaluated in it, a `Doubt`: a property function, a property defined nowhere, a condition beyond
the ones evaluated, a `Choose`. A doubt travels with every value it touches, through properties, conditions and items, and is
reported once, where it is, only when it reaches what is read: a script, a script's settings, the database's. An item that may take a
script out of the build, or change its settings, and isn't evaluated leaves out every script it may touch: what the build reads
then isn't known, so nothing it might not read is typed. That keeps two
things true at once. Nothing read is a guess, since what a doubt reaches isn't read. And a project beside a shared
`Directory.Build.props` full of C# settings reads without a word, since none of those reach anything a database build reads.

A project is read as `Debug`, as `dotnet build` builds it, and evaluated again as `Release` to find what differs by
configuration, which is reported. Paths are matched ignoring case, as on Windows, where these projects are written and
built. Where the file system ignores case, or where a path the project writes isn't on disk in that case, the path is found
name by name in each folder's listing, so that a location is written as on disk, and the same on every machine. One read lists
each folder once (`FolderListings`), for every script, deployment include, project and configuration: listing afresh for each
script made a large project slow to read on macOS, and on Linux too when it named its folders in another case. A wildcard's folders are walked as a build walks them, following a link to a folder elsewhere, and each folder is
entered once by where it really is (`DiskPath.Real`: every link followed, each name in its case on disk), so a link back up
the tree is no loop. The real path is read from the root down, and a root is never asked for a link, which Windows can't
answer for a drive's root. A link to a folder that isn't there, which Windows lists as a folder, can't be entered, and a
build then takes the pattern for a file's name and stops; so the pattern is that item here too, and isn't found (HAR1009). The projects of the same database it refers to are read from their own files, transitively, each with its own scripts'
settings, into the one model, as a DACPAC's packages are; locations are relative to the given project's folder, so a
referenced project's script is `../press/pressing.sql:8:1`, a file a person can open.

**References.** What else a project refers to is read as a DACPAC's references are, from where its build takes each, which was
observed rather than read in documentation
([decision 0045](../decisions/0045-a-project-s-references-are-read-from-where-its-build-takes-them.md)). `ProjectReferences`
resolves each; `ProjectReading` reads them; `PackageSet` follows a package's own references for both readers, so a DACPAC is
read one way whoever refers to it.

- **What is referred to.** Another database project (`ProjectReference`), a DACPAC by its path (`ArtifactReference`, whose
  `Include` the build uses and whose `HintPath` it doesn't), or the DACPAC a NuGet package holds (`PackageReference`, in a
  `Microsoft.Build.Sql` project only: a legacy project's build makes no reference of one). A package's DACPAC is
  `tools/<name>.dacpac` in the folder the restore gave its version, as the SDK's own targets name it; a package restored without
  that file is no reference at all, since the build makes none. A version that is a range or a floating one is settled by the
  restore against a feed, which isn't read, so it is reported rather than resolved to whatever the cache holds.
- **Which database.** A reference that names a database, by `DatabaseSqlCmdVariable` or `DatabaseVariableLiteralValue`, is to
  that database, and is read into a model of its own under the name a body writes (`[$(VaultDb)]`, `almanac`), one level down,
  as from a DACPAC. A variable is taken by its name: a build binds a variable the project doesn't declare as it binds one it does, and
  records every variable's value empty, so nothing about the reference rests on a value. One that names a server too isn't read
  ([HAR1012](../diagnostics/HAR1012.md)): a body reaches it only by a four-part name, which nothing binds. A reference that
  names no database is to the project's own, and its DACPAC is read into the one model with the packages of the database it
  refers to; a reference among those to the package a project of the database builds is that project, already read from its
  scripts.
- **Visual Studio's `master.dacpac`.** SSDT's projects refer to it under `$(DacPacRootPath)`, which only a Visual Studio
  install defines. It is looked for by its file name in the config file's `references`, as any DACPAC not where its build
  takes it is, and the file found there stands for Visual Studio's: whether it is the version the path names (the `150` in
  `SqlServer\150`) isn't checked, and the IR's hash says which file was read. So is a package that isn't restored. One found nowhere is a warning saying where it was looked for
  ([HAR1003](../diagnostics/HAR1003.md)), and is recorded in the IR without a hash.

The IR's `source.references` then lists the packages a project read, with their hashes, as a DACPAC's does; a project of
another database is read from its scripts, as the project given is, and is listed nowhere, since its scripts, like the given
project's, aren't hashed.

**The proof.** `ProjectEquivalenceTests` builds nothing: the packages it compares with were built by DacFx from the same
project files ([`tests/dacpacs`](../../tests/dacpacs/README.md)), legacy ones on Linux with SSDT's own build targets. For each,
the model has exactly the package's objects and settings, and the IR and Zod are byte for byte the package's, with locations
rewritten as for a DACPAC. That covers a `Microsoft.Build.Sql` database over three projects with every kind of item, a legacy
project as Visual Studio writes it, WideWorldImporters' own project, and every fixture as a project that sets nothing. The
references are proved the same way, each other database's model and settings included: a project that refers to every kind of
thing a project can (another database's project through a variable and by name, a DACPAC of its own database and of another,
`master.dacpac` by its package) built with `Microsoft.Build.Sql` 2.3.0 and 1.0.0, and a legacy project that refers to another
database's project, two DACPACs and Visual Studio's own `master.dacpac`, each read with the stand-in for `master.dacpac`. Microsoft's own
is read, from where the test project's restore put it, by a project's package reference.

## SQLCMD variables

Every kind of source holds text that isn't yet what the server runs. `'$(Region)'` in a procedure is a hole in a template: SqlPackage
publishing a DACPAC, or sqlcmd running a script, fills it with the variable's value, as text, before SQL Server parses anything. A
DACPAC keeps the hole as written and records every variable's value empty; a project's build does the same; a folder's script may
be given any variable by sqlcmd's `-v` or the environment. Only a script that sets the variable itself, with `:setvar`, says what
fills the hole, and the reader fills it then. So a literal still holding one is read as what it is, a value only the deployment
knows: unknown, with the reason `sqlcmd-variable`, and so is everything drawn from its text, a length, a value set, a JSON
document. A name holding one, an alias `[$(Label)]`, leaves the keys it gives unknown, while a database's name, `[$(LedgerDb)]`,
is bound through the reference that names it, as above.

It is the general rule of [Abstract interpretation](04-abstract-interpretation.md) met at the input: an analysis claims only what
holds for every run, and here every run means every deployment. The value may be empty, or longer than the column it lands in,
and a value holding a quotation mark ends the string, so even the type isn't the text's (`SqlcmdVariableObservationTests`, which
deploys such text with values of each kind and holds haruspex's claims to them;
[decision 0046](../decisions/0046-a-sqlcmd-variable-in-a-body-is-unknown.md)). The form of a reference is defined once, in
`SqlcmdVariableReference`, which the reader that fills a script's own variables and the inference that leaves the rest unknown
both use.

## Where things are

Every object knows where it was read: its `SourceSpan`, the file and where the object starts and ends, captured once, when it
is read. Every location haruspex reports from inside an object (a diagnostic, an `at` in the IR) is a position in its span's
file, so a file name never travels apart from the span it belongs to. A point, such as where a column is declared, is a
`SourceLocation`.

Positions are ScriptDom's: lines and columns from 1, a tab counted as one column, and a line ended by CRLF, LF or a lone
carriage return. The `plots` fixture holds them to that: its scripts have byte order marks, one is UTF-16, and they mix CRLF,
LF and a lone CR, with tabs before objects and objects after `GO` written in each way it can be
([its README](../../tests/fixtures/plots/README.md)). `ModelLocationsTests` keeps the location of every object of every
fixture and both public corpora as a snapshot, so a change that moves one fails there, object by object.

## One order

The model keeps every collection of schema objects in *source order*: by file, in ordinal order of the relative paths, then
by where each object starts (`SourceSpan.InSourceOrder`). `DatabaseModel` sorts them itself, so the order is the model's,
whatever order a reader hands them over in, and the same folder gives the same model however its files are listed
(`ShuffledReadTests`, `DatabaseModelOrderTests`).

Source order rather than name order, because it is the order the objects are in, and it also orders the definitions of one
name, which triggers have. A reader that wants names in order, to list them in a message or a file, sorts for itself: the CLI
lists procedures by name, and when an unqualified name could mean either of two objects, the message names them by name
(`ExecTests`, `TableFunctionTests`).

## What it deliberately doesn't do

- **No order of scripts.** Nothing in a folder says which script runs first, so no change after a definition is applied.
  That is the price of reading a project as it is kept rather than a deployment as it ran.
- **No running anything.** A change made by code that would have to run, such as dynamic SQL built at run time, isn't seen,
  in a project's scripts or its deployment scripts. Dynamic SQL written as literals (`LiteralDynamicSql`) and `EXEC sp_rename`
  with literal arguments (`NameChanges`), in a body, a query file or a deployment script, are read as the statements they run;
  in a batch of the database's own scripts only what they rename or move is
  ([decision 0255](../decisions/0255-what-a-script-renames-is-doubted-not-followed.md)). Rows loaded in bulk from outside the project, by `bcp` or an
  application's bulk copy, aren't seen either.
- **One database.** `USE` isn't followed, and every object the scripts define is read into one model. A DACPAC's packages of
  the same database, and a project's projects and packages of the same database, are composed into that one model. Another
  database, a package or a project, is read into a model of its own, one level down; a database on another server isn't read.
- **No `:r`.** A sqlcmd include isn't followed, so a script that uses one fails to parse rather than being read as a different
  script from the one that runs.

## Reading further

- Yaron Minsky's talk "Effective ML", and his post "Effective ML Revisited" on the Jane Street blog (2011): the source of the
  maxim "make illegal states unrepresentable", which is the argument for sum types over a kind and nullable fields.
- Benjamin C. Pierce, *Types and Programming Languages* (MIT Press, 2002), chapter 11, on sums and variants.
- Microsoft's documentation of `sys.sql_modules`, for which objects SQL Server keeps a definition of.
