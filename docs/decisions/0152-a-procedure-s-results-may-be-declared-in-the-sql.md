# A procedure's results may be declared in the SQL

**Date:** 29 Nov 2026.

**Decision.** The extended property `haruspex.results` on a procedure names a file holding the procedure's declared results: a
path relative to the config file's folder, with a JSON Pointer after `#` allowed, as `haruspex.jsonSchema` names a schema
([decision 0141](0141-a-column-s-json-schema-may-be-named-in-the-sql.md)). The file, or the value the pointer names in it, holds
what a `procedures` entry declares ([decision 0013](0013-results-that-cannot-be-inferred-are-declared.md)): `results` (`"none"`,
one result or an array) and the required `why`, with `$schema` allowed for an editor. A schema in it is inline or a file relative to
it. It is read from scripts and from a package alike, by the reader that reads `haruspex.jsonSchema`.

- **One declaration, one set of rules.** The file is read by the config reader's own code for `results`, and the declaration joins
  the config file's `procedures` as a declared entry before anything is inferred. So every rule holds of it by the same code: any
  procedure can be declared; a declaration haruspex can infer is an error when it disagrees and a warning when it agrees
  (`ResultsComparison`), reported in the file; a call contributes it to the caller, whose IR lists a `results` claim with `via`;
  `INSERT … EXEC` staging is unchanged; and `paths` in the config file for the procedure is HAR3014.
- **Both declared.** A config file's entry with `name` or `sets` and no `results` names the procedure and its sets, and the SQL
  declares the results: the common case, since naming is one application's and the results are the database's. An entry with
  `results` must say the same as the file: the same result sets and types once translated, and the same `why`. Otherwise the run
  stops with HAR4114, whose meaning now covers results as well as schemas, and neither is taken. `name`, `sets` and `paths` in
  the file are an error naming the config file as their place.
- **What can't be read is HAR4115**: a value that isn't literal text, a property set twice, updated or dropped, one on a
  procedure the source doesn't define, one on anything but a procedure itself, and one on a numbered procedure's group. The server
  takes it on the group (`dir.numbered`) and on no one number of it, and a source that defines only `;1` reads it as that procedure,
  so the property can't say which number's results it declares; the model marks a numbered definition, and one with another number beside it (`Procedure.Numbered`, [decision 0213](0213-only-number-1-of-a-numbered-procedure-is-read.md)). A
  file that can't be read is HAR3001, a pointer to nothing HAR3113, an empty path HAR4115, and a URL HAR3112, as for a schema the
  SQL names.
- **No warning that nothing uses it.** The config file's declaration that no selected procedure uses is HAR4203, since the
  application wrote it and can remove it. The SQL's isn't: a database declares its procedures for every application that reads
  it, and one that calls none of them has nothing to remove, so the warning would say so on every run, for each one.
- **Where it came from is said.** A problem with the declaration as a whole (HAR4201, HAR4202) is reported at the
  property, in its script or package, and names it and its file (`the results declared in the SQL (dir.apply_changes's
  haruspex.results, in schemas/apply-changes.results.json)`); one inside the file is reported in the file. The IR doesn't record
  whether a declaration is the config file's or the SQL's, so the texts made from it say neither: a value or a result declared
  to be null or absent is so "as its declaration says", where they said "as the config file declares".
- **No IR change.** Declared results reach the IR only as what they declare: the procedure's results and their types, and the
  `results` override with its `why` on the procedure and every caller. `check` compares the claims, which the types are, and not
  the overrides, whose effect is in the types ([decision 0050](0050-check-compares-claims-not-files.md)). So a change to the file
  or the property that changes what is declared, the property removed or added included, is a change it reports, and one that
  changes nothing declared (a blank, the order of keys) changes nothing. A change to the words of `why` alone changes no claim, so
  `check` reports none as one; where the JSON Schema document is written, whose notes give each claim's `why`, it reports the
  document as differing (HAR6015), as for a change of the config file's `why`. The config file's `results` has always been
  recorded and checked so, and the property follows decision 0050 as it does. A column's JSON is recorded with its files' hashes because
  it is a fact of the column, which can change what a selected object may return without that showing in any one object's
  types; declared results are themselves the types of the procedure and of each caller.

Observed on SQL Server 2025 RTM-CU10 (`ClrResultsObservationTests`): the server takes the property on a CLR procedure, on a
numbered procedure's group and on a function, refuses it on one number of a numbered procedure (15135), refuses a second add of a name that differs only in case in a database that
ignores case (15233), and refuses a value of more than 7,500 bytes (15097). In a database that compares names by case the server
takes both `haruspex.results` and `HARUSPEX.RESULTS` on one procedure; haruspex takes the name ignoring case wherever it is, so
the two are a property set twice, HAR4115, rather than one read and one passed over.

**Context.** A procedure whose results haruspex can't infer (a CLR procedure, dynamic SQL, an encrypted module, one in another
database) could be declared only in `haruspex.json`. On premises, the IO of a database often lives in CLR procedures it owns, and
every application that calls them had to declare them again. A team could put a column's, a parameter's and a CLR function's
JSON in the SQL, where it travels with the scripts and the DACPAC, but not a procedure's results.

**Alternatives.**
- *The JSON in the property's value.* A value holds 7,500 bytes at most (15097), a declaration can be longer, and JSON inside a T-SQL string
  is hard to keep; a file can be edited and checked as JSON, and the IR's types say what it declared.
- *The config file wins where both declare*, or the SQL does. A silent choice keeps one declaration and ignores the other, which may
  be the one the callers follow, as decision 0141 found for schemas.
- *Compare two declarations as `ResultsComparison` compares one with inference.* It leaves out value sets and lengths, which a
  declaration does give and the generated code checks, so two that it calls the same could type a value differently.
- *Read `name` and `sets` from the file too.* They are the application's words for the procedure, and two applications may choose
  differently; the database says what it returns.
- *Record the file and its hash in the IR*, as a column's schema is. It would need a new IR version for something the IR already
  holds: a column's schema can change what a selected object returns without showing it, but declared results are themselves what
  each selected object and caller returns.
- *A warning on a function, as `haruspex.jsonSchema` gives on an object.* That annotation may be meant for a column or a parameter
  beside it; `haruspex.results` means only a procedure's results, so one anywhere else is a mistake to say.

**Reason.** The declaration is the same claim as a `procedures` entry, made where the database is kept. Reading it into the same
entry keeps every rule about declared results in one place, and refusing a disagreement keeps the claim one the team made once.

**What it costs.** A team that declares a procedure in both places must keep the two the same. Generating needs the file at the
path the database names, relative to each application's config file.

**In the code:** `ResultsAnnotations`, `ConfigReader.ReadResults`, `DeclaredResultsOverride.DeclaredAt` and `DeclaredResultsOverride.DeclaredBy` in the
config layer; `Procedure.Numbered` in the model; `IrReasons` and `IrResultText` for the texts; `SqlProject.Infer`; `ResultsAnnotationTests` and `ClrResultsObservationTests`.
