# A baseline fits when the running application accepts every value the database can give it

**Date:** 18 Nov 2026

**Decision.** Whether one IR fits within another (`IrFit`) is asked of an application built against one document meeting a
database described by another, and judged on the IR's claims. Values flow two ways, and each is judged in its own
direction:

- **Results flow to the application**, so they fit when every value the database can return is one the application's types
  accept. A value that may now be null, a key or a result set that went, a key that may now be left out, a result that may
  now be absent, a type of another kind, and a length, range, number of digits, number of rows or value set that widened are
  each refused. The reverse of each (a value proved never null, a shorter string) fits. A key the application has as left out
  when null is written as optional and never null, so one that may now arrive as `null` (`INCLUDE_NULL_VALUES` added) is
  refused too. A result is judged absent as the application's function counts it (decision 0063): a `FOR JSON` set absent only
  for want of rows still arrives, so the function counts it on every call, and one that may now not be sent at all is refused. Integers of another size are compared
  by the range each allows, since every schema checks them as numbers; a `bigint` is refused either way, since a row delivers
  it as a string.
- **Parameters flow to the database**, so they fit when everything the application may send is something the procedure takes.
  A new parameter fits only with a default, and is then ignored. One removed is refused, with or without a default, since the
  application may send it and SQL Server refuses the call (error 8144). A default lost, a parameter no longer `OUTPUT` (error
  8162) and a type narrowed (`int` to `tinyint` fails with error 8114 on a value past 255; a string cut short is cut silently)
  are refused. A type widened (`int` to `bigint`) fits, since the server converts what is sent. An `OUTPUT` parameter's value comes
  back too, declared as the application's type, so it is also judged as a result is: one widened (`int` to `bigint`, or
  `nvarchar(5)` to `nvarchar(10)`) fails the call with 8114 on a value past the old range, or is cut short without an error. A date or time is compared by
  the range and fraction of its SQL type, which the IR keeps and has no other fact for: `datetime2(7)` to `smalldatetime`
  fails with error 8114 on a date past 2079, and to `datetime2(0)` rounds the fraction without an error, so both are refused;
  a type outside the list decision 0041 spells can't be compared, and a change of it is refused. In a result the IR claims no
  range or fraction for a date, and the schemas check none, so there it is compared by kind and format alone.
- **What the application doesn't know is ignored**, as its generated code ignores it: a key its type doesn't list (decision
  0008), a result set after those it knows (decision 0063), a parameter it doesn't send that has a default, a procedure it
  doesn't call. Under `"objects": "strict"` a key and a result set are refused, since the code then refuses them.
- **What can't be shown to fit doesn't.** A value that became unknown, a length counted in another unit, a value set matched
  under another fold, results that can no longer be listed: each is refused. A result the application had as unknown accepts
  anything, as its schema does. A parameter the procedure has as unknown is refused, since nothing is known of what it takes
  (`int` to `hierarchyid` fails with error 206). Unknown on both sides, it fits only when both documents name the same
  built-in type whose name is all there is to it: `hierarchyid`, `geography`, `geometry`, `sql_variant`, or `binary` or
  `varbinary` of a length. A type the database defines may change under its name, and the IR doesn't hold its definition: a
  table type that gains a column fails the old call (error 500), and an `xml` schema collection that narrows an element fails
  it (6926). So a table type, a CLR type and `xml` are refused even when named alike (`xml` too because the IR spells it alike
  with a collection and without). From IR 0.34 `xml` is a kind of its own, no longer unknown
  ([decision 0133](0133-an-xml-value-is-a-kind-of-its-own-a-branded-string.md)), and its `sql` names the collection that types
  it: an untyped `xml` parameter fits, and one typed by a collection is still refused, for the same reason (`IrFit`). That fails a module with such a parameter on every check, for a change it may not have
  made; it is sound, and carrying the definition in the IR is what would let it fit. A user's type is named with its schema,
  so one named as a built-in type is not taken for it.
- **Result sets are matched by place**, as the server sends them. A set's name (decision 0070) is the key the application's
  own function returns it under, which the running application keeps, so a name given, changed or taken away is no finding
  here: it changes the application's next build, which `check` warns of as a return shape (decision 0069).

Each finding is said as the change `IrComparison` words (`results[0][].note: became nullable`), the application's claim
before and the database's after, with whether the application refuses or ignores it and why.

**Context.** An application and its database deploy separately, so for a while the application already running meets the
database being deployed, or the reverse. A real application's trial found this the blocker: a procedure that gained a second
result set broke the running application's calls. The operation is asked both ways round: `haruspex check --baseline` with the
baseline as the application, and, later, `generate` making types that hold for both. It generalises the claim comparison of
[decision 0050](0050-check-compares-claims-not-files.md), which reports every change, to a direction, which reports only the
changes that matter to one side.

**Alternatives.**
- *Judge each emitter's output, not the IR.* The Zod module leaves some claims as comments (a value set matched ignoring case,
  a decimal's places), and the JSON Schema checks others. But the claim is what the application may rely on, in code a schema
  doesn't check (a `switch` over a value set, a non-null assertion), and an emitter added later may check it. So a grown value
  set is refused even where the Zod module would let the new value through.
- *Refuse only a removed parameter the application required.* A parameter with a default may be sent all the same, and a call
  that sends it fails, so its removal can't be shown to fit.
- *Compare integer formats exactly.* A `smallint` that becomes `tinyint` would be refused, though every value fits.
- *Treat a key that went as fitting when the application's type lists it as optional.* It is: a key the application's schema
  allows to be left out may go, since it then never arrives.

