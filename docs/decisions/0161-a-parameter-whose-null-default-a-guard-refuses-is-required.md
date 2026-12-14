# A parameter whose NULL default a guard refuses is required

**Date:** 1 Dec 2026

**Decision.** Two refinements of [decision 0158](0158-a-parameter-a-guard-refuses-null-is-required.md), each claiming what the
server guarantees and 0158 left out, and one correction of it.

*A refused parameter whose default is the literal NULL is required.* Leaving it out, or sending `DEFAULT` for it, gives it NULL,
which the guard refuses, so a call that leaves it out fails as one that sends NULL. The IR records it (0.45): such a parameter
has `"defaultNull": true` beside `"hasDefault": true` and `"nullable": false`, and `IrParameter.MayBeLeftOut` is false. Its
generated schema drops `.optional()` as well as `.nullable()`, and its function binds it as it binds a parameter with no default. The
keyword `DEFAULT` as a default (`@x int = DEFAULT`) is that NULL too, and is read as it is (corrected 14 Dec 2026, when it was found
taken for a default that isn't NULL). A
default of any other value, the string `'NULL'` and a bare word among them, leaves the parameter optional. The fact is written only
on a refused parameter, where it changes a claim; on any other, a NULL default changes nothing a client does, and writing it there
would change the version of nearly every document for a fact nothing reads. So its absence says nothing of what a default is.

Every source gives the default the same way: a procedure's parameters are read from its text, by ScriptDom, whether the text is
a folder's script, a project's, a built package's or an extracted package's header and body. A package extracted from a
database holds the server's definition of the procedure, since `sys.parameters` records no default of a T-SQL procedure. A
module whose text the source doesn't hold (a CLR or encrypted one) has no body to walk, so its parameters are never refused and
claim nothing new: such a parameter with a NULL default may still be left out
(`A_procedure_whose_body_the_package_lacks_says_nothing_of_its_null_default`).

`check` reports a parameter that may no longer be left out, or may be again, while it keeps a default
(`parameter-left-out-changed`); a default that becomes or stops being NULL on a parameter that isn't refused changes no claim, so
it reports nothing. The fit check refuses a baseline whose application may leave out a parameter it now may not. A combined
document records `defaultNull` where either database does, as it refuses NULL where either does: an application built against it
must work against both, and leaving the parameter out fails against the one whose default is that NULL. The fit check then finds
the combined document fits both.

*A condition that can't raise adds no failed path.* 0158 followed a path past any `IF` whose condition wasn't only `IS [NOT] NULL`
tests of variables, as one that failed and goes on. Most conditions can't raise: `@kind = N'gift'` compares two strings. One place,
`Typer.NeverRaises`, decides it from what is observed: comparisons of integers or bits, of strings, or of two values of one type;
`BETWEEN` and `IN` of a list of the same; `LIKE` of two strings without `ESCAPE` and with a pattern whose type can't be max (a variable declared so, NULL, a literal of at
most 4,000 `nvarchar` or 2,000 `varchar` characters, or `ISNULL` of such a first argument); `ISNULL` and `COALESCE` whose conversions only widen or cut a
string short; and `NOT`, `AND`, `OR` and `IS [NOT] NULL` over them, all of operands that read a variable or a literal. Anything
else may raise. Such a condition names no error in `refusedBy`, and a write after its `IF` no longer lets the NULL through.

*A condition that raises takes the `ELSE` arm.* 0158 said such a condition takes neither arm; the server takes the `ELSE` arm, if
there is one, whatever the condition's truth would have been, and goes on after the `IF`. The `IF`s 0158 observed had no `ELSE`,
so they couldn't tell the two apart. The walk now follows the failed path through the `ELSE` arm, so a write there lets the NULL
through: `IF COALESCE(@tiny, '300') = '300' THROW … ELSE INSERT …` refused its NULL, and now accepts it.

**Context.** Observed on SQL Server 2025 RTM-CU10:

- `@x int = NULL` left out, sent `DEFAULT` by name or by position, fails at the guard; `= 5`, `= -1`, `= N'NULL'` and `= none` (a
  bare word, read as the string) pass it (`A_parameter_left_out_or_sent_default_takes_its_default_and_only_a_null_one_meets_the_guard`).
