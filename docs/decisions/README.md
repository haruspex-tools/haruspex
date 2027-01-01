# Decisions

The decisions haruspex's design rests on, one short record each: when it was made, what was decided, the context, the
alternatives, and why they lost. The code and the guide link here rather than repeat the argument. A record describes the
decision as it stands; when one is reversed, the record says so and links its successor, and is not deleted. A number is
set aside when work that may need a record starts, so a number whose work needed none is never used: the log has gaps, and
no record was deleted to make them.

| Record | Date | Decision |
|---|---|---|
| [0001](0001-infer-from-source-never-a-live-database.md) | 7 Nov 2026 | Infer from the source, never from a live database |
| [0002](0002-unknown-with-a-reason-never-a-guess.md) | 7 Nov 2026 | Never claim more than the engine guarantees: unknown, with a reason, never a guess |
| [0003](0003-an-ir-of-its-own.md) | 7 Nov 2026 | An intermediate representation of its own, not JSON Schema |
| [0004](0004-scriptdom-is-the-only-sql-dependency.md) | 9 Nov 2026 | ScriptDom is the only SQL dependency; no DacFx |
| [0005](0005-claim-everything-the-engine-guarantees.md) | 9 Nov 2026 | Claim everything the engine guarantees |
| [0006](0006-layers-with-one-way-dependencies.md) | 9 Nov 2026 | Layers, with dependencies one way and checked by a test |
| [0007](0007-every-engine-rule-is-observed.md) | 9 Nov 2026 | Every rule about the engine is observed on a real server |
| [0008](0008-objects-strip-unknown-keys-by-default.md) | 9 Nov 2026 | Objects strip unknown keys by default; strict is a setting |
| [0009](0009-parameters-are-strict.md) | 9 Nov 2026 | Parameter objects are strict |
| [0010](0010-procedures-are-selected-per-schema.md) | 9 Nov 2026 | Procedures are selected per schema |
| [0011](0011-generated-names-leave-the-schema-out.md) | 9 Nov 2026 | Generated names leave the schema out, and a clash is an error |
| [0012](0012-recursion-is-solved-as-a-fixed-point.md) | 9 Nov 2026 | Recursion is solved as a fixed point |
| [0013](0013-results-that-cannot-be-inferred-are-declared.md) | 9 Nov 2026 | Results that cannot be inferred are declared, and still checked |
| [0014](0014-count-is-nullable.md) | 10 Nov 2026 | `COUNT` is nullable |
| [0015](0015-fetch-without-into-is-unknown.md) | 10 Nov 2026 | `FETCH` without `INTO` is unknown |
| [0016](0016-visible-read-uncommitted-drops-key-claims.md) | 10 Nov 2026 | Visible read uncommitted drops key claims; the caller's isolation is assumed |
| [0017](0017-stored-json-is-typed-only-by-declaration.md) | 11 Nov 2026 | JSON stored in a column is typed only by declaration |
| [0018](0018-snapshots-without-a-snapshot-library.md) | 9 Nov 2026 | Snapshots without a snapshot library |
| [0019](0019-the-guide-is-held-to-the-code-by-tests.md) | 11 Nov 2026 | The guide is held to the code by tests |
| [0020](0020-public-figures-come-from-public-corpora.md) | 11 Nov 2026 | Public figures come only from public corpora, written by a test |
| [0021](0021-fixtures-are-found-never-listed.md) | 11 Nov 2026 | Fixtures are found by listing their folder, never named in a list |
| [0022](0022-values-compare-by-structure.md) | 12 Nov 2026 | Values compare by structure, never by their rendered text |
| [0023](0023-the-ir-schema-is-generated-from-the-model.md) | 12 Nov 2026 | The IR's JSON Schema is generated from the model |
| [0024](0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md) | 12 Nov 2026 | An IR reader reads only versions whose documents mean what its own do |
| [0025](0025-null-reasons-in-neutral-terms.md) | 12 Nov 2026 | Reasons to be null are named for the reason, not the SQL |
| [0026](0026-the-emitter-plans-lowers-and-prints.md) | 12 Nov 2026 | The emitter plans, lowers and prints, and walks over types go through one graph |
| [0027](0027-one-lattice-per-fact.md) | 12 Nov 2026 | One lattice per fact, facts dropped to their top by default, and the type rule named apart from the join |
| [0028](0028-one-fixed-point-and-one-environment-of-facts.md) | 12 Nov 2026 | One fixed-point iteration with one cap, and one immutable environment of what conditions prove |
| [0029](0029-built-in-types-are-one-catalogue-observed-row-by-row.md) | 12 Nov 2026 | Built-in types and conversions are one catalogue of data, observed row by row |
| [0030](0030-built-in-functions-are-entries-with-stable-codes-typed-through-one-table.md) | 13 Nov 2026 | Built-in functions are entries with stable codes, typed through one table |
| [0031](0031-the-model-is-closed-hierarchies-of-records.md) | 13 Nov 2026 | The model is closed hierarchies of records, read from ScriptDom in one place, in source order |
| [0032](0032-a-switch-over-a-closed-hierarchy-is-exhaustive.md) | 13 Nov 2026 | A switch over a closed hierarchy is exhaustive, and the build checks it |
| [0033](0033-binding-is-on-demand-and-kept-for-each-set-of-names.md) | 13 Nov 2026 | Binding is on demand, and kept for each set of names |
| [0034](0034-collections-that-compare-by-value-are-a-layer-of-their-own.md) | 13 Nov 2026 | Collections that compare by value are a layer of their own |
| [0035](0035-the-typer-apart-from-the-walker.md) | 13 Nov 2026 | The typer apart from the walker: expressions as a function of their scope, statements as the flow |
| [0036](0036-diagnostics-have-stable-codes.md) | 13 Nov 2026 | Diagnostics have stable codes, one type and one written form |
| [0037](0037-steps-return-outcomes.md) | 13 Nov 2026 | Steps return outcomes; exceptions are for faults |
| [0038](0038-the-callers-session-is-declared.md) | 14 Nov 2026 | The callers' session options are declared, and not known by default |
| [0039](0039-a-location-in-a-dacpac-names-the-package-and-the-object.md) | 14 Nov 2026 | A location in a DACPAC names the package and the object |
| [0040](0040-a-dacpac-is-read-with-the-packages-of-its-database.md) | 14 Nov 2026 | A DACPAC is read with the packages of its database, found beside it first |
| [0041](0041-a-type-is-spelt-with-its-defaults-written-out.md) | 14 Nov 2026 | A type is spelt with its defaults written out |
| [0042](0042-a-table-of-another-database-is-read-as-its-package-declares-it.md) | 14 Nov 2026 | A table of another database is read as its package declares it |
| [0043](0043-a-value-set-is-canonical-by-a-fold-observed-from-the-server.md) | 14 Nov 2026 | A value set is canonical by a fold observed from the server |
| [0044](0044-a-project-file-is-evaluated-in-part-and-the-rest-reported.md) | 15 Nov 2026 | A project file is evaluated in part, and the rest reported |
| [0045](0045-a-project-s-references-are-read-from-where-its-build-takes-them.md) | 15 Nov 2026 | A project's references are read from where its build takes them |
| [0046](0046-a-sqlcmd-variable-in-a-body-is-unknown.md) | 15 Nov 2026 | A SQLCMD variable in a body is unknown |
| [0047](0047-a-star-is-bound-against-the-tables-the-project-defines.md) | 15 Nov 2026 | A star is bound against the tables the project defines |
| [0048](0048-an-absent-json-result-reads-as-null.md) | 16 Nov 2026 | An absent JSON result reads as null, as the mssql driver hands it over |
| [0050](0050-check-compares-claims-not-files.md) | 16 Nov 2026 | `check` compares claims, not files, and fails when there is nothing to compare |
| [0051](0051-one-json-schema-document-per-module-every-value-as-json.md) | 16 Nov 2026 | One JSON Schema document per module, every value as JSON writes it |
| [0052](0052-a-decimal-s-places-are-a-note-not-multiple-of.md) | 16 Nov 2026 | A decimal's places are a note in JSON Schema, not `multipleOf` |
| [0053](0053-a-guard-narrows-the-state-and-a-select-that-may-assign-nothing-is-kept-for-one.md) | 16 Nov 2026 | A guard narrows the state, and a SELECT that may assign nothing is kept for one |
| [0054](0054-a-parameter-is-checked-against-its-declared-type.md) | 16 Nov 2026 | A parameter is checked against its declared type |
| [0055](0055-dates-and-times-are-sent-as-iso-8601-strings.md) | 16 Nov 2026 | Dates and times are sent as ISO 8601 strings |
| [0056](0056-a-function-throws-three-kinds-of-failure.md) | 16 Nov 2026 | A function throws three kinds of failure |
| [0057](0057-parameter-keys-are-their-declared-names.md) | 16 Nov 2026 | Parameter keys are their declared names |
| [0058](0058-the-functions-are-a-file-of-their-own-named-for-their-driver.md) | 16 Nov 2026 | The functions are a file of their own, named for their driver |
| [0059](0059-a-query-file-s-parameters-are-typed-from-their-uses.md) | 16 Nov 2026 | A query file's parameters are typed from their uses |
| [0060](0060-a-call-returns-its-one-result-itself.md) | 16 Nov 2026 | A call returns its one result itself |
| [0061](0061-the-npm-packages-are-haruspex-and-a-scope-per-platform.md) | 17 Nov 2026 | The npm packages are `haruspex` and a scope per platform |
| [0062](0062-generated-files-pass-typescript-eslint-s-strict-rules-with-no-disable-header.md) | 17 Nov 2026 | Generated files pass typescript-eslint's strict rules, with no disable header |
| [0063](0063-a-function-ignores-result-sets-after-those-it-knows.md) | 17 Nov 2026 | A function ignores result sets after those it knows, and refuses them under strict objects |
| [0064](0064-the-command-line-s-output-is-designed.md) | 17 Nov 2026 | The command line's output is designed for a command run many times a day |
| [0065](0065-a-warning-is-acknowledged-by-its-code-and-subject.md) | 17 Nov 2026 | A warning is acknowledged by its code and subject; a missing `master.dacpac` stays a warning |
| [0066](0066-a-mapper-accounts-for-every-key-of-a-generated-row.md) | 17 Nov 2026 | A mapper accounts for every key of a generated row, with a helper asked for by name |
| [0067](0067-a-function-a-compatibility-level-lacks-is-unknown-only-at-a-level-known-to-lack-it.md) | 17 Nov 2026 | A function a compatibility level lacks is unknown only at a level known to lack it |
| [0068](0068-a-baseline-fits-when-the-running-application-accepts-every-value.md) | 18 Nov 2026 | A baseline fits when the running application accepts every value the database can give it |
| [0069](0069-check-with-a-baseline-judges-the-deploy-window.md) | 18 Nov 2026 | `check` with a baseline judges the deploy window, beside the comparison with the output folder |
| [0070](0070-a-procedure-s-result-sets-are-named-all-or-none.md) | 18 Nov 2026 | A procedure's result sets are named all or none |
| [0071](0071-a-shared-shape-is-named-by-declaration-or-by-its-structure.md) | 18 Nov 2026 | A shared shape is named by declaration or by its structure |
| [0072](0072-a-document-written-with-a-baseline-is-the-combined-one-and-says-so.md) | 18 Nov 2026 | A document written with a baseline is the combined one, and says so |
| [0073](0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md) | 18 Nov 2026 | `generate` with a baseline writes types that hold against both databases |
| [0074](0074-a-config-may-split-its-output-into-modules.md) | 18 Nov 2026 | A config may split its output into modules |
| [0075](0075-what-several-modules-share-is-written-once-in-a-shared-file.md) | 18 Nov 2026 | What several modules share is written once in a shared file |
| [0076](0076-a-table-valued-parameter-is-an-array-of-strict-rows-of-its-type.md) | 19 Nov 2026 | A table-valued parameter is an array of strict rows of its type |
| [0077](0077-the-ir-carries-a-table-type-s-definition.md) | 19 Nov 2026 | The IR carries a table type's definition |
| [0078](0078-the-ir-says-where-each-field-came-from.md) | 19 Nov 2026 | The IR says where each field came from |
| [0079](0079-a-surprise-is-explained-where-it-is-written.md) | 19 Nov 2026 | A surprise is explained where it is written |
| [0080](0080-the-last-definition-in-a-script-stands.md) | 19 Nov 2026 | The last definition of a procedure, function or view in a script stands; across scripts, a second is a doubt |
| [0081](0081-binary-values-are-a-kind-of-their-own-counted-in-bytes.md) | 19 Nov 2026 | Binary values are a kind of their own, counted in bytes |
| [0082](0082-a-binary-value-is-a-buffer-in-a-rowset-and-base64-in-json.md) | 19 Nov 2026 | A binary value is a `Buffer` in a rowset and base64 in JSON |
| [0083](0083-a-body-s-own-table-has-the-keys-sql-server-enforces-at-each-statement.md) | 20 Nov 2026 | A body's own table has the keys SQL Server enforces on it at each statement |
| [0084](0084-json-assembled-as-text-is-typed-where-each-element-is-one-json-value.md) | 20 Nov 2026 | JSON assembled as text is typed where each element is one JSON value |
| [0085](0085-json-built-as-text-is-a-note-wherever-it-is-written.md) | 20 Nov 2026 | JSON built as text is a note wherever it is written |
| [0086](0086-a-json-object-assembled-as-text-is-typed-where-each-key-is-written-once-in-a-literal.md) | 20 Nov 2026 | A JSON object assembled as text is typed where each key is written once in a literal |
| [0087](0087-keys-built-from-data-make-an-object-whose-keys-are-data.md) | 20 Nov 2026 | Keys built from data make an object whose keys are data |
| [0088](0088-a-type-that-depends-on-folding-is-typed-where-the-server-never-folds.md) | 21 Nov 2026 | A type that depends on folding is typed where the server never folds |
| [0091](0091-generate-removes-only-the-files-its-list-names.md) | 21 Nov 2026 | `generate` removes only the files its list names |
| [0092](0092-a-key-named-proto-is-refused-by-the-typescript-emitters.md) | 21 Nov 2026 | A key named `__proto__` is refused by the TypeScript emitters |
| [0093](0093-a-column-s-json-is-part-of-its-type-completed-by-the-config.md) | 21 Nov 2026 | A column's JSON is part of its type, completed by the config |
| [0094](0094-any-json-is-a-type-of-its-own.md) | 21 Nov 2026 | Any JSON is a type of its own |
| [0095](0095-a-length-is-the-server-s-and-a-target-claims-the-fewest-code-points-it-can-hold.md) | 21 Nov 2026 | A length is the server's, and a target claims the fewest code points it can hold |
| [0097](0097-a-path-into-json-of-known-shape-is-walked-step-by-step.md) | 22 Nov 2026 | A path into JSON of known shape is walked step by step |
| [0107](0107-names-that-differ-only-in-case-are-unknown.md) | 22 Nov 2026 | Names that differ only in case are unknown |
| [0112](0112-a-script-is-parsed-as-the-server-parses-each-batch.md) | 23 Nov 2026 | A script is parsed as the server parses each batch, and its synonyms are played in order |
| [0113](0113-a-clause-no-rule-reads-makes-the-call-unknown.md) | 23 Nov 2026 | A clause no rule reads makes the call unknown |
| [0117](0117-an-ir-document-names-the-build-that-made-its-claims.md) | 23 Nov 2026 | An IR document names the build that made its claims |
| [0118](0118-a-masked-column-claims-only-its-type-nullability-and-greatest-length.md) | 24 Nov 2026 | A masked column claims only its type, nullability and greatest length |
| [0119](0119-names-that-differ-only-in-case-are-an-error.md) | 24 Nov 2026 | Names that differ only in case are an error |
| [0120](0120-an-extract-s-key-constraints-are-no-key.md) | 24 Nov 2026 | An extract's key constraints are no key |
| [0121](0121-every-address-haruspex-writes-is-served-from-haruspex-tools.md) | 24 Nov 2026 | Every address haruspex writes is served from haruspex.tools |
| [0122](0122-the-ir-records-the-packages-declared-builds.md) | 25 Nov 2026 | The IR records the packages declared builds |
| [0127](0127-a-source-may-be-several-folders.md) | 26 Nov 2026 | A source may be several folders |
| [0128](0128-a-column-s-description-reaches-the-fields-that-are-that-column.md) | 26 Nov 2026 | A column's description reaches the fields that are that column |
| [0133](0133-an-xml-value-is-a-kind-of-its-own-a-branded-string.md) | 26 Nov 2026 | An `xml` value is a kind of its own, a branded string |
| [0135](0135-a-full-text-search-s-key-is-its-key-column-s-type-and-its-rank-is-nullable.md) | 26 Nov 2026 | A full-text search's key is its key column's type, and its rank is nullable |
| [0137](0137-xml-s-nodes-query-for-xml-and-openxml-are-typed-as-the-server-gives-them.md) | 26 Nov 2026 | XML's `nodes()`, `query()`, `FOR XML` subqueries and `OPENXML` are typed as the server gives them |
| [0139](0139-xml-is-typed-from-its-schema-collection-where-the-schema-proves-it.md) | 26 Nov 2026 | XML is typed from its schema collection where the schema proves it |
| [0140](0140-a-rest-response-is-typed-from-a-schema-declared-for-its-endpoint.md) | 27 Nov 2026 | A REST response is typed from a schema declared for its endpoint |
| [0141](0141-a-column-s-json-schema-may-be-named-in-the-sql.md) | 27 Nov 2026 | A column's JSON Schema may be named in the SQL |
| [0142](0142-a-call-s-declared-result-sets-are-its-type.md) | 27 Nov 2026 | A call's declared result sets are its type |
| [0143](0143-a-parameter-s-json-may-be-declared.md) | 27 Nov 2026 | A parameter's JSON may be declared |
| [0144](0144-for-json-auto-is-typed-from-observed-nesting.md) | 27 Nov 2026 | FOR JSON AUTO is typed from observed nesting |
| [0145](0145-varchar-json-is-read-through-its-code-page.md) | 28 Nov 2026 | JSON in `varchar` text is read through its code page |
| [0146](0146-a-session-value-is-nullable-unless-it-is-never-null-in-any-state.md) | 19 Nov 2026 | A session value is nullable unless it is never NULL in any state |
| [0147](0147-a-key-a-writer-may-escape-may-be-missing-from-a-path.md) | 28 Nov 2026 | A key a writer may escape may be missing from a path |
| [0148](0148-a-clr-function-is-typed-from-its-declaration.md) | 28 Nov 2026 | A CLR function is typed from its declaration |
| [0150](0150-a-value-the-server-may-compute-again-is-proved-by-no-filter.md) | 28 Nov 2026 | A value the server may compute again is proved by no filter |
| [0151](0151-json-a-clr-function-returns-may-be-declared.md) | 29 Nov 2026 | JSON a CLR function returns may be declared |
| [0152](0152-a-procedure-s-results-may-be-declared-in-the-sql.md) | 29 Nov 2026 | A procedure's results may be declared in the SQL |
| [0153](0153-a-filter-proves-the-values-it-compares-a-column-with.md) | 29 Nov 2026 | A filter proves the values it compares a column with |
| [0154](0154-pivot-and-unpivot-are-relations-over-their-input.md) | 29 Nov 2026 | PIVOT and UNPIVOT are relations over their input |
| [0155](0155-a-declared-table-holds-what-its-writes-stored.md) | 29 Nov 2026 | A declared table holds what its writes stored |
| [0156](0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md) | 29 Nov 2026 | A REST response may be typed from the service's OpenAPI document |
| [0157](0157-a-function-claims-what-holds-wherever-its-value-is-read.md) | 30 Nov 2026 | A function claims what holds wherever its value is read |
| [0158](0158-a-parameter-a-guard-refuses-null-is-required.md) | 30 Nov 2026 | A parameter a guard refuses NULL is required |
| [0159](0159-an-unnamed-column-is-typed-in-its-place.md) | 30 Nov 2026 | An unnamed column is typed in its place |
| [0160](0160-json-a-function-writes-is-typed-where-its-input-s-shape-is-known.md) | 1 Dec 2026 | JSON a function writes is typed where its input's shape is known |
| [0161](0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md) | 1 Dec 2026 | A parameter whose NULL default a guard refuses is required, and a condition that can't raise fails no call |
| [0162](0162-the-ir-is-reset-at-0-46-and-read-alone.md) | 1 Dec 2026 | The IR is reset at 0.46 and read alone |
| [0163](0163-what-no-release-has-carried-changes-without-compatibility.md) | 2 Dec 2026 | What no release has carried changes without compatibility: `jsonSchema`, and a code removed |
| [0164](0164-every-file-haruspex-writes-is-checked-against-its-schema.md) | 2 Dec 2026 | Every file haruspex writes is checked against its schema before it is written, with Corvus.Text.Json's validator |
| [0165](0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md) | 2 Dec 2026 | Types that hold only what a schema allows are written by hand, not generated; the list of files is the first |
| [0166](0166-a-side-may-say-optional.md) | 3 Dec 2026 | A side may say optional, IR 0.47, labelled by content |
| [0167](0167-a-union-s-variants-pair-one-to-one.md) | 3 Dec 2026 | A union's variants pair one to one |
| [0168](0168-from-1-0-a-minor-version-of-the-ir-only-adds.md) | 4 Dec 2026 | From 1.0 a minor version of the IR only adds |
| [0169](0169-a-major-version-is-for-haruspex-s-own-choices-and-a-minor-one-for-the-claims.md) | 4 Dec 2026 | A major version is for haruspex's own choices, and a minor one for the claims |
| [0170](0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md) | 4 Dec 2026 | The IR carries an xml schema collection's and a CLR type's definition |
| [0171](0171-a-name-is-deprecated-before-it-is-removed.md) | 4 Dec 2026 | A name is deprecated before it is removed |
| [0172](0172-a-coverage-bar-that-can-t-fall-unnoticed.md) | 4 Dec 2026 | A coverage bar that can't fall unnoticed |
| [0173](0173-a-session-or-server-value-is-typed-as-observed-in-every-state-a-client-can-make.md) | 5 Dec 2026 | A session or server value is typed as observed in every state a client can make |
| [0174](0174-a-catalogue-lookup-is-nullable-whatever-the-project-defines.md) | 5 Dec 2026 | A catalogue lookup is nullable whatever the project defines |
| [0177](0177-a-release-is-built-and-published-by-one-workflow-from-a-tag.md) | 6 Dec 2026 | A release is built and published by one workflow, from a tag on main |
| [0179](0179-a-case-over-json-is-typed-where-it-nests-as-one-thing-in-that-place.md) | 6 Dec 2026 | A CASE over JSON is typed where it nests as one thing in that place |
| [0180](0180-a-write-through-a-join-is-typed-from-the-one-table-its-columns-name.md) | 6 Dec 2026 | A write through a join is typed from the one table its columns name |
| [0181](0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md) | 7 Dec 2026 | A parameter's JSON is inferred from what the procedure reads |
| [0182](0182-a-case-or-coalesce-the-server-folds-is-typed-as-the-result-it-folds-to.md) | 7 Dec 2026 | A CASE or COALESCE the server folds is typed as the result it folds to |
| [0183](0183-a-declared-parameter-the-procedure-refuses-is-warned-of.md) | 8 Dec 2026 | A declared parameter the procedure refuses is warned of |
| [0184](0184-a-vector-is-json-text-holding-its-dimensions-reals.md) | 8 Dec 2026 | A `vector` is JSON text holding its dimensions' reals, and `AI_GENERATE_CHUNKS`' columns are never NULL |
| [0185](0185-a-baseline-s-json-content-is-judged-by-a-witness.md) | 8 Dec 2026 | A baseline's JSON content is judged by a witness |
| [0186](0186-a-graph-id-is-json-text-holding-its-object.md) | 9 Dec 2026 | A graph id is JSON text holding its object, and unknown in `json_object` and `json_array` |
| [0188](0188-a-vector-parameter-takes-an-array-of-its-dimensions-reals.md) | 9 Dec 2026 | A `vector` parameter takes an array of its dimensions' reals, sent as JSON text |
| [0189](0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md) | 9 Dec 2026 | A declared parameter's bounds are checked before it is sent |
| [0190](0190-a-declared-integer-is-checked-whole-before-it-is-sent.md) | 9 Dec 2026 | A declared integer is checked whole before it is sent |
| [0191](0191-a-shortest-path-s-aggregate-is-the-ordinary-aggregate-over-at-least-one-step.md) | 9 Dec 2026 | A `SHORTEST_PATH` aggregate is the ordinary aggregate over at least one step |
| [0192](0192-a-declared-number-a-read-changes-is-warned-of.md) | 10 Dec 2026 | A declared number a read changes is warned of |
| [0193](0193-a-key-a-call-may-not-be-able-to-use-is-a-null-reason-of-its-own.md) | 10 Dec 2026 | A key a call may not be able to use is a null reason of its own |
| [0194](0194-a-declared-step-is-checked-before-it-is-sent.md) | 10 Dec 2026 | A declared step is checked before it is sent |
| [0195](0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md) | 10 Dec 2026 | A `json` parameter's numbers are checked as the `json` type keeps them |
| [0196](0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md) | 10 Dec 2026 | A table type's `json` or `vector` column is JSON text, as its parameter is |
| [0197](0197-a-valibot-module-beside-the-zod-one.md) | 11 Dec 2026 | A Valibot module beside the Zod one |
| [0198](0198-nchar-s-type-is-the-database-collation-s.md) | 11 Dec 2026 | `NCHAR`'s type is the database collation's |
| [0200](0200-a-folder-s-compatibility-level-is-declared-in-the-config-file.md) | 12 Dec 2026 | A folder's compatibility level is declared in the config file |
| [0201](0201-a-level-not-known-gives-no-claim-that-is-wrong-at-a-supported-one.md) | 12 Dec 2026 | A level that isn't known gives no claim that is wrong at a supported one |
| [0202](0202-a-decimal-sent-is-held-to-its-places-exactly.md) | 12 Dec 2026 | A decimal sent is held to its places exactly |
| [0203](0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md) | 13 Dec 2026 | A `json` value's text is checked for what the server was seen to refuse |
| [0204](0204-a-number-sent-to-a-decimal-is-its-shortest-text.md) | 13 Dec 2026 | A number sent to a decimal is its shortest text |
| [0205](0205-plain-types-for-teams-that-validate-elsewhere.md) | 13 Dec 2026 | Plain types for teams that validate elsewhere |
| [0206](0206-a-backend-in-any-language-reads-the-ir-through-a-package.md) | 13 Dec 2026 | A backend outside haruspex reads the IR through a package |
| [0207](0207-a-date-or-time-output-parameter-is-bound-as-its-own-type.md) | 13 Dec 2026 | A date or time OUTPUT parameter is bound as its own type |
| [0208](0208-an-output-parameter-that-can-t-be-received-is-left-out-where-it-has-a-default.md) | 14 Dec 2026 | An OUTPUT parameter that can't be received is left out where it has a default |
| [0210](0210-json-a-function-writes-is-checked-for-the-json-type-s-limits.md) | 14 Dec 2026 | JSON a function writes is checked for the `json` type's limits |
| [0212](0212-a-backend-is-held-to-recorded-rows.md) | 14 Dec 2026 | A backend is held to rows recorded from SQL Server |
| [0213](0213-only-number-1-of-a-numbered-procedure-is-read.md) | 14 Dec 2026 | Only number 1 of a numbered procedure is read |
| [0214](0214-a-json-number-is-judged-by-what-the-type-keeps-of-it.md) | 14 Dec 2026 | A JSON number is judged by what the `json` type keeps of it |
| [0215](0215-a-valibot-object-refuses-an-array.md) | 14 Dec 2026 | A Valibot object refuses an array |
| [0216](0216-a-ddl-trigger-counts-where-the-project-has-it.md) | 14 Dec 2026 | A DDL trigger counts where the project has it |
| [0217](0217-what-the-project-s-code-does-counts-wherever-it-is-written.md) | 15 Dec 2026 | What the project's code does counts wherever it is written |
| [0218](0218-json-a-parameter-sends-is-the-value-checked.md) | 15 Dec 2026 | JSON a parameter sends is the value checked: a `toJSON` is refused |
| [0219](0219-a-statement-that-assigns-a-variable-it-reads-assumes-no-order.md) | 15 Dec 2026 | A statement that assigns a variable it reads assumes no order |
| [0220](0220-names-are-compared-as-the-collation-compares-them.md) | 15 Dec 2026 | Names are compared as the collation compares them |
| [0221](0221-a-query-file-s-function-sets-ansi-nulls-and-quoted-identifier.md) | 16 Dec 2026 | A query file's function sets `ANSI_NULLS` and `QUOTED_IDENTIFIER` on |
| [0222](0222-a-procedure-is-executed-by-its-name-with-every-part-bracketed.md) | 16 Dec 2026 | A procedure is executed by its name with every part bracketed |
| [0223](0223-an-unknown-is-counted-where-a-claim-in-the-output-rests-on-it.md) | 16 Dec 2026 | An unknown is counted where a claim in the output rests on it, through its type or only through its nullability |
| [0224](0224-a-compound-assignment-is-its-operation-converted-to-the-variable-s-type.md) | 17 Dec 2026 | A compound assignment is its operation, converted to the variable's type |
| [0225](0225-an-object-sql-server-refuses-to-create-is-warned-of.md) | 18 Dec 2026 | An object SQL Server refuses to create is warned of |
| [0226](0226-accents-are-folded-as-each-collation-folds-them.md) | 17 Dec 2026 | Accents are folded as each collation folds them |
| [0227](0227-a-compound-assignment-to-a-column-is-its-operation-stored-in-the-column.md) | 18 Dec 2026 | A compound assignment to a column is its operation, stored in the column |
| [0229](0229-a-literal-is-its-own-value-and-an-operand-s-set-is-converted-with-it.md) | 18 Dec 2026 | A literal is its own value, and an operand's set is converted with it |
| [0230](0230-a-column-sql-server-can-t-find-is-a-warning-where-it-reaches-no-output.md) | 18 Dec 2026 | A column SQL Server can't find is a warning where it reaches no output, worded by when the server refuses it |
| [0231](0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md) | 18 Dec 2026 | A construct a compatibility level refuses is unknown at a level known to refuse it |
| [0232](0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md) | 21 Dec 2026 | A derived table, CTE or construct SQL Server refuses refuses its module |
| [0233](0233-an-operator-the-server-refuses-refuses-its-module.md) | 21 Dec 2026 | An operator the server refuses refuses its module |
| [0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md) | 21 Dec 2026 | What else SQL Server refuses at `CREATE` refuses its module |
| [0235](0235-an-expression-sql-server-refuses-for-its-type-refuses-its-module.md) | 22 Dec 2026 | An expression SQL Server refuses for its type refuses its module |
| [0236](0236-a-warning-over-a-table-needs-the-server-to-surely-create-it.md) | 22 Dec 2026 | A warning over a table needs SQL Server to surely create it |
| [0237](0237-a-query-maker-run-that-tries-too-little-fails.md) | 22 Dec 2026 | A query maker run that tries too little fails |
| [0239](0239-an-object-beside-one-of-any-keys-is-closed-there.md) | 22 Dec 2026 | An object beside one of any keys is closed there |
| [0240](0240-json-without-its-array-wrapper-is-claimed-as-one-object.md) | 23 Dec 2026 | JSON without its array wrapper is claimed as one object, with a warning where it may be several |
| [0241](0241-a-type-fits-only-where-the-server-keeps-every-value.md) | 23 Dec 2026 | A type fits only where the server keeps every value |
| [0242](0242-a-scan-can-repeat-or-miss-a-row.md) | 23 Dec 2026 | A scan can repeat or miss a row, so a key read by one proves nothing |
| [0243](0243-a-string-cut-by-characters-is-as-long-as-its-collation-allows.md) | 24 Dec 2026 | A string cut by characters is as long as its collation allows |
| [0244](0244-a-file-of-sql-is-decoded-strictly.md) | 23 Dec 2026 | A file of SQL is decoded strictly |
| [0245](0245-a-team-can-accept-a-rare-race-by-name.md) | 26 Dec 2026 | A team can accept a rare race by name |
| [0246](0246-inserted-under-an-instead-of-trigger-is-the-row-proposed.md) | 24 Dec 2026 | `inserted` under an `INSTEAD OF` trigger is the row proposed |
| [0247](0247-a-refusal-is-an-unknown-reason-of-its-own.md) | 23 Dec 2026 | A refusal is an unknown reason of its own |
| [0248](0248-a-name-is-claimed-only-where-each-catalog-collation-agrees.md) | 24 Dec 2026 | A name is claimed only where each catalog collation agrees |
| [0249](0249-a-document-is-json-only-where-no-value-may-be-written-raw.md) | 24 Dec 2026 | A document is JSON only where no value may be written raw |
| [0250](0250-advice-is-given-for-the-place-as-well-as-the-reason.md) | 24 Dec 2026 | Advice is given for the place as well as the reason |
| [0251](0251-a-row-no-constraint-judged-keeps-its-columns-types.md) | 25 Dec 2026 | A row no constraint judged keeps its columns' types, and nothing a constraint proves |
| [0252](0252-text-beside-a-value-of-the-type-json-is-json.md) | 25 Dec 2026 | Text beside a value of the type `json` is JSON |
| [0253](0253-each-key-of-a-parameter-s-json-lists-its-reads.md) | 25 Dec 2026 | Each key of a parameter's JSON lists its reads |
| [0254](0254-a-source-gives-its-collation-where-what-a-caller-sends-is-held-in-it.md) | 26 Dec 2026 | A source gives its collation where what a caller sends is held in it |
| [0255](0255-what-a-script-renames-is-doubted-not-followed.md) | 26 Dec 2026 | What a script renames is doubted, not followed |
| [0257](0257-strings-whose-collations-conflict-refuse-their-module.md) | 26 Dec 2026 | Strings whose collations conflict refuse their module |
| [0258](0258-a-column-that-is-only-null-is-the-null-literal-to-what-reads-it.md) | 26 Dec 2026 | A column that is only `NULL` is the `NULL` literal to what reads it |
| [0259](0259-go-with-a-count-runs-its-batch-that-often.md) | 26 Dec 2026 | `GO` with a count runs its batch that often |
| [0260](0260-a-refusal-is-said-only-over-what-the-server-surely-creates.md) | 26 Dec 2026 | A refusal is said only over what the server surely creates |
| [0261](0261-a-changed-procedure-s-parameters-have-no-type.md) | 26 Dec 2026 | A changed procedure's parameters have no type |
| [0262](0262-a-body-s-own-table-filled-once-with-one-row-has-one-at-most.md) | 27 Dec 2026 | A body's own table filled once with one row has one at most |
| [0263](0263-a-statement-that-always-fails-is-warned-of.md) | 27 Dec 2026 | A statement that always fails is warned of |
| [0264](0264-a-definition-counts-only-where-it-is-surely-committed.md) | 28 Dec 2026 | A definition counts only where it is surely committed |
| [0265](0265-a-name-that-may-be-another-s-in-another-case-is-unknown.md) | 28 Dec 2026 | A name that may be another's in another case is unknown |
| [0266](0266-a-query-file-sql-server-refuses-to-run-is-warned-of.md) | 28 Dec 2026 | A query file SQL Server refuses to run is warned of |
| [0267](0267-a-message-shows-no-string-the-sql-holds.md) | 28 Dec 2026 | A message shows no string the SQL holds |
| [0268](0268-a-declared-not-null-holds-only-where-the-server-checks-it.md) | 29 Dec 2026 | A declared `NOT NULL` holds only where the server checks it |
| [0269](0269-a-grouped-expression-is-null-in-a-subtotal-row.md) | 29 Dec 2026 | A grouped expression is null in a subtotal row |
| [0270](0270-a-callee-not-all-read-can-only-send-more-sets.md) | 29 Dec 2026 | A callee that isn't all read can only send more sets than are read |
| [0271](0271-a-sort-by-a-constant-the-server-works-out-refuses-its-module.md) | 29 Dec 2026 | A sort by a constant the server works out refuses its module |
| [0272](0272-a-document-s-names-are-read-as-sql-server-reads-them.md) | 29 Dec 2026 | A document's names are read as SQL Server reads them |
| [0273](0273-a-generated-check-holds-every-fact-the-ir-has.md) | 29 Dec 2026 | A generated check holds every fact the IR has, and a sent value's type holds what the check takes |
| [0274](0274-sql-that-is-too-deep-is-an-error.md) | 29 Dec 2026 | SQL that is too deep is an error |
| [0275](0275-json-is-warned-of-as-several-objects-whatever-it-holds.md) | 29 Dec 2026 | JSON is warned of as several objects whatever it holds |
| [0276](0276-a-try-may-take-a-declaration-s-error.md) | 30 Dec 2026 | A `TRY` may take a declaration's error |
| [0277](0277-ansi-nulls-off-is-read-by-each-form-s-own-rule.md) | 29 Dec 2026 | ANSI_NULLS off is read by each form's own rule |
| [0278](0278-an-operation-that-can-t-be-read-answers-for-its-url.md) | 29 Dec 2026 | An operation that can't be read answers for its URL |
| [0279](0279-the-graph-is-a-document-and-a-builder.md) | 30 Dec 2026 | The graph is a document and a builder |
| [0280](0280-the-graph-says-how-far-each-doubt-goes.md) | 30 Dec 2026 | The graph says how far each doubt goes |
| [0281](0281-what-each-statement-does-to-what-it-names-is-a-closed-list.md) | 29 Dec 2026 | What each statement does to what it names is a closed list |
| [0282](0282-a-warning-comes-only-from-the-reading-that-settled.md) | 29 Dec 2026 | A warning comes only from the reading that settled |
| [0283](0283-grouping-proves-that-a-row-does-not-total-over-an-item.md) | 29 Dec 2026 | GROUPING proves that a row doesn't total over an item |
| [0284](0284-a-parameter-holds-its-argument-until-the-body-assigns-it.md) | 30 Dec 2026 | A parameter holds its argument until the body assigns it |
| [0285](0285-an-exact-length-is-a-fact-of-the-value.md) | 30 Dec 2026 | An exact length is a fact of the value, not of its type |
| [0286](0286-a-number-in-a-url-may-be-a-fixed-path-s-digits.md) | 30 Dec 2026 | A number in a URL may be a fixed path's digits |
| [0287](0287-declared-results-say-what-a-direct-call-returns.md) | 30 Dec 2026 | Declared results say what a direct call returns |
| [0288](0288-a-set-operation-is-refused-by-the-type-each-column-takes.md) | 31 Dec 2026 | A set operation is refused by the type each column takes |
| [0289](0289-a-schema-is-read-by-the-draft-it-names.md) | 30 Dec 2026 | A schema is read by the draft it names |
| [0290](0290-a-name-the-server-keeps-for-itself-is-never-the-project-s.md) | 30 Dec 2026 | A name the server keeps for itself is never the project's |
| [0291](0291-a-pointer-starts-at-the-nearest-schema-with-an-address.md) | 30 Dec 2026 | A pointer starts at the nearest schema with an address |
| [0292](0292-a-write-through-another-source-is-refused-as-one-of-its-table.md) | 30 Dec 2026 | A write through another source is refused as one of its table |
| [0293](0293-a-claim-is-made-only-if-it-holds-on-sql-server-2022-and-2025.md) | 30 Dec 2026 | A claim is made only if it holds on SQL Server 2022 and 2025 |
| [0294](0294-a-built-in-rowset-function-s-name-is-the-project-s-below-its-level.md) | 30 Dec 2026 | A built-in rowset function's name is the project's below its level |
| [0296](0296-a-module-is-refused-for-the-error-sql-server-gives-first.md) | 31 Dec 2026 | A module is refused for the error SQL Server gives first |
| [0297](0297-a-project-s-own-type-called-json-leaves-the-name-unknown.md) | 31 Dec 2026 | A project's own type called `json` leaves the name unknown |
| [0298](0298-a-warning-names-the-error-of-each-version.md) | 31 Dec 2026 | A warning names the error of each version where 2022 and 2025 differ |
| [0299](0299-sp-droptype-takes-away-dbo-s-type-of-the-name.md) | 31 Dec 2026 | `sp_droptype` takes away `dbo`'s type of the name |
| [0300](0300-a-string-literal-with-collate-keeps-its-type.md) | 31 Dec 2026 | A string literal with COLLATE keeps its type |
| [0301](0301-a-value-of-a-clr-type-keeps-its-type.md) | 31 Dec 2026 | A value of a CLR type keeps its type |
| [0302](0302-a-file-may-hold-the-schema-an-address-names.md) | 31 Dec 2026 | A file may hold the schema an address names |
| [0303](0303-a-table-row-s-text-is-sent-as-nvarchar.md) | 31 Dec 2026 | A table row's text is sent as nvarchar |
| [0304](0304-a-claim-covers-only-the-strings-calls-and-names-that-meet.md) | 31 Dec 2026 | A claim covers only the strings, calls and names that meet |
| [0305](0305-a-warning-s-number-is-the-error-of-what-it-names.md) | 1 Jan 2027 | A warning's number is the error of what it names |
| [0306](0306-a-return-code-is-never-null-only-where-a-procedure-surely-runs.md) | 1 Jan 2027 | A return code is never null only where a procedure surely runs |
| [0307](0307-sql-in-a-string-is-read-where-it-is-run.md) | 1 Jan 2027 | SQL in a string is read where it is run |
| [0308](0308-a-script-has-what-it-does-and-an-object-what-it-is.md) | 1 Jan 2027 | A script has what it does, and an object what it is |
| [0309](0309-the-graph-has-a-command-of-its-own.md) | 1 Jan 2027 | The graph has a command of its own |

## Writing a record

Number it after the last, and name the file after the decision. Keep it short: a date, the decision in a sentence or two,
the context, the alternatives with why each lost, and the reason. Write "we" for the project if it reads better, as
nowhere else in the documentation. A record states only what was decided about haruspex's design and why; history that
explains nothing about the code as it is belongs nowhere.

The code that rests on a decision links its record (`docs/decisions/0014-count-is-nullable.md`) rather than repeating the
argument, and the test in `CodeReferenceTests` checks that every such path resolves.
