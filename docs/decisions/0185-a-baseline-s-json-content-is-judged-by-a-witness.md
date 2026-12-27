# A baseline's JSON content is judged by a witness

**Date:** 8 Dec 2026

**Extends** [decision 0068](0068-a-baseline-fits-when-the-running-application-accepts-every-value.md), under which a change fits
only when the application already running accepts every value, and a narrowed parameter is refused;
[decision 0069](0069-check-with-a-baseline-judges-the-deploy-window.md), under which `check --baseline` judges the window between
a database's deployment and the application's; and the JSON content of a parameter, declared
([decision 0143](0143-a-parameter-s-json-may-be-declared.md)) or inferred from the procedure's reads
([decision 0181](0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)).

**Decision.** `check --baseline` judges a JSON parameter's content as well as its SQL type. The application built against the
baseline sends what the baseline's content admits. Where the database's content refuses such a value, the change is refused on
HAR6026, and the message names the value: a witness, which the baseline admits and the database refuses. Where a key the
application may send is no longer read, or where neither a witness nor proof that there is none can be found, the change is a
warning, HAR6049. A refusal is never given without a witness.

1. **The witness.** A value is built to reach the place that changed, as 0183's are: an object for each key on the way, a
   one-item array for each row, each key the database requires filled with a value both sides take there. It is checked before
   it is named: the baseline's content admits it, the database's refuses it, and the database's admits it once repaired at that
   one place. Each check is by an evaluator of the IR's content that answers yes, no or can't say; a witness
   needs all three answered so. A can't-say never refuses.
