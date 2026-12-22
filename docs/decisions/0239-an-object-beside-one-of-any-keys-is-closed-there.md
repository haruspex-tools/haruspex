# An object beside one of any keys is closed there

**Date:** 22 Dec 2026

**Decision.** In a union, where an object whose keys haruspex knows stands beside a type that may hold any key, the object's schema
refuses every key it doesn't list: `.strict()` in Zod, `v.strictObject` in Valibot and `"additionalProperties": false` in the JSON
Schema. A type that may hold any key is a map (a record), an object declared to allow other keys, any JSON, an unknown, or a type of the
application's own. It holds at that place alone. The same named type used anywhere else still strips, as
[decision 0008](0008-objects-strip-unknown-keys-by-default.md) says. The rule reaches every place where two variants can hold a value at
once: fields, items, a tuple's positions, a map's values, and whatever any JSON may hold.

**Context.** Zod and Valibot take the first variant of a union that accepts a value, and an object that strips accepts one with keys it doesn't know. Each
object already refused the keys its siblings list, but these siblings have none to list. The procedure `inn.nights` of the
`guesthouse` fixture returns `{"total":3}` from one branch and `{"101":2,"best":1}`, a map of rooms, from the other. The object's one key
may be absent, so its schema accepted the map and gave the application `{}`.

**What it costs.** A key added to such an object in the database is refused by an application generated before the change, where elsewhere it would be
stripped. The value can't be told from one of the sibling's, and the sibling's own schema may refuse it too.
Regenerate and deploy the application before the database change, or together with it.

**Alternatives.**

- *Put the type of any keys first.* An object with a value that the map's values can't be would be told apart, but any JSON accepts
  everything, so the object's own checks would never run.
- *Loosen the object, so that it keeps keys it doesn't know.* No key is lost, but the value is then said to be the object, whose type doesn't
  list them, and the map's values aren't checked.
- *Close it only beside a map.* It is the likeliest case, and the others lose data in the same way.
- *Leave it, and say so.* The application gets an empty object without an error. A refused value is seen, and lost data isn't.

**Reason.** Decision 0008 strips a key so that an application isn't broken by a column it doesn't use. That rests on knowing which object
the key was added to. Here the key is more likely the sibling's, and stripping it changes what the value says.

**What it doesn't reach.** The plain TypeScript types can't say it, since they check nothing. Objects in JSON text aren't closed, as the text is checked and
handed over as it is. A cycle of recursive types is gone into once: at the next object of the cycle the keys are refused, and below that a
recursive object is told apart only by its own type's schema, which strips. So a key only the sibling has, that deep, can still be lost.

**In the code:** `IrVariants` and `IrVariantKeys.Closed` in `Haruspex.Ir`, and each emitter's `TypeLowering`, where it is written.
