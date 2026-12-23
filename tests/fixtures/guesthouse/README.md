# Fixture: guesthouse

An invented guesthouse's guests and their stays, for unions in which one variant is an object whose keys haruspex knows and another may
hold any key: a map, an object declared to allow other keys, or JSON that nothing declares
([decision 0239](../../../docs/decisions/0239-an-object-beside-one-of-any-keys-is-closed-there.md)). A schema that strips the keys it
doesn't know would take the other's value and drop them. No part of it comes from a real system.

Each procedure takes `@short`, which chooses the branch:

| Procedure | With `@short = 1` | Without |
|---|---|---|
| `inn.nights` | an object with one key, `total`, absent for a guest with no stays | a map of rooms to nights |
| `inn.card` | an object with one key, `phone`, absent where it is NULL | `inn.guest.prefs`, declared in `haruspex.json` as an [object](schemas/prefs.schema.json) that allows other keys |
| `inn.contact` | rows holding that object | rows holding `inn.guest.notes`, which is any object or array |
| `inn.entry` | rows holding a tuple whose second item is that object | the same with a second key |
| `inn.rooms` | a map of rooms to objects of one key | a map of rooms to objects of two |
| `inn.best_room` | an object with one key, `best`, holding an object | a map of rooms to objects of another key |

The seed has a guest whose rooms are `101` and `best`, so that a map has a key that the object beside it lists and one that it doesn't,
and a room called `total`, so that a map is also a value of the object. A guest without a phone gives `{}` for the short card, and
preferences without the one declared key show a value none of whose keys is known. Another guest's room, preferences and notes have the
keys `constructor` and `prototype`, which are ordinary keys of JSON that Valibot's own record and loose object drop. Every procedure is run down both branches and
with no guests.
