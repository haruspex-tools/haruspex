# `generate` with a baseline writes types that hold against both databases

**Date:** 18 Nov 2026

**Decision.** `haruspex generate` takes a baseline, as `check` does (`--baseline`, or `"baseline"` in the config file), the database
the application meets before the change is deployed. It combines the source's document with the baseline's
(`IrCombination`), and every emitter writes the combined one, so the application works against the database before and after.
Values flow two ways, and each is combined in its own direction, as
[decision 0068](0068-a-baseline-fits-when-the-running-application-accepts-every-value.md) judges them:

- **Results widen.** Each takes the widest type both databases allow, merged into one object type rather than given as
  alternatives: a key only one returns may be left out; a value is nullable if either's is; a length, a range, digits and a value
  set are the larger; integers of two sizes the wider; a trailing result set only one returns may be missing (`not-in-both`, so
  its function doesn't count on it); a value of another kind is a union of both; a fact only one side has is dropped. A value set
  compared under a fold the two documents hold differently behind one name, as two versions of haruspex may observe one
  collation, is dropped too, and the procedure kept: without it the result claims nothing of its values. A key that went with
  another that appeared in the same type is a warning, a possible rename (HAR6034): the combined type has both.
- **Parameters narrow.** The function sends only what both procedures take: a parameter only one has is left out while it has a
  default there; a type is the narrower of the two (a shorter length, a smaller integer, a tighter range, the common values, and
  for two decimals neither of which holds the other, the fewer places on each side of the point: `decimal(9,3)` and
  `decimal(9,2)` meet at `decimal(8,2)`); a parameter has a default only where both have one, and is `OUTPUT` only where both are.
  An `OUTPUT` parameter in both is declared once, and its value both goes and comes back, so it is bridged only when its type is
  the same in both: declared as the narrower, the wider value returned fails the call (8114) or a longer string is cut short.
- **What can't be bridged in one call** is an error at its procedure (HAR6033), which the module leaves out while it is written for
  every other: a new required parameter, a removed one the baseline requires, types with no value in common (or lengths counted in
  another unit, characters against bytes), an `OUTPUT` parameter of another type, a result set read another way (rows against
  JSON), a query file whose text changed since an IR baseline, and a query file whose text names what the baseline's database
  doesn't have (a table, a column or a procedure its reading there couldn't bind, which fails there with 207, 208 or 2812, though
  the unknown it gives would accept any value). Each is said with the SQL types it names. The run fails, and so does `check`.
- **Named result sets are read from a source baseline by position.** The baseline is read with the module's config file, whose
  `sets` name the source's sets; where the baseline returns fewer, they take the list's first names, and where it returns more,
  none (`HaruspexConfig.AppliedToBaseline`), rather than stopping the run. A trailing set only the baseline returns, with no name of
  its own, is then set aside, as the function sets aside any set after those it knows, and is unbridgeable under
  `"objects": "strict"`, where the function refuses it. What the baseline leaves unknown in it goes with it: the combined object
  doesn't return it, so a value there needs no reason ([decision 0002](0002-unknown-with-a-reason-never-a-guess.md)).
- **A procedure only one database has** is left out with a warning (HAR6035): one only the source has can't be called before the
  change is deployed, and one only the baseline has can't be called after.
- **A function whose return shape changes** under [decision 0060](0060-a-call-returns-its-one-result-itself.md), one result becoming
  several, is a warning (HAR6028), as for `check`.
- **The combined document is held to the fit itself**: an application built against it must meet each database with nothing
  refused. Anything refused is reported as unbridgeable and its procedure left out, so it never claims a fit that can't be shown.
  A parameter unknown in both stays unknown and claims nothing, as in a document of one database.
- **`check` compares the output folder with what `generate` with the same arguments writes**, so with a baseline, with the combined
  module; the fit with the baseline judges the source's own document. `check --fit-only` combines nothing.

**Context.** An application and its database deploy separately. [Decision 0069](0069-check-with-a-baseline-judges-the-deploy-window.md)
gave the database's side, which refuses a change the running application would fail on; this is the application's side, a
release that works against the database before and after its change. The maintainer settled the design on 18 Nov 2026: merged types by
default, a change that can't be bridged an error naming the procedure, the module still written for the rest.

