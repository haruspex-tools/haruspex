# What each statement does to what it names is a closed list

**Date:** 29 Dec 2026

**Decision.** `WrittenNames.In` reads every name that a piece of SQL writes of an object, a type, a sequence, an XML schema collection, an assembly, a trigger, a
temporary table or a cursor, with what is done to it and what it means. `StatementAccess` lists each of ScriptDom's kinds of statement and table source, and says what
it does to what it names or why it names nothing. Whatever is in neither a rule nor the list is said, as an `UnfollowedUse` with its reason, and never dropped.

**Context.** A graph of a project's objects answers "what depends on this table?", and a missing edge with nothing said is a false all-clear. The readers there were
can't build one. `Binder` stops at the first thing it can't model, and `DefinitionReads` at the first name it can't prove, which is right for a type and wrong for a list
of all that a body touches.

**Three nets** catch what is forgotten:

1. A statement or source with no row gives `UnfollowedReason.StatementNotHandled`.
2. ScriptDom keeps most names in `SchemaObjectName` or `MultiPartIdentifier`. The visitor meets each of those wherever it is, and one that no rule took gives `UnfollowedReason.NameNotHandled`.
   ScriptDom's visitor passes over a few parts of a statement, such as the predicates of a security policy, so one test holds the list of those
   parts, and another fails on any other part of an example that isn't met.
3. Other names are in plain identifiers and strings, where a name can't be told from a column or a password. `tests/coverage/names.txt` lists each such property with who
   reads it or why it names no object, and a test fails when ScriptDom has one that isn't there. `NamingFunctions` does the same for functions that take a name in a string.

**What a name means.** Each object that a name may mean is given, and whether it surely is that one.

- *Whose schema.* A name without a schema is looked for in the module's schema and then `dbo` in a query and a write. In any other statement it is looked for in the caller's,
  which the source doesn't say, so each object of the name is possible (observed: `A_name_a_body_makes_or_drops_without_a_schema_is_the_callers`,
  `A_table_another_statement_of_a_body_names_without_a_schema_is_the_callers`).
- *Names that change.* Where a statement moves or renames an object, or makes a synonym, to the name that is written, the object it was is possible too, however many statements that takes.
- *Another database.* The source doesn't say what its own database is called, so a name in a database the project doesn't declare may be one of this one's.
- *`inserted` and `deleted`* are the changed rows only in a DML trigger's own text. Elsewhere they are names like any other.
- *A temporary table or a cursor* is the body's own only while it surely is there. A procedure that is called, a trigger that a write fires or a rollback can take a temporary
  table away, and the name is then the caller's. `OwnNames` lists the statements that may stand between, and any other ends what was made before it.
- *A procedure named `sp_` or `xp_`* may be the server's own. Where the project has one of the name, both are kept: the object, as possible, and `SystemProcedure`.
- *A write through a CTE or a derived table* changes a table under it. Each is possible where there are several.

**Alternatives.**

- *Find names wherever they are, with no list of statements.* It can't tell a read from a write, and a new statement would be read as nothing.
- *Leave out what isn't sure.* A tool can always drop what is marked possible, and can't ask about what it was never told.
- *Show the text that isn't followed.* It may hold a password ([0267](0267-a-message-shows-no-string-the-sql-holds.md)), so only a kind of statement or a function's name is shown.

**In the code:** `WrittenNames`, `WrittenNamesFinder`, `StatementAccess`, `NameResolver`, `OwnNames`, `NamingFunctions` and `ScopedFinder`, which `DefinitionReads` shares; tests in
`WrittenNamesTests`, `StatementAccessTests` and `NamePropertiesTests`.