2. **What a witness shows.** The repair classifies the finding:
   - a key a strict read certain to run requires, which the baseline leaves optional: the procedure fails on the value;
   - a narrowing (a shorter length, a narrower range, fewer digits, a kind no longer kept, a value set or an array's bounds):
     where the content is inferred the procedure fails on the value or loses it, and both are refused: a cut or a rounded
     value changes the data that arrives, as 0068 refuses a narrowed parameter that only cuts. Where the database's content is
     declared, it is refused on the declaration, though the server may still run the value: the generated function checks
     what it sends against the declaration, so the application, once redeployed, and any caller through it, fails;
   - a key no longer read: the procedure sets it aside, nothing fails, and it is HAR6049 only.
3. **A baseline without content.** In a baseline inferred from its source by the build that runs, a plain string parameter is
   one its procedure doesn't read as JSON, so it is any text, and its content is judged as any JSON: a read the database adds
   that is certain to run and fails on some JSON (a strict key, a kind, text that isn't JSON) is refused. A baseline whose
   procedure reads the parameter in a way haruspex doesn't follow (`contentNotInferred`, such as behind an `ISJSON` test) says
   nothing about what is sent, so it is undecided, HAR6049. So is a plain string in an IR baseline, which doesn't say how its
   procedure reads it: `generate --baseline` leaves a parameter a string where its two sides' content differs, so the module it
   writes, used as the baseline of the database it was combined with, would otherwise refuse that database's own procedures;
   and an IR written before inference holds no content at all. A database whose content isn't inferred is undecided; one with
   no content takes any text, and fits.
4. **The witness as written.** It is quoted whole, without spaces, as `JSON.stringify` writes it, and holds only ASCII. It fits
   both parameters' SQL lengths. A number has at most 15 significant digits. A value at a `char` or `varchar` parameter with a
   character past ASCII, or longer than either parameter, isn't named, for 0183's reasons.
5. **Whatever the session's options.** Each witness is observed under default options and again with `ANSI_WARNINGS` and
   `ARITHABORT` off (`BaselineFitTests`). A key a strict read requires (13608), a kind a strict read fails on (13623) and text
   that isn't an object or an array (13609) fail under both. A value past a narrower range fails under default options (244)
   and reads as NULL with the options off, so it is lost there; a longer string is cut, and a finer number rounded, under both.
   Each is a value the procedure fails on or loses, so no refusal rests on the session's options.
6. **Only `check`.** `generate --baseline` combines with the same fit and drops a procedure it refuses, so it would drop one for
   a narrowing the combined content already avoids. It doesn't judge content (`IrFitOptions.Content`), and its output is as it
   was.

**Amended 26 Dec 2026: the type that reads a key is judged too.** Two types may take the same kinds of value and keep them differently: a time read into
`datetime2(0)` where it was read into `datetime2(7)` is rounded without an error. The IR lists the reads of each key
([decision 0253](0253-each-key-of-a-parameter-s-json-lists-its-reads.md)), so `check --baseline` compares the two lists, wherever the types say no more
than that they are alike.

- **It fits where that is proved:** each read is one the baseline had, or keeps everything each of the baseline's kept, and each of the baseline's is kept whole by some
  read ([decision 0241](0241-a-type-fits-only-where-the-server-keeps-every-value.md) has the table). A read that has become certain to run is a new one, since a value it fails on now fails every call.
- **Whole numbers a `real` holds, now read as one, fit too,** as they did. The text lost is of a sign and no digit, or a space after
  the sign, such as `"-"`, which an `int` reads as 0, and `"- 5"`: a `real` fails on each.
- **It is refused with a value that shows a loss.** Either a read certain to run fails on a value that none certain to run failed on before, or a value some
  read kept whole is kept whole by none now. What a read does with a value is observed, for each type and each value a message may name.
  A value that the types alone show is held to the reads too, where both sides list them: a `bit` takes a number, and fails on `0.5`, so `true` is named. The other keys of the
  value are filled with what the baseline's reads kept, where such a value is found.
- **Anything else is HAR6049.** So is a type that isn't known, and a list only one side gives. Where a value is lost that isn't written as one of its type, such
  as `""`, which an `int` reads as 0 and a `decimal` fails on, the warning names it: no application is known to send it, and one that does fails now.

**Consequences.** `IrFit` judges content only where asked; `check --baseline` asks. A narrowing of inferred content that loses a
value is refused where before it fitted; a value set and an array's bounds are declared only, so no server observation shows
them, and they are refused on the declaration. `BaselineFitTests` sends each witness through the baseline's generated function
to the baseline's procedure and to the database's, which fails on it with the error named, gives back another value, or, for a
key no longer read, sets the key aside. No corpus has a baseline whose content changes, so no corpus output changes.

**Known gaps.** A refusal needs a witness shown to run on the baseline. Where that isn't shown, the finding is undecided,
HAR6049, naming the value, though the change may break the application:
- **A declared baseline against inferred content.** The declaration says what the application sends, not what the baseline's
  procedure took, and the IR keeps no inferred content beside a declared one. The baseline's procedure may fail on a value its
  declaration allows (HAR2107 says where a read certain to run does: `"integer"` is held as any number, so `0.5` at an `int`
  column both sides read), so a value the database's procedure fails on isn't shown to be new. A declared number or boolean the database's
  procedure now reads as shorter text is undecided too, since the content allows it and the text would be cut without an error (`IrTextLimit`).
- **A strict read not certain to run.** A strict read the baseline makes under a `WHERE`, a branch or `TOP` isn't counted
  certain, so its key stays optional and a null row allowed, though its procedure failed on a value without the key (observed
  under `WHERE 1 = 1`). Inference marks such a key `mayBeRequired`, and such an array `itemsMayBeNonNull`, in the IR (0.49,
  within the version as no release has carried it, decision 0163), and a key the database now requires, or a null item it now
  refuses, is undecided there. So is null at such a key, where the baseline's parameter is of type `json`, whose strict `WITH` column fails on it, or where the key takes more
  than a plain value, since a strict path through it fails on null from a string too. A string's strict read of a plain value gives NULL, so there the refusal is shown. `check` reports a change of either as a changed claim, since the next baseline is judged by them. A key read lax isn't marked, so making that read strict is still refused.
- **A split object.** Where one place's object is split across two of the database's objects, such as the empty object
  `OPENJSON` reads as no row beside one whose key a strict `WITH` path requires, no proof is found that the database takes it,
  though it may.

- **What a procedure does with a value once it is read.** The IR says that `JSON_VALUE` reads a key, or that an object around it is kept whole, and
  not what the value is converted to next: `CAST(JSON_VALUE(@p, '$.a') AS int)`, or a variable of `varchar(3)` it is stored in. So where the
  script of a procedure that reads its JSON so has changed, or may have, `check` names it beside "fits".
- **A key whose parameter's JSON is declared,** on either side, lists no reads, so the type that reads it isn't compared, and the procedure is named in the same way.
- **An array's items that a column at `'$'` reads** list no reads either, so a type changed there fits, and the procedure is named.
- **A read that is no longer certain to run** counts as keeping what it kept. `IF @a = 1` a `varchar(3)` read, then always a `varchar(50)` one, may become the same two under `IF` and `ELSE`: that fits,
  though a call that runs the first alone now keeps `abc` of `abcdef`.
- **A changed collation where text becomes `varchar` other than in a parameter or a key's `WITH` column:** at a column at `'$'`, in a `CAST`, or in JSON that is declared. The IR doesn't hold that such text is in
  the database's collation, so it isn't compared, and `check` says nothing of it where the script is the same.

A column that converts text takes some strings only, which the IR doesn't say. Where the key lists its reads, a witness is one they kept. Elsewhere a string witness is written in the form most
such columns take: digits where the place may hold a number but no boolean (a numeric column), a GUID where it takes only
strings and the length allows (38 characters braced), and `x` otherwise. A filler may still fail a column that converts dates;
the observation tests hold each witness of theirs to the baseline.

**Alternatives.**
- *Compare the two schemas for inclusion and refuse any difference.* Without a witness, a refusal can't be shown, and the
  translation of a declared schema is wider than the schema (0183), so it would refuse safe changes.
- *Warn on a loss and refuse only a failure.* A cut value reaches the procedure as another value, silently; 0068 already
  refuses a parameter narrowed so that it only cuts.
- *Judge content in `generate --baseline` too.* It would drop procedures whose combined content already takes both sides.
- *Refuse where it can't be decided.* A refusal blocks a deployment; one that can't be shown would block safe ones.

**In the code:** `IrFit.Content.cs`, `IrFit.KeyReads.cs`, `IrReadWitnesses`, `IrSqlTypes.Reading` and `IrJsonValues` in the IR, `IrFitOptions.Content`; `BaselineCheck` in the CLI;
[HAR6026](../diagnostics/HAR6026.md), [HAR6049](../diagnostics/HAR6049.md).