**Alternatives.**
- *Alternatives (`Old | New`).* Exact, but awkward to narrow in TypeScript; possibly later, as `"baselineTypes": "alternatives"`.
- *Write the source's types and warn.* The function then fails at run time against the old database, which is what this exists to
  prevent.
- *Fail the whole run on one unbridgeable change.* One stuck procedure would hold up every other.
- *Treat a return shape that flips as unbridgeable.* It is bridged: the combined function, with the trailing set
  that only one database returns as one that may be missing, works against both. What changes is the application's code, which
  is rebuilt anyway, as for any change to the module; the warning says so, with the advice to name the sets
  ([decision 0070](0070-a-procedure-s-result-sets-are-named-all-or-none.md)), and the design settled it as a warning.
- *Keep a procedure only one database has, with a warning.* Its call fails against the other database at run time; leaving it out
  makes that a compile error, which is caught before the deploy.
- *Combine nothing in `check` unless `generate` did*: two runs given the same baseline would disagree about what the module is.

**Reason.** Soundness holds for the set of two databases: every value either returns is accepted, and every call is one both take.
The fit operation decision 0068 built is the judge of both halves, so the two can't drift apart. Holding the combined document to
it also changed the fit in two places: a trailing set that the application's function doesn't count on, and may read as missing,
is ignored when it goes, not refused; and an `OUTPUT` parameter's value, which comes back, is judged as a result as well as a
parameter, so one widened is refused.

**Amended** (3 Dec 2026). A `FOR JSON` key from a nullable column that only one database returns is combined as it was, optional
and never null, and is now written: the fit no longer refuses a key the database leaves out when null against one that may be left
out, since it never arrives as null ([decision 0068](0068-a-baseline-fits-when-the-running-application-accepts-every-value.md)'s
amendment of the same date). It changed the fit in a third place, and the combining rules not at all.

**Amended** (3 Dec 2026). Where a result is a union, each of the baseline's variants joins the candidate's that corresponds to
it, one to one, rather than the first alike, so a procedure combined with itself is itself, with no possible rename
([decision 0167](0167-a-union-s-variants-pair-one-to-one.md)).

