# JSON a parameter sends is the value checked: a `toJSON` is refused

**Date:** 15 Dec 2026

**Amends** [decision 0210](0210-json-a-function-writes-is-checked-for-the-json-type-s-limits.md), under which a `toJSON` counted as
what it gives, since the type's limits were checked on the text `JSON.stringify` writes.

**Decision.** The text the generated function sends for a parameter's JSON is the value its schema checked, or the value is refused
with an issue at the parameter. A value with a `toJSON` that `JSON.stringify` would call is refused, wherever it is in the value:
its own, a `Date`'s, a class's, or one a global gives a primitive's prototype, as `BigInt.prototype.toJSON` often is. So is a value
`JSON.stringify` can't write: a bigint, a cycle, or a function, a symbol or `undefined` in place of the whole value. Each is an issue
with its path, never a throw. This holds for every string parameter type and `json`, in the Zod and the Valibot module alike.

**Context.** A schema copies every object and array whose shape it knows into a new plain one, so a getter or a proxy at a known key
is read once into the copy, and a prototype's `toJSON` is left behind. But the copy of an open object keeps each key it doesn't list
as the caller gave it, an own `toJSON` among them, and `JSON.stringify` then sends what that gives in place of every key checked.
Through the driver, `{}` was sent in place of a key the procedure requires, and a column claimed never null came back null. Below
an open key, and in content of unknown type, nothing is copied, so a `toJSON` there decides the text, unchecked. A bigint or a cycle
there made `JSON.stringify` throw, and the call failed with the engine's error, not an issue. A probe of 1,800 values over the parameter
kinds and both libraries threw 308 times on the code this replaces.

**The check** is a helper, `sentJson`, that each module which sends JSON defines. It calls `JSON.stringify` once, then walks the value
where `JSON.stringify` looked, for a `toJSON`. A second `JSON.stringify`, with a replacer, runs only after a throw, to name the
bigint's path. On a million small rows the helper takes about half as long again as `JSON.stringify` alone, and less than either
library's own check of the same rows. Below the top, `JSON.stringify` still leaves out `undefined`, a function and a symbol, and writes
each as `null` in an array; that happens only where nothing is claimed.

**What it costs.** A `Date` under a key an open object doesn't list, or in content of unknown type, was sent as its ISO text and is
refused now. The caller sends the text itself, as it must already at a key the declaration types as a string. No one used the old
behaviour: there are no users yet.

**Alternatives.**

- *Counting a `toJSON` as what it gives*, as decision 0210 did. That is the hole above.
- *Checking the text sent*, by parsing it and checking it again with the content's schema. The claims would hold, but it costs a parse
  and a second check, which is more than the whole helper, and its issues would describe the text, not the value the caller passed.
  It would still need its own answer to a bigint and a cycle.
- *Refusing only an own `toJSON` at an unlisted key of an object the schema checked.* It is sound too: a `toJSON` deeper under an
  open key changes only content nothing is claimed of, and a `Date` there would still be sent. But it needs the helper to tell checked
  objects from open content at run time, and a rule that refuses a `toJSON` everywhere is easier to state and to test.
- *A replacer on every value*, which sees each `toJSON`'s result as `JSON.stringify` writes. It was six to ten times slower than the
  plain call.

**Reason.** A schema whose function sends other data than it checked is unsound, and here it put a NULL where the types say none can
be. One rule, refusing every `toJSON`, closes it at the cost of one convenience.

**In the code:** `TypeScriptHelpers.SentJsonHelper` in `Haruspex.Emit.TypeScript`, whose remarks give the argument that refusing is
enough; the `JsonSent` expression in the Zod and Valibot emitters. Observed: `SentJsonTests`, and through the driver
`MssqlFunctionTests`.
