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
     where the content is inferred the procedure fails on the value or loses it, and both are refused, as 0068 refuses a
     narrowed parameter that only cuts; where the content is declared, it is refused on the declaration, which is a claim about
     every caller that no server observation can show;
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

**Consequences.** `IrFit` judges content only where asked; `check --baseline` asks. A narrowing of inferred content that loses a
value is refused where before it fitted; a value set and an array's bounds are declared only, so no server observation shows
them, and they are refused on the declaration. `BaselineFitTests` sends each witness through the baseline's generated function
to the baseline's procedure and to the database's, which fails on it with the error named, gives back another value, or, for a
key no longer read, sets the key aside. No corpus has a baseline whose content changes, so no corpus output changes.

**Limitations.** A witness is a value the baseline's content admits, which isn't always one the baseline's procedure takes:
- A declared baseline's procedure may fail on a value its declaration allows (HAR2107 says where a read certain to run does),
  and the IR keeps no inferred content beside a declared one, so the database's procedure failing on the same value is refused
  though nothing newly fails (`"integer"` is held as any number, so `0.5` at an `int` column that both sides read).
- A read the baseline makes that isn't counted certain to run (under `WHERE 1 = 1`) leaves a key optional that its procedure in
  fact requires.
- A column that converts text takes some strings only, which the IR doesn't say. A string witness is written in the form most
  such columns take: digits where the place may hold a number but no boolean (a numeric column), a GUID where it takes only
  strings and the length allows (38 characters braced), and `x` otherwise. A filler may still fail a column that converts dates.
In each, the message is true of the database's procedure, and the change may still break nothing. Where one place's object is
split across two of the database's objects, such as the empty object `OPENJSON` reads as no row beside one whose key a strict
`WITH` path requires, no proof is found that the database takes it, and it is undecided, HAR6049, though it may take it.

**Alternatives.**
- *Compare the two schemas for inclusion and refuse any difference.* Without a witness, a refusal can't be shown, and the
  translation of a declared schema is wider than the schema (0183), so it would refuse safe changes.
- *Warn on a loss and refuse only a failure.* A cut value reaches the procedure as another value, silently; 0068 already
  refuses a parameter narrowed so that it only cuts.
- *Judge content in `generate --baseline` too.* It would drop procedures whose combined content already takes both sides.
- *Refuse where it can't be decided.* A refusal blocks a deployment; one that can't be shown would block safe ones.

**In the code:** `IrFit.Content.cs` and `IrJsonValues` in the IR, `IrFitOptions.Content`; `BaselineCheck` in the CLI;
[HAR6026](../diagnostics/HAR6026.md), [HAR6049](../diagnostics/HAR6049.md).