**Amended** (3 Dec 2026). One `FOR JSON` array, or one rowset of exactly one row, against a baseline whose branches each return
one, where the branches' arrays join the candidate's, is combined as it was and is now written: one array read as null or at least
one item, or one rowset of exactly one row. That is true of both databases. A `FOR JSON` query over no rows returns no row in every
branch, and a result's cardinality is joined over every branch, so it is one only where each branch returns one row. The fit now
bounds each array of the baseline's union by the result's bounds, as it bounded one array ([decision
0068](0068-a-baseline-fits-when-the-running-application-accepts-every-value.md)'s second amendment of the same date). It changed
the fit, and the combining rules not at all.

**Amended** (5 Dec 2026). Where the combined results can't be listed, nothing of either document points into them. The unknown at
`results` stays, with the reason of the database whose results can't be listed
([decision 0002](0002-unknown-with-a-reason-never-a-guess.md)); no unknown inside a result and no override at or inside `results`
is kept. A document of one database never has one: a declaration lists the results it claims (`ConfigApplying`), inference claims
nothing on results it can't list (`IrInference`), and a path override into them is refused
([HAR4104](../diagnostics/HAR4104.md)). So the combined document agrees with a plain one, and says nothing of fields it doesn't
have: the combined function hands over whatever arrives, and a claim about the candidate's results holds of neither database's
whole. A declaration of a procedure's results applies to a baseline given as its source, which is read with the same config file,
so that both list them and the claim stays.

Where the baseline still can't list them, the claims the config file or the SQL declares of the procedure's results (its results,
or a field's not-null, type or exact values) are left out with a warning at the procedure, once for it, naming each and the
baseline's reason ([HAR6048](../diagnostics/HAR6048.md)). The baseline's procedure may itself be unable to list them: its SQL
lacks a declaration the release's has ([decision 0152](0152-a-procedure-s-results-may-be-declared-in-the-sql.md)), or a path
override, which lists nothing, is all that is declared. Then the claims take effect once the baseline lists the results. Or the
baseline is an IR file written before a declaration in the config file, which isn't applied to an IR file; given as its source
instead, it takes the declaration. The warning gives that remedy only to an IR baseline where results are declared. The claims
inference makes there (a declared callee's results, a declared column's, endpoint's, parameter's or function's JSON) rest on what
the candidate's procedure reads or calls, which the baseline's doesn't share, so they go without one. The warning ends a silence
that was there before: the combined results were already unlisted, so the declaration never was in effect, and no message said so;
the IR said it was.

**Amended** (5 Dec 2026). A source baseline is read with the config file, which describes the release, so an entry the baseline's
procedure can't take is no longer an error there. It isn't applied to the baseline, and the baseline's own inference stands at
that place: a selection pattern that matches only what the release adds (HAR4001 to HAR4006, each pattern by itself, so the
baseline is selected by every other), an entry for a procedure the release adds (HAR4101), a path override whose path its results don't have or
whose claim its value can't take (HAR4104 to HAR4109, the entry whole, so that no part of a claim stands without the rest),
declared results that differ from those it infers (HAR4201), and `sets` for results it can't list (HAR4112). Each entry is
judged by its own place, so one the baseline takes is still applied. A release that lists what the deployed database runs as
dynamic SQL, and adds a `paths` entry for the new results, could otherwise only be generated against an IR baseline or with the
entry removed. Generated on its own, the baseline refuses such an entry as ever, and so does the release: a plain run is
unchanged.

This follows the decision's reading of named sets. `sets` was relaxed when generating against a baseline was reviewed (18
Nov 2026, `ce6700e9`): the list names the source's sets, so a baseline that returns another number of them took names by position
rather than stopping the run. `paths` and the other entries describe the source in the same way, and nothing kept them strict on
purpose; they weren't considered then.

So that nothing is dropped silently, a claim declared of the release's results is kept in the combined output only where the
combined value still rests on it. Not where the baseline's results can't be listed (above), nor where its value at the claim's
place is wider: it may be null against a not-null claim, its value set isn't known to be exact against an exact one, or it is of
another type than a declared one, a union with the declared type among its variants included, since the claim is of the whole
value and a path can't name a variant. The combined value is then the wider one, true of both databases without the claim. Each
claim left out is said, with set names the release gives results the baseline can't list ([HAR6048](../diagnostics/HAR6048.md),
widened). A claim on a key only the release returns is kept: the baseline never sends the key. An entry for a procedure the release
adds is said by HAR6035. Nor are a release's declared results kept where the baseline infers its own, whether it infers them
otherwise or alike: the combined results take the baseline's inference too, so "declared, not inferred" isn't true of what the
deployed database returns, and the generated schema would say it of a key only the baseline sends. They are kept where the
baseline declares its results as well. Nor, for the same reason, is a caller's claim that its results are a callee's declared
results (made by inference, through the callee) kept where the baseline's caller makes no such claim: its callee's results are
inferred there, so the combined results take that inference too, and the generated schema would say "declared, not inferred,
through" the callee of a row with a key only the baseline sends. The warning names it for the caller (amended 7 Dec 2026, CM18),
whether or not the callee is selected. This closes a hole that was already there for an IR baseline written before a claim: the combined IR kept
the claim, though the combined type had widened it away (a not-null claim on a nullable value, for one).

`check --baseline` reads the baseline the same way, so it judges by the same rules
([decision 0068](0068-a-baseline-fits-when-the-running-application-accepts-every-value.md)).

**Amended** (6 Dec 2026). Where only the baseline's results can't be listed and nothing declared of them is left out, the
results themselves are said, with the same warning, once for the procedure, naming the baseline's reason and where it arises
([HAR6048](../diagnostics/HAR6048.md), widened again, its title now "Results or claims that don't hold of the baseline"). The
summary counts the combined object's unknown at `results` among "results only a declaration can give, as the warnings say", and
until now no warning said it: the release, which lists the results, gives no [HAR4204](../diagnostics/HAR4204.md), and the claims'
warning spoke only where something was declared. Where something is, that warning already says the results can't be listed, so
no second one is given. The combined function hands over every result set as it arrives, unchecked (`z.unknown()`). HAR4204
itself isn't raised over the combined document: its title says only a declaration can give the results, and its remedy is a
declaration, which does nothing for an IR baseline, which isn't read with the config file, and which the release's inference
already agrees with, so [HAR4202](../diagnostics/HAR4202.md) asks to remove it. The warning says the results are known once the
baseline lists them, naming no one way, since neither the baseline's moving on nor a declaration is the only one for every baseline.
A baseline reason with a note of its own (HAR2xxx, such as a trigger's result set) keeps it: the note says why the baseline's
results are unknown, and HAR6048 what the combination does with them. `check --baseline` says the same warning
(decision 0068), beside its error for results that can't be listed ([HAR6016](../diagnostics/HAR6016.md)). A plain run is
unchanged.

**Amended** (6 Dec 2026, CM20). Where the combined object lists its results, a value the baseline leaves unknown for a reason
only a path override could settle (after a call that isn't followed, say), and the release types, is said too, with the same
warning, once for each procedure and reason, naming the paths ([HAR6048](../diagnostics/HAR6048.md)). The summary counts it
among what the warnings say, and until now none did: [HAR4205](../diagnostics/HAR4205.md) names the release's unknowns only. A
value the release leaves unknown too is the release's, which HAR4205 names as in a plain run, and a value the config file
overrides is named by the claims' warning, so neither is said twice. HAR4205 itself isn't raised over the combined document: its
only remedy, a path override, does nothing for an IR baseline. The warning gives the override as a remedy only for a source
baseline, which is read with it, and says that it types the release's value too, in place of what the release infers, which the
release takes without a word. For an IR baseline it says to give the source; for either, that the value is known once the baseline
moves on to a release that types it. `check --baseline` says the same (decision 0068). A plain run is unchanged.

**Amended** (6 Dec 2026, CM21). A declaration in the config file of results the release infers, which a plain run asks to
remove ([HAR4202](../diagnostics/HAR4202.md)), may be what lists the baseline's: a source baseline is read with it. Removing it
would leave the combined results unlisted, so in a run with a baseline the same warning asks for it to be kept until the baseline
moves on to a release whose results can be listed, where a source baseline's results are listed by the declaration, or an IR
baseline's can't be listed (given as its source, it would be read with the declaration). A declaration in the SQL is the
release's own, and an IR baseline written with the declaration lists its results already, so for either the warning is as in a
plain run. The warning is raised as the release's config file is applied, before the baseline is read, and reworded once it is;
`check --baseline` reads the same rules (decision 0068), and `--fit-only`, which combines nothing, is as a plain run.

The summary no longer counts the baseline's unknowns among "results only a declaration can give", which isn't true of an IR
baseline: an unknown with no note of its own that only the baseline has, which HAR6048 names, is counted as "unknown in the
baseline only", and the listing of what changed since the last run names a new one so too. The JSON report, which counts by
reason, is unchanged, and so is a plain run.

**Amended** (7 Dec 2026, CM22). `check --baseline` fails a selected procedure whose combined results can't be listed
([HAR6016](../diagnostics/HAR6016.md)), and its message asked for a declaration in the config file whatever the baseline was.
That does nothing for an IR baseline, which isn't read with the config file, and where the declaration was already there it
asked for what exists. The message now gives a remedy that works for the baseline given: where only the baseline's results can't
be listed, a declaration for a source baseline, which is read with it, and for an IR baseline, giving it as its source, which
then takes the declaration (one already there, the procedure's or a callee's its results rest on, isn't asked for again); where the release's can't be listed either, the declaration
as in a plain run, adding that an IR baseline still can't take it. Leaving the procedure out of the selection and the baseline's
moving on are said beside it, so no remedy is the only one where it does nothing. A plain check is unchanged.

**Amended** (7 Dec 2026, CM19). The rule of 5 Dec 2026, that an entry a source baseline can't take is left out of it and its
inference stands, now covers the declarations checked before inference too. A declaration of a column's, a parameter's or a
function's JSON that the baseline's project lacks or can't hold there ([HAR4113](../diagnostics/HAR4113.md),
[HAR4117](../diagnostics/HAR4117.md), [HAR4118](../diagnostics/HAR4118.md)); an entry the baseline's own SQL declares otherwise,
whose declaration stands, as the deployed database's own ([HAR4114](../diagnostics/HAR4114.md), results and JSON alike); and the
declared results of a callee that isn't selected, where the baseline infers others ([HAR4201](../diagnostics/HAR4201.md)). A
callee's declaration was kept checked on the ground that the baseline's callers would otherwise rest on a declaration their callee
disagrees with, but inference stands a callee's declaration in for its results only where a call's results can't be inferred;
left out before the callers are inferred, none rests on it, and a call that can't be inferred is unknown, saying why. Leaving a
declaration out can only make the baseline's inference less specific, never claim more than its database returns. Where the
baseline has what the entry names, that changes the combined values, which take what the baseline returns as well, and
[HAR6048](../diagnostics/HAR6048.md) says so once at each procedure whose results rest on the entry, naming it; a callee's is said
by the claims' warning at each caller whose claim through it is left out. Where the baseline lacks what the entry names (a column,
parameter or function the release adds), nothing in it reads what the declaration types, so nothing changes and nothing is said,
as an IR baseline written before the entry says nothing. No message asks for the entry to change, since it is right for the
release. A claim through a column's or function's declaration is kept where the combined value is a union of the declared JSON and
the baseline's other type: unlike declared results, it says only that what of the results is that JSON rests on the declaration,
which stays true of the union's JSON variant. `check --baseline` reads the same rules (decision 0068), and a plain run of the
deployed database refuses each entry as ever.

**In the code:** `IrCombination`, `IrCombined`, `IrCombinationFinding`; `CombinedTypes`, `Baseline`, `ModuleRun` and `Check` in the CLI;
`HaruspexConfig.AppliedToBaseline`, `ProcedureSelection`, `ConfigApplying`, `OverrideApplier` and `BaselineDeclarations`; `IrCombinationTests`, `GenerateBaselineTests`,
`ConfigApplicationTests` and, on the server, `CombinedTypesTests`; [HAR6033](../diagnostics/HAR6033.md) to
[HAR6036](../diagnostics/HAR6036.md), and [HAR6048](../diagnostics/HAR6048.md).

**Amended** (19 Nov 2026, [decision 0077](0077-the-ir-carries-a-table-type-s-definition.md)). A table-valued parameter narrows as any
parameter does: the combined function sends rows both types take, each column the narrower of the two and nullable only where both
are, under every key and CHECK of either. It is bridged only when both procedures take the same type with the same columns in the
same order and collations, since the server matches columns by place; otherwise it is unbridgeable (HAR6033).

**Amended** (25 Dec 2026). A value the baseline leaves unknown inside the type of a recursive function is listed among the combined document's
unknowns, as one anywhere else in the results is. So the count includes it, `"check": { "unknowns": "fail" }` fails on it, and
[HAR6048](../diagnostics/HAR6048.md) names it where it has no note of its own. The type belongs to the function and not to a result, so its path begins with the function's name
(`<bom.part_tree>.note`). The combined type may be named otherwise: another function's where the release renames it, or a result's own where the
function no longer calls itself. The unknown, the baseline's or the release's, is listed for every procedure whose combined result holds the type, also where its own database
lists it only for another procedure: the types that one procedure's results widen are the ones the others return. It is listed at each place in the combined document whose type takes its own, and at none that no combined result holds.

**Amended** (27 Dec 2026, [decision 0261](0261-a-changed-procedure-s-parameters-have-no-type.md)). A parameter whose type only one of the two leaves unknown, since a script there changes the
procedure after its `CREATE`, is unknown in the combined document, with a warning ([HAR6048](../diagnostics/HAR6048.md), its title now "Results, types or claims that don't hold of
both databases"). One unknown in only one for any other reason is still unbridgeable.