- `@x … = DEFAULT` gives NULL for every type, an alias type `NOT NULL` among them
  (`The_keyword_default_as_a_procedure_s_default_is_null_for_every_type`). `[DEFAULT]`, `"DEFAULT"` and `[NULL]` are strings, as any
  bare word is. A function, a table type and a cursor take no such default
  (`A_function_a_table_type_and_a_cursor_take_no_default_written_as_the_keyword`), and a CLR procedure's is recorded as NULL.
- `sys.parameters` has `has_default_value` 0 and `default_value` NULL for every parameter of a T-SQL procedure, and
  `OBJECT_DEFINITION` holds the header as written (`A_procedures_defaults_are_in_its_definition_and_not_in_sys_parameters`).
  SqlPackage 170.6.60's extract keeps that header in the package, and `DefaultExpressionScript` beside it
  (`A_parameters_null_default_is_read_from_a_built_package_and_from_an_extract_alike`).
- A condition that raises 244, 248 or 8134 takes the `ELSE` arm with `XACT_ABORT` off: the `INSERT` there and the one after the
  `IF` are both made (`A_condition_that_raises_an_error_takes_the_else_arm_and_the_procedure_goes_on`).
- At the ends of each type's range, and with `ARITHABORT` and `ANSI_WARNINGS` both on and both off, no comparison of two integers
  or bits, of two strings of any width and code page, or of two values of one type raises; nor do `BETWEEN`, `IN`, `LIKE` of a pattern not of a max type,
  `COALESCE` of integers or of strings, or `ISNULL` of strings or into a wider integer, its first argument NULL
  (`Comparisons_that_convert_nothing_or_only_widen_never_raise`, one comparison an `IF`, since the server stops at the first TRUE of
  an `OR`). A `LIKE` pattern of a max type past 8,000 bytes raises 8152 (4,001 characters of `nvarchar(max)`, or of `varchar(max)`
  against an `nvarchar` subject), at every setting; one of `varchar(8000)`, `char(8000)` or `nvarchar(4000)` never does, against
  an `nvarchar(max)` subject of 9,000 characters
  (`A_like_pattern_of_a_max_type_past_8000_bytes_raises_and_one_of_another_type_never_does`). The server types an `nvarchar`
  literal of 4,001 characters, and `COALESCE` of `nvarchar(10)` and `nvarchar(max)`, as max, and each raises 8152 as a pattern
  past that length; `ISNULL` of the same, first argument `nvarchar(10)`, doesn't (`A_like_pattern_literal_past_4000_nchar_is_max_and_raises`,
  `A_like_pattern_of_coalesce_takes_its_widest_argument_s_type_and_may_raise`). A string compared with an `int` raises 245, with a `date` 241,
  with a `uniqueidentifier` 8169; `ISNULL(@tinyint, 300)` 220 and `ISNULL(@int, @bigint)` 8115; arithmetic, `CAST` and `ABS` overflow;
  a subquery of two rows raises 512 and one that divides by zero 8134; `ESCAPE N'ab'` raises 506
  (`Conditions_that_convert_by_precedence_overflow_or_read_a_subquery_raise`).

**Alternatives.**
- *Record the default's value*, as a literal of the parameter's type. Each type would need an encoding, a bare word would be a string
  and a date's text converted only at the call, which may fail then; and nothing reads any value but NULL.
- *Record `defaultNull` on every parameter whose default is NULL.* A pure fact of the declaration, but nearly every document would
  change version for a fact that changes no claim outside a refused parameter.
- *Combine `defaultNull` only where both databases record it.* The combined schema would then let an application leave out a
  parameter that one database fails the call for, and the fit check refuses the combined document against that database.
- *Claim "can't raise" for every comparison the server was seen to make without an error*, such as a `decimal` with an `int` or a
  `datetime` with a `date`. Each was tried at its ends without an error, but the rules for them aren't observed as a whole, and leaving
  them out claims less.
- *Treat ARITHABORT and ANSI_WARNINGS off as the session.* With both off, an overflow gives NULL rather than an error, but a
  caller's session is its own, so a rule must hold under both.

**Reason.** Never claim more than the engine guarantees, and claim everything it does: a call that leaves out a parameter whose NULL
default the guard refuses fails at the server, so a schema that allows it allows only a failure, and a condition that can't raise
fails no call, so a path past it that failed never happens.