**Reason.** Fit is a soundness claim, like every claim haruspex makes: a change it passes must not break the application
already running. `BaselineFitTests` holds it to the server: each pair of procedures is deployed as the baseline and as the
candidate, and the baseline's generated functions call the candidate. A call returns exactly when nothing is refused, and each
refused pair fails on a real value, as its finding says.

**In the code:** `IrFit`, `IrFitFinding`, `IrFitVerdict`, `IrFitOptions`; `IrFitTests` and `BaselineFitTests`.

**Amended** (19 Nov 2026, [decision 0077](0077-the-ir-carries-a-table-type-s-definition.md)). The IR now holds a table type's
definition, so a table-valued parameter is judged by it rather than refused by name: what the application sends, rows of its
definition, must be rows the procedure's type takes. Another type, even of the same columns, is refused (206); so are a column
added or removed (500), one renamed or moved, which the server matches by place, one that became `NOT NULL` (515) or narrower, a
CHECK added (547), a key added (2627), a column the server fills, and a collation changed. A column widened or made nullable, a key
or CHECK removed and a default added or removed fit. `BaselineFitTests` calls each change through the old function. A CLR type and
`xml` are still refused by name.

**Amended again** (19 Nov 2026, [decision 0081](0081-binary-values-are-a-kind-of-their-own-counted-in-bytes.md)). A binary value
is a scalar of its own kind now, so `binary` and `varbinary` of a length are judged by their length in bytes as a string is by
its: a result that became longer, or lost its fixed length, is refused, and a parameter that became longer fits. A pair of
documents written before IR 0.27, both of which leave one unknown, still fits by its name. `IrFitTests.Binary.cs` holds the rules,
and `BaselineFitTests` calls a binary parameter and field through the old function.

**Amended** (3 Dec 2026). A key's presence is read before its nullability. A key the database leaves out when null never
arrives as null: SQL Server leaves the key out instead. So it fits an application whose key may be left out whatever its value
(`optional`), which accepts the key absent, even where that schema refuses null. The fit refused it as "became nullable" until
then, which left out of a combined document (decision 0073) every `FOR JSON` key from a nullable column that only one database
returns: the combined key may be left out and is never null, which is true of both. Every other key is judged as before, and its
findings are the same: a key the application requires (`always`, or left out when null and never null, which is always there)
is refused one that may be missing, and a key left out when null in the application is refused one sent as null. One case was
let through, and is now refused: a key left out when null and never null in the application, which the schemas require, met by
one that may be left out whatever its value and is never null ("presence changed from omitted-when-null to optional"). Met by one
that may also be null, it was refused already, with the same presence change, and still is, once. A value inside the key, an
array's items, a tuple's element or a record's values, has no presence, and a null there is refused as before.
`IrFitTests.LeftOutKeys.cs` holds the rules and the exact findings, `BaselineCheckTests` an application built with such a key,
and `CombinedTypesTests` calls such keys, in a row, a nested object and a nested array, against both databases.

**Amended again** (3 Dec 2026). A result's number of rows is judged in each array the database may send, where its result is a
union of arrays, one branch's rows or another's. The result's bounds are facts of every call, whichever branch runs: a `FOR JSON`
query over no rows returns no row, so any array that arrives has an item, and a query the IR proves returns one row, or at most
one, does so in every branch. The fit bounded only a result that is one array, so an application that counts on at least one
item, as every one built against a `FOR JSON` array does, was refused a procedure that now returns one of two branches' arrays
("number of items changed from at least 1 to any"), though both always send one. That left out of a combined document (decision
0073) one array against a baseline whose branches join it. Only the side that gives is bounded so,
the database's for a result. The application's union of arrays is read as before, with no bound of the result's, since its
schemas write none on a union's arrays and so accept any number of rows there: bounded, it would refuse what the running
application accepts. A database's bound only tightens what it gives, which can remove a finding and never add one, and only a
bound that holds on every call is used: the result's cardinality is joined over every branch, so one branch of one row and
another of many bound neither array, and a rowset that may be missing gets no minimum. A real narrowing is still
refused, for a union as for one array: a branch that may return no rows met by an application that counts on one, a set that may
now be missing (a missing rowset reads as no rows), a branch that may return more than one met by one that takes at most one.
A union whose arrays differ in shape is still judged array by array, and an object beside an array is still another kind.
`IrFitTests.UnionBounds.cs` holds the rules, and `BaselineFitTests` calls one array that becomes two branches' arrays, one row
that becomes two branches' one row, and one that becomes two branches' where one may return none, through the old function.

**Amended** (4 Dec 2026, [decision 0170](0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md)). The IR
now holds an `xml` schema collection's and a CLR type's definition where the source proves it, so a typed `xml` or CLR value fits
where both documents hold its definition alike, and is refused, naming what changed, where they differ. Where either holds none,
it is refused as before. A table type's CLR column, which fitted on its name alone, is now held to the same rule.

**Amended** (8 Dec 2026, [decision 0185](0185-a-baseline-s-json-content-is-judged-by-a-witness.md)). Under `check`, a JSON
parameter's content is judged too: a change the database fails on or loses, for a value the baseline's content admits, is
refused with that value; a key no longer read is warned of.

**Amended** (23 Dec 2026, [decision 0241](0241-a-type-fits-only-where-the-server-keeps-every-value.md)). Two types the IR's kind, format and
facets say alike are compared by their SQL type: `float` to `real` and `nvarchar(max)` to `varchar(max)` lose values without an
error, and are refused. An `OUTPUT` parameter's value is judged by the type it comes back into. "The schemas check none" is true of a date in a row, and not of
one in JSON, whose schema takes only the fraction its own type is written with. "What the application doesn't know is ignored" has two exceptions
without `"objects": "strict"`: a key added to one variant of a union that another variant may have, and a key an object no longer lists but may still hold.
