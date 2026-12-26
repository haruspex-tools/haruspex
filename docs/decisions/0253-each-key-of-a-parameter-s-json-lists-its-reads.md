# Each key of a parameter's JSON lists its reads

**Date:** 25 Dec 2026

**Decision.** In a parameter's inferred JSON, each key read as a scalar lists how the procedure reads it: the SQL type of each `WITH`
column, `JSON_VALUE`, or a read that keeps an object around the key whole. Each says whether it is certain to run. The IR has the list as
the field's `reads` (0.49).

- **Two reads alike but for being certain are one**, certain where either is. A read in a procedure or function the parameter is passed to
  is certain only where the call is too.
- **A column's own collation is part of its read** (`COLLATE`), since a `varchar` keeps only the characters of its code page: `日é` arrives as
  `日e` in `varchar(10) COLLATE Japanese_CI_AS`, and as `?é` in a Latin1 one (observed,
  `A_with_column_s_own_collation_decides_which_characters_it_keeps`). So two that differ only in it are two reads. A column that writes none is
  in the database's.
- **An alias type is given as the type it is an alias of**, which it reads the same as, so the two are one read.
- **A read whose type isn't known has no type.** It may keep any value.
- **A read that keeps the object whole has no type either**, because it converts the value to none. It keeps every value and fails on none,
  so it isn't the same as a type that isn't known.
- **A list left out says that the reads aren't given**, never that there are none. An array's items that a column at `'$'` reads are no key, so
  their reads aren't given. `generate --baseline` leaves it out where the two databases
  read a key differently and its type is the same in both. The type is kept, since a string in the parameter's place would accept the same
  values and lose the keys and types too. Where a null reason's place or words alone differ, the type is kept as well, with the later
  database's: adding a `COLLATE` or an `IF` changes the words or the place of a read, and moving the procedure down its file changes the place.
  Whether a value may be null is still compared, so a strict read put under an `IF`, which may then not refuse a null, leaves the parameter a string.
- **The generated schemas hold a number and a boolean to what the reads keep** (`IrTextLimit`): one that no read of the key keeps is refused, though the type
  takes it. The rule, with what each type keeps, is [decision 0181](0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)'s. Where the
  list is left out, only the length of the string beside the number limits it. A key read as two number types and as no text, `int` and `bigint`, isn't held to either: `0.5` is accepted
  and the call fails, since neither loses it without an error.
- **A key read another way at the same type is a change** the comparison reports (`IrChangeKind.ReadsChanged`). It breaks no caller's code, since the type
  the caller sends is the same. It can break a call, or lose a value, in one direction: where a read that kept the value is gone, narrower
  or may no longer run, or where a read is added or becomes certain that fails on it. A key read as `int` and `varchar(50)` keeps `true`
  through the text; read as `int` and `varchar(3)` its type is the same, and `true` is cut to `tru`. In the other direction, where a read is
  widened or added that keeps more and fails on nothing, nothing is lost. The comparison reports both, since it says what changed and not
  whether it fits.

**Context.** The type of a key joins what every read keeps. For `varchar(3)` and `int` that is any string, any number and either boolean,
because an `int` column takes a string of any length. Which read keeps which value is lost in the join, so nothing that reads the IR could
say that `true` is kept by neither, or that a release cuts a value its baseline kept.

**Alternatives.**

- **A limit on a number's text, as a fact of its own.** It serves the emitters alone, and says again what the types say.
- **The list on the parameter, by path.** A path would have to be matched to a field again by everything that reads it.
- **The certain reads alone.** A read that may run still keeps values, so a value would be said to be lost that a call returns.
