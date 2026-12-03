# A union's variants pair one to one

**Date:** 3 Dec 2026

**Decision.** Where a result of the baseline's or the candidate's is a union (a procedure whose branches return rows or objects
of different types), combining it joins each of the baseline's variants with the candidate's variant that corresponds to it, one
to one, rather than with the first of the candidate's it is alike to. Pairing runs in passes. Each pass goes through every one of
the baseline's variants, in order, before the next begins, and takes only a variant of the candidate's alike to it and not yet
taken:

1. one that names the same object type, with the same keys: an unchanged branch;
2. one with the same keys under another name;
3. one that names the same type: a branch whose keys changed;
4. any.

Only where every variant of the candidate's alike to it is taken does one of the baseline's join a variant that already has a
partner: the one that shares most of its keys, the first of those that share as many. A branch removed then widens, and is said
against, the type that has most of what it returned, not one it shares nothing with. Keys are the names of the type's fields and
how many columns have no name; a variant names the object type it is, or holds as an array's items, as JSON or as a record's
values. A variant of the baseline's alike to none of the candidate's is added to the union as it is. The check that refuses rows
of different numbers of columns without a name ([decision 0159](0159-an-unnamed-column-is-typed-in-its-place.md)) pairs the
variants with the same function, so the two can't disagree.

So a procedure combined with itself combines into itself, with nothing found: each branch pairs with its own. Only a real change
widens one branch's type by another's, says a possible rename (HAR6034), or reaches the fit's refusal (HAR6033).

**Why names come second to keys.** A union's types are numbered in the order its branches are written
([configuration](../configuration.md), "Names don't shift"). A procedure that returned `GetOrderRow { order_id, status }` or
`GetOrderRow2 { customer, note }`, and gains a branch before both, returns `GetOrderRow` of the new branch's keys,
`GetOrderRow2 { order_id, status }` and `GetOrderRow3 { customer, note }`. By name each unchanged branch would pair with the one
before it, and each would say its keys as possible renames; by keys each pairs with its own.

**Why each pass goes through every variant first.** Paired one variant at a time, a variant of the baseline's could take one of
the candidate's by a weaker step that a later variant would take by a stronger. The baseline's `[GetOrderRow { qty },
GetOrderRow2 { order_id, status }]` against the candidate's `[GetOrderRow { order_id, status }, GetOrderRow2 { total }]`: one
at a time, the first takes the candidate's first by name before the second can find its own keys there, and the unchanged branch
is split from itself. By passes, the second takes the candidate's first by keys, and the first then takes the free second.

**Why it is sound, whatever the pairing.** Each variant of the candidate's stays in the union, widened by whatever joins it, and a
join accepts every value of both its inputs. Each variant of the baseline's is joined into exactly one of them or added as it is.
So the union accepts every value either database returns at that place, whichever variant each of the baseline's is paired with.
The pairing decides only how exact the union is, never whether it accepts both, so it can't make a combined type narrower than
either side.

**A variant alike to none of the candidate's is added as it is.** It used to be joined into one added before it where the two were
alike. Added as it is, it is still accepted, by itself, and the union says it exactly as the baseline does. Two of the baseline's
alike to each other and to none of the candidate's are rare: two object types are always alike, so this is reached only by
values of one kind where the candidate's is another, such as strings of two lengths where the candidate returns a number. There
the union now holds both strings rather than the longer.

**Context.** Any two object types are alike, so each of the baseline's variants joined the candidate's first. An unchanged
procedure whose branches return different types was combined with every branch's type joined into the first: that type took
the other branches' keys, each optional and said as a possible rename, and every other type was written as the candidate's.
Combined with themselves, the fixtures reported 19 possible renames in bitwarden, calls, flow, kits, parcels and tariffs, and
`flow.notes_or_names`, whose branches return `{ id, note }` and `{ id, name }`, was left out, because the fit couldn't show that
one array of the first type accepts the baseline's two. A baseline side that stands for several types (decisions 0078, amended,
and 0166) was reached the same way, by procedures that hadn't changed.

**Alternatives.**
- *By name alone*, as above: an added or removed branch pairs each unchanged one after it with its neighbour.
- *By the most keys in common, in place of steps 2 to 4.* It would pair a changed branch better where its keys mostly survive,
  but it needs a measure and a way to break ties, and step 3 already pairs a branch whose keys changed and whose place didn't.
  Where every alike variant is taken, a choice by keys can't take a variant from another, so the last step uses it.
- *Add a variant of the baseline's whose alike ones are all taken as a variant of its own*, rather than joining it to one. It
  would be more exact, but it would name a type of the baseline's beside the candidate's, and a union's types share a name space
  numbered by branch, so the two could meet under one name.

**Reason.** The pairing can only make a combined type wider than it needs to be, never too narrow, so the rule is chosen for
exactness: the one that keeps an unchanged branch as it is, whether its place in the procedure moved or not.

**In the code:** `IrCombination` in `src/Haruspex.Ir` (`IrCombination.Types.cs`: one pairing, which both the union and the check
of columns without a name call); `IrCombinationTests` (`IrCombinationTests.Variants.cs`) and `IrUnnamedColumnTests`.
