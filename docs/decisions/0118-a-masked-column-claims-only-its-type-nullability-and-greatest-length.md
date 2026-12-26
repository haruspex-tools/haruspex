# A masked column claims only its type, nullability and greatest length

**Date:** 24 Nov 2026

**Decision.** Dynamic data masking is modelled. A column declared `MASKED WITH (FUNCTION = '…')` is masked, in a folder of
scripts, a project or a package, and so is one an `ALTER TABLE … ALTER COLUMN … ADD MASKED` that may run masks, wherever it is;
a `DROP MASKED` is followed only when it certainly runs last, in the table's own script (`MaskChange`). By default haruspex assumes
the callers don't hold `UNMASK`, so of a masked column, and of every value computed from one, it claims only the type, whether it
may be null and the greatest length. A CHECK's range and set of values, a `char`'s, `nchar`'s or `binary`'s fixed length and a
minimum length are dropped; the type's own range and digits stay. JSON computed from a masked column is unknown, since its mask
is not JSON, and a top-level `FOR JSON` that nests such JSON leaves the procedure's results unknown. The config file's
`"session": { "unmask": true }` says the callers hold `UNMASK`, and every claim comes back, unless a module of the project runs
`WITH EXECUTE AS` another user (HAR2103). The IR records the declaration in `source.session`, as it records every option there,
so the IR's format doesn't change.

What the server does, observed in `MaskingObservationTests` as a user who holds only `SELECT` and `EXECUTE`:

- **Each mask is of the column's type and no longer than it.** `default()` gives `0`, `'xxxx'` (cut to the type's length),
  `0x30`, `1900-01-01`, `false`, the zero GUID, `<masked />` for xml and `{"masked":true}` for json; `email()` gives
  `aXXX@XXXX.com`, `partial()` its prefix, padding and suffix, `random(a, b)` a value between them, `datetime("Y")` the date with
  its year 2000 and `datetime("M")` with its month January. None is padded to a `char(n)` or `binary(n)`, and an empty string
  becomes four characters, so neither a fixed length nor a minimum length holds. A `random()` range the type can't hold is refused
  when the column is declared (16005), so the type's range does.
- **A mask keeps NULL and makes none.**
- **An expression whose value comes from a masked column is masked as a whole**: `rating + 1` is `0`, `'[' + v + ']'` is
  `'xxx'`, `COUNT(rating)` is `0`, a `CASE` that may give one gives `0` in its other branches too, and so does every row of a set
  operation one of whose queries gives one. A condition doesn't mask: `CASE WHEN rating = 4 THEN 'a' ELSE 'b' END` gives `'a'` or
  `'b'`. JSON built from one (`JSON_OBJECT`, a `FOR JSON` subquery) is the text `xxxx`, and a top-level `FOR JSON` writes it into
  its text without quotes, which is not JSON.
- **A rowset function given a masked argument returns every column as its mask**: `STRING_SPLIT`'s ordinal is `0`, and so is a
  multi-statement function's literal; an inline function, which is inlined, keeps its literal. `json_query` of a masked column
  in a top-level `FOR JSON` is written as its mask, unquoted.
- **A scalar function that reads a masked column returns its mask**, even with inlining off and through a variable. A value a
  procedure keeps in a variable or a temporary table is the mask, and what is computed from it later is computed as from any
  value. A view, a derived table and a procedure's caller pass a mask on.
- **A masked column of a temporary table is not masked to the session that made it**, which owns it.
- **A user who holds `UNMASK` reads every value**, and a module declared `WITH EXECUTE AS` reads with the permissions of the user
  it runs as, whatever the caller holds.

**How.** A value carries the masked column it comes from (`Value.MaskedBy`), a fact of its own, kept by every `with` and joined
as either side's; `Value.Masked` leaves it the facets a mask keeps. Every expression the typer types counts the masked values its
operands gave (`MaskTally`), and is masked when any did, so a rule that types an expression doesn't have to pass the fact on.
Conditions are read as proofs, not typed as values, so a column one reads doesn't mask what it chooses. A scalar function call is
masked when its body may read a masked column, found by name (`MaskedReaders`), and every column of a built-in or multi-statement
rowset function's call when one of its arguments is masked.

**Where it claims less than the server.** A value kept in a variable or a body's table stays masked, though the server computes
on it as on any value; a function that only filters on a masked column, and a body that names a table with one without reading
it, are taken to read it; a masked value of unknown shape in a top-level `FOR JSON` is taken to be JSON, so the results are
unknown, and so is a json column's own mask there, though it is JSON; and one module anywhere that runs as another user keeps
every mask, whichever procedures reach it.

**Context.** Audit finding F012: nothing read `MASKED WITH`, so a masked column kept its CHECK facets and fixed length, and a
caller without `UNMASK`, the reason to mask a column, received `0` where the generated schema said 1 to 5. The guide and the
package reader said permissions can't change what a procedure returns. The maintainer, 24 Nov 2026, chose to model masking, with a
setting that restores the claims, over listing masking as an assumption of the guarantee.

**Alternatives.**
- *List masking as an assumption, and claim as if callers hold `UNMASK`.* Then the default is false for every caller a mask is
  meant for, which the guarantee exists to rule out.
- *Make a masked column unknown.* Its type, whether it may be null and its greatest length hold under every mask, and an unknown
  throws them away.
- *Mask only what each rule says.* Every rule that builds a value (a `CAST`'s fixed length, a `CASE`'s literals, a set
  operation's values) would have to pass the fact on, and one that forgot would claim what the mask breaks. Counting masked
  operands per expression leaves nothing to an expression's rule once the operands it doesn't read are read too (the amendment below).
- *Mask a value kept in a variable or a temporary table only where it was kept.* It would claim more where the server computes on
  the kept mask, but every write would have to drop the fact, and a value written in one place and read in another would follow
  the flow of the procedure, not of one expression.
- *Record the setting outside `source.session`, or the masked columns in the IR.* `source.session` is already where the IR says
  what the callers are declared to have, and it is an open map; a masked column shows in the IR as what it claims.

**Amended** (25 Dec 2026). Counting masked operands did forget some: a rule that never typed an argument never counted its mask. `COUNT(m)` is an `int` whatever
`m` is, so its rule didn't read it, and JSON that holds the count was claimed to be JSON where the server gives `xxxx`. So the rule is now: **a call or
an operator is masked when any argument is, whether or not its claim rests on that argument**, for a function haruspex doesn't
know as for one it does (`A_call_is_masked_by_any_argument`). An argument that no rule read is read for its mask alone, by a typer that records
nothing and hands back only the masked column's name, so that nothing else can come of it. It doesn't enter a view's or a function's body, which may hold warnings
of its own, but asks by name whether one may read a masked column. What only chooses, compares, orders or partitions still doesn't mask
(`What_only_chooses_or_orders_does_not_mask_the_result`).

An operand isn't always an argument. The value a method or a property is read from is one (`t.place.STAsText()`, `t.place.Lat`), and so is a column an XML method's path
names by `sql:column` (`A_method_or_property_is_masked_by_the_value_it_is_read_from_and_by_its_arguments`,
`A_column_an_xml_method_s_path_names_masks_what_it_gives`). A list of operands by kind of expression could miss a kind, so any kind the rule doesn't name has every expression
beneath it for operands: what isn't known is taken to pass a mask on.

**What isn't found is taken to be masked,** where the source has any masked column. A column of a table the source lacks, one whose name only the collation decides, one
behind a star over a missing table, a missing function, and a view or function whose body names something missing may each be a masked column, or read one
(`What_is_not_read_may_be_masked`). So may a column that an XQuery path names in any way but the plain `sql:column("name")`: XQuery allows a comment, a quoted name and
another prefix for the function's namespace, so a path that says `column` in any other way is taken to name a masked one, and so is one that holds a SQLCMD
variable. The system's own views, temporary tables and table variables aren't: none of their columns is declared masked.

**What a definition reads is proven, not presumed.** A function whose body isn't typed for its value, a view read for its mask and a table with a computed column hold no
mask only where everything they read is proven to: an object of this database, found for certain; a table of another database the source holds, with no masked column; the
system's own; a CTE where its name is in scope; or a method of a column whose type has methods. Anything else may read a masked column: a view, function or synonym of
another database, a name that two objects may have, a definition the source lacks or holds twice, and any kind of source not listed (`DefinitionReads`,
`What_a_definition_reads_in_any_way_masks_what_it_returns`, `What_a_body_reads_in_another_database_masks_what_it_returns`). A call
of `MIS.value(…)` is a method's only where the collation surely takes `MIS` for the column's name: where case tells names apart the server calls the
function (`A_column_named_in_another_case_does_not_hide_a_function`). The schemas SYS and Information_Schema are the system's by the same rule, since a
project may make its own there (`A_schema_named_as_the_systems_in_another_case_is_a_projects_own`). Another database's
schemas are told apart by its own collation, not by this one's (`Another_databases_schemas_are_told_apart_by_its_own_collation`), and so are the columns of its
tables (`Another_databases_columns_are_told_apart_by_its_own_collation`). An earlier form listed what was missing instead,
and each way of naming a thing that the list left out lost a mask.

**The assumption.** Where the source has no masked column at all, it is taken to be missing none. A project that leaves out a table with a masked column, and declares no
masked column anywhere, may be told that JSON computed from it is JSON. The alternative takes those claims away from every project that reads a table it doesn't hold,
most of which have no mask.

It may claim less than the server gives. From level 150 the server inlines a user's function, and masks its result only where that comes from the
argument, so `dbo.seven(m)`, whose body is `RETURN 7`, isn't masked there and is at 140
(`A_users_function_is_masked_by_its_argument_as_the_level_inlines_it`). The level may not be known, and whether a call is inlined depends on more
than its level, so it is taken to be masked at every one. An argument's subquery that reads a view or a function with a masked column anywhere in it is taken to give one too.

Two places dropped the mark on the way, where a value is made without an expression of its own, so counting couldn't help. An inline function's parameter now
holds its argument's mask whatever type the argument is converted to, and `UNPIVOT`'s value and name columns are masked in every row when any
column it lists is, as the server does
(`An_inline_functions_parameter_holds_its_arguments_mask_whatever_it_is_converted_to`, `Unpivot_masks_its_value_and_its_name_when_one_listed_column_is_masked`).
